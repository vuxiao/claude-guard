// src/ClaudeGuard.Core/Accounts/ClaudeCodePlatform.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.Accounts;

public sealed class ClaudeCodePlatform(
    AccountStateStore state,
    ISnapshotStore snapshots,
    ClaudeInstallLocator locator,
    ClaudeCodeAuthStore auth,
    IAppPaths paths) : AccountPlatformBase(state, snapshots)
{
    public override AccountPlatformKind Kind => AccountPlatformKind.ClaudeCode;
    public override string DisplayName => "Claude Code";
    protected override string SlotDirectory(string slot) => Path.Combine(paths.AccountsDir, "claude-code", slot);

    public override bool IsRunning() => locator.FindProcesses(ProcessKind.ClaudeCodeCli).Count > 0;

    /// <summary>不强杀 CLI（会丢失进行中的会话，原 L171-193）：只返回 0，由界面提示用户自行退出。</summary>
    public override Task<int> StopProcessesAsync(CancellationToken ct = default) => Task.FromResult(0);

    public override async Task<OperationResult> ArchiveActiveAsync(CancellationToken ct = default)
    {
        var slot = await ActiveSlotAsync(ct).ConfigureAwait(false);
        var r = await auth.SaveAsync(SlotDirectory(slot), ct).ConfigureAwait(false);
        return r.Ok ? OperationResult.Success($"已保存到槽位 {slot}") : r;
    }

    public override async Task<OperationResult> SwitchAsync(string targetSlot, CancellationToken ct = default)
    {
        if (!SlotNames.IsValid(targetSlot)) return OperationResult.Fail("无效槽位");
        if (IsRunning()) return OperationResult.Fail("Claude Code 正在运行。请先在所有终端中退出 Claude Code 会话（/exit），再切换账号。");

        var current = await ActiveSlotAsync(ct).ConfigureAwait(false);
        var saved = await auth.SaveAsync(SlotDirectory(current), ct).ConfigureAwait(false);
        if (!saved.Ok) return saved;
        if (targetSlot == current) return OperationResult.Success($"已保存槽位 {current}");

        var restored = await auth.RestoreAsync(SlotDirectory(targetSlot), ct).ConfigureAwait(false);
        if (!restored.Ok)
        {
            // 恢复失败：把刚归档的当前账号写回，保证登录态与记录一致
            await auth.RestoreAsync(SlotDirectory(current), CancellationToken.None).ConfigureAwait(false);
            return restored;
        }
        var set = await State.SetActiveAsync(Kind, targetSlot, ct).ConfigureAwait(false);
        if (set.Ok) return OperationResult.Success($"已切换到槽位 {targetSlot}，新开的终端生效");
        await auth.RestoreAsync(SlotDirectory(current), CancellationToken.None).ConfigureAwait(false);
        return OperationResult.Fail("记录激活槽位失败，已回滚：" + set.Message);
    }
}
