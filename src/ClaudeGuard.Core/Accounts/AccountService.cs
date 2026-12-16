// src/ClaudeGuard.Core/Accounts/AccountService.cs
using ClaudeGuard.Core.Common;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

public sealed class AccountService(
    IEnumerable<IAccountPlatform> platforms,
    AccountStateStore state,
    SwitchJournal journal,
    ClaudeInstallLocator locator,
    ILogger<AccountService> logger) : IAccountService
{
    private readonly IReadOnlyList<IAccountPlatform> all = platforms.OrderBy(p => p.Kind).ToList();

    public IReadOnlyList<IAccountPlatform> Platforms => all;

    public IAccountPlatform Get(AccountPlatformKind kind) =>
        all.FirstOrDefault(p => p.Kind == kind) ?? throw new InvalidOperationException($"平台 {kind} 未注册");

    public async Task<string> GetActiveSlotAsync(AccountPlatformKind kind, CancellationToken ct = default)
    {
        var st = await state.ReadAsync(ct).ConfigureAwait(false);
        return st.Ok && SlotNames.IsValid(st.Value!.For(kind).ActiveSlot) ? st.Value!.For(kind).ActiveSlot! : "A";
    }

    public Task<OperationResult> SetLabelAsync(AccountPlatformKind kind, string slot, string? label, CancellationToken ct = default)
    {
        if (!SlotNames.IsValid(slot)) return Task.FromResult(OperationResult.Fail("无效槽位"));
        var normalized = SlotNames.NormalizeLabel(label);
        return state.UpdateAsync(kind, s =>
        {
            var labels = new Dictionary<string, string>(s.Labels);
            if (normalized is null) labels.Remove(slot); else labels[slot] = normalized;
            return s with { Labels = labels };
        }, ct);
    }

    /// <summary>纯进程表 + 文件锁检查，无 MainModule 枚举（替代 L121-169），可在 2 秒遥测周期中调用。</summary>
    public LiveAppStates GetLiveStates()
    {
        var procs = locator.FindProcesses(ProcessKind.ClaudeDesktop, ProcessKind.ClaudeDesktopHelper, ProcessKind.ClaudeCodeCli, ProcessKind.Unknown);
        int desktop = procs.Count(p => locator.Classify(p) is ProcessKind.ClaudeDesktop or ProcessKind.Unknown);
        int cli = procs.Count(p => locator.Classify(p) == ProcessKind.ClaudeCodeCli);
        var web = ((ClaudeWebPlatform)Get(AccountPlatformKind.Web)).RunningSlots();
        return new LiveAppStates(desktop, cli, web);
    }

    public async Task RecoverAllAsync(CancellationToken ct = default)
    {
        var n = await journal.RecoverAsync(ct).ConfigureAwait(false);
        if (n > 0) logger.LogWarning("启动时恢复了 {Count} 个未完成的账号目录交换", n);
    }
}
