// src/ClaudeGuard.Core/Settings/ISettingsStore.cs
namespace ClaudeGuard.Core.Settings;

public interface ISettingsStore
{
    AppSettings Current { get; }
    Task LoadAsync(CancellationToken ct = default);
    Task UpdateAsync(Func<AppSettings, AppSettings> mutate, CancellationToken ct = default);
    event EventHandler<AppSettings>? Changed;
}
