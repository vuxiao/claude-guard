// src/ClaudeGuard.Core/Mihomo/YamlNodes.cs
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ClaudeGuard.Core.Mihomo;

/// <summary>YamlDotNet 表示模型的小工具：所有字符串一律双引号输出，由发射器负责转义（含 C1 控制字符）。</summary>
internal static class YamlNodes
{
    public static YamlScalarNode Str(string value) => new(value) { Style = ScalarStyle.DoubleQuoted };
    public static YamlScalarNode Num(long value) => new(value.ToString(System.Globalization.CultureInfo.InvariantCulture)) { Style = ScalarStyle.Plain };
    public static YamlScalarNode Bool(bool value) => new(value ? "true" : "false") { Style = ScalarStyle.Plain };
    public static YamlScalarNode Plain(string value) => new(value) { Style = ScalarStyle.Plain };

    public static YamlSequenceNode Seq(IEnumerable<string> items) => new(items.Select(i => (YamlNode)Str(i)));
    /// <summary>与 Seq(IEnumerable&lt;string&gt;) 分开命名：YamlNode 存在从 string 的隐式转换，同名重载会使集合表达式产生歧义。</summary>
    public static YamlSequenceNode SeqOf(IEnumerable<YamlNode> items) => new(items);

    public static YamlMappingNode Map(params (string Key, YamlNode Value)[] entries)
    {
        var map = new YamlMappingNode();
        foreach (var (k, v) in entries) map.Add(Plain(k), v);
        return map;
    }

    /// <summary>订阅节点（JsonObject，已经过 ProxyNodePolicy 白名单）→ YAML 映射。</summary>
    public static YamlNode FromJson(JsonNode? node) => node switch
    {
        null => new YamlScalarNode("null") { Style = ScalarStyle.Plain },
        JsonObject obj => new YamlMappingNode(obj.Select(kv => new KeyValuePair<YamlNode, YamlNode>(Plain(kv.Key), FromJson(kv.Value)))),
        JsonArray arr => new YamlSequenceNode(arr.Select(FromJson)),
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => Str(v.GetValue<string>()),
            JsonValueKind.Number => Plain(v.ToJsonString()),
            JsonValueKind.True => Bool(true),
            JsonValueKind.False => Bool(false),
            _ => new YamlScalarNode("null") { Style = ScalarStyle.Plain }
        },
        _ => throw new InvalidDataException("不支持的节点值类型")
    };

    public static string Serialize(YamlMappingNode root)
    {
        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        new YamlStream(new YamlDocument(root)).Save(writer, assignAnchors: false);
        return writer.ToString();
    }
}
