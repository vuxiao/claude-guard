// src/ClaudeGuard.Core/Subscriptions/UriParsers/ShadowsocksUriParser.cs
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Subscriptions.UriParsers;

/// <summary>支持 SIP002（userinfo 为 base64 或 method:password 百分号编码）与旧式整体 base64；支持 obfs / v2ray-plugin 插件（原 L793 丢弃）。</summary>
public sealed class ShadowsocksUriParser : IProxyUriParser
{
    public IReadOnlyList<string> Schemes { get; } = ["ss"];

    public OperationResult<JsonObject> Parse(string uri)
    {
        string body = uri["ss://".Length..];
        string? name = null;
        int hash = body.IndexOf('#');
        if (hash >= 0) { name = Uri.UnescapeDataString(body[(hash + 1)..]); body = body[..hash]; }
        string query = "";
        int q = body.IndexOf('?');
        if (q >= 0) { query = body[(q + 1)..]; body = body[..q]; }
        body = body.TrimEnd('/');

        string userInfo, hostPort;
        int at = body.LastIndexOf('@');
        if (at > 0)
        {
            userInfo = Uri.UnescapeDataString(body[..at]);
            hostPort = body[(at + 1)..];
            if (!userInfo.Contains(':'))
            {
                if (!Base64Util.TryDecode(userInfo, out var decodedUser)) return ParserCommon.Fail("ss 用户信息不是有效的 base64");
                userInfo = decodedUser;
            }
        }
        else
        {
            if (!Base64Util.TryDecode(body, out var decoded)) return ParserCommon.Fail("ss 链接不是有效的 base64");
            int dAt = decoded.LastIndexOf('@');
            if (dAt <= 0) return ParserCommon.Fail("ss 链接缺少 @");
            userInfo = decoded[..dAt];
            hostPort = decoded[(dAt + 1)..];
        }

        int colon = userInfo.IndexOf(':');
        if (colon <= 0) return ParserCommon.Fail("ss 缺少加密方式或密码");
        int portSep = hostPort.LastIndexOf(':');
        if (portSep <= 0 || !int.TryParse(hostPort[(portSep + 1)..], out int port) || port is <= 0 or > 65535)
            return ParserCommon.Fail("ss 端口无效");

        string host = hostPort[..portSep].Trim('[', ']');
        var node = new JsonObject
        {
            ["name"] = string.IsNullOrWhiteSpace(name) ? $"SS-{host}:{port}" : name.Trim(),
            ["type"] = "ss",
            ["server"] = host,
            ["port"] = port,
            ["cipher"] = userInfo[..colon],
            ["password"] = userInfo[(colon + 1)..],
            ["udp"] = true
        };

        var qs = ShareLink.ParseQuery(query);
        if (qs.TryGetValue("plugin", out var plugin) && plugin.Length > 0)
        {
            var pluginError = ApplyPlugin(node, plugin);
            if (pluginError is not null) return ParserCommon.Fail(pluginError);
        }
        return OperationResult<JsonObject>.Success(node);
    }

    /// <summary>"obfs-local;obfs=http;obfs-host=example.com" / "v2ray-plugin;mode=websocket;tls;host=x;path=/y"</summary>
    private static string? ApplyPlugin(JsonObject node, string plugin)
    {
        var parts = plugin.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var opts = parts.Skip(1)
            .Select(p => p.Split('=', 2))
            .ToDictionary(kv => kv[0], kv => kv.Length > 1 ? kv[1] : "true", StringComparer.OrdinalIgnoreCase);
        switch (parts[0])
        {
            case "obfs-local":
            case "simple-obfs":
                node["plugin"] = "obfs";
                node["plugin-opts"] = new JsonObject
                {
                    ["mode"] = opts.GetValueOrDefault("obfs", "http"),
                    ["host"] = opts.GetValueOrDefault("obfs-host", "")
                };
                return null;
            case "v2ray-plugin":
                var o = new JsonObject
                {
                    ["mode"] = opts.GetValueOrDefault("mode", "websocket"),
                    ["host"] = opts.GetValueOrDefault("host", ""),
                    ["path"] = opts.GetValueOrDefault("path", "/"),
                    ["tls"] = opts.ContainsKey("tls")
                };
                node["plugin"] = "v2ray-plugin";
                node["plugin-opts"] = o;
                return null;
            default:
                return $"ss 插件 {parts[0]} 暂不支持";
        }
    }
}
