// src/ClaudeGuard.Core/Audit/PreLaunchGate.cs
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Settings;

namespace ClaudeGuard.Core.Audit;

public sealed class PreLaunchGate(
    AuditRunner runner,
    IProbeHub probeHub,
    IBaselineStore baselines,
    ISettingsStore settings)
{
    public async Task<GateDecision> EvaluateAsync(AccountPlatformKind platform, string slot, CancellationToken ct)
    {
        var snap = await probeHub.CaptureAsync(ProbeScope.Gate, ct).ConfigureAwait(false);
        var key = new BaselineKey(platform, slot);
        var prev = await baselines.GetAsync(key, ct).ConfigureAwait(false);
        var ctx = new AuditContext(snap, prev, settings.Current);

        var gateChecks = runner.Checks.Where(c => c.IncludedInGate).ToList();
        var results = await Task.WhenAll(gateChecks.Select(c => runner.RunOneSafeAsync(c, ctx, null, ct))).ConfigureAwait(false);

        var fails = results.Where(r => r.Level is CheckLevel.Fail or CheckLevel.Error).ToList();
        var candidate = BaselineComparer.CaptureFromSnapshot(snap);
        bool isFirst = prev is null;
        DriftReport? drift = prev is not null ? BaselineComparer.Compare(prev, candidate) : null;

        if (fails.Count > 0 || (drift is not null && drift.HasHard))
        {
            var reasons = fails.Select(f => $"• {f.Title}：{f.Summary}").ToList();
            if (drift is not null) reasons.AddRange(drift.Hard.Select(h => $"• {h}"));
            return new GateDecision(GateDecisionKind.Block, results, drift, isFirst, candidate, string.Join(Environment.NewLine, reasons), snap);
        }

        if (drift is not null && drift.HasSoft)
        {
            var warnText = string.Join(Environment.NewLine, drift.Soft.Select(s => $"• {s}"));
            return new GateDecision(GateDecisionKind.AllowWithWarning, results, drift, false, candidate, warnText, snap);
        }

        var exitDesc = !string.IsNullOrEmpty(candidate.ExitIp)
            ? $"{candidate.ExitIp} ({candidate.City ?? "--"}, {candidate.Country})"
            : "已通过";
        return new GateDecision(GateDecisionKind.Allow, results, drift, isFirst, candidate, exitDesc, snap);
    }
}
