// src/ClaudeGuard.Core/Accounts/AccountModels.cs
namespace ClaudeGuard.Core.Accounts;

public enum AccountPlatformKind { Web, ClaudeDesktop, ClaudeCode }

public sealed record AccountSlotInfo(
    AccountPlatformKind Platform,
    string Slot,
    string Label,
    bool IsActive,
    bool HasSnapshot,
    long SizeBytes,
    int FileCount,
    bool SizeIsPartial,
    DateTimeOffset? LastSaved);

public sealed record SnapshotStats(bool HasContent, long SizeBytes, int FileCount, bool Partial, DateTimeOffset? LastWrite)
{
    public static readonly SnapshotStats Empty = new(false, 0, 0, false, null);
}

public sealed record LiveAppStates(int DesktopProcesses, int CliProcesses, IReadOnlyList<string> RunningWebSlots)
{
    public bool DesktopRunning => DesktopProcesses > 0;
    public bool CliRunning => CliProcesses > 0;
    public bool WebRunning => RunningWebSlots.Count > 0;
}

public sealed record PlatformState(string? ActiveSlot, Dictionary<string, string> Labels);

public sealed record AccountState(int Version, Dictionary<AccountPlatformKind, PlatformState> Platforms)
{
    public static AccountState Default() => new(1, []);

    public PlatformState For(AccountPlatformKind kind) =>
        Platforms.TryGetValue(kind, out var s) ? s : new PlatformState(null, []);

    public AccountState With(AccountPlatformKind kind, PlatformState state)
    {
        var copy = new Dictionary<AccountPlatformKind, PlatformState>(Platforms) { [kind] = state };
        return this with { Platforms = copy };
    }
}

public static class SlotNames
{
    public const int MaxLabelLength = 64;

    public static bool IsValid(string? slot) => slot is not null && Common.Brand.Slots.Contains(slot);

    public static string DefaultLabel(AccountPlatformKind kind, string slot) => kind switch
    {
        AccountPlatformKind.Web => slot == "A" ? "主力环境 A" : $"独立环境 {slot}",
        _ => slot == "A" ? "主力账号" : $"备用账号 {slot}"
    };

    public static string? NormalizeLabel(string? label)
    {
        var s = new string((label ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length == 0 ? null : s.Length > MaxLabelLength ? s[..MaxLabelLength] : s;
    }
}
