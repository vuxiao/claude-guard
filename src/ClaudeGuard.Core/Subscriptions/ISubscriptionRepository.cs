// src/ClaudeGuard.Core/Subscriptions/ISubscriptionRepository.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Subscriptions;

public interface ISubscriptionRepository
{
    Task<OperationResult<IReadOnlyList<SubscriptionItem>>> LoadAllAsync(CancellationToken ct = default);
    /// <summary>原子读-改-写；索引损坏时返回失败，不写入。</summary>
    Task<OperationResult<IReadOnlyList<SubscriptionItem>>> UpdateAsync(
        Func<IReadOnlyList<SubscriptionItem>, IReadOnlyList<SubscriptionItem>> mutate, CancellationToken ct = default);
    Task<OperationResult<IReadOnlyList<ProxyNode>>> LoadNodesAsync(SubscriptionItem item, CancellationToken ct = default);
    Task SaveNodesAsync(string subscriptionId, IReadOnlyList<ProxyNode> nodes, CancellationToken ct = default);
    Task DeleteNodesAsync(string subscriptionId, CancellationToken ct = default);
}
