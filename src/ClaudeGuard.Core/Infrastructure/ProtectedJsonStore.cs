// src/ClaudeGuard.Core/Infrastructure/ProtectedJsonStore.cs
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Infrastructure;

/// <summary>DPAPI 加密的 JSON 文件。解密 / 解析失败 → 隔离 + 抛 StoreCorruptedException（调用方拒绝写入）。</summary>
public sealed class ProtectedJsonStore<T>(string path, ISecretStore secrets, Func<T> createDefault, ILogger logger) where T : class
{
    private static readonly byte[] Magic = "CGv3"u8.ToArray();
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool corrupted;

    public async Task<T> ReadAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadUnlockedAsync(ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    public async Task<T> UpdateAsync(Func<T, T> mutate, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await ReadUnlockedAsync(ct).ConfigureAwait(false);   // 损坏时抛出：不会用默认值覆盖
            var next = mutate(current);
            await WriteUnlockedAsync(next, ct).ConfigureAwait(false);
            return next;
        }
        finally { gate.Release(); }
    }

    /// <summary>整体覆盖（不读取旧内容）：用于"更新订阅"这类旧数据即便损坏也应被替换的场景。</summary>
    public async Task WriteAsync(T value, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteUnlockedAsync(value, ct).ConfigureAwait(false);
            corrupted = false;
        }
        finally { gate.Release(); }
    }

    public async Task DeleteAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
            corrupted = false;
        }
        finally { gate.Release(); }
    }

    private async Task<T> ReadUnlockedAsync(CancellationToken ct)
    {
        if (corrupted) throw new StoreCorruptedException(path, path, new InvalidDataException("此前已检测到损坏"));
        if (!File.Exists(path)) return createDefault();
        try
        {
            return Decode(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or InvalidDataException)
        {
            if (File.Exists(path + ".bak"))
            {
                try
                {
                    var restored = Decode(await File.ReadAllBytesAsync(path + ".bak", ct).ConfigureAwait(false));
                    logger.LogWarning(ex, "{Path} 无法读取，已使用 .bak", path);
                    AtomicFile.Quarantine(path);
                    await WriteUnlockedAsync(restored, ct).ConfigureAwait(false);
                    return restored;
                }
                catch (Exception bakEx) when (bakEx is CryptographicException or JsonException or InvalidDataException)
                {
                    logger.LogError(bakEx, "{Path}.bak 同样无法读取", path);
                }
            }
            corrupted = true;
            var quarantined = AtomicFile.Quarantine(path);
            logger.LogError(ex, "{Path} 无法读取（DPAPI 或 JSON 错误），已隔离为 {Q}", path, quarantined);
            throw new StoreCorruptedException(path, quarantined, ex);
        }
    }

    private T Decode(byte[] bytes)
    {
        if (bytes.Length < Magic.Length || !bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("文件头不匹配");
        var plain = secrets.Unprotect(bytes.AsSpan(Magic.Length));
        return JsonSerializer.Deserialize<T>(plain, JsonFileStore<T>.Options) ?? throw new InvalidDataException("内容为空");
    }

    private async Task WriteUnlockedAsync(T value, CancellationToken ct)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(value, JsonFileStore<T>.Options);
        var cipher = secrets.Protect(plain);
        CryptographicOperations.ZeroMemory(plain);
        await AtomicFile.WriteAllBytesAsync(path, [.. Magic, .. cipher], ct).ConfigureAwait(false);
    }
}
