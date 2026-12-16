// src/ClaudeGuard.Core/Infrastructure/AtomicFile.cs
using System.Text;

namespace ClaudeGuard.Core.Infrastructure;

public static class AtomicFile
{
    public static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>写临时文件 → Flush 到磁盘 → File.Replace（保留 .bak）或 File.Move。任何一步失败原文件保持不变。</summary>
    public static async Task WriteAllTextAsync(string path, string content, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path) ?? throw new ArgumentException("无效路径", nameof(path));
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                             FileOptions.WriteThrough | FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(fs, Utf8NoBom))
            {
                await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
                File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public static async Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path) ?? throw new ArgumentException("无效路径", nameof(path));
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                             FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await fs.WriteAsync(content, ct).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
            else File.Move(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    /// <summary>把损坏文件改名隔离，返回隔离后的路径（供提示用户）。</summary>
    public static string Quarantine(string path)
    {
        var target = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
        File.Move(path, target, overwrite: true);
        return target;
    }
}
