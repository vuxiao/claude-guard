// src/ClaudeGuard.Core/Audit/AuditRunner.cs
using System.Diagnostics;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Settings;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Audit;

public sealed class AuditRunner(
    IEnumerable<IAuditCheck> checks,
    IProbeHub probeHub,
    IBaselineStore baselines,
    IAccountService accounts,
    ISettingsStore settings,
    ILogger<AuditRunner> logger)
{
    private readonly IReadOnlyList<IAuditCheck> checkList = checks.ToList();
    private readonly SemaphoreSlim runGate = new(1, 1);

    public IReadOnlyList<IAuditCheck> Checks => checkList;
    public ProbeSnapshot? LastSnapshot { get; private set; }
    public IReadOnlyList<CheckResult> LastResults { get; private set; } = Array.Empty<CheckResult>();

    public async Task<IReadOnlyList<CheckResult>> RunAllAsync(IProgress<CheckResult>? progress, CancellationToken ct)
    {
        await runGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var snap = await probeHub.CaptureAsync(ProbeScope.Full, ct).ConfigureAwait(false);
            LastSnapshot = snap;
            var activeSlot = await accounts.GetActiveSlotAsync(AccountPlatformKind.ClaudeDesktop, ct).ConfigureAwait(false);
            var baseline = await baselines.GetAsync(new BaselineKey(AccountPlatformKind.ClaudeDesktop, activeSlot), ct).ConfigureAwait(false);
            var ctx = new AuditContext(snap, baseline, settings.Current);

            var tasks = checkList.Select(c => RunOneSafeAsync(c, ctx, progress, ct)).ToArray();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            LastResults = results;
            return results;
        }
        finally
        {
            runGate.Release();
        }
    }

    internal async Task<CheckResult> RunOneSafeAsync(IAuditCheck check, AuditContext ctx, IProgress<CheckResult>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        CheckResult res;
        try
        {
            res = await check.RunAsync(ctx, ct).ConfigureAwait(false);
            sw.Stop();
            if (res.ElapsedMs == 0) res = res with { ElapsedMs = sw.ElapsedMilliseconds };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning(ex, "体检项 {Key} 执行异常", check.Key);
            res = new CheckResult(check.Key, check.Title, check.Category, CheckLevel.Error, "探针异常", ex.Message, sw.ElapsedMilliseconds, check.IsCritical);
        }
        progress?.Report(res);
        return res;
    }
}
