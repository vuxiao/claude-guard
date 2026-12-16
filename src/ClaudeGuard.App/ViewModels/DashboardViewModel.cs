// src/ClaudeGuard.App/ViewModels/DashboardViewModel.cs
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Subscriptions;
using ClaudeGuard.Core.SystemEnv;
using ClaudeGuard.Core.Telemetry;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject
{
    private static readonly SolidColorBrush GreenBrush = Frozen(0x34, 0xC7, 0x59);
    private static readonly SolidColorBrush OrangeBrush = Frozen(0xFF, 0x95, 0x00);
    private static readonly SolidColorBrush RedBrush = Frozen(0xFF, 0x3B, 0x30);

    private readonly ICoreService core;
    private readonly ICoreAssetBootstrapper assets;
    private readonly IEnvironmentService env;
    private readonly ISubscriptionService subscriptions;
    private readonly IAccountService accounts;
    private readonly ISettingsStore settings;
    private readonly LaunchCoordinator launcher;
    private readonly AuditViewModel auditVm;
    private readonly AuditRunner auditRunner;
    private readonly IDialogService dialogs;
    private readonly IToastService toasts;
    private readonly IUiDispatcher ui;
    private readonly DispatcherTimer clockTimer;
    private bool isTogglingVpn;

    [ObservableProperty] private double score;
    [ObservableProperty] private string scoreLabel = "检测中";
    [ObservableProperty] private Brush scoreBrush = GreenBrush;
    [ObservableProperty] private string heroLocation = "正在检测出口环境...";
    [ObservableProperty] private string heroMeta = "等待首次体检同步...";
    [ObservableProperty] private string vpnButtonText = "开启纯净环境";
    [ObservableProperty] private bool isConnected;
    [ObservableProperty] private string dnsTitle = "--";
    [ObservableProperty] private string dnsSub = "等待检测";
    [ObservableProperty] private string clockTitle = "出口本地时间";
    [ObservableProperty] private string usClockTime = "--:--:--";
    [ObservableProperty] private string usClockDate = "Pacific Time";
    private string activeTimeZoneId = "Pacific Standard Time";
    private string activeRegionShort = "纯净";
    [ObservableProperty] private string auditSummary = "--";
    [ObservableProperty] private string auditSub = "等待检测";
    [ObservableProperty] private string desktopBadge = "未运行 · 安检启动";
    [ObservableProperty] private string webBadge = "未运行 · 独立隔离浏览器";
    [ObservableProperty] private string cliBadge = "未运行 · 隔离终端";

    public event EventHandler? OpenAuditRequested;
    public event EventHandler? OpenSubsRequested;

    public DashboardViewModel(
        ICoreService core,
        ICoreAssetBootstrapper assets,
        IEnvironmentService env,
        ISubscriptionService subscriptions,
        IAccountService accounts,
        ISettingsStore settings,
        LaunchCoordinator launcher,
        AuditViewModel auditVm,
        AuditRunner auditRunner,
        ITelemetryService telemetry,
        IDialogService dialogs,
        IToastService toasts,
        IUiDispatcher ui)
    {
        this.core = core;
        this.assets = assets;
        this.env = env;
        this.subscriptions = subscriptions;
        this.accounts = accounts;
        this.settings = settings;
        this.launcher = launcher;
        this.auditVm = auditVm;
        this.auditRunner = auditRunner;
        this.dialogs = dialogs;
        this.toasts = toasts;
        this.ui = ui;

        auditVm.AuditCompleted += (_, _) => ui.Post(SyncFromAudit);
        telemetry.FrameUpdated += (_, frame) => ui.Post(() => SyncFromTelemetry(frame));

        clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clockTimer.Tick += (_, _) => UpdateClock();
        clockTimer.Start();
        UpdateClock();
    }

    private void UpdateClock()
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(activeTimeZoneId);
            var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
            UsClockTime = now.ToString("HH:mm:ss");
            UsClockDate = $"{now:yyyy-MM-dd} ({tz.Id})";
        }
        catch { UsClockTime = DateTime.Now.ToString("HH:mm:ss"); }
    }

    private void SyncFromAudit()
    {
        Score = auditVm.Score;
        if (auditVm.FailCount > 0) { ScoreLabel = "需处理"; ScoreBrush = RedBrush; }
        else if (auditVm.WarnCount > 0) { ScoreLabel = "已保护"; ScoreBrush = OrangeBrush; }
        else { ScoreLabel = "纯净满分"; ScoreBrush = GreenBrush; }

        var snap = auditRunner.LastSnapshot;
        if (snap is not null)
        {
            var primary = snap.Exits.FirstOrDefault();
            var profile = RegionProfileResolver.Resolve(primary?.Country ?? snap.Trace?.Loc, primary?.TimeZone, primary?.City);
            activeTimeZoneId = profile.WindowsTimeZoneId;
            activeRegionShort = profile.DisplayName.Split('·')[0].Trim();
            ClockTitle = $"{profile.DisplayName}本地时间";
            UpdateClock();

            HeroLocation = primary is not null
                ? $"{primary.City ?? primary.Ip.ToString()}, {primary.Country}"
                : (snap.Mode == VpnRuntimeMode.Disconnected ? "未连接代理环境" : "代理环境已连接");
            HeroMeta = $"{primary?.Ip.ToString() ?? snap.Trace?.Ip ?? "--"} · CF {snap.Trace?.Colo ?? "--"} · {snap.Mode}";

            DnsTitle = snap.Dns is { Ok: true, Geo: not null }
                && !snap.Dns.Geo.Contains("China", StringComparison.OrdinalIgnoreCase)
                && !snap.Dns.Geo.Contains("Hong Kong", StringComparison.OrdinalIgnoreCase)
                ? $"零泄露 · {profile.CountryCode}" : (snap.Dns?.Ok == true ? "需关注" : "待核验");
            DnsSub = snap.Dns?.Geo ?? "等待检测";
        }

        int total = Math.Max(1, auditVm.Rows.Count);
        AuditSummary = $"{auditVm.PassCount} / {total} 通过";
        AuditSub = auditVm.FailCount > 0 ? $"{auditVm.FailCount} 项异常 · 点击查看 →" : $"查看全部 {total} 项详情 →";
    }

    private void SyncFromTelemetry(TelemetryFrame frame)
    {
        IsConnected = frame.Mode == VpnRuntimeMode.BuiltInCore;
        VpnButtonText = frame.Mode switch
        {
            VpnRuntimeMode.BuiltInCore => "已接管 · 还原",
            VpnRuntimeMode.ExternalClash => "一键接管环境",
            _ => "开启纯净环境"
        };

        DesktopBadge = frame.Apps.DesktopRunning
            ? (frame.Findings.ActiveConnections.Count > 0 ? $"● 运行中 · {frame.Findings.ActiveConnections.Count} 条代理连接" : $"● 运行中 · {activeRegionShort}护航")
            : "未运行 · 安检启动";
        WebBadge = frame.Apps.WebRunning ? "● 隔离浏览器运行中" : $"未运行 · 独立{activeRegionShort}浏览器";
        CliBadge = frame.Apps.CliRunning ? "● 终端运行中" : $"未运行 · {activeRegionShort}隔离终端";

        if (frame.Health == NetworkHealthState.NoPhysicalNetwork)
        {
            Score = 0;
            ScoreLabel = "已断网";
            ScoreBrush = RedBrush;
            HeroLocation = "网络已断开";
            HeroMeta = "系统无可用网络 · 请检查 Wi-Fi 或网线";
            DnsTitle = "无网络";
            DnsSub = "等待网络恢复";
            return;
        }
        if (frame.Health == NetworkHealthState.ProxyUnreachable)
        {
            Score = 0;
            ScoreLabel = "连接超时";
            ScoreBrush = RedBrush;
            HeroLocation = "代理节点不可达";
            HeroMeta = "节点无响应或外网中断 · 请前往「节点」页测速切换";
            DnsTitle = "连接超时";
            DnsSub = "代理通道无响应";
            return;
        }
        if (frame.Health == NetworkHealthState.VpnDisconnected)
        {
            HeroLocation = "未连接代理 VPN";
            HeroMeta = "点击右侧按钮一键开启纯净 AI 环境";
            return;
        }

        if (frame.ActiveNodePingMs > 0 && auditRunner.LastSnapshot is not null)
        {
            var primary = auditRunner.LastSnapshot.Exits.FirstOrDefault();
            var ks = frame.KillSwitch?.State == KillSwitchState.Armed ? "断网锁 ON" : "断网锁待命";
            HeroMeta = $"{primary?.Ip.ToString() ?? "--"} · CF {auditRunner.LastSnapshot.Trace?.Colo ?? "--"} · {frame.ActiveNodePingMs}ms · {ks}";
        }
    }

    [RelayCommand]
    private async Task ToggleVpnAsync()
    {
        if (isTogglingVpn) return;
        isTogglingVpn = true;
        try
        {
            await ToggleVpnCoreAsync();
        }
        finally
        {
            isTogglingVpn = false;
        }
    }

    private async Task ToggleVpnCoreAsync()
    {
        var mode = await core.RefreshModeAsync();
        if (mode == VpnRuntimeMode.BuiltInCore)
        {
            bool yes = await dialogs.ConfirmAsync("一键还原为日常环境？",
                "将安全关闭内置 VPN，并恢复接管前的系统时区、区域格式、DNS 与代理设置。", "立即还原", "保持接管", isDanger: true);
            if (!yes) return;
            using (dialogs.ShowBusy("正在还原系统环境", "正在安全停止内核并恢复原始系统设置..."))
            {
                var r = await env.RestoreAsync();
                toasts.Show(r.AllOk ? "已一键还原为日常环境" : r.ToString(), r.AllOk ? ToastKind.Success : ToastKind.Warning);
            }
            await auditVm.RunCommand.ExecuteAsync(null);
            return;
        }

        // 1. 三态智能决策：有订阅走模式一(单跳内置TUN)；0订阅时自动检测本地端口走模式二(内核TUN串联)或第三方TUN走模式三(协同内核防护)
        if (await subscriptions.GetActiveAsync() is null)
        {
            var auto = await subscriptions.AutoImportFromLocalAsync();
            if (auto.Ok && auto.Value is not null)
            {
                toasts.Show($"已自动导入本机订阅：{auto.Value.Item.Name}（{auto.Value.Item.NodeCount} 个节点）", ToastKind.Success, 4000);
            }
            else
            {
                var foreignTun = ClaudeGuard.Core.Infrastructure.NetUtil.FindTunInterface();
                if (foreignTun is not null && !foreignTun.IsOurs)
                {
                    // 模式三：保留第三方 TUN，叠加防火墙断网锁 + IPv6/DNS 防泄露 + 按出口 IP 自动对齐全栈环境
                    bool overlay = await dialogs.ConfirmAsync(
                        "检测到第三方 TUN 代理在线（协同防护模式）",
                        $"当前尚未配置订阅，但检测到外部虚拟网卡（{foreignTun.Name}）正在工作。\n\n是否保留当前外部代理，并由 Claude Guard 叠加内核防火墙断网锁、防泄露与按出口 IP 对齐系统/浏览器/Claude 环境？",
                        "开启协同防护", "去添加订阅");
                    if (!overlay) { OpenSubsRequested?.Invoke(this, EventArgs.Empty); return; }

                    using (dialogs.ShowBusy("正在开启协同内核防护", "正在对齐出口时区、语言、DNS/IPv6 防泄露与防火墙断网锁..."))
                    {
                        var primary = auditRunner.LastSnapshot?.Exits.FirstOrDefault();
                        var profile = RegionProfileResolver.Resolve(primary?.Country ?? auditRunner.LastSnapshot?.Trace?.Loc, primary?.TimeZone, primary?.City);
                        var rep = await env.RepairEnvironmentAsync(profile, settings.Current.KillSwitchEnabled, settings.Current.KillSwitchIncludesClaudeCode);
                        toasts.Show(rep.AnyFailed ? rep.ToString() : $"已开启协同内核防护（对齐 {profile.DisplayName}）", rep.AnyFailed ? ToastKind.Warning : ToastKind.Success, 5000);
                    }
                    await auditVm.RunCommand.ExecuteAsync(null);
                    return;
                }

                var upstreamPort = await core.DetectLocalUpstreamProxyPortAsync();
                if (upstreamPort is { } port)
                {
                    // 模式二：免订阅 · 内置 ClaudeGuardTUN 串联本地代理端口
                    bool chain = await dialogs.ConfirmAsync(
                        $"免订阅 · 内核级串联本地代理（127.0.0.1:{port}）",
                        $"当前尚未配置订阅，但检测到本机端口 {port} 有可用代理。\n\n将由内置 ClaudeGuardTUN 在内核层接管全部 Claude 流量并自动转发至 127.0.0.1:{port}（自动放行上游代理防回环），同时对齐系统/浏览器环境与防火墙断网锁。",
                        "立即串联接管", "去添加订阅");
                    if (!chain) { OpenSubsRequested?.Invoke(this, EventArgs.Empty); return; }

                    if (!assets.GetStatus().Ready)
                    {
                        using (dialogs.ShowBusy("正在初始化内置内核与规则库", "正在下载 Mihomo 内核与规则库..."))
                        {
                            var init = await assets.EnsureAsync(progress: null, CancellationToken.None);
                            if (!init.Ok) { await dialogs.AlertAsync("初始化失败", init.Message); return; }
                        }
                    }

                    using (dialogs.ShowBusy("正在启动内核级串联接管", $"正在启动 ClaudeGuardTUN → 127.0.0.1:{port} 并对齐全栈环境..."))
                    {
                        var chainRes = await core.StartUpstreamChainAsync(port);
                        if (!chainRes.Ok) { await dialogs.AlertAsync("串联接管失败", chainRes.Message); return; }
                        var primary = auditRunner.LastSnapshot?.Exits.FirstOrDefault();
                        var profile = RegionProfileResolver.Resolve(primary?.Country ?? auditRunner.LastSnapshot?.Trace?.Loc, primary?.TimeZone, primary?.City);
                        await env.RepairEnvironmentAsync(profile, settings.Current.KillSwitchEnabled, settings.Current.KillSwitchIncludesClaudeCode);
                    }
                    toasts.Show($"内核级 TUN 已串联 127.0.0.1:{port}", ToastKind.Success, 5000);
                    await auditVm.RunCommand.ExecuteAsync(null);
                    return;
                }

                await dialogs.AlertAsync("请先添加代理订阅",
                    "当前尚未配置任何代理订阅，且未检测到运行中的本地代理。\n\n将为你自动跳转到「订阅与规则」页，粘贴订阅链接或导入 YAML 后即可一键开启。");
                OpenSubsRequested?.Invoke(this, EventArgs.Empty);
                return;
            }
        }

        // 2. 再检查内核或规则库：缺失则自动下载、SHA-256 校验并安装（开箱即用）
        if (!assets.GetStatus().Ready)
        {
            using (dialogs.ShowBusy("正在初始化内置内核与规则库", "首次接管需要补齐 Mihomo 内核与地理/分流规则库..."))
            {
                var init = await assets.EnsureAsync(progress: null, CancellationToken.None);
                if (!init.Ok)
                {
                    await dialogs.AlertAsync("初始化失败", init.Message);
                    return;
                }
            }
        }

        var externalApps = core.GetRunningExternalProxyApps();
        bool takeOver = mode == VpnRuntimeMode.ExternalClash || externalApps.Count > 0;
        if (takeOver)
        {
            var appList = externalApps.Count > 0 ? string.Join("、", externalApps) : "外部 Clash";
            bool yes = await dialogs.ConfirmAsync("接管整机为纯净 AI 环境？",
                $"检测到本机正在运行外部代理（{appList}）。\n\n将先优雅关闭它们以避免双 TUN / 路由冲突，再由本软件内置 Mihomo 核心独立接管整机，并按出口 IP 自动对齐时区、语言与浏览器指纹。",
                "一键接管", "取消");
            if (!yes) return;
        }

        using (dialogs.ShowBusy("正在配置纯净 AI 环境", "正在启动内置 Mihomo 内核并按出口 IP 智能对齐时区、区域与 DNS 防泄露..."))
        {
            var primary = auditRunner.LastSnapshot?.Exits.FirstOrDefault();
            var profile = RegionProfileResolver.Resolve(primary?.Country ?? auditRunner.LastSnapshot?.Trace?.Loc, primary?.TimeZone, primary?.City);
            var opts = new TakeoverOptions(
                TakeOverExternalClash: takeOver,
                EnableKillSwitch: settings.Current.KillSwitchEnabled,
                IncludeClaudeCodeInKillSwitch: settings.Current.KillSwitchIncludesClaudeCode,
                SyncUserEnvProxy: settings.Current.SyncTerminalProxyEnv,
                TargetTimeZoneId: profile.WindowsTimeZoneId,
                TargetIanaTimeZone: profile.IanaTimeZone,
                TargetCulture: profile.Culture);
            var r = await env.TakeOverAsync(opts);
            if (!r.AllOk)
            {
                await dialogs.AlertAsync("接管遇到异常", r.ToString());
                return;
            }
        }
        toasts.Show("整机已切换为纯净 AI 环境", ToastKind.Success);
        await auditVm.RunCommand.ExecuteAsync(null);

        // 若新连接节点的出口 IP 所在时区与当前系统时区不同，自动按新出口二次对齐
        var postPrimary = auditRunner.LastSnapshot?.Exits.FirstOrDefault();
        if (postPrimary is not null)
        {
            var postProfile = RegionProfileResolver.Resolve(postPrimary.Country, postPrimary.TimeZone, postPrimary.City);
            if (!string.Equals(RegionalSettings.CurrentTimeZoneId(), postProfile.WindowsTimeZoneId, StringComparison.OrdinalIgnoreCase))
            {
                await env.RepairEnvironmentAsync(postProfile, settings.Current.KillSwitchEnabled, settings.Current.KillSwitchIncludesClaudeCode);
                await auditVm.RunCommand.ExecuteAsync(null);
            }
        }
    }

    [RelayCommand]
    private void OpenAudit() => OpenAuditRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private Task RefreshAuditAsync() => auditVm.RunCommand.ExecuteAsync(null);

    [RelayCommand]
    private async Task LaunchDesktopAsync()
    {
        var slot = await accounts.GetActiveSlotAsync(AccountPlatformKind.ClaudeDesktop);
        await launcher.LaunchAsync(AccountPlatformKind.ClaudeDesktop, slot);
    }

    [RelayCommand]
    private async Task LaunchWebAsync()
    {
        var slot = await accounts.GetActiveSlotAsync(AccountPlatformKind.Web);
        await launcher.LaunchAsync(AccountPlatformKind.Web, slot);
    }

    [RelayCommand]
    private async Task LaunchCliAsync()
    {
        var slot = await accounts.GetActiveSlotAsync(AccountPlatformKind.ClaudeCode);
        await launcher.LaunchAsync(AccountPlatformKind.ClaudeCode, slot);
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
