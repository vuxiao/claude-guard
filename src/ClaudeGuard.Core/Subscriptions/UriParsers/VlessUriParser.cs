// src/ClaudeGuard.Core/Subscriptions/UriParsers/VlessUriParser.cs
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Subscriptions.UriParsers;

public sealed class VlessUriParser : IProxyUriParser
{
    public IReadOnlyList<string> Schemes { get; } = ["vless"];

    public OperationResult<JsonObject> Parse(string uri)
    {
        ShareLink link;
        try { link = ShareLink.Parse(uri); }
        catch (FormatException ex) { return ParserCommon.Fail(ex.Message); }
        if (string.IsNullOrEmpty(link.UserInfo)) return ParserCommon.Fail("缺少 UUID");

        var node = new JsonObject
        {
            ["name"] = ParserCommon.NameOr(link, "VLESS"),
            ["type"] = "vless",
            ["server"] = link.Host,
            ["port"] = link.Port ?? 443,
            ["uuid"] = link.UserInfo,
            ["udp"] = true
        };
        if (link.Q("flow") is { } flow) node["flow"] = flow;
        if (link.Q("packetEncoding") is { } pe) node["packet-encoding"] = pe;

        switch (link.Q("security") ?? "none")
        {
            case "none":
                break;
            case "tls":
                node["tls"] = true;
                ParserCommon.ApplyTls(node, link, "servername");
                break;
            case "reality":
                if (link.Q("pbk") is not { } pbk) return ParserCommon.Fail("REALITY 缺少 pbk（原实现会静默生成普通 TLS）");
                node["tls"] = true;
                ParserCommon.ApplyTls(node, link, "servername");
                var reality = new JsonObject { ["public-key"] = pbk };
                if (link.Q("sid") is { } sid) reality["short-id"] = sid;
                node["reality-opts"] = reality;
                node["client-fingerprint"] ??= "chrome";          // REALITY 必须有指纹
                break;
            default:
                return ParserCommon.Fail($"不支持的 security：{link.Q("security")}");
        }

        var transportError = ParserCommon.ApplyTransport(node, link, link.Q("type") ?? "tcp");
        return transportError is null ? OperationResult<JsonObject>.Success(node) : ParserCommon.Fail(transportError);
    }
}
