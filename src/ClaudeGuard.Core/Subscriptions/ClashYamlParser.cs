// src/ClaudeGuard.Core/Subscriptions/ClashYamlParser.cs
using System.Globalization;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ClaudeGuard.Core.Subscriptions;

/// <summary>
/// 用 YamlDotNet 解析 Clash / Mihomo 配置中的 proxies 序列（替代 L488-536 行扫描器）。
/// 只读取根映射的 proxies 键；锚点 / 别名由解析器展开，不会"引用块外内容"。
/// </summary>
public static class ClashYamlParser
{
    public static bool LooksLikeYaml(string text) =>
        text.Contains("proxies:", StringComparison.Ordinal) || text.Contains("proxy-providers:", StringComparison.Ordinal);

    public static (IReadOnlyList<JsonObject> Nodes, string? Error) Parse(string text)
    {
        YamlMappingNode root;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode m)
                return ([], "YAML 根节点不是映射");
            root = m;
        }
        catch (YamlException ex)
        {
            return ([], $"YAML 语法错误（第 {ex.Start.Line} 行）：{ex.Message}");
        }
        catch (ArgumentException ex)
        {
            return ([], "YAML 含重复键：" + ex.Message);
        }

        if (!root.Children.TryGetValue(new YamlScalarNode("proxies"), out var proxiesNode))
        {
            return root.Children.ContainsKey(new YamlScalarNode("proxy-providers"))
                ? ([], "该订阅只包含 proxy-providers（远程节点集），暂不支持；请使用机场提供的 Clash 完整订阅")
                : ([], "YAML 中没有 proxies");
        }
        if (proxiesNode is not YamlSequenceNode seq) return ([], "proxies 不是列表");

        var list = new List<JsonObject>();
        var budget = new Budget();
        foreach (var item in seq.Children)
        {
            if (item is not YamlMappingNode map) continue;
            if (ToJson(map, 0, budget) is JsonObject obj) list.Add(obj);
            if (budget.Exhausted) return ([], "YAML 结构过大（可能是别名展开攻击），已拒绝");
        }
        return (list, null);
    }

    /// <summary>别名（*ref）在表示模型里是共享引用，逐层展开可指数膨胀（"billion laughs"）：限制总节点数与深度。</summary>
    private sealed class Budget
    {
        public int Remaining = 500_000;
        public bool Exhausted => Remaining <= 0;
    }

    private static JsonNode? ToJson(YamlNode node, int depth, Budget budget)
    {
        if (--budget.Remaining <= 0 || depth > 16) { budget.Remaining = 0; return null; }
        return node switch
        {
            YamlMappingNode map => new JsonObject(map.Children
                .Where(kv => kv.Key is YamlScalarNode)
                .Select(kv => new KeyValuePair<string, JsonNode?>(((YamlScalarNode)kv.Key).Value ?? "", ToJson(kv.Value, depth + 1, budget)))),
            YamlSequenceNode seq => new JsonArray(seq.Children.Select(c => ToJson(c, depth + 1, budget)).ToArray()),
            YamlScalarNode s => ScalarToJson(s),
            _ => null
        };
    }

    /// <summary>YAML 1.1/1.2 核心模式的标量：带引号一律字符串；裸值按 bool / int / float / null / string 推断。</summary>
    private static JsonNode? ScalarToJson(YamlScalarNode s)
    {
        var v = s.Value ?? "";
        if (s.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted or ScalarStyle.Literal or ScalarStyle.Folded)
            return JsonValue.Create(v);
        if (v is "" or "~" or "null" or "Null" or "NULL") return null;
        if (v is "true" or "True" or "TRUE") return JsonValue.Create(true);
        if (v is "false" or "False" or "FALSE") return JsonValue.Create(false);
        if (long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && v.Contains('.')) return JsonValue.Create(d);
        return JsonValue.Create(v);
    }
}
