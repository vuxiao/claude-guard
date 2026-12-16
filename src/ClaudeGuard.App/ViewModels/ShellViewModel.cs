// src/ClaudeGuard.App/ViewModels/ShellViewModel.cs
using System.Windows.Media;
using ClaudeGuard.App.Converters;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Sentinel;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Subscriptions;
using ClaudeGuard.Core.SystemEnv;
using ClaudeGuard.Core.Telemetry;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class ShellViewModel : ObservableObject
{
    private static readonly SolidColorBrush GreenDot = Frozen(0x34, 0xC7, 0x59);
    private static readonly SolidColorBrush BlueDot = Frozen(0x00, 0x7A, 0xFF);
    private static readonly SolidColorBrush RedDot = Frozen(0xFF, 0x3B, 0x30);
    private static readonly SolidColorBrush GrayDot = Frozen(0x8E, 0x8E, 0x93);

    public DashboardViewModel Dashboard { get; }
    public SubscriptionsViewModel Subscriptions { get; }
    public NodesViewModel Nodes { get; }
    public AuditViewModel Audit { get; }
    public AccountsViewModel Accounts { get; }
    public SettingsViewModel Settings { get; }
    public DialogService Dialogs { get; }
    public ToastService Toasts { get; }

    private readonly ICoreService core;
    private readonly IEnvironmentService env;
    private readonly ISubscriptionService subscriptionService;
    private readonly ITelemetryService telemetry;
    private readonly ISentinelService sentinel;
    private readonly ICrashMarker crashMarker;
    private readonly ISettingsStore settingsStore;
    private readonly IUiDispatcher ui;
    private bool initialized;
    private NetworkHealthState? lastHealth;
    private VpnRuntimeMode? lastMode;
    private DateTimeOffset lastAutoAuditAt = DateTimeOffset.MinValue;

    [ObservableProperty] private object currentPage;
    [ObservableProperty] private bool isDashboardSelected = true;
    [ObservableProperty] private bool isSubsSelected;
    [ObservableProperty] private bool isNodesSelected;
    [ObservableProperty] private bool isAuditSelected;
    [ObservableProperty] private bool isAccountsSelected;
    [ObservableProperty] private bool isSettingsSelected;
    [ObservableProperty] private string topPillText = "正在初始化...";
    [ObservableProperty] private Brush topPillDotBrush = GrayDot;
    [ObservableProperty] private string sidebarModeText = "检测内核中...";
    [ObservableProperty] private string sidebarSpeedText = "↑ 0 B/s   ↓ 0 B/s";
    [ObservableProperty] private string sidebarSentinelText = "● L3 透明哨兵待命";

    public ShellViewModel(
        DashboardViewModel dashboard,
        SubscriptionsViewModel subscriptions,
        NodesViewModel nodes,
        AuditViewModel audit,
        AccountsViewModel accounts,
        SettingsViewModel settings,
        DialogService dialogs,
        ToastService toasts,
        ICoreService core,
        IEnvironmentService env,
        ISubscriptionService subscriptionService,
        ITelemetryService telemetry,
        ISentinelService sentinel,
        ICrashMarker crashMarker,
        ISettingsStore settingsStore,
        IUiDispatcher ui)
    {
        Dashboard = dashboard;
        Subscriptions = subscriptions;
        Nodes = nodes;
        Audit = audit;
        Accounts = accounts;
        Settings = settings;
        Dialogs = dialogs;
        Toasts = toasts;
        this.core = core;
        this.env = env;
        this.subscriptionService = subscriptionService;
        this.telemetry = telemetry;
        this.sentinel = sentinel;
        this.crashMarker = crashMarker;
        this.settingsStore = settingsStore;
        this.ui = ui;

        currentPage = dashboard;
        dashboard.OpenAuditRequested += (_, _) => Navigate("Audit");
        dashboard.OpenSubsRequested += (_, _) => Navigate("Subs");
        telemetry.FrameUpdated += (_, frame) => this.ui.Post(() => OnTelemetry(frame));
        sentinel.AlertRaised += (_, alert) => this.ui.Post(() => Toasts.Show(alert.Message, ToastKind.Error, 6000));
    }

    public async Task InitializeAsync()
    {
        Settings.LoadFromStore();

        var crashInfo = crashMarker.ReadPrevious();
        if (crashInfo is not null)
        {
            Toasts.Show($"上次运行于 {crashInfo.At.LocalDateTime:HH:mm} 异常退出，如系统仍处于环境接管可一键还原", ToastKind.Warning, 6000);
            crashMarker.Clear();
        }
        else if (env.HasPendingRestore && await core.RefreshModeAsync() == VpnRuntimeMode.Disconnected)
        {
            // 最坏情况兜底：电脑意外断电/重启后，上次接管快照仍在但内置内核未运行 → 主动询问一键还原或重新接管
            bool restoreNow = await Dialogs.ConfirmAsync(
                "检测到上次未还原的接管状态",
                "上次接管后电脑可能经历了重启或意外断电，当前内置 VPN 未在运行，但系统设置或防火墙断网锁仍处于接管状态。\n\n是否立即一键还原为日常环境？（点「稍后处理」可点击「开启纯净环境」重新续接）",
                "立即一键还原", "稍后处理");
            if (restoreNow)
            {
                using (Dialogs.ShowBusy("正在还原系统环境", "正在安全恢复原始时区、区域、DNS、IPv6 与防火墙规则..."))
                {
                    var r = await env.RestoreAsync();
                    Toasts.Show(r.AllOk ? "已恢复为日常环境" : r.ToString(), r.AllOk ? ToastKind.Success : ToastKind.Warning, 5000);
                }
            }
        }

        // 若本机尚无任何订阅，启动时自动从 Clash Verge 当前配置或旧版目录导入，做到开箱即用
        if (await subscriptionService.GetActiveAsync() is null)
        {
            var auto = await subscriptionService.AutoImportFromLocalAsync();
            if (auto.Ok && auto.Value is not null)
                Toasts.Show($"已自动导入本机订阅：{auto.Value.Item.Name}（{auto.Value.Item.NodeCount} 个节点）", ToastKind.Success, 5000);
        }

        await telemetry.StartAsync();
        await sentinel.StartAsync();

        // 启动仅触发一次全量体检（彻底消除旧版重复检测两次的 Bug！）
        await Task.WhenAll(
            Audit.RunCommand.ExecuteAsync(null),
            Subscriptions.RefreshCommand.ExecuteAsync(null),
            Nodes.RefreshCommand.ExecuteAsync(null),
            Accounts.RefreshCommand.ExecuteAsync(null));
        initialized = true;

        // 若用户开启了「启动时自动连接内置 VPN」且当前未连接且已有启用订阅，自动接管
        if (settingsStore.Current.AutoConnectOnStartup
            && await core.RefreshModeAsync() == VpnRuntimeMode.Disconnected
            && await subscriptionService.GetActiveAsync() is not null)
        {
            await Dashboard.ToggleVpnCommand.ExecuteAsync(null);
        }
    }

    private void OnTelemetry(TelemetryFrame frame)
    {
        SidebarSpeedText = $"↑ {SpeedFormatter.Format(frame.Speed.UpBytesPerSecond)}   ↓ {SpeedFormatter.Format(frame.Speed.DownBytesPerSecond)}";

        // 实时断网 / 节点超时 / 模式切换智能感知与自动恢复体检
        if (initialized)
        {
            bool becameOffline = frame.Health is NetworkHealthState.NoPhysicalNetwork or NetworkHealthState.ProxyUnreachable
                && lastHealth is not (NetworkHealthState.NoPhysicalNetwork or NetworkHealthState.ProxyUnreachable);
            bool recoveredOnline = frame.Health == NetworkHealthState.Online
                && lastHealth is NetworkHealthState.NoPhysicalNetwork or NetworkHealthState.ProxyUnreachable;
            bool modeChanged = lastMode is not null && lastMode != frame.Mode;

            if (becameOffline)
            {
                Toasts.Show(frame.HealthMessage ?? "检测到网络已断开", ToastKind.Error, 6000);
            }
            else if ((recoveredOnline || modeChanged) && (DateTimeOffset.UtcNow - lastAutoAuditAt) > TimeSpan.FromSeconds(5))
            {
                lastAutoAuditAt = DateTimeOffset.UtcNow;
                if (recoveredOnline) Toasts.Show("网络已恢复，正在自动重新体检...", ToastKind.Success, 4000);
                _ = Audit.RunCommand.ExecuteAsync(null);
                _ = Nodes.RefreshCommand.ExecuteAsync(null);
            }
        }
        lastHealth = frame.Health;
        lastMode = frame.Mode;

        if (frame.Health == NetworkHealthState.NoPhysicalNetwork)
        {
            SidebarModeText = "● 网络已断开";
            SidebarSentinelText = "⚠ 系统无可用网络";
            TopPillDotBrush = RedDot;
            TopPillText = "网络已断开 · 无外网连接";
            return;
        }
        if (frame.Health == NetworkHealthState.ProxyUnreachable)
        {
            SidebarModeText = frame.Mode == VpnRuntimeMode.BuiltInCore ? "● 内置 VPN（超时）" : "● 外部 Clash（超时）";
            SidebarSentinelText = "⚠ 节点不可达，请切换可用节点";
            TopPillDotBrush = RedDot;
            TopPillText = "节点超时 · 无法连通外网";
            return;
        }

        SidebarModeText = frame.Mode switch
        {
            VpnRuntimeMode.BuiltInCore => "● 内置纯净 VPN",
            VpnRuntimeMode.ExternalClash => "● 外部 Clash 在线",
            _ => "○ 未连接"
        };
        SidebarSentinelText = frame.Findings.ConfirmedLeak
            ? $"⚠ 拦截 {frame.Findings.LeakedConnectionIds.Count} 条泄露"
            : (frame.Findings.ActiveConnections.Count > 0
                ? $"● Claude 托管 · {frame.Findings.ActiveConnections.Count} 条代理"
                : (frame.KillSwitch?.State == KillSwitchState.FirewallDisabled
                    ? "⚠ 系统防火墙已关"
                    : "● L3 TUN 透明哨兵 · 0 泄露"));

        if (frame.Mode == VpnRuntimeMode.Disconnected)
        {
            TopPillDotBrush = RedDot;
            TopPillText = "未连接代理 VPN";
        }
        else if (Audit.FailCount > 0)
        {
            TopPillDotBrush = RedDot;
            TopPillText = $"{Audit.FailCount} 项异常 · 已拦截";
        }
        else
        {
            TopPillDotBrush = frame.Mode == VpnRuntimeMode.BuiltInCore ? GreenDot : BlueDot;
            var ping = frame.ActiveNodePingMs > 0 ? $" · {frame.ActiveNodePingMs}ms" : "";
            var conns = frame.Findings.ActiveConnections.Count > 0 ? $" · {frame.Findings.ActiveConnections.Count} 条连接" : " · 实时护航";
            TopPillText = $"{Dashboard.HeroLocation}{ping}{conns}";
        }
    }

    [RelayCommand]
    private void Navigate(string page)
    {
        IsDashboardSelected = page is not ("Subs" or "Nodes" or "Audit" or "Accounts" or "Settings");
        IsSubsSelected = page == "Subs";
        IsNodesSelected = page == "Nodes";
        IsAuditSelected = page == "Audit";
        IsAccountsSelected = page == "Accounts";
        IsSettingsSelected = page == "Settings";

        CurrentPage = page switch
        {
            "Subs" => Subscriptions,
            "Nodes" => Nodes,
            "Audit" => Audit,
            "Accounts" => Accounts,
            "Settings" => Settings,
            _ => Dashboard
        };
        if (page == "Subs") _ = Subscriptions.RefreshCommand.ExecuteAsync(null);
        else if (page == "Nodes") _ = Nodes.RefreshCommand.ExecuteAsync(null);
        else if (page == "Accounts") _ = Accounts.RefreshCommand.ExecuteAsync(null);
    }

    public async Task RequestExitAsync()
    {
        bool restore = false;
        if (env.HasPendingRestore)
        {
            // 若主窗口当前最小化隐藏在托盘中，先唤出到前台，防止确认弹窗不可见导致假死
            (System.Windows.Application.Current?.MainWindow as Views.ShellWindow)?.RestoreFromTray();
            restore = await Dialogs.ConfirmAsync(
                "退出前是否还原系统环境？",
                "检测到当前系统仍处于环境接管状态。点击「还原并退出」将恢复原时区/区域并停止内核；点击「仅退出」将保持接管。",
                "还原并退出", "仅退出");
        }
        await App.Current.ExitAsync(restore);
    }

    public bool ShouldCloseToTray =>
        settingsStore.Current.CloseToTray || core.Mode == VpnRuntimeMode.BuiltInCore;

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
