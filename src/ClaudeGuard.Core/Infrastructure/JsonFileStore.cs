// src/ClaudeGuard.Core/Infrastructure/JsonFileStore.cs
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Infrastructure;

public sealed class StoreCorruptedException(string path, string quarantinedTo, Exception inner)
    : IOException($"数据文件已损坏：{path}（已隔离到 {quarantinedTo}）", inner)
{
    public string QuarantinedTo { get; } = quarantinedTo;
}

/// <summary>
/// 带进程内锁的 JSON 文件存储。读取：主文件 → .bak → 都失败则抛 StoreCorruptedException（绝不静默返回默认值再覆盖）。
/// </summary>
public sealed class JsonFileStore<T> where T : class
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string path;
    private readonly Func<T> createDefault;
    private readonly ILogger logger;
    private readonly SemaphoreSlim gate = new(1, 1);

    public JsonFileStore(string path, Func<T> createDefault, ILogger logger)
    {
        this.path = path;
        this.createDefault = createDefault;
        this.logger = logger;
    }

    public async Task<T> ReadAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadUnlockedAsync(ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    /// <summary>原子的读-改-写。mutate 返回新对象（推荐 record with）。</summary>
    public async Task<T> UpdateAsync(Func<T, T> mutate, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await ReadUnlockedAsync(ct).ConfigureAwait(false);
            var next = mutate(current);
            await AtomicFile.WriteAllTextAsync(path, JsonSerializer.Serialize(next, Options), ct).ConfigureAwait(false);
            return next;
        }
        finally { gate.Release(); }
    }

    public async Task WriteAsync(T value, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { await AtomicFile.WriteAllTextAsync(path, JsonSerializer.Serialize(value, Options), ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task<T> ReadUnlockedAsync(CancellationToken ct)
    {
        if (!File.Exists(path)) return createDefault();
        try
        {
            await using var fs = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<T>(fs, Options, ct).ConfigureAwait(false) ?? createDefault();
        }
        catch (JsonException ex)
        {
            var bak = path + ".bak";
            if (File.Exists(bak))
            {
                try
                {
                    await using var bs = File.OpenRead(bak);
                    var restored = await JsonSerializer.DeserializeAsync<T>(bs, Options, ct).ConfigureAwait(false);
                    if (restored is not null)
                    {
                        logger.LogWarning(ex, "{Path} 损坏，已从 .bak 恢复", path);
                        var q = AtomicFile.Quarantine(path);
                        logger.LogWarning("损坏文件已隔离到 {Quarantine}", q);
                        return restored;
                    }
                }
                catch (JsonException) { /* 继续走隔离分支 */ }
            }
            var quarantined = AtomicFile.Quarantine(path);
            logger.LogError(ex, "{Path} 损坏且无可用备份，已隔离到 {Quarantine}", path, quarantined);
            throw new StoreCorruptedException(path, quarantined, ex);
        }
    }
}
