// src/ClaudeGuard.Core/DependencyInjection.cs
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Audit.Checks;
using ClaudeGuard.Core.SystemEnv;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Sentinel;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Subscriptions;
using ClaudeGuard.Core.Subscriptions.UriParsers;
using ClaudeGuard.Core.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace ClaudeGuard.Core;

public static class DependencyInjection
{
    public static IServiceCollection AddClaudeGuardCore(this IServiceCollection s)
    {
        // Infrastructure
        s.AddSingleton<ISecretStore, DpapiSecretStore>();
        s.AddSingleton<IProcessRunner, ProcessRunner>();
        s.AddSingleton<ProcessInspector>();
        s.AddSingleton<ISettingsStore, SettingsStore>();
        s.AddSingleton<ICrashMarker, CrashMarker>();
        s.AddSingleton(TimeProvider.System);
        s.AddClaudeGuardHttp();

        // Privileged
        s.AddSingleton<ElevatorLauncher>();
        s.AddSingleton<IPrivilegedOperations, PipePrivilegedOperations>();

        // 内核资源引导（下载在用户态，校验 + 安装在 Elevator）
        s.AddSingleton<ICoreAssetBootstrapper, CoreAssetBootstrapper>();

        // Mihomo
        s.AddSingleton<ExternalClashConfigReader>();
        s.AddSingleton<ControllerEndpoint>();
        s.AddSingleton<IMihomoApi, MihomoApi>();
        s.AddSingleton<ITrafficMonitor, TrafficMonitor>();
        s.AddSingleton<ICustomRuleStore, CustomRuleStore>();
        s.AddSingleton<UsNodeMatcher>();
        s.AddSingleton<CustomRuleValidator>();
        s.AddSingleton<IConfigBuilder, MihomoConfigBuilder>();
        s.AddSingleton<ICoreService, CoreService>();

        // Subscriptions
        s.AddSingleton<IProxyUriParser, VlessUriParser>();
        s.AddSingleton<IProxyUriParser, VmessUriParser>();
        s.AddSingleton<IProxyUriParser, TrojanUriParser>();
        s.AddSingleton<IProxyUriParser, ShadowsocksUriParser>();
        s.AddSingleton<IProxyUriParser, Hysteria2UriParser>();
        s.AddSingleton<ProxyNodePolicy>();
        s.AddSingleton<SubscriptionParser>();
        s.AddSingleton<SubscriptionDownloader>();
        s.AddSingleton<ISubscriptionRepository, SubscriptionRepository>();
        s.AddSingleton<ISubscriptionService, SubscriptionService>();

        // Environment
        s.AddSingleton<ClaudeClientConfig>();
        s.AddSingleton<SnapshotIntegrity>();
        s.AddSingleton<EnvironmentSnapshotStore>();
        s.AddSingleton<RegionalSettings>();
        s.AddSingleton<IEnvironmentService, EnvironmentService>();

        // Accounts
        s.AddSingleton<ClaudeInstallLocator>();
        s.AddSingleton<ISnapshotStore, DirectorySnapshotStore>();
        s.AddSingleton<SwitchJournal>();
        s.AddSingleton<LegacyDataMigrator>();
        s.AddSingleton<AccountStateStore>();
        s.AddSingleton<IAccountPlatform, ClaudeDesktopPlatform>();
        s.AddSingleton<ClaudeWebPlatform>();
        s.AddSingleton<IAccountPlatform>(sp => sp.GetRequiredService<ClaudeWebPlatform>());   // AppLauncher 需要具体类型
        s.AddSingleton<ClaudeCodeAuthStore>();
        s.AddSingleton<IAccountPlatform, ClaudeCodePlatform>();
        s.AddSingleton<IAccountService, AccountService>();
        s.AddSingleton<IAppLauncher, AppLauncher>();

        // Audit（顺序即界面展示顺序）
        s.AddSingleton<IAuditCheck, ProxyCheck>();
        s.AddSingleton<IAuditCheck, TunCheck>();
        s.AddSingleton<IAuditCheck, ExitIpCheck>();
        s.AddSingleton<IAuditCheck, BaselineCheck>();
        s.AddSingleton<IAuditCheck, MultiSourceIpCheck>();
        s.AddSingleton<IAuditCheck, IpReputationCheck>();
        s.AddSingleton<IAuditCheck, DnsLeakCheck>();
        s.AddSingleton<IAuditCheck, WebRtcCheck>();
        s.AddSingleton<IAuditCheck, TlsTraceCheck>();
        s.AddSingleton<IAuditCheck, EdgeRiskCheck>();
        s.AddSingleton<IAuditCheck, AnthropicReachCheck>();
        s.AddSingleton<IAuditCheck, TimeZoneCheck>();
        s.AddSingleton<IAuditCheck, LocaleCheck>();
        s.AddSingleton<IAuditCheck, Ipv6Check>();
        s.AddSingleton<IAuditCheck, RulesPinnedCheck>();
        s.AddSingleton<IAuditCheck, ProxySignatureCheck>();
        s.AddSingleton<IAuditCheck, ClientVersionCheck>();
        s.AddSingleton<IAuditCheck, AuthHygieneCheck>();
        s.AddSingleton<StunClient>();
        s.AddSingleton<IProbeHub, ProbeHub>();
        s.AddSingleton<IBaselineStore, BaselineStore>();
        s.AddSingleton<AuditRunner>();
        s.AddSingleton<PreLaunchGate>();
        s.AddSingleton<DiagnosticsExporter>();

        // Telemetry（替代 KernelFirewallGuard 的连接表审计、MainWindow 的 1s/2s/15s 三层定时器）
        s.AddSingleton<IConnectionTableReader, ConnectionTableReader>();
        s.AddSingleton<IClaudeTrafficInspector, ClaudeTrafficInspector>();
        s.AddSingleton<ITrafficLog, TrafficLogWriter>();
        s.AddSingleton<ITelemetryService, TelemetryService>();

        // Sentinel
        s.AddSingleton<LeakPolicy>();
        s.AddSingleton<ISentinelService, SentinelService>();
        return s;
    }
}
