// src/ClaudeGuard.Core/Mihomo/IMihomoApi.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Mihomo;

public interface IMihomoApi
{
    /// <summary>GET /version 且通过认证：用于确认"端口上是我们的内核"。</summary>
    Task<bool> PingAsync(CancellationToken ct = default);
    Task<OperationResult<string>> GetVersionAsync(CancellationToken ct = default);
    Task<OperationResult<IReadOnlyList<ProxyGroupInfo>>> GetGroupsAsync(CancellationToken ct = default);
    Task<OperationResult> SelectNodeAsync(string group, string node, CancellationToken ct = default);
    Task<DelayResult> TestDelayAsync(string node, CancellationToken ct = default);
    Task<OperationResult<RoutingMode>> GetRoutingModeAsync(CancellationToken ct = default);
    Task<OperationResult> SetRoutingModeAsync(RoutingMode mode, CancellationToken ct = default);
    Task<OperationResult<IReadOnlyList<RuleEntry>>> GetRulesAsync(int maxCount, CancellationToken ct = default);
    Task<OperationResult<ConnectionsSnapshot>> GetConnectionsAsync(CancellationToken ct = default);
    Task<OperationResult> CloseConnectionAsync(string id, CancellationToken ct = default);
    Task<OperationResult<int>> CloseConnectionsThroughAsync(string group, CancellationToken ct = default);
    Task<OperationResult> CloseAllConnectionsAsync(CancellationToken ct = default);
    IAsyncEnumerable<TrafficSample> StreamTrafficAsync(CancellationToken ct);
}
