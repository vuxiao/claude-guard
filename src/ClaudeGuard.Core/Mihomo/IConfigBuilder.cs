// src/ClaudeGuard.Core/Mihomo/IConfigBuilder.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Subscriptions;

namespace ClaudeGuard.Core.Mihomo;

/// <param name="AllowUnrecognizedAiExit">
/// 订阅中识别不到美国节点时，是否仍允许 AI 组使用全部节点。默认 false → AI 组为 REJECT（SEC-06）。
/// 只能由用户在设置页显式开启（文案："我确认这些节点都是美国出口"）。
/// </param>
public sealed record ConfigBuildRequest(
    IReadOnlyList<ProxyNode> Nodes,
    RoutingMode Routing,
    IReadOnlyList<CustomRule> CustomRules,
    string ControllerSecret,
    IReadOnlySet<string> AvailableRuleSets,
    bool AllowUnrecognizedAiExit = false);

public sealed record RuleStats(
    int ClaudePinned, int Gemini, int OpenAi, int Grok, int CodingAi, int AntiLeakReject,
    int RuleSets, int Custom, int Total, int UsNodes, int TotalNodes);

public interface IConfigBuilder
{
    OperationResult<string> Build(ConfigBuildRequest request);
    /// <summary>免订阅模式：构建 L3 ClaudeGuardTUN 串联本机上游代理端口的零回环配置。</summary>
    OperationResult<string> BuildUpstreamChain(int upstreamPort, RoutingMode routing, IReadOnlyList<CustomRule> customRules,
        string controllerSecret, IReadOnlySet<string> availableRuleSets);
    RuleStats ComputeStats(ConfigBuildRequest request);
}
