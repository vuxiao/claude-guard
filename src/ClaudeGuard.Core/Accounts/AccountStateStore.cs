// src/ClaudeGuard.Core/Accounts/AccountStateStore.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

public sealed class AccountStateStore(IAppPaths paths, ILogger<AccountStateStore> logger)
{
    private readonly JsonFileStore<AccountState> store = new(paths.AccountStateFile, AccountState.Default, logger);

    public async Task<OperationResult<AccountState>> ReadAsync(CancellationToken ct)
    {
        try { return OperationResult<AccountState>.Success(await store.ReadAsync(ct).ConfigureAwait(false)); }
        catch (StoreCorruptedException ex) { return OperationResult<AccountState>.Fail("账号状态文件损坏，已隔离；请重新设置各槽位标签", ex); }
    }

    public async Task<OperationResult> UpdateAsync(AccountPlatformKind kind, Func<PlatformState, PlatformState> mutate, CancellationToken ct)
    {
        try
        {
            await store.UpdateAsync(s => s.With(kind, mutate(s.For(kind))), ct).ConfigureAwait(false);
            return OperationResult.Success();
        }
        catch (StoreCorruptedException ex)
        {
            return OperationResult.Fail("账号状态文件损坏，已拒绝写入", ex);
        }
        catch (IOException ex)
        {
            return OperationResult.Fail("写入账号状态失败：" + ex.Message, ex);
        }
    }

    public Task<OperationResult> SetActiveAsync(AccountPlatformKind kind, string slot, CancellationToken ct) =>
        UpdateAsync(kind, s => s with { ActiveSlot = slot }, ct);
}
