// src/ClaudeGuard.App/Bootstrapper.cs
using ClaudeGuard.App.Services;
using ClaudeGuard.App.ViewModels;
using ClaudeGuard.App.Views;
using ClaudeGuard.Core;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.App;

public static class Bootstrapper
{
    public static ServiceProvider BuildServices(bool includeUi)
    {
        var services = new ServiceCollection();
        var paths = new AppPaths();
        paths.EnsureUserDirectories();
        var fileLog = new FileLogProvider(paths);

        services.AddSingleton<IAppPaths>(paths);
        services.AddSingleton(fileLog);
        services.AddLogging(b => b
            .ClearProviders()
            .AddProvider(fileLog)
            .SetMinimumLevel(LogLevel.Information)
            .AddFilter("System.Net.Http.HttpClient", LogLevel.Warning));
        services.AddClaudeGuardCore();

        if (includeUi)
        {
            services.AddSingleton<IUiDispatcher, UiDispatcher>();
            services.AddSingleton<DialogService>();
            services.AddSingleton<IDialogService>(sp => sp.GetRequiredService<DialogService>());
            services.AddSingleton<ToastService>();
            services.AddSingleton<IToastService>(sp => sp.GetRequiredService<ToastService>());
            services.AddSingleton<ITrayService, TrayService>();
            services.AddSingleton<LaunchCoordinator>();
            services.AddSingleton<TrafficViewModel>();
            services.AddSingleton<SettingsViewModel>();

            services.AddSingleton<LogViewModel>();
            services.AddSingleton<AuditViewModel>();
            services.AddSingleton<DashboardViewModel>();
            services.AddSingleton<SubscriptionsViewModel>();
            services.AddSingleton<NodesViewModel>();
            services.AddSingleton<AccountsViewModel>();
            services.AddSingleton<ShellViewModel>();
            services.AddSingleton<ShellWindow>();
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
