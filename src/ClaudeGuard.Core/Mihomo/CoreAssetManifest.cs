// src/ClaudeGuard.Core/Mihomo/CoreAssetManifest.cs
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeGuard.Core.Mihomo;

public enum DataAssetKind { Mmdb, Mrs }

public sealed record DataAsset(string Name, string Url, long MinBytes, long MaxBytes, bool Required, DataAssetKind Kind);

public sealed record CoreAssetManifest(
    string CoreVersion,
    string CoreZipUrl,
    string CoreZipSha256,
    long CoreZipMaxBytes,
    string CoreExeEntryName,
    IReadOnlyList<DataAsset> DataAssets,
    IReadOnlyList<string> DataMirrorPrefixes)
{
    private static readonly Lazy<CoreAssetManifest> Embedded = new(LoadEmbedded);

    /// <summary>编译进程序集的清单；Elevator 引用同一个源文件并嵌入自己的副本。</summary>
    public static CoreAssetManifest Current => Embedded.Value;

    public DataAsset? FindAsset(string name) =>
        DataAssets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));

    private static CoreAssetManifest LoadEmbedded()
    {
        var asm = typeof(CoreAssetManifest).Assembly;
        var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith("core-manifest.json", StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(resource)!;
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            Converters = { new JsonStringEnumConverter() }
        };
        var manifest = JsonSerializer.Deserialize<CoreAssetManifest>(stream, options)
                       ?? throw new InvalidDataException("内核清单为空");
        Validate(manifest);
        return manifest;
    }

    internal static void Validate(CoreAssetManifest m)
    {
        if (m.CoreZipSha256.Length != 64 || !m.CoreZipSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("内核清单中的 SHA-256 不是 64 位十六进制（请运行 tools/Update-CoreManifest.ps1）");
        if (!m.CoreZipUrl.StartsWith("https://github.com/MetaCubeX/mihomo/releases/download/", StringComparison.Ordinal))
            throw new InvalidDataException("内核下载地址必须是 MetaCubeX 官方 GitHub Release");
        if (m.CoreExeEntryName.Contains('/') || m.CoreExeEntryName.Contains('\\') || !m.CoreExeEntryName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("内核条目名非法");
        foreach (var a in m.DataAssets)
        {
            if (!a.Url.StartsWith("https://", StringComparison.Ordinal)) throw new InvalidDataException($"数据资源 {a.Name} 必须使用 HTTPS");
            if (a.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException($"数据资源名非法：{a.Name}");
        }
    }
}
