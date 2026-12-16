// src/ClaudeGuard.Core/Mihomo/ExternalClashConfigReader.cs
using System.Net;
using ClaudeGuard.Core.Common;
using Microsoft.Extensions.Logging;
using YamlDotNet.RepresentationModel;

namespace ClaudeGuard.Core.Mihomo;

public sealed record ExternalControllerInfo(string HostPort, string? Secret);

/// <summary>
/// 读取 Clash Verge Rev 的控制器地址与密钥（替代 ClashController L52-81 的正则解析）。
/// 只接受回环地址；0.0.0.0 / 空主机绑定规范化为 127.0.0.1。按文件修改时间缓存。
/// </summary>
public sealed class ExternalClashConfigReader(ILogger<ExternalClashConfigReader> logger)
{
    private const long MaxConfigBytes = 2 * 1024 * 1024;
    private static readonly ExternalControllerInfo Default = new($"{Brand.LoopbackHost}:{Brand.ExternalControllerPort}", null);

    // 需实测：Clash Verge Rev 运行时生效的是合并后的 clash-verge.yaml 还是 config.yaml；两者按顺序尝试
    private static readonly string[] CandidateFiles =
    [
        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
            "io.github.clash-verge-rev.clash-verge-rev", "clash-verge.yaml"),
        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
            "io.github.clash-verge-rev.clash-verge-rev", "config.yaml")
    ];

    private readonly object sync = new();
    private string? cachedPath;
    private DateTime cachedMtime;
    private ExternalControllerInfo cached = Default;

    public ExternalControllerInfo Read()
    {
        lock (sync)
        {
            var path = CandidateFiles.FirstOrDefault(File.Exists);
            if (path is null) return cached = Default;
            var info = new FileInfo(path);
            if (path == cachedPath && info.LastWriteTimeUtc == cachedMtime) return cached;

            cachedPath = path;
            cachedMtime = info.LastWriteTimeUtc;
            try
            {
                if (info.Length > MaxConfigBytes) throw new InvalidDataException("配置文件过大");
                var yaml = new YamlStream();
                using (var reader = new StreamReader(path))
                    yaml.Load(reader);
                if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root)
                    return cached = Default;

                string? controller = Scalar(root, "external-controller");
                string? secret = Scalar(root, "secret");
                var hostPort = Normalize(controller);
                if (hostPort is null)
                {
                    logger.LogWarning("外部 Clash 控制器地址不是回环地址，已忽略：{Controller}", controller);
                    return cached = Default with { Secret = secret };
                }
                return cached = new ExternalControllerInfo(hostPort, string.IsNullOrEmpty(secret) ? null : secret);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException or InvalidDataException)
            {
                logger.LogDebug(ex, "读取外部 Clash 配置失败：{Path}", path);
                return cached = Default;
            }
        }
    }

    private static string? Scalar(YamlMappingNode root, string key) =>
        root.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode s ? s.Value : null;

    /// <summary>":9097" / "0.0.0.0:9097" → "127.0.0.1:9097"；"[::1]:9097" 保留；非回环返回 null。</summary>
    internal static string? Normalize(string? controller)
    {
        if (string.IsNullOrWhiteSpace(controller)) return null;
        var value = controller.Trim();
        int colon = value.LastIndexOf(':');
        if (colon < 0 || !int.TryParse(value[(colon + 1)..], out int port) || port is <= 0 or > 65535) return null;
        string host = value[..colon].Trim('[', ']');
        if (host.Length == 0 || host == "0.0.0.0" || host == "::") return $"{Brand.LoopbackHost}:{port}";
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return $"{Brand.LoopbackHost}:{port}";
        if (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip))
            return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]:{port}" : $"{ip}:{port}";
        return null;
    }
}
