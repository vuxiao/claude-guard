// src/ClaudeGuard.Core/SystemEnv/EnvironmentSnapshotStore.cs
using System.Text.Json;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.SystemEnv;

public enum SnapshotLoadState { None, Valid, Tampered }

public sealed record SnapshotLoadResult(SnapshotLoadState State, EnvironmentSnapshot? Snapshot, string? QuarantinedTo = null);

public sealed class EnvironmentSnapshotStore(IAppPaths paths, SnapshotIntegrity integrity, ILogger<EnvironmentSnapshotStore> logger)
{
    private sealed record Envelope(int Version, string Payload, string Mac);

    public bool Exists => File.Exists(paths.EnvironmentSnapshotFile);

    public async Task<SnapshotLoadResult> LoadAsync(CancellationToken ct)
    {
        var file = paths.EnvironmentSnapshotFile;
        if (!File.Exists(file)) return new SnapshotLoadResult(SnapshotLoadState.None, null);
        try
        {
            var env = JsonSerializer.Deserialize<Envelope>(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), JsonFileStore<object>.Options)
                      ?? throw new JsonException("空文件");
            var payload = Convert.FromBase64String(env.Payload);
            if (!integrity.Verify(payload, Convert.FromBase64String(env.Mac))) throw new InvalidDataException("HMAC 不匹配");
            var snap = JsonSerializer.Deserialize<EnvironmentSnapshot>(payload, JsonFileStore<object>.Options)
                       ?? throw new JsonException("快照为空");
            if (snap.Version != EnvironmentSnapshot.CurrentVersion) throw new InvalidDataException($"未知版本 {snap.Version}");
            return new SnapshotLoadResult(SnapshotLoadState.Valid, snap);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException)
        {
            var q = AtomicFile.Quarantine(file);
            logger.LogError(ex, "环境快照校验失败，已隔离为 {Q}", q);
            return new SnapshotLoadResult(SnapshotLoadState.Tampered, null, q);
        }
    }

    public async Task SaveAsync(EnvironmentSnapshot snapshot, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonFileStore<object>.Options);
        var env = new Envelope(1, Convert.ToBase64String(payload), Convert.ToBase64String(integrity.Sign(payload)));
        await AtomicFile.WriteAllTextAsync(paths.EnvironmentSnapshotFile, JsonSerializer.Serialize(env, JsonFileStore<object>.Options), ct)
                        .ConfigureAwait(false);
    }

    public void Delete()
    {
        var file = paths.EnvironmentSnapshotFile;
        if (File.Exists(file)) File.Delete(file);
        if (File.Exists(file + ".bak")) File.Delete(file + ".bak");
    }
}
