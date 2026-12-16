// src/ClaudeGuard.Core/Subscriptions/UriParsers/TrojanUriParser.cs
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Subscriptions.UriParsers;

public sealed class TrojanUriParser : IProxyUriParser
{
    public IReadOnlyList<string> Schemes { get; } = ["trojan"];

    public OperationResult<JsonObject> Parse(string uri)
    {
        ShareLink link;
        try { link = ShareLink.Parse(uri); }
        catch (FormatException ex) { return ParserCommon.Fail(ex.Message); }
        if (string.IsNullOrEmpty(link.UserInfo)) return ParserCommon.Fail("缺少密码");

        var node = new JsonObject
        {
            ["name"] = ParserCommon.NameOr(link, "Trojan"),
            ["type"] = "trojan",
            ["server"] = link.Host,
            ["port"] = link.Port ?? 443,
            ["password"] = link.UserInfo,
            ["udp"] = true
        };
        ParserCommon.ApplyTls(node, link, "sni");
        var transportError = ParserCommon.ApplyTransport(node, link, link.Q("type") ?? "tcp");
        return transportError is null ? OperationResult<JsonObject>.Success(node) : ParserCommon.Fail(transportError);
    }
}
