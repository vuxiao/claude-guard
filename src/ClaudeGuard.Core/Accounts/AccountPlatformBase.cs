// src/ClaudeGuard.Core/Accounts/AccountPlatformBase.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Accounts;

public abstract class AccountPlatformBase(AccountStateStore state, ISnapshotStore snapshots) : IAccountPlatform
{
    protected AccountStateStore State => state;
    protected ISnapshotStore Snapshots => snapshots;

    public abstract AccountPlatformKind Kind { get; }
    public abstract string DisplayName { get; }
    protected abstract string SlotDirectory(string slot);
    public abstract Task<OperationResult> ArchiveActiveAsync(CancellationToken ct = default);
    public abstract Task<OperationResult> SwitchAsync(string targetSlot, CancellationToken ct = default);
    public abstract Task<int> StopProcessesAsync(CancellationToken ct = default);
    public abstract bool IsRunning();

    public async Task<IReadOnlyList<AccountSlotInfo>> GetSlotsAsync(CancellationToken ct = default)
    {
        var st = await state.ReadAsync(ct).ConfigureAwait(false);
        var ps = st.Ok ? st.Value!.For(Kind) : new PlatformState(null, []);
        var list = new List<AccountSlotInfo>();
        foreach (var slot in Brand.Slots)
        {
            var stats = await snapshots.MeasureAsync(SlotDirectory(slot), ct).ConfigureAwait(false);
            list.Add(new AccountSlotInfo(Kind, slot,
                ps.Labels.TryGetValue(slot, out var l) && l.Length > 0 ? l : SlotNames.DefaultLabel(Kind, slot),
                IsActive: (ps.ActiveSlot ?? "A") == slot,
                stats.HasContent, stats.SizeBytes, stats.FileCount, stats.Partial, stats.LastWrite));
        }
        return list;
    }

    protected async Task<string> ActiveSlotAsync(CancellationToken ct)
    {
        var st = await state.ReadAsync(ct).ConfigureAwait(false);
        return st.Ok && SlotNames.IsValid(st.Value!.For(Kind).ActiveSlot) ? st.Value!.For(Kind).ActiveSlot! : "A";
    }
}
