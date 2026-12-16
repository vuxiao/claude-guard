// src/ClaudeGuard.Core/Settings/SettingsStore.cs
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Settings;

public sealed class SettingsStore(IAppPaths paths, ILogger<SettingsStore> logger) : ISettingsStore
{
    private readonly JsonFileStore<AppSettings> store = new(paths.SettingsFile, () => new AppSettings(), logger);
    private volatile AppSettings current = new();

    public AppSettings Current => current;
    public event EventHandler<AppSettings>? Changed;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        try { current = await store.ReadAsync(ct).ConfigureAwait(false); }
        catch (StoreCorruptedException ex)
        {
            logger.LogError(ex, "设置文件损坏，使用默认设置");
            current = new AppSettings();
        }
    }

    public async Task UpdateAsync(Func<AppSettings, AppSettings> mutate, CancellationToken ct = default)
    {
        current = await store.UpdateAsync(mutate, ct).ConfigureAwait(false);
        Changed?.Invoke(this, current);
    }
}
