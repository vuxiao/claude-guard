// src/ClaudeGuard.Core/Mihomo/CustomRuleValidator.cs
using System.Collections.Immutable;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.Mihomo;

/// <summary>
/// 逐行解析自定义规则：类型白名单、目标白名单、逻辑规则括号配平、禁止 MATCH、
/// 禁止把受监控的 Claude 域名路由到非 Claude / AI 组（SEC-16）。
/// </summary>
public sealed class CustomRuleValidator
{
    private static readonly ImmutableHashSet<string> DomainTypes =
        ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "DOMAIN", "DOMAIN-SUFFIX", "DOMAIN-KEYWORD", "DOMAIN-REGEX");

    private static readonly ImmutableHashSet<string> SimpleTypes = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
        "DOMAIN", "DOMAIN-SUFFIX", "DOMAIN-KEYWORD", "DOMAIN-REGEX",
        "IP-CIDR", "IP-CIDR6", "IP-SUFFIX", "IP-ASN", "GEOIP", "SRC-IP-CIDR",
        "DST-PORT", "SRC-PORT", "NETWORK", "PROCESS-NAME", "PROCESS-PATH", "RULE-SET");

    private static readonly ImmutableHashSet<string> LogicTypes = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "AND", "OR", "NOT");

    private static readonly ImmutableHashSet<string> AllowedParams = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "no-resolve", "src");

    public const int MaxRules = 500;

    public CustomRuleValidation Validate(string? content)
    {
        var rules = new List<CustomRule>();
        var issues = new List<CustomRuleIssue>();
        if (string.IsNullOrWhiteSpace(content)) return new(rules, issues);

        var targets = new HashSet<string>(RuleCatalog.GroupOrder, StringComparer.Ordinal) { "DIRECT", "REJECT", "REJECT-DROP" };
        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            int lineNo = i + 1;
            string s = lines[i].Trim();
            if (s.Length == 0 || s.StartsWith('#')) continue;

            if (s.Any(char.IsControl))
            {
                issues.Add(new(lineNo, s, "包含控制字符", true));
                continue;
            }
            if (s.StartsWith("MATCH,", StringComparison.OrdinalIgnoreCase) || s.Equals("MATCH", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new(lineNo, s, "不允许自定义 MATCH 规则（会覆盖全局兜底分流）", true));
                continue;
            }

            var parsed = Parse(s);
            if (parsed is null)
            {
                issues.Add(new(lineNo, s, "格式无效（示例：DOMAIN-SUFFIX,example.com,全球代理）", true));
                continue;
            }
            var (type, payload, target, extra) = parsed.Value;

            if (!SimpleTypes.Contains(type) && !LogicTypes.Contains(type))
            {
                issues.Add(new(lineNo, s, $"不支持的规则类型：{type}", true));
                continue;
            }
            if (!targets.Contains(target))
            {
                issues.Add(new(lineNo, s, $"目标「{target}」不存在。可用目标：{string.Join("、", targets)}", true));
                continue;
            }
            if (extra.Any(p => !AllowedParams.Contains(p)))
            {
                issues.Add(new(lineNo, s, $"未知参数：{string.Join(",", extra.Where(p => !AllowedParams.Contains(p)))}", true));
                continue;
            }
            if (LogicTypes.Contains(type) && !IsBalanced(payload))
            {
                issues.Add(new(lineNo, s, "逻辑规则括号不配平", true));
                continue;
            }
            if (type.Equals("RULE-SET", StringComparison.OrdinalIgnoreCase)
                && !RuleCatalog.RuleSets.Any(r => r.ProviderName.Equals(payload, StringComparison.Ordinal)))
            {
                issues.Add(new(lineNo, s, $"规则集「{payload}」不存在", true));
                continue;
            }

            // SEC-16：受监控的 Claude 域名只能走 Claude / AI 组
            if (DomainTypes.Contains(type) && TouchesWatchedDomain(type, payload) && !RuleCatalog.AiGroups.Contains(target))
            {
                issues.Add(new(lineNo, s, "该规则会把 Claude / Anthropic 相关域名路由到非美国出口，已拒绝", true));
                continue;
            }
            // 被内置规则遮蔽（位于内置 Claude 规则之后，永远不会命中）：警告而非错误
            if (DomainTypes.Contains(type) && TouchesWatchedDomain(type, payload))
                issues.Add(new(lineNo, s, "内置规则已覆盖该域名，此行不会生效", false));

            rules.Add(new CustomRule(lineNo, s, type.ToUpperInvariant(), payload, target));
        }

        if (rules.Count > MaxRules)
            issues.Add(new(0, "", $"自定义规则最多 {MaxRules} 条", true));
        return new(rules, issues);
    }

    /// <summary>拆分 "TYPE,PAYLOAD,TARGET[,param...]"；逻辑规则的 PAYLOAD 含逗号，按括号深度切分。</summary>
    internal static (string Type, string Payload, string Target, IReadOnlyList<string> Extra)? Parse(string line)
    {
        int firstComma = line.IndexOf(',');
        if (firstComma <= 0) return null;
        string type = line[..firstComma].Trim();
        string rest = line[(firstComma + 1)..];

        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < rest.Length; i++)
        {
            char c = rest[i];
            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ',' && depth == 0)
            {
                parts.Add(rest[start..i].Trim());
                start = i + 1;
            }
            if (depth < 0) return null;
        }
        parts.Add(rest[start..].Trim());
        if (parts.Count < 2 || parts.Any(p => p.Length == 0)) return null;
        return (type, parts[0], parts[1], parts.Skip(2).ToList());
    }

    private static bool IsBalanced(string payload)
    {
        int depth = 0;
        foreach (char c in payload)
        {
            if (c == '(') depth++;
            else if (c == ')' && --depth < 0) return false;
        }
        return depth == 0 && payload.StartsWith('(') && payload.EndsWith(')');
    }

    private static bool TouchesWatchedDomain(string type, string payload)
    {
        string p = payload.Trim().TrimStart('+', '.').ToLowerInvariant();
        foreach (var watched in RuleCatalog.ClaudeWatchedDomains)
        {
            switch (type.ToUpperInvariant())
            {
                case "DOMAIN":
                case "DOMAIN-SUFFIX":
                    // 规则覆盖的范围与受监控域名有交集：规则域名是受监控域名的子域，或反之（例如 DOMAIN-SUFFIX,ai 覆盖 claude.ai）
                    if (NetUtil.HostMatchesSuffix(p, [watched]) || NetUtil.HostMatchesSuffix(watched, [p])) return true;
                    break;
                case "DOMAIN-KEYWORD":
                    if (watched.Contains(p, StringComparison.Ordinal)) return true;
                    break;
                case "DOMAIN-REGEX":
                    try
                    {
                        if (System.Text.RegularExpressions.Regex.IsMatch(watched, payload, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(50)))
                            return true;
                    }
                    catch (ArgumentException) { return true; }   // 无效正则按"可能命中"处理，交给内核校验报错
                    catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return true; }
                    break;
            }
        }
        return false;
    }
}
