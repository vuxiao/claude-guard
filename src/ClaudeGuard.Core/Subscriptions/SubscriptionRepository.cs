// src/ClaudeGuard.Core/Subscriptions/SubscriptionRepository.cs
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Subscriptions;

public sealed class SubscriptionRepository : ISubscriptionRepository
{
    private sealed record IndexFile(int Version, List<SubscriptionItem> Items);
    private sealed record NodeDto(string Name, string Type, string Server, int Port, JsonObject Raw);
    private sealed record NodesFile(int Version, List<NodeDto> Nodes);

    private readonly IAppPaths paths;
    private readonly ISecretStore secrets;
    private readonly ILogger<SubscriptionRepository> logger;
    private readonly ProtectedJsonStore<IndexFile> index;
    private readonly ConcurrentDictionary<string, ProtectedJsonStore<NodesFile>> nodeStores = new();

    public SubscriptionRepository(IAppPaths paths, ISecretStore secrets, ILogger<SubscriptionRepository> logger)
    {
        this.paths = paths;
        this.secrets = secrets;
        this.logger = logger;
        index = new ProtectedJsonStore<IndexFile>(paths.SubscriptionIndexFile, secrets, () => new IndexFile(1, []), logger);
    }

    public async Task<OperationResult<IReadOnlyList<SubscriptionItem>>> LoadAllAsync(CancellationToken ct = default)
    {
        try
        {
            var file = await index.ReadAsync(ct).ConfigureAwait(false);
            return OperationResult<IReadOnlyList<SubscriptionItem>>.Success(file.Items);
        }
        catch (StoreCorruptedException ex)
        {
            return OperationResult<IReadOnlyList<SubscriptionItem>>.Fail(
                $"订阅列表无法读取（可能是更换了电脑 / 重装系统导致无法解密）。原文件已保留为 {Path.GetFileName(ex.QuarantinedTo)}，请重新添加订阅。", ex);
        }
    }

    public async Task<OperationResult<IReadOnlyList<SubscriptionItem>>> UpdateAsync(
        Func<IReadOnlyList<SubscriptionItem>, IReadOnlyList<SubscriptionItem>> mutate, CancellationToken ct = default)
    {
        try
        {
            var next = await index.UpdateAsync(f => f with { Items = mutate(f.Items).ToList() }, ct).ConfigureAwait(false);
            return OperationResult<IReadOnlyList<SubscriptionItem>>.Success(next.Items);
        }
        catch (StoreCorruptedException ex)
        {
            return OperationResult<IReadOnlyList<SubscriptionItem>>.Fail("订阅列表损坏，已拒绝写入以免覆盖", ex);
        }
    }

    public async Task<OperationResult<IReadOnlyList<ProxyNode>>> LoadNodesAsync(SubscriptionItem item, CancellationToken ct = default)
    {
        try
        {
            var file = await StoreFor(item.Id).ReadAsync(ct).ConfigureAwait(false);
            var nodes = file.Nodes.Select(n => new ProxyNode(n.Name, n.Type, n.Server, n.Port, n.Raw)).ToList();
            return OperationResult<IReadOnlyList<ProxyNode>>.Success(nodes);
        }
        catch (StoreCorruptedException ex)
        {
            return OperationResult<IReadOnlyList<ProxyNode>>.Fail($"订阅「{item.Name}」的节点数据无法读取，请重新更新该订阅", ex);
        }
    }

    public async Task SaveNodesAsync(string subscriptionId, IReadOnlyList<ProxyNode> nodes, CancellationToken ct = default)
    {
        // 更新订阅：旧数据（即便损坏）整体替换；原子写保证失败时旧文件不变
        await StoreFor(subscriptionId)
            .WriteAsync(new NodesFile(1, nodes.Select(n => new NodeDto(n.Name, n.Type, n.Server, n.Port, n.Raw)).ToList()), ct)
            .ConfigureAwait(false);
    }

    public async Task DeleteNodesAsync(string subscriptionId, CancellationToken ct = default)
    {
        await StoreFor(subscriptionId).DeleteAsync(ct).ConfigureAwait(false);
        nodeStores.TryRemove(subscriptionId, out _);
    }

    private ProtectedJsonStore<NodesFile> StoreFor(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("非法订阅 Id", nameof(id));   // 防止路径穿越
        return nodeStores.GetOrAdd(id, key => new ProtectedJsonStore<NodesFile>(
            Path.Combine(paths.SubscriptionsDir, key + ".nodes"), secrets, () => new NodesFile(1, []), logger));
    }
}
