// src/ClaudeGuard.Core/Accounts/IAccountService.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Accounts;

public interface IAccountService
{
    IReadOnlyList<IAccountPlatform> Platforms { get; }
    IAccountPlatform Get(AccountPlatformKind kind);
    Task<string> GetActiveSlotAsync(AccountPlatformKind kind, CancellationToken ct = default);
    Task<OperationResult> SetLabelAsync(AccountPlatformKind kind, string slot, string? label, CancellationToken ct = default);
    LiveAppStates GetLiveStates();
    /// <summary>启动时调用：恢复未完成的目录交换。</summary>
    Task RecoverAllAsync(CancellationToken ct = default);
}
