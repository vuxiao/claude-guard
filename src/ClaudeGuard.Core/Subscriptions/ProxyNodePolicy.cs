// src/ClaudeGuard.Core/Subscriptions/ProxyNodePolicy.cs
using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using YamlDotNet.RepresentationModel;

namespace ClaudeGuard.Core.Subscriptions;

public sealed class ProxyNodePolicy
{
    public static readonly ImmutableHashSet<string> AllowedTypes = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
        "ss", "ssr", "vmess", "vless", "trojan", "hysteria", "hysteria2", "tuic", "wireguard", "anytls", "snell");

    /// <summary>能让节点绕过 TUN、绑定到物理网卡或链式跳到其它出口的字段：一律删除。</summary>
    public static readonly ImmutableHashSet<string> StrippedKeys = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
        "interface-name", "routing-mark", "dialer-proxy");

    public const int MaxKeys = 64;
    public const int MaxDepth = 6;
    public const int MaxStringLength = 4096;
    public const int MaxNodesPerSubscription = 5000;
    public const int MaxNameLength = 128;

    /// <summary>白名单处理；返回清洗后的节点或拒绝原因。</summary>
    public OperationResult<ProxyNode> Sanitize(JsonObject raw)
    {
        if (raw.Count > MaxKeys) return OperationResult<ProxyNode>.Fail("字段过多");
        var clean = new JsonObject();
        foreach (var (key, value) in raw)
        {
            if (StrippedKeys.Contains(key)) continue;
            var check = CheckValue(value, depth: 1);
            if (!check.Ok) return OperationResult<ProxyNode>.Fail($"字段 {key}：{check.Message}");
            clean[key] = value?.DeepClone();
        }

        string? name = GetString(clean, "name")?.Trim();
        string? type = GetString(clean, "type")?.Trim();
        string? server = GetString(clean, "server")?.Trim();
        int? port = GetInt(clean, "port");

        if (string.IsNullOrEmpty(name)) return OperationResult<ProxyNode>.Fail("缺少 name");
        if (name.Length > MaxNameLength) return OperationResult<ProxyNode>.Fail("节点名过长");
        if (name.Any(char.IsControl)) return OperationResult<ProxyNode>.Fail("节点名含控制字符");
        if (string.IsNullOrEmpty(type) || !AllowedTypes.Contains(type))
            return OperationResult<ProxyNode>.Fail($"不支持或不安全的节点类型：{type ?? "(空)"}");   // 拒绝 direct / reject / dns 伪装节点
        if (string.IsNullOrEmpty(server)) return OperationResult<ProxyNode>.Fail("缺少 server");
        if (port is null or <= 0 or > 65535)
        {
            // hysteria2 允许用 ports 端口跳跃而无 port 字段（需实测内核行为），其它类型必须有 port
            if (!(type.Equals("hysteria2", StringComparison.OrdinalIgnoreCase) && clean.ContainsKey("ports")))
                return OperationResult<ProxyNode>.Fail("端口无效");
            port = 443;
        }
        server = server.Trim('[', ']');
        if (IPAddress.TryParse(server, out var ip) && NetUtil.IsPrivateOrReserved(ip))
            return OperationResult<ProxyNode>.Fail($"服务器地址 {server} 是本机或局域网地址");
        if (server.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return OperationResult<ProxyNode>.Fail("服务器地址为 localhost");

        clean["name"] = name;
        clean["type"] = type.ToLowerInvariant();
        clean["server"] = server;
        return OperationResult<ProxyNode>.Success(new ProxyNode(name, type.ToLowerInvariant(), server, port.Value, clean));
    }

    /// <summary>Elevator 复核（ConfigSecurityPolicy 调用）：与 Sanitize 同一口径，但只判断不修改。</summary>
    public static OperationResult ValidateYaml(YamlMappingNode node)
    {
        if (node.Children.Count > MaxKeys) return OperationResult.Fail("节点字段过多");
        string? name = null, type = null, server = null;
        foreach (var (k, v) in node.Children)
        {
            var key = (k as YamlScalarNode)?.Value ?? "";
            if (StrippedKeys.Contains(key)) return OperationResult.Fail($"节点包含禁止字段 {key}");
            if (key == "name") name = (v as YamlScalarNode)?.Value;
            if (key == "type") type = (v as YamlScalarNode)?.Value;
            if (key == "server") server = (v as YamlScalarNode)?.Value;
        }
        // 允许本程序内部生成的本地上游串联节点（仅限 127.0.0.1 的 socks5，防止免订阅串联被拦截）
        if (string.Equals(name, "本地上游代理", StringComparison.Ordinal)
            && string.Equals(type, "socks5", StringComparison.OrdinalIgnoreCase)
            && string.Equals(server, Brand.LoopbackHost, StringComparison.Ordinal))
            return OperationResult.Success();

        if (type is null || !AllowedTypes.Contains(type)) return OperationResult.Fail($"禁止的节点类型：{type ?? "(空)"}");
        if (server is null) return OperationResult.Fail("节点缺少 server");
        if (IPAddress.TryParse(server.Trim('[', ']'), out var ip) && NetUtil.IsPrivateOrReserved(ip))
            return OperationResult.Fail($"节点服务器为本机或局域网地址：{server}");
        return OperationResult.Success();
    }

    private static OperationResult CheckValue(JsonNode? value, int depth)
    {
        if (depth > MaxDepth) return OperationResult.Fail("嵌套过深");
        switch (value)
        {
            case null: return OperationResult.Success();
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                return v.GetValue<string>().Length > MaxStringLength ? OperationResult.Fail("字符串过长") : OperationResult.Success();
            case JsonValue: return OperationResult.Success();
            case JsonArray arr:
                if (arr.Count > 256) return OperationResult.Fail("数组过长");
                foreach (var item in arr)
                {
                    var r = CheckValue(item, depth + 1);
                    if (!r.Ok) return r;
                }
                return OperationResult.Success();
            case JsonObject obj:
                if (obj.Count > MaxKeys) return OperationResult.Fail("字段过多");
                foreach (var (_, item) in obj)
                {
                    var r = CheckValue(item, depth + 1);
                    if (!r.Ok) return r;
                }
                return OperationResult.Success();
            default: return OperationResult.Fail("未知值类型");
        }
    }

    private static string? GetString(JsonObject o, string key) =>
        o.TryGetPropertyValue(key, out var n) && n is JsonValue v ? v.ToString() : null;

    private static int? GetInt(JsonObject o, string key)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l) && l is > 0 and <= 65535) return (int)l;
        return v.TryGetValue<string>(out var s) && int.TryParse(s, out var p) ? p : null;
    }
}
