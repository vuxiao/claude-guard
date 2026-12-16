// src/ClaudeGuard.Core/Subscriptions/UriParsers/VmessUriParser.cs
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Subscriptions.UriParsers;

public sealed class VmessUriParser : IProxyUriParser
{
    public IReadOnlyList<string> Schemes { get; } = ["vmess"];

    public OperationResult<JsonObject> Parse(string uri)
    {
        var payload = uri["vmess://".Length..].Trim();
        if (!Base64Util.TryDecode(payload, out var json)) return ParserCommon.Fail("vmess 链接不是有效的 base64");

        JsonObject src;
        try
        {
            src = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("根不是对象");
        }
        catch (JsonException ex)
        {
            return ParserCommon.Fail("vmess JSON 无效：" + ex.Message);
        }

        string S(string key) => src.TryGetPropertyValue(key, out var n) && n is not null ? n.ToString().Trim() : "";
        int I(string key, int fallback) => int.TryParse(S(key), out var v) ? v : fallback;   // 修复：TryParse 失败不再把端口置 0

        if (S("add").Length == 0 || S("id").Length == 0) return ParserCommon.Fail("vmess 缺少 add 或 id");
        int port = I("port", 443);
        if (port is <= 0 or > 65535) return ParserCommon.Fail("vmess 端口无效");

        var node = new JsonObject
        {
            ["name"] = S("ps").Length > 0 ? S("ps") : $"VMess-{S("add")}",
            ["type"] = "vmess",
            ["server"] = S("add").Trim('[', ']'),
            ["port"] = port,
            ["uuid"] = S("id"),
            ["alterId"] = I("aid", 0),
            ["cipher"] = S("scy").Length > 0 ? S("scy") : "auto",
            ["udp"] = true
        };

        if (S("tls") == "tls")
        {
            node["tls"] = true;
            if (S("sni").Length > 0) node["servername"] = S("sni");
            if (S("alpn").Length > 0) node["alpn"] = new JsonArray(S("alpn").Split(',').Select(a => (JsonNode)a.Trim()).ToArray());
            if (S("fp").Length > 0) node["client-fingerprint"] = S("fp");
            if (S("skip-cert-verify") is "true" or "1" || S("allowInsecure") is "true" or "1") node["skip-cert-verify"] = true;
        }

        // 用 vmess JSON 的 net/path/host 构造一个等价的 ShareLink 查询，复用传输层逻辑（修复：grpc / h2 静默变 tcp）
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (S("path").Length > 0) query["path"] = S("path");
        if (S("host").Length > 0) query["host"] = S("host");
        if (S("net") == "grpc" && S("path").Length > 0) query["serviceName"] = S("path");
        if (S("type") == "http") query["headerType"] = "http";
        var pseudo = new ShareLink("vmess", "", S("add"), port, query, null);
        var transportError = ParserCommon.ApplyTransport(node, pseudo, S("net").Length > 0 ? S("net") : "tcp");
        return transportError is null ? OperationResult<JsonObject>.Success(node) : ParserCommon.Fail(transportError);
    }
}
