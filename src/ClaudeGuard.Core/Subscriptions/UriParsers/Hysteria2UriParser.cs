// src/ClaudeGuard.Core/Subscriptions/UriParsers/Hysteria2UriParser.cs
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Subscriptions.UriParsers;

public sealed class Hysteria2UriParser : IProxyUriParser
{
    public IReadOnlyList<string> Schemes { get; } = ["hysteria2", "hy2"];

    public OperationResult<JsonObject> Parse(string uri)
    {
        var normalized = uri.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) ? "hysteria2://" + uri[6..] : uri;
        ShareLink link;
        try { link = ShareLink.Parse(normalized); }
        catch (FormatException ex) { return ParserCommon.Fail(ex.Message); }

        var node = new JsonObject
        {
            ["name"] = ParserCommon.NameOr(link, "Hy2"),
            ["type"] = "hysteria2",
            ["server"] = link.Host,
            ["port"] = link.Port ?? 443,
            ["password"] = link.UserInfo
        };
        if (string.IsNullOrEmpty(link.UserInfo)) return ParserCommon.Fail("缺少密码");
        ParserCommon.ApplyTls(node, link, "sni");
        if (link.Q("obfs") is { } obfs) node["obfs"] = obfs;
        if (link.Q("obfs-password") is { } obfsPwd) node["obfs-password"] = obfsPwd;
        if (link.Q("mport") is { } mport) node["ports"] = mport;
        if (link.Q("pinSHA256") is { } pin) node["fingerprint"] = pin;           // 证书指纹固定（原实现忽略）
        if (link.Q("up") is { } up) node["up"] = up;
        if (link.Q("down") is { } down) node["down"] = down;
        return OperationResult<JsonObject>.Success(node);
    }
}
