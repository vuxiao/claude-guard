// src/ClaudeGuard.Core/Subscriptions/UriParsers/IProxyUriParser.cs
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Subscriptions.UriParsers;

public interface IProxyUriParser
{
    IReadOnlyList<string> Schemes { get; }
    /// <returns>未经白名单处理的 mihomo 节点映射；格式错误时返回失败原因（不抛异常）。</returns>
    OperationResult<JsonObject> Parse(string uri);
}

internal static class ParserCommon
{
    public static OperationResult<JsonObject> Fail(string reason) => OperationResult<JsonObject>.Fail(reason);

    /// <summary>传输层参数（ws / grpc / h2 / httpupgrade），vless 与 trojan 共用。不支持的传输返回失败，而不是生成内核无法加载的配置。</summary>
    public static string? ApplyTransport(JsonObject node, ShareLink link, string network)
    {
        switch (network)
        {
            case "tcp":
                if (link.Q("headerType") == "http") return "tcp+http 伪装暂不支持";
                return null;
            case "ws":
                node["network"] = "ws";
                var ws = new JsonObject { ["path"] = link.Q("path") ?? "/" };
                if (link.Q("host") is { } wsHost) ws["headers"] = new JsonObject { ["Host"] = wsHost };
                node["ws-opts"] = ws;
                return null;
            case "grpc":
                node["network"] = "grpc";
                if (link.Q("serviceName") is { } svc) node["grpc-opts"] = new JsonObject { ["grpc-service-name"] = svc };
                return null;
            case "h2":
            case "http":
                node["network"] = "h2";
                var h2 = new JsonObject { ["path"] = link.Q("path") ?? "/" };
                if (link.Q("host") is { } h2Host) h2["host"] = new JsonArray(h2Host.Split(',').Select(h => (JsonNode)h.Trim()).ToArray());
                node["h2-opts"] = h2;
                return null;
            case "httpupgrade":
                // mihomo 以 ws + v2ray-http-upgrade 表达 httpupgrade（需实测内核版本）
                node["network"] = "ws";
                var hu = new JsonObject { ["path"] = link.Q("path") ?? "/", ["v2ray-http-upgrade"] = true };
                if (link.Q("host") is { } huHost) hu["headers"] = new JsonObject { ["Host"] = huHost };
                node["ws-opts"] = hu;
                return null;
            default:
                return $"传输方式 {network} 暂不支持";            // xhttp / splithttp / quic / kcp
        }
    }

    public static void ApplyTls(JsonObject node, ShareLink link, string sniKey)
    {
        if ((link.Q("sni") ?? link.Q("peer")) is { } sni) node[sniKey] = sni;   // 注意括号：is 的优先级高于 ??
        if (link.Q("alpn") is { } alpn) node["alpn"] = new JsonArray(alpn.Split(',').Select(a => (JsonNode)a.Trim()).ToArray());
        if (link.Q("fp") is { } fp) node["client-fingerprint"] = fp;
        if (link.QFlag("allowInsecure") || link.QFlag("insecure")) node["skip-cert-verify"] = true;
    }

    public static string NameOr(ShareLink link, string prefix) =>
        string.IsNullOrWhiteSpace(link.Fragment) ? $"{prefix}-{link.Host}" : link.Fragment!.Trim();
}
