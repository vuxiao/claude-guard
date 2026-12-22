// src/ClaudeGuard.Core/Settings/AppSettings.cs
using ClaudeGuard.Core.Subscriptions;   // DownloadRoute { Direct, ViaProxy } 定义在第 10.3 节
namespace ClaudeGuard.Core.Settings;

public sealed record AppSettings
{
    public bool FirstRunCompleted { get; init; }
    public bool AutoConnectOnStartup { get; init; }               // 默认 false
    public bool SyncTerminalProxyEnv { get; init; }               // 默认 false：L3 TUN 全局透明接管，不污染用户代理环境变量，避免国内软件异常或断网残留
    public bool KillSwitchEnabled { get; init; } = true;
    public bool KillSwitchIncludesClaudeCode { get; init; }        // 默认不杀 CLI（SEC-21）
    public bool CloseToTray { get; init; } = true;                 // 与急停解耦
    public DownloadRoute SubscriptionDownloadRoute { get; init; } = DownloadRoute.Direct;   // 直连失败自动改走代理，绝不反向降级（第 10.6 节）
    public string RoutingMode { get; init; } = "rule";             // 持久化，内核重启后不再被重置为 rule（BUG-03）
    public string? ClaudePackageFamilyName { get; init; } = "Claude_pzs8sxrjxfjjc";   // 可配置，需实测
    public bool TrafficLogEnabled { get; init; }                   // claude-traffic 日志默认关闭（SEC-20）
    public bool AllowPlainHttpSubscription { get; init; }          // 默认拒绝 http:// 订阅（SEC-19）
    public bool AllowUnrecognizedAiExit { get; init; }             // 识别不到美国节点时 AI 组默认 REJECT（SEC-06）
}
