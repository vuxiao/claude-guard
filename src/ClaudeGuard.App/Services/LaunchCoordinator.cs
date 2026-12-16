// src/ClaudeGuard.App/Services/LaunchCoordinator.cs
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.SystemEnv;

namespace ClaudeGuard.App.Services;

/// <summary>统一启动协调器（第 18.2 节）：安检 → 按出口 IP 智能对齐全栈环境 → 漂移确认 → 首次基线确认 → 防火墙断网锁如实上报 → 启动应用。</summary>
public sealed class LaunchCoordinator(
    ICoreService core,
    PreLaunchGate gate,
    AuditRunner auditRunner,
    IEnvironmentService env,
    IBaselineStore baselines,
    IAppLauncher launcher,
    ClaudeInstallLocator locator,
    IPrivilegedOperations privileged,
    ISettingsStore settings,
    IDialogService dialogs,
    IToastService toasts)
{
    private readonly SemaphoreSlim launchLock = new(1, 1);

    public async Task<OperationResult> LaunchAsync(AccountPlatformKind platform, string slot, Uri? url = null, CancellationToken ct = default)
    {
        if (!await launchLock.WaitAsync(0, ct).ConfigureAwait(false))
            return OperationResult.Fail("正在执行安全启动，请稍候");

        try
        {
            var mode = await core.RefreshModeAsync(ct).ConfigureAwait(false);
            if (mode == VpnRuntimeMode.Disconnected)
            {
                await dialogs.AlertAsync("代理未连接", "为保护账号安全，请先在「概览」页开启纯净 AI 环境后再启动 Claude。").ConfigureAwait(false);
                return OperationResult.Fail("代理未连接");
            }

            GateDecision decision;
            using (dialogs.ShowBusy("启动前实时安检", "正在核验出口地区、基线一致、DNS 零泄露与边缘风控..."))
            {
                decision = await gate.EvaluateAsync(platform, slot, ct).ConfigureAwait(false);
            }

            // 根据本次门禁刚实测的出口 IP 解析完整地区画像
            var snap = decision.Snapshot ?? auditRunner.LastSnapshot;
            var primary = snap?.Exits.FirstOrDefault();
            var profile = RegionProfileResolver.Resolve(
                primary?.Country ?? decision.CandidateBaseline?.Country ?? snap?.Trace?.Loc,
                primary?.TimeZone,
                primary?.City ?? decision.CandidateBaseline?.City);

            // 若门禁仅因为可自动修复的本地项（时区/语言/IPv6/系统代理）被拦，而出口与 DNS 均干净，则当场自动对齐并复检放行！
            if (decision.Kind == GateDecisionKind.Block)
            {
                var failedKeys = decision.Checks.Where(c => c.Level is CheckLevel.Fail or CheckLevel.Error).Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                bool onlyAutoFixableLocal = failedKeys.Count > 0
                    && failedKeys.IsSubsetOf(["tz", "locale", "ipv6", "proxysig"])
                    && (decision.Drift is null || !decision.Drift.HasHard);

                if (onlyAutoFixableLocal && profile.IsClaudeSupported)
                {
                    using (dialogs.ShowBusy("正在按出口 IP 自动修复环境", $"检测到本地环境与出口 {profile.DisplayName} 不一致，正在自动对齐并复检..."))
                    {
                        await env.RepairEnvironmentAsync(profile, settings.Current.KillSwitchEnabled, settings.Current.KillSwitchIncludesClaudeCode, ct: ct).ConfigureAwait(false);
                        decision = await gate.EvaluateAsync(platform, slot, ct).ConfigureAwait(false);
                    }
                }
            }

            if (decision.Kind == GateDecisionKind.Block)
            {
                var remainingFails = decision.Checks
                    .Where(c => c.Level is CheckLevel.Fail or CheckLevel.Error && !string.Equals(c.Key, "baseline", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                // 区分“真实安全/网络拦截”与“用户主动跨国家/时区换节点触发的基线硬漂移”
                if (remainingFails.Count == 0 && decision.Drift is { HasHard: true } && decision.CandidateBaseline is not null && profile.IsClaudeSupported)
                {
                    bool acceptHard = await dialogs.ConfirmAsync(
                        "高危环境变更确认（跨地区/时区切换）",
                        $"本次出口与上次锁定的账号基线存在跨区变化：\n\n{decision.Summary}\n\n如果你确实更换了新的固定地区节点（当前已对齐为 {profile.DisplayName}），可更新基线并继续启动；否则请取消并切回原节点。",
                        "确认更新基线并继续", "取消", isDanger: true).ConfigureAwait(false);
                    if (!acceptHard) return OperationResult.Fail("用户取消跨区启动");
                    await baselines.SaveAsync(new BaselineKey(platform, slot), decision.CandidateBaseline, ct).ConfigureAwait(false);
                }
                else
                {
                    await dialogs.AlertAsync("实时安检未通过 · 已拦截启动",
                        $"为保护账号安全，已阻止启动：\n\n{decision.Summary}\n\n请先修复或切回原固定节点后再重试。", "我知道了").ConfigureAwait(false);
                    return OperationResult.Fail("安检未通过");
                }
            }

            var key = new BaselineKey(platform, slot);
            if (decision.Kind == GateDecisionKind.AllowWithWarning && decision.CandidateBaseline is not null)
            {
                bool accept = await dialogs.ConfirmAsync(
                    "检测到环境与上次基线存在变化",
                    $"检测到本次出口与上次锁定的基线存在差异：\n\n{decision.Summary}\n\n如你确实更换了新的固定节点，可更新基线并继续。",
                    "更新基线并继续", "取消", isDanger: true).ConfigureAwait(false);
                if (!accept) return OperationResult.Fail("用户取消启动");
                await baselines.SaveAsync(key, decision.CandidateBaseline, ct).ConfigureAwait(false);
            }
            else if (decision.IsFirstBaseline && decision.CandidateBaseline is not null)
            {
                await baselines.SaveAsync(key, decision.CandidateBaseline, ct).ConfigureAwait(false);
            }

            // 如实武装防火墙断网锁（SEC-09：绝不静默丢弃失败状态）
            if (settings.Current.KillSwitchEnabled)
            {
                var progs = locator.FindKillSwitchPrograms(includeClaudeCode: true);
                var ksRes = await privileged.EnableKillSwitchAsync(new KillSwitchArgs(progs, true), ct).ConfigureAwait(false);
                if (!ksRes.Ok || ksRes.Value?.State == KillSwitchState.FirewallDisabled)
                {
                    var warnMsg = !ksRes.Ok ? ksRes.Message : string.Join("\n", ksRes.Value!.Problems);
                    toasts.Show("防火墙断网锁未生效：" + warnMsg, ToastKind.Warning, 5500);
                }
            }

            var launchRes = await launcher.LaunchAsync(platform, slot, url, profile, ct).ConfigureAwait(false);

            if (launchRes.Ok)
                toasts.Show($"安检通过 · 已安全启动（{decision.Summary}）", ToastKind.Success);
            else
                await dialogs.AlertAsync("启动失败", launchRes.Message).ConfigureAwait(false);

            return launchRes;
        }
        finally
        {
            launchLock.Release();
        }
    }
}
