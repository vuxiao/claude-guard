// src/ClaudeGuard.App/ViewModels/SettingsViewModel.cs
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsStore settings;
    private readonly ICoreService core;
    private readonly ClaudeInstallLocator locator;
    private readonly IPrivilegedOperations privileged;
    private readonly IToastService toasts;

    [ObservableProperty] private bool autoConnectVpn;
    [ObservableProperty] private bool killSwitchEnabled;
    [ObservableProperty] private bool syncTerminalProxy;
    [ObservableProperty] private bool closeToTray;
    [ObservableProperty] private bool trafficLogEnabled;
    private bool loading;

    public SettingsViewModel(
        ISettingsStore settings,
        ICoreService core,
        ClaudeInstallLocator locator,
        IPrivilegedOperations privileged,
        IToastService toasts)
    {
        this.settings = settings;
        this.core = core;
        this.locator = locator;
        this.privileged = privileged;
        this.toasts = toasts;
        LoadFromStore();
    }

    public void LoadFromStore()
    {
        loading = true;
        var s = settings.Current;
        AutoConnectVpn = s.AutoConnectOnStartup;
        KillSwitchEnabled = s.KillSwitchEnabled;
        SyncTerminalProxy = s.SyncTerminalProxyEnv;
        CloseToTray = s.CloseToTray;
        TrafficLogEnabled = s.TrafficLogEnabled;
        loading = false;
    }

    partial void OnAutoConnectVpnChanged(bool value) => Persist(s => s with { AutoConnectOnStartup = value });
    partial void OnKillSwitchEnabledChanged(bool value)
    {
        Persist(s => s with { KillSwitchEnabled = value });
        if (!loading) _ = ApplyKillSwitchToggleAsync(value);
    }
    partial void OnSyncTerminalProxyChanged(bool value) => Persist(s => s with { SyncTerminalProxyEnv = value });
    partial void OnCloseToTrayChanged(bool value) => Persist(s => s with { CloseToTray = value });
    partial void OnTrafficLogEnabledChanged(bool value) => Persist(s => s with { TrafficLogEnabled = value });

    private void Persist(Func<AppSettings, AppSettings> mutator)
    {
        if (loading) return;
        _ = settings.UpdateAsync(mutator);
    }

    private async Task ApplyKillSwitchToggleAsync(bool enabled)
    {
        if (!enabled)
        {
            var r = await privileged.DisableKillSwitchAsync();
            if (r.Ok) toasts.Show("已实时解除防火墙断网锁", ToastKind.Info);
            return;
        }
        if (core.Mode != VpnRuntimeMode.Disconnected)
        {
            var targets = locator.FindKillSwitchPrograms(settings.Current.KillSwitchIncludesClaudeCode);
            if (targets.Count > 0)
            {
                var r = await privileged.EnableKillSwitchAsync(new KillSwitchArgs(targets, settings.Current.KillSwitchIncludesClaudeCode));
                toasts.Show(r.Ok ? $"已实时武装防火墙断网锁 ({r.Value!.RuleCount} 条规则)" : r.Message, r.Ok ? ToastKind.Success : ToastKind.Warning);
            }
        }
    }

    [RelayCommand]
    private async Task DisableKillSwitchNowAsync()
    {
        var r = await privileged.DisableKillSwitchAsync();
        toasts.Show(r.Ok ? "已立即解除防火墙断网锁" : r.Message, r.Ok ? ToastKind.Success : ToastKind.Warning);
    }
}
