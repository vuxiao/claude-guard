// src/ClaudeGuard.Core/Accounts/IAccountPlatform.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Accounts;

public interface IAccountPlatform
{
    AccountPlatformKind Kind { get; }
    string DisplayName { get; }
    Task<IReadOnlyList<AccountSlotInfo>> GetSlotsAsync(CancellationToken ct = default);
    /// <summary>把当前登录态保存到激活槽位。</summary>
    Task<OperationResult> ArchiveActiveAsync(CancellationToken ct = default);
    /// <summary>归档当前 → 恢复目标 → 更新激活槽位。</summary>
    Task<OperationResult> SwitchAsync(string targetSlot, CancellationToken ct = default);
    Task<int> StopProcessesAsync(CancellationToken ct = default);
    bool IsRunning();
}
