// src/ClaudeGuard.Core/Mihomo/ICoreService.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.Mihomo;

public enum VpnRuntimeMode { Disconnected, BuiltInCore, ExternalClash }
public enum RoutingMode { Rule, Global, Direct }
public enum CoreLifecycle { Stopped, Starting, Running, Stopping }

/// <summary>出口代理端点：探针与浏览器、终端都从这里取，不再各自探测端口。</summary>
public sealed record ProxyEndpoint(string Host, int Port, string HttpClientName)
{
    public string HttpUri => $"http://{Host}:{Port}";
    public string Socks5Uri => $"socks5://{Host}:{Port}";
    public static readonly ProxyEndpoint BuiltIn = new(Brand.LoopbackHost, Brand.MixedPort, HttpClientNames.ViaProxy);
    public static readonly ProxyEndpoint External = new(Brand.LoopbackHost, Brand.ExternalMixedPort, HttpClientNames.ViaExternalProxy);
}

public sealed record CoreExitInfo(long Generation, int? ExitCode, string? LastError, IReadOnlyList<string> RecentOutput);

public enum StartOutcome { StartedBuiltIn, AlreadyRunning, ReusedExternal }

public interface ICoreService
{
    VpnRuntimeMode Mode { get; }
    CoreLifecycle Lifecycle { get; }
    DateTimeOffset? ConnectedSince { get; }
    /// <summary>Disconnected 时为 null。</summary>
    ProxyEndpoint? ActiveProxyEndpoint { get; }
    /// <summary>本次接管中被停止的外部服务（供环境快照记录并在还原时恢复）。</summary>
    IReadOnlyList<string> StoppedExternalServices { get; }
    /// <summary>检测本机当前运行的其他代理客户端进程名（Clash Verge / Mihomo Party / v2rayN / FlClash / Sing-box 等）。</summary>
    IReadOnlyList<string> GetRunningExternalProxyApps();
    /// <summary>探测本机是否已有可用代理端口（7897/7890/10808/10809/2080/1080），供免订阅串联接管。</summary>
    Task<int?> DetectLocalUpstreamProxyPortAsync(CancellationToken ct = default);
    Task<OperationResult<StartOutcome>> StartUpstreamChainAsync(int upstreamPort, CancellationToken ct = default);
    event EventHandler<VpnRuntimeMode>? ModeChanged;
    /// <summary>仅当内核在 Running 状态下非预期退出时触发（启动失败不会触发，修复 BUG-02）。</summary>
    event EventHandler<CoreExitInfo>? UnexpectedExit;
    Task<VpnRuntimeMode> RefreshModeAsync(CancellationToken ct = default);
    Task<OperationResult<StartOutcome>> StartAsync(bool takeOverExternal, CancellationToken ct = default);
    Task<OperationResult> StopAsync(CancellationToken ct = default);
    /// <summary>用当前激活订阅 + 自定义规则 + 路由模式重新生成配置并应用（运行中热重载）。</summary>
    Task<OperationResult> ApplyActiveConfigAsync(CancellationToken ct = default);
    /// <summary>先持久化到设置，运行中再即时切换（修复 BUG-03 / BUG-21）。</summary>
    Task<OperationResult> SetRoutingModeAsync(RoutingMode routing, CancellationToken ct = default);
}
