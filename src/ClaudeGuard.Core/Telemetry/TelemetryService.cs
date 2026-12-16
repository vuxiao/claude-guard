// src/ClaudeGuard.Core/Telemetry/TelemetryService.cs
using System.Net.NetworkInformation;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Telemetry;

public enum NetworkHealthState
{
    Online,
    NoPhysicalNetwork,
    ProxyUnreachable,
    VpnDisconnected
}

public sealed record TelemetryFrame(
    DateTimeOffset At,
    VpnRuntimeMode Mode,
    TrafficSample Speed,
    LeakFindings Findings,
    LiveAppStates Apps,
    NetUtil.TunInterface? Tun,
    KillSwitchStatus? KillSwitch,
    int ActiveNodePingMs,
    NetworkHealthState Health = NetworkHealthState.Online,
    string? HealthMessage = null);

public interface ITelemetryService : IAsyncDisposable
{
    TelemetryFrame? Latest { get; }
    event EventHandler<TelemetryFrame>? FrameUpdated;
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
}

/// <summary>三层遥测服务（L0 推送速率 + OS 网卡断网瞬时事件 + L1 2秒连接/进程/泄露 + L2 6秒节点连通/14秒防火墙），单 PeriodicTimer 后台循环。</summary>
public sealed class TelemetryService(
    ICoreService core,
    IMihomoApi mihomo,
    ITrafficMonitor trafficMonitor,
    IConnectionTableReader connReader,
    IClaudeTrafficInspector inspector,
    ITrafficLog trafficLog,
    IAccountService accounts,
    IPrivilegedOperations privileged,
    ISettingsStore settings,
    TimeProvider clock,
    ILogger<TelemetryService> logger) : ITelemetryService
{
    private readonly object gate = new();
    private CancellationTokenSource? loopCts;
    private Task? loopTask;
    private TrafficSample lastSpeed;
    private KillSwitchStatus? lastKillSwitch;
    private NetUtil.TunInterface? lastTun;
    private int lastPingMs;
    private int consecutiveProbeFailures;
    private volatile bool forceProbeNextTick;
    private NetworkHealthState lastHealth = NetworkHealthState.Online;
    private string? lastHealthMessage;
    private TelemetryFrame? latest;

    public TelemetryFrame? Latest => Volatile.Read(ref latest);
    public event EventHandler<TelemetryFrame>? FrameUpdated;

    public Task StartAsync(CancellationToken ct = default)
    {
        lock (gate)
        {
            if (loopTask is not null) return Task.CompletedTask;
            loopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            trafficMonitor.Sample += OnSpeedSample;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            trafficMonitor.Start();
            loopTask = Task.Run(() => RunLoopAsync(loopCts.Token));
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (gate)
        {
            cts = loopCts; loopCts = null;
            task = loopTask; loopTask = null;
        }
        trafficMonitor.Sample -= OnSpeedSample;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        await trafficMonitor.StopAsync().ConfigureAwait(false);
        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Dispose();
        }
        if (task is not null)
        {
            try { await task.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        forceProbeNextTick = true;
        if (!e.IsAvailable || !HasPhysicalNetwork())
        {
            lastPingMs = 0;
            consecutiveProbeFailures = 2;
            lastHealth = NetworkHealthState.NoPhysicalNetwork;
            lastHealthMessage = "系统网络已断开，请检查 Wi-Fi 或网线连接";
            var cur = Volatile.Read(ref latest);
            if (cur is not null)
            {
                var next = cur with
                {
                    At = clock.GetUtcNow(),
                    ActiveNodePingMs = 0,
                    Speed = default,
                    Health = lastHealth,
                    HealthMessage = lastHealthMessage
                };
                Volatile.Write(ref latest, next);
                FrameUpdated?.Invoke(this, next);
            }
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        forceProbeNextTick = true;
    }

    private static bool HasPhysicalNetwork()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return false;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = nic.Description ?? "";
                if (desc.Contains("Wintun", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Meta", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("ClaudeGuard", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase))
                    continue;
                var ipProps = nic.GetIPProperties();
                if (ipProps.GatewayAddresses.Count > 0) return true;
            }
            return false;
        }
        catch { return NetworkInterface.GetIsNetworkAvailable(); }
    }

    private void OnSpeedSample(object? sender, TrafficSample sample)
    {
        lastSpeed = sample;
        var cur = Volatile.Read(ref latest);
        if (cur is not null)
        {
            var next = cur with { Speed = sample, At = clock.GetUtcNow() };
            Volatile.Write(ref latest, next);
            FrameUpdated?.Invoke(this, next);
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        int tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool physUp = HasPhysicalNetwork();
                var mode = await core.RefreshModeAsync(ct).ConfigureAwait(false);
                var apps = accounts.GetLiveStates();
                var osTable = connReader.Snapshot();

                IReadOnlyList<ConnectionView> mihomoConns = Array.Empty<ConnectionView>();
                if (mode != VpnRuntimeMode.Disconnected)
                {
                    var cRes = await mihomo.GetConnectionsAsync(ct).ConfigureAwait(false);
                    if (cRes.Ok && cRes.Value is not null)
                        mihomoConns = cRes.Value.Connections;
                }

                var findings = inspector.Evaluate(osTable, mihomoConns);
                if (settings.Current.TrafficLogEnabled)
                {
                    foreach (var c in findings.ActiveConnections)
                        trafficLog.Record(c);
                }

                // 防火墙/TUN 每 7 ticks (~14s) 或首次刷新
                if (tick % 7 == 0 || forceProbeNextTick)
                {
                    lastTun = NetUtil.FindTunInterface();
                    try
                    {
                        lastKillSwitch = await privileged.GetKillSwitchStatusAsync(ct).ConfigureAwait(false);
                    }
                    catch { /* Elevator may not be launched yet; non-fatal */ }
                }

                // 物理网络 & 上游连通性实时检测（每 3 ticks ~6s 或网络事件触发）
                if (!physUp)
                {
                    lastPingMs = 0;
                    consecutiveProbeFailures = 2;
                    lastHealth = NetworkHealthState.NoPhysicalNetwork;
                    lastHealthMessage = "系统网络已断开，请检查 Wi-Fi 或网线连接";
                    forceProbeNextTick = false;
                }
                else if (mode == VpnRuntimeMode.Disconnected)
                {
                    lastPingMs = 0;
                    consecutiveProbeFailures = 0;
                    lastHealth = NetworkHealthState.VpnDisconnected;
                    lastHealthMessage = "未连接美区 VPN";
                    forceProbeNextTick = false;
                }
                else if (tick % 3 == 0 || forceProbeNextTick)
                {
                    forceProbeNextTick = false;
                    bool probeOk = false;
                    try
                    {
                        var gRes = await mihomo.GetGroupsAsync(ct).ConfigureAwait(false);
                        var main = gRes.Ok
                            ? gRes.Value?.FirstOrDefault(g => g.Name == RuleCatalog.Groups.AiMain)
                              ?? gRes.Value?.FirstOrDefault(g => !string.IsNullOrEmpty(g.Current) && g.Current != "DIRECT" && g.Current != "REJECT")
                              ?? gRes.Value?.FirstOrDefault()
                            : null;
                        if (main is not null && !string.IsNullOrEmpty(main.Current))
                        {
                            var dRes = await mihomo.TestDelayAsync(main.Current, ct).ConfigureAwait(false);
                            if (dRes.Ok && dRes.Milliseconds is > 0)
                            {
                                lastPingMs = dRes.Milliseconds.Value;
                                probeOk = true;
                            }
                        }
                    }
                    catch { /* handled below */ }

                    if (probeOk)
                    {
                        consecutiveProbeFailures = 0;
                        lastHealth = NetworkHealthState.Online;
                        lastHealthMessage = null;
                    }
                    else
                    {
                        consecutiveProbeFailures++;
                        lastPingMs = 0;
                        if (consecutiveProbeFailures >= 2)
                        {
                            lastHealth = NetworkHealthState.ProxyUnreachable;
                            lastHealthMessage = "代理节点无响应或已断网（请切换节点或检查网络）";
                        }
                    }
                }

                var frame = new TelemetryFrame(
                    clock.GetUtcNow(), mode, lastSpeed, findings, apps, lastTun, lastKillSwitch,
                    lastPingMs, lastHealth, lastHealthMessage);
                Volatile.Write(ref latest, frame);
                FrameUpdated?.Invoke(this, frame);
                tick++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogDebug(ex, "遥测周期异常"); }

            try { await timer.WaitForNextTickAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
