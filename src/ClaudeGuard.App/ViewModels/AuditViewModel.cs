// src/ClaudeGuard.App/ViewModels/AuditViewModel.cs
using System.Collections.ObjectModel;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.SystemEnv;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class AuditRowViewModel : ObservableObject
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    [ObservableProperty] private CheckLevel level = CheckLevel.Skipped;
    [ObservableProperty] private string summary = "等待检测...";
    [ObservableProperty] private string elapsedText = "";
}

public sealed partial class AuditViewModel : ObservableObject
{
    private readonly AuditRunner runner;
    private readonly DiagnosticsExporter exporter;
    private readonly IEnvironmentService env;
    private readonly ISettingsStore settings;
    private readonly IDialogService dialogs;
    private readonly IToastService toasts;
    private readonly IUiDispatcher ui;

    [ObservableProperty] private int score;
    [ObservableProperty] private string metaText = "等待首次体检...";
    [ObservableProperty] private int passCount;
    [ObservableProperty] private int warnCount;
    [ObservableProperty] private int failCount;
    [ObservableProperty] private bool isRunning;
    public bool HasIssues => FailCount > 0 || WarnCount > 0;

    partial void OnFailCountChanged(int value) => OnPropertyChanged(nameof(HasIssues));
    partial void OnWarnCountChanged(int value) => OnPropertyChanged(nameof(HasIssues));

    public ObservableCollection<AuditRowViewModel> Rows { get; } = new();
    public event EventHandler? AuditCompleted;

    public AuditViewModel(AuditRunner runner, DiagnosticsExporter exporter, IEnvironmentService env, ISettingsStore settings, IDialogService dialogs, IToastService toasts, IUiDispatcher ui)
    {
        this.runner = runner;
        this.exporter = exporter;
        this.env = env;
        this.settings = settings;
        this.dialogs = dialogs;
        this.toasts = toasts;
        this.ui = ui;
        foreach (var c in runner.Checks)
            Rows.Add(new AuditRowViewModel { Key = c.Key, Title = c.Title });
    }

    [RelayCommand]
    public async Task RunAsync()
    {
        if (IsRunning) return;
        IsRunning = true;
        MetaText = "正在执行 18 项环境体检...";
        try
        {
            var progress = new Progress<CheckResult>(r =>
            {
                var row = Rows.FirstOrDefault(x => x.Key == r.Key);
                if (row is not null)
                {
                    row.Level = r.Level;
                    row.Summary = r.Summary;
                    row.ElapsedText = $"{r.ElapsedMs} ms";
                }
            });

            var results = await runner.RunAllAsync(progress, CancellationToken.None);
            PassCount = results.Count(r => r.Level == CheckLevel.Pass);
            WarnCount = results.Count(r => r.Level == CheckLevel.Warn);
            FailCount = results.Count(r => r.Level is CheckLevel.Fail or CheckLevel.Error);
            Score = AuditScore.Compute(results);
            MetaText = $"体检完成 ({DateTime.Now:HH:mm:ss}) · 通过 {PassCount} · 提示 {WarnCount} · 异常 {FailCount}";
            AuditCompleted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            MetaText = "体检异常：" + ex.Message;
            toasts.Show("体检异常：" + ex.Message, ToastKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private async Task RepairAsync()
    {
        var snap = runner.LastSnapshot;
        var primary = snap?.Exits.FirstOrDefault();
        var profile = RegionProfileResolver.Resolve(primary?.Country ?? snap?.Trace?.Loc, primary?.TimeZone, primary?.City);

        using (dialogs.ShowBusy("正在一键智能修复", $"正在按当前出口地区（{profile.DisplayName} · {profile.WindowsTimeZoneId}）对齐时区、区域、DNS、IPv6 与断网锁..."))
        {
            var r = await env.RepairEnvironmentAsync(
                profile,
                enableKillSwitch: settings.Current.KillSwitchEnabled,
                includeClaudeCode: settings.Current.KillSwitchIncludesClaudeCode);
            if (r.AnyFailed)
            {
                await dialogs.AlertAsync("部分修复项未完成", r.ToString());
            }
            else
            {
                toasts.Show($"已按出口地区「{profile.DisplayName}」完成一键智能修复", ToastKind.Success);
            }
        }
        await RunAsync();
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        bool raw = await dialogs.ConfirmAsync(
            "导出诊断报告（脱敏说明）",
            "默认报告会自动脱敏 IP 后两段与用户名。\n\n是否导出脱敏报告？（选「含完整信息」将包含真实出口 IP）",
            "导出脱敏报告（推荐）", "取消");
        if (!raw) return;
        var path = await exporter.ExportAsync(runner.LastSnapshot, runner.LastResults, includeSensitiveDetails: false, CancellationToken.None);
        toasts.Show($"诊断报告已导出至 {System.IO.Path.GetFileName(path)}", ToastKind.Success);
    }
}
