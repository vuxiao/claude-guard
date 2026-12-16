// src/ClaudeGuard.Core/Sentinel/SentinelService.cs
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Telemetry;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Sentinel;

public sealed record SentinelAlert(string Kind, string Message, bool KilledProcesses, int KilledCount);

public sealed class LeakPolicy
{
    public bool ShouldSeverConnections(RoutingMode mode) => mode != RoutingMode.Direct;
}

public interface ISentinelService
{
    bool IsArmed { get; }
    event EventHandler<SentinelAlert>? AlertRaised;
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
}

/// <summary>
/// 断网急停与泄露哨兵（修复 BUG-01 / BUG-07）：
/// 仅在本会话观测到隧道成功连接后才武装；从未连接时不杀用户正常的 Claude 进程。
/// </summary>
public sealed class SentinelService(
    ICoreService core,
    IMihomoApi mihomo,
    ITelemetryService telemetry,
    IAccountService accounts,
    ISettingsStore settings,
    LeakPolicy policy,
    TimeProvider clock,
    ILogger<SentinelService> logger) : ISentinelService
{
    private bool hasEverConnected;
    private DateTimeOffset lastActionAt = DateTimeOffset.MinValue;
    private bool started;

    public bool IsArmed => hasEverConnected && settings.Current.KillSwitchEnabled;
    public event EventHandler<SentinelAlert>? AlertRaised;

    public Task StartAsync(CancellationToken ct = default)
    {
        if (started) return Task.CompletedTask;
        started = true;
        telemetry.FrameUpdated += OnFrame;
        core.UnexpectedExit += OnCoreUnexpectedExit;
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        if (!started) return Task.CompletedTask;
        started = false;
        telemetry.FrameUpdated -= OnFrame;
        core.UnexpectedExit -= OnCoreUnexpectedExit;
        return Task.CompletedTask;
    }

    private void OnCoreUnexpectedExit(object? sender, CoreExitInfo e)
    {
        if (!IsArmed) return;
        _ = HandleIncidentAsync("CORE-EXIT", $"内置内核意外退出（{e.LastError ?? $"退出码 {e.ExitCode}"}）", killSwitchArmed: false);
    }

    private void OnFrame(object? sender, TelemetryFrame frame)
    {
        if (frame.Mode != VpnRuntimeMode.Disconnected && frame.Tun is not null)
        {
            hasEverConnected = true;
        }
        else if (hasEverConnected && frame.Mode == VpnRuntimeMode.Disconnected)
        {
            // 用户主动点击「还原 / 断开」时 Lifecycle 已进入 Stopping/Stopped，不误报「隧道意外中断」
            if (IsArmed && core.Lifecycle == CoreLifecycle.Running)
            {
                bool fwArmed = frame.KillSwitch?.State == KillSwitchState.Armed;
                _ = HandleIncidentAsync("TUNNEL-DROP", "代理隧道意外中断", fwArmed);
            }
            return;
        }

        if (frame.Findings.ConfirmedLeak && policy.ShouldSeverConnections(
                Enum.TryParse<RoutingMode>(settings.Current.RoutingMode, true, out var rm) ? rm : RoutingMode.Rule))
        {
            _ = HandleLeakAsync(frame);
        }
    }

    private async Task HandleLeakAsync(TelemetryFrame frame)
    {
        foreach (var id in frame.Findings.LeakedConnectionIds)
        {
            try { await mihomo.CloseConnectionAsync(id, CancellationToken.None).ConfigureAwait(false); }
            catch { }
        }
        bool fwArmed = frame.KillSwitch?.State == KillSwitchState.Armed;
        var hosts = string.Join(", ", frame.Findings.LeakedHosts);
        await HandleIncidentAsync("LEAK-BLOCK", $"已瞬断直连泄露 ({hosts})", fwArmed).ConfigureAwait(false);
    }

    private async Task HandleIncidentAsync(string kind, string message, bool killSwitchArmed)
    {
        var now = clock.GetUtcNow();
        if (now - lastActionAt < TimeSpan.FromSeconds(30)) return;
        lastActionAt = now;

        int killed = 0;
        if (!killSwitchArmed && settings.Current.KillSwitchEnabled)
        {
            killed = await accounts.Get(AccountPlatformKind.ClaudeDesktop).StopProcessesAsync(CancellationToken.None).ConfigureAwait(false);
        }

        var finalMsg = killed > 0 ? $"{message}，已急停 {killed} 个 Claude 进程" : message;
        logger.LogWarning("哨兵触发 [{Kind}]：{Message}", kind, finalMsg);
        AlertRaised?.Invoke(this, new SentinelAlert(kind, finalMsg, killed > 0, killed));
    }
}
