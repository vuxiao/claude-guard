// src/ClaudeGuard.App/App.xaml.cs
using System.Windows;
using System.Windows.Threading;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.SystemEnv;
using ClaudeGuard.App.Views;
using System.IO;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Sentinel;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.App;

/// <summary>仅作日志分类名使用。</summary>
public sealed class ActivationChannelLog;

public partial class App : Application
{
    private ServiceProvider? services;
    private readonly CancellationTokenSource lifetime = new();
    private ILogger<App>? logger;
    private int exiting;

    public static new App Current => (App)Application.Current;
    public IServiceProvider Services => services ?? throw new InvalidOperationException("服务尚未初始化");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();
        try
        {
            services = Bootstrapper.BuildServices(includeUi: true);
            logger = services.GetRequiredService<ILogger<App>>();
            await services.GetRequiredService<ISettingsStore>().LoadAsync(lifetime.Token);

            // 旧版 AppRoot\data 一次性迁移（第 12.9 节），随后恢复上次崩溃时未完成的账号切换（第 12.6 节）
            var migration = await services.GetRequiredService<LegacyDataMigrator>().MigrateIfNeededAsync(lifetime.Token);
            if (migration.Message.Length > 0) logger.LogInformation("旧数据迁移：{Message}", migration.Message);
            await services.GetRequiredService<IAccountService>().RecoverAllAsync(lifetime.Token);

            var tray = services.GetRequiredService<ITrayService>();
            tray.Initialize();

            var shell = services.GetRequiredService<ShellWindow>();
            MainWindow = shell;
            shell.Show();

            _ = ActivationChannel.ListenAsync(() => Dispatcher.BeginInvoke(() => shell.RestoreFromTray()),
                services.GetRequiredService<ILogger<ActivationChannelLog>>(), lifetime.Token);

            // 内核与断网锁由 Elevator 托管：UI 启动时先对账一次防火墙规则，再交给 ShellViewModel 判断是否需要恢复提示
            await services.GetRequiredService<IPrivilegedOperations>().ReconcileKillSwitchAsync(lifetime.Token);
            logger.LogInformation("Claude Guard {Version} 已启动", Core.Common.Brand.Version);
        }
        catch (Exception ex)
        {
            ReportFatal(ex, "启动失败");
            Shutdown(2);
        }
    }

    /// <summary>唯一的退出路径（替代旧版"关闭窗口但进程残留"）。</summary>
    public async Task ExitAsync(bool restoreEnvironment)
    {
        if (Interlocked.Exchange(ref exiting, 1) == 1) return;
        try
        {
            lifetime.Cancel();
            if (services is not null)
            {
                await StepAsync("停止哨兵", () => services.GetRequiredService<ISentinelService>().StopAsync());
                await StepAsync("停止遥测", () => services.GetRequiredService<ITelemetryService>().StopAsync());
                if (restoreEnvironment)
                    await StepAsync("还原环境", () => services.GetRequiredService<IEnvironmentService>().RestoreAsync());
                else if (!services.GetRequiredService<IEnvironmentService>().HasPendingRestore)
                    await StepAsync("停止内核", () => services.GetRequiredService<ICoreService>().StopAsync());
                // 若 HasPendingRestore==true 且用户选「仅退出」，刻意保留内置内核与断网锁，确保“保持接管”名副其实
                services.GetRequiredService<ICrashMarker>().Clear();
                services.GetRequiredService<ITrayService>().Dispose();
            }
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "退出清理失败");
        }
        finally
        {
            if (services is not null)
            {
                try { await services.DisposeAsync(); } catch { }
            }
            Shutdown(0);
        }
    }

    /// <summary>每个清理步骤独立捕获：任一步失败都不阻止后续步骤与 Shutdown（旧 MainWindow.Actions.cs L1240-1281 的单一 try 链）。</summary>
    private async Task StepAsync(string name, Func<Task> step)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await step().WaitAsync(cts.Token);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "退出步骤失败：{Step}", name);
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            ReportFatal(args.Exception, "界面线程未处理异常");
            args.Handled = true;   // UI 线程异常不终止进程，保留用户还原环境的机会
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            // 非 UI 线程异常无法阻止进程终止。这里刻意不停止内核：内核与断网锁归 Elevator 托管，
            // UI 崩溃后保持"失败关闭"（Claude 仍然只能走美区隧道或被防火墙阻断），
            // 下次启动由 ShellViewModel 根据崩溃标记给出恢复选项（旧 App.cs L93-96 只写日志，Job Object 随即杀死内核 → 失败开放）。
            logger?.LogCritical(args.ExceptionObject as Exception, "进程即将因未处理异常终止");
            try { services?.GetService<ICrashMarker>()?.Write(args.ExceptionObject as Exception); }
            catch (IOException) { /* 磁盘不可写时无更多可做之事 */ }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger?.LogError(args.Exception, "未观察的任务异常");
            args.SetObserved();
        };
    }

    private void ReportFatal(Exception ex, string title)
    {
        logger?.LogCritical(ex, "{Title}", title);
        var dialogs = services?.GetService<IDialogService>();
        var message = $"{ex.Message}\n\n详细信息已写入日志。若系统仍处于美区接管状态，可在概览页一键还原。";
        if (dialogs is not null && MainWindow is { IsLoaded: true })
            _ = dialogs.AlertAsync(title, message);
        else
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);   // 只在 UI 尚未建立时使用
    }

    protected override void OnExit(ExitEventArgs e)
    {
        lifetime.Dispose();
        base.OnExit(e);
    }
}
