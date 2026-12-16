// src/ClaudeGuard.Core/Subscriptions/ISubscriptionService.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Mihomo;

namespace ClaudeGuard.Core.Subscriptions;

public sealed record SubscriptionSaveResult(SubscriptionItem Item, ParseReport Report, string ValidationNote);

public interface ISubscriptionService
{
    Task<OperationResult<IReadOnlyList<SubscriptionItem>>> ListAsync(CancellationToken ct = default);
    Task<OperationResult<SubscriptionSaveResult>> AddOrUpdateAsync(string? name, string urlOrContent,
        DownloadRoute route, string? existingId, CancellationToken ct = default);
    Task<OperationResult<SubscriptionSaveResult>> ImportFileAsync(string? name, string path, CancellationToken ct = default);
    /// <summary>自动扫描本机 Clash Verge 当前激活配置或旧版数据目录并导入为订阅。</summary>
    Task<OperationResult<SubscriptionSaveResult>> AutoImportFromLocalAsync(CancellationToken ct = default);
    /// <summary>设为激活并在内核运行时热应用。</summary>
    Task<OperationResult> ActivateAsync(string id, CancellationToken ct = default);
    Task<OperationResult> DeleteAsync(string id, CancellationToken ct = default);
    Task<OperationResult<CustomRuleValidation>> SaveCustomRulesAsync(string raw, CancellationToken ct = default);
    Task<SubscriptionItem?> GetActiveAsync(CancellationToken ct = default);
    Task<RuleStats> GetRuleStatsAsync(CancellationToken ct = default);
}
