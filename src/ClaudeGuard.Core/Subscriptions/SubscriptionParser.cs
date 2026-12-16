// src/ClaudeGuard.Core/Subscriptions/SubscriptionParser.cs
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Subscriptions.UriParsers;

namespace ClaudeGuard.Core.Subscriptions;

/// <summary>识别格式 → 解析 → 白名单 → 去重；逐条报告跳过原因（替代 L439-618）。</summary>
public sealed class SubscriptionParser(IEnumerable<IProxyUriParser> uriParsers, ProxyNodePolicy policy)
{
    private readonly IReadOnlyDictionary<string, IProxyUriParser> byScheme =
        uriParsers.SelectMany(p => p.Schemes.Select(s => (s, p)))
                  .ToDictionary(x => x.s, x => x.p, StringComparer.OrdinalIgnoreCase);

    public ParseReport Parse(string raw, bool isLocalFile)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new ParseReport(SubscriptionFormat.ShareUri, [], [new SkippedEntry("", "内容为空")]);

        // 1. Clash / Mihomo YAML
        if (ClashYamlParser.LooksLikeYaml(raw))
        {
            var (nodes, error) = ClashYamlParser.Parse(raw);
            if (error is null) return Finish(isLocalFile ? SubscriptionFormat.LocalFile : SubscriptionFormat.ClashYaml,
                nodes.Select((n, i) => (Source: $"proxies[{i}]", Node: (JsonObject?)n, Error: (string?)null)));
            if (!Base64Util.TryDecode(raw.Trim(), out _))
                return new ParseReport(SubscriptionFormat.ClashYaml, [], [new SkippedEntry("YAML", error)]);
        }

        // 2. Base64 → YAML 或 URI 列表
        if (!raw.Contains("://", StringComparison.Ordinal) && Base64Util.TryDecode(raw.Trim(), out var decoded))
        {
            if (ClashYamlParser.LooksLikeYaml(decoded))
            {
                var (nodes, error) = ClashYamlParser.Parse(decoded);
                return error is null
                    ? Finish(SubscriptionFormat.ClashYamlBase64, nodes.Select((n, i) => ($"proxies[{i}]", (JsonObject?)n, (string?)null)))
                    : new ParseReport(SubscriptionFormat.ClashYamlBase64, [], [new SkippedEntry("YAML", error)]);
            }
            if (decoded.Contains("://", StringComparison.Ordinal))
                return Finish(SubscriptionFormat.ShareUriBase64, ParseUriLines(decoded));
        }

        // 3. 明文分享链接
        return Finish(SubscriptionFormat.ShareUri, ParseUriLines(raw));
    }

    private IEnumerable<(string Source, JsonObject? Node, string? Error)> ParseUriLines(string text)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith('#')) continue;
            int sep = line.IndexOf("://", StringComparison.Ordinal);
            var source = $"第 {i + 1} 行";
            if (sep <= 0) { yield return (source, null, "不是分享链接"); continue; }
            if (!byScheme.TryGetValue(line[..sep], out var parser)) { yield return (source, null, $"不支持的协议 {line[..sep]}"); continue; }
            var r = parser.Parse(line);
            yield return r.Ok ? (source, r.Value, null) : (source, null, r.Message);
        }
    }

    private ParseReport Finish(SubscriptionFormat format, IEnumerable<(string Source, JsonObject? Node, string? Error)> items)
    {
        var nodes = new List<ProxyNode>();
        var skipped = new List<SkippedEntry>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (source, raw, error) in items)
        {
            if (raw is null) { skipped.Add(new SkippedEntry(source, $"{source}：{error}")); continue; }
            var sanitized = policy.Sanitize(raw);
            if (!sanitized.Ok) { skipped.Add(new SkippedEntry(source, $"{source}：{sanitized.Message}")); continue; }

            var node = sanitized.Value!;
            // 结构化去重（原 L605-609 用字符串 Replace 改名）
            string unique = node.Name;
            for (int n = 2; !usedNames.Add(unique); n++) unique = $"{node.Name} #{n}";
            if (unique != node.Name)
            {
                node.Raw["name"] = unique;
                node = node with { Name = unique };
            }
            nodes.Add(node);
            if (nodes.Count >= ProxyNodePolicy.MaxNodesPerSubscription)
            {
                skipped.Add(new SkippedEntry("", $"节点数超过 {ProxyNodePolicy.MaxNodesPerSubscription}，其余已忽略"));
                break;
            }
        }
        return new ParseReport(format, nodes, skipped);
    }
}
