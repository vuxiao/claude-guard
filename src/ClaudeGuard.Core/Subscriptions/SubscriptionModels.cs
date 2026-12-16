// src/ClaudeGuard.Core/Subscriptions/SubscriptionModels.cs
using System.Text.Json.Nodes;

namespace ClaudeGuard.Core.Subscriptions;

public enum DownloadRoute { Direct, ViaProxy }

public enum SubscriptionFormat { ClashYaml, ClashYamlBase64, ShareUriBase64, ShareUri, LocalFile, Migrated }

public sealed record SubscriptionItem(
    string Id,
    string Name,
    string? Url,
    SubscriptionFormat Format,
    DownloadRoute Route,
    int NodeCount,
    int UsNodeCount,
    long? UsedBytes,
    long? TotalBytes,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset UpdatedAt,
    bool IsActive,
    bool ValidatedByCore);

/// <param name="Raw">完整的 mihomo 节点映射（含 name/type/server/port），已经过 ProxyNodePolicy 白名单。</param>
public sealed record ProxyNode(string Name, string Type, string Server, int Port, JsonObject Raw);

public sealed record SkippedEntry(string Source, string Reason);

public sealed record ParseReport(SubscriptionFormat Format, IReadOnlyList<ProxyNode> Nodes, IReadOnlyList<SkippedEntry> Skipped)
{
    public string Summary => Skipped.Count == 0
        ? $"成功解析 {Nodes.Count} 个节点"
        : $"成功解析 {Nodes.Count} 个节点，跳过 {Skipped.Count} 条（{string.Join("；", Skipped.Take(3).Select(s => s.Reason))}{(Skipped.Count > 3 ? "…" : "")}）";
}

public sealed record SubscriptionUserInfo(long? Upload, long? Download, long? Total, DateTimeOffset? Expire)
{
    /// <summary>解析 "upload=1; download=2; total=3; expire=1700000000"（原 L410-436）。</summary>
    public static SubscriptionUserInfo? TryParse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        long? up = null, down = null, total = null;
        DateTimeOffset? expire = null;
        foreach (var part in header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (kv.Length != 2 || !long.TryParse(kv[1], out var v) || v < 0) continue;
            switch (kv[0].ToLowerInvariant())
            {
                case "upload": up = v; break;
                case "download": down = v; break;
                case "total": total = v; break;
                case "expire" when v > 0: expire = DateTimeOffset.FromUnixTimeSeconds(v); break;
            }
        }
        return new SubscriptionUserInfo(up, down, total, expire);
    }
}
