// src/ClaudeGuard.Core/Accounts/ClaudeDesktopPlatform.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

public sealed class ClaudeDesktopPlatform(
    AccountStateStore state,
    ISnapshotStore snapshots,
    ClaudeInstallLocator locator,
    ProcessInspector inspector,
    IAppPaths paths,
    ILogger<ClaudeDesktopPlatform> logger) : AccountPlatformBase(state, snapshots)
{
    private static readonly TimeSpan Graceful = TimeSpan.FromSeconds(8);   // 原 600ms 不足以让 Electron 落盘 LevelDB

    public override AccountPlatformKind Kind => AccountPlatformKind.ClaudeDesktop;
    public override string DisplayName => "Claude 桌面版";
    protected override string SlotDirectory(string slot) => Path.Combine(paths.AccountsDir, "desktop", slot);

    public override bool IsRunning() => locator.FindProcesses(ProcessKind.ClaudeDesktop, ProcessKind.ClaudeDesktopHelper, ProcessKind.Unknown).Count > 0;

    public override async Task<int> StopProcessesAsync(CancellationToken ct = default)
    {
        // Unknown（读不到映像路径）只用于"是否在运行"的判断，不结束
        var targets = locator.FindProcesses(ProcessKind.ClaudeDesktop, ProcessKind.ClaudeDesktopHelper);
        return targets.Count == 0 ? 0 : await inspector.TerminateAsync(targets, Graceful, ct).ConfigureAwait(false);
    }

    private async Task<OperationResult> EnsureStoppedAsync(CancellationToken ct)
    {
        if (!IsRunning()) return OperationResult.Success();
        await StopProcessesAsync(ct).ConfigureAwait(false);
        return IsRunning()
            ? OperationResult.Fail("Claude 桌面版仍在运行（可能以其他权限运行），为保护登录数据已取消。请手动退出 Claude 后重试。")
            : OperationResult.Success();
    }

    public override async Task<OperationResult> ArchiveActiveAsync(CancellationToken ct = default)
    {
        var live = locator.FindDesktopDataDir();
        if (live is null) return OperationResult.Fail("未找到 Claude 桌面版的数据目录");
        var stopped = await EnsureStoppedAsync(ct).ConfigureAwait(false);   // 修复 BUG-27：复制前确认进程已退出
        if (!stopped.Ok) return stopped;
        var slot = await ActiveSlotAsync(ct).ConfigureAwait(false);
        await Snapshots.ReplaceDirectoryAsync(live, SlotDirectory(slot), SnapshotFilter.ClaudeDesktop, ct).ConfigureAwait(false);
        return OperationResult.Success($"已保存到槽位 {slot}");
    }

    public override async Task<OperationResult> SwitchAsync(string targetSlot, CancellationToken ct = default)
    {
        if (!SlotNames.IsValid(targetSlot)) return OperationResult.Fail("无效槽位");
        var live = locator.FindDesktopDataDir();
        if (live is null) return OperationResult.Fail("未找到 Claude 桌面版的数据目录，请先安装并登录一次 Claude");
        var stopped = await EnsureStoppedAsync(ct).ConfigureAwait(false);
        if (!stopped.Ok) return stopped;

        var current = await ActiveSlotAsync(ct).ConfigureAwait(false);
        try
        {
            // 1. 归档当前登录态
            if (await Snapshots.HasContentAsync(live, ct).ConfigureAwait(false))
                await Snapshots.ReplaceDirectoryAsync(live, SlotDirectory(current), SnapshotFilter.ClaudeDesktop, ct).ConfigureAwait(false);
            if (targetSlot == current) return OperationResult.Success($"已保存槽位 {current}");

            // 2. 恢复目标（保留 live 中的 claude-code 与配置文件）
            var target = SlotDirectory(targetSlot);
            if (await Snapshots.HasContentAsync(target, ct).ConfigureAwait(false))
                await Snapshots.ReplaceDirectoryAsync(target, live, SnapshotFilter.ClaudeDesktop, ct).ConfigureAwait(false);
            else
                await Snapshots.ClearDirectoryAsync(live, SnapshotFilter.ClaudeDesktop, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "切换 Claude 桌面版账号失败");
            return OperationResult.Fail("切换失败：" + ex.Message + "（目录交换是原子的，当前登录态未被破坏）", ex);
        }

        // 3. 目录已交换 → 更新激活槽位；失败时把 live 换回原槽位，避免"实际是 B、记录是 A"的串号（修复 L476 ⑤）
        var set = await State.SetActiveAsync(Kind, targetSlot, ct).ConfigureAwait(false);
        if (set.Ok) return OperationResult.Success($"已切换到槽位 {targetSlot}");

        logger.LogError("更新激活槽位失败：{Message}，回滚目录", set.Message);
        await Snapshots.ReplaceDirectoryAsync(SlotDirectory(current), live, SnapshotFilter.ClaudeDesktop, CancellationToken.None).ConfigureAwait(false);
        return OperationResult.Fail("记录激活槽位失败，已回滚到原账号：" + set.Message);
    }
}
