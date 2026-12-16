// src/ClaudeGuard.Core/Subscriptions/UriParsers/ShareLink.cs
using System.Text;

namespace ClaudeGuard.Core.Subscriptions.UriParsers;

/// <summary>分享链接的公共解析：正确处理 IPv6 方括号、百分号解码（不把 + 当空格）、片段名称。</summary>
public sealed record ShareLink(string Scheme, string UserInfo, string Host, int? Port, IReadOnlyDictionary<string, string> Query, string? Fragment)
{
    public static ShareLink Parse(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) throw new FormatException("链接格式无效");
        return new ShareLink(
            u.Scheme.ToLowerInvariant(),
            Uri.UnescapeDataString(u.UserInfo),
            u.IdnHost.Trim('[', ']'),                                  // 修复：u.Host 对 IPv6 保留方括号（原 L652/L751/L855）
            u.IsDefaultPort || u.Port <= 0 ? null : u.Port,
            ParseQuery(u.Query),
            string.IsNullOrEmpty(u.Fragment) ? null : Uri.UnescapeDataString(u.Fragment.TrimStart('#')));
    }

    /// <summary>URI 查询串只做百分号解码；'+' 保持原样（原 L629-630 把 '+' 当空格，破坏 base64 参数与路径）。</summary>
    public static IReadOnlyDictionary<string, string> ParseQuery(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int i = pair.IndexOf('=');
            if (i <= 0) continue;
            d[Uri.UnescapeDataString(pair[..i])] = Uri.UnescapeDataString(pair[(i + 1)..]);
        }
        return d;
    }

    public string? Q(string key) => Query.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
    public bool QFlag(string key) => Q(key) is "1" or "true" or "True";
}

public static class Base64Util
{
    /// <summary>兼容标准 / URL 安全字母表与缺失的填充。</summary>
    public static bool TryDecode(string input, out string text)
    {
        text = "";
        var clean = new StringBuilder(input.Length);
        foreach (char c in input)
            if (!char.IsWhiteSpace(c)) clean.Append(c == '-' ? '+' : c == '_' ? '/' : c);
        if (clean.Length < 4) return false;
        while (clean.Length % 4 != 0) clean.Append('=');
        var buffer = new byte[clean.Length * 3 / 4];
        if (!Convert.TryFromBase64String(clean.ToString(), buffer, out int written)) return false;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer, 0, written);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
