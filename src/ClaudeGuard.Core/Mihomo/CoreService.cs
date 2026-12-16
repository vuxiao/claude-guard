// src/ClaudeGuard.Core/Mihomo/CoreService.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Subscriptions;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Mihomo;

public sealed class CoreService(
    IPrivilegedOperations privileged,
    ISubscriptionRepository repository,
    IConfigBuilder builder,
    ICustomRuleStore customRules,
    ISettingsStore settings,
    IMihomoApi api,
    ControllerEndpoint endpoint,
    ProcessInspector inspector,
    ICoreAssetBootstrapper assets,
    ILogger<CoreService> logger) : ICoreService, IAsyncDisposable
{
    private static readonly string[] ExternalCoreProcessNames =
        ["verge-mihomo", "mihomo-party", "clash-meta", "clash-nyanpasu", "FlClashCore", "sing-box", "xray", "v2ray"];
    private static readonly string[] ExternalGuiProcessNames =
        ["clash-verge", "mihomo-party", "clash-nyanpasu", "FlClash", "v2rayN", "nekoray", "nekobox"];
    private const string ExternalServiceName = "clash_verge_service";
    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private readonly List<string> stoppedServices = [];
    private readonly object stateSync = new();
    private VpnRuntimeMode mode = VpnRuntimeMode.Disconnected;
    private CoreLifecycle lifecycle = CoreLifecycle.Stopped;
    private DateTimeOffset? connectedSince;
    private long runningGeneration;               // 0 = 当前没有处于 Running 的内核
    private CancellationTokenSource? watchCts;
    private Task? watchLoop;

    public VpnRuntimeMode Mode { get { lock (stateSync) return mode; } }
    public CoreLifecycle Lifecycle { get { lock (stateSync) return lifecycle; } }
    public DateTimeOffset? ConnectedSince { get { lock (stateSync) return connectedSince; } }

    public ProxyEndpoint? ActiveProxyEndpoint => Mode switch
    {
        VpnRuntimeMode.BuiltInCore => ProxyEndpoint.BuiltIn,
        VpnRuntimeMode.ExternalClash => ProxyEndpoint.External,
        _ => null
    };

    public IReadOnlyList<string> StoppedExternalServices { get { lock (stoppedServices) return stoppedServices.ToArray(); } }
    public IReadOnlyList<string> GetRunningExternalProxyApps() =>
        inspector.Find(_ => true, ExternalGuiProcessNames.Concat(ExternalCoreProcessNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
                 .Select(p => p.Name)
                 .Distinct(StringComparer.OrdinalIgnoreCase)
                 .ToArray();

    private static readonly int[] CandidateUpstreamPorts = [7897, 7890, 10808, 10809, 2080, 1080];

    public async Task<int?> DetectLocalUpstreamProxyPortAsync(CancellationToken ct = default)
    {
        foreach (var port in CandidateUpstreamPorts)
        {
            if (port == Brand.MixedPort) continue;
            if (await NetUtil.IsPortOpenAsync(Brand.LoopbackHost, port, TimeSpan.FromMilliseconds(150), ct).ConfigureAwait(false))
                return port;
        }
        return null;
    }

    public async Task<OperationResult<StartOutcome>> StartUpstreamChainAsync(int upstreamPort, CancellationToken ct = default)
    {
        await lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var foreignTun = NetUtil.FindTunInterface();
            if (foreignTun is not null && !foreignTun.IsOurs)
                return OperationResult<StartOutcome>.Fail($"检测到第三方 TUN 网卡（{foreignTun.Name}），请先关闭对方 TUN 再串联，或使用协同防护模式");

            var assetStatus = assets.GetStatus();
            if (!assetStatus.Ready)
                return OperationResult<StartOutcome>.Fail("内核或必需规则库未就绪：" + string.Join("、", assetStatus.MissingRequired));

            var routing = Enum.TryParse<RoutingMode>(settings.Current.RoutingMode, true, out var m) ? m : RoutingMode.Rule;
            var rules = await customRules.LoadAsync(ct).ConfigureAwait(false);
            var yaml = builder.BuildUpstreamChain(upstreamPort, routing, rules, endpoint.Secret, assetStatus.InstalledDataAssets);
            if (!yaml.Ok) return OperationResult<StartOutcome>.Fail(yaml.Message);

            SetLifecycle(CoreLifecycle.Starting);
            var started = await privileged.StartCoreAsync(yaml.Value!, ct).ConfigureAwait(false);
            if (!started.Ok)
            {
                SetLifecycle(CoreLifecycle.Stopped);
                return OperationResult<StartOutcome>.Fail(started.Message);
            }

            endpoint.SetMode(VpnRuntimeMode.BuiltInCore);
            bool pingOk = false;
            for (int i = 0; i < 6 && !pingOk; i++)
            {
                pingOk = await api.PingAsync(ct).ConfigureAwait(false);
                if (!pingOk) await Task.Delay(250, ct).ConfigureAwait(false);
            }
            if (!pingOk)
            {
                await privileged.StopCoreAsync(ct).ConfigureAwait(false);
                SetLifecycle(CoreLifecycle.Stopped);
                SetMode(VpnRuntimeMode.Disconnected, null);
                return OperationResult<StartOutcome>.Fail($"内核已启动但控制器认证失败（端口 {Brand.ControllerPort}）");
            }

            lock (stateSync) runningGeneration = started.Value!.Generation;
            SetLifecycle(CoreLifecycle.Running);
            SetMode(VpnRuntimeMode.BuiltInCore, started.Value.StartedAt);
            EnsureWatching();
            logger.LogInformation("免订阅内核级串联已启动（上游 127.0.0.1:{Port}，第 {Generation} 代）", upstreamPort, started.Value.Generation);
            return OperationResult<StartOutcome>.Success(StartOutcome.StartedBuiltIn, $"内核级 TUN 已串联本地代理 127.0.0.1:{upstreamPort}");
        }
        finally { lifecycleGate.Release(); }
    }
    public event EventHandler<VpnRuntimeMode>? ModeChanged;
    public event EventHandler<CoreExitInfo>? UnexpectedExit;

    public async Task<VpnRuntimeMode> RefreshModeAsync(CancellationToken ct = default)
    {
        var status = await privileged.GetCoreStatusAsync(ct).ConfigureAwait(false);
        VpnRuntimeMode next;
        if (status.Running || await NetUtil.IsPortOpenAsync(Brand.LoopbackHost, Brand.MixedPort, TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false))
            next = VpnRuntimeMode.BuiltInCore;
        else if (await DetectExternalAsync(ct).ConfigureAwait(false))
            next = VpnRuntimeMode.ExternalClash;
        else
            next = VpnRuntimeMode.Disconnected;
        SetMode(next, status.Running ? status.StartedAt : null);
        return next;
    }

    public async Task<OperationResult<StartOutcome>> StartAsync(bool takeOverExternal, CancellationToken ct = default)
    {
        await lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = await RefreshModeAsync(ct).ConfigureAwait(false);
            if (current == VpnRuntimeMode.BuiltInCore && await api.PingAsync(ct).ConfigureAwait(false))
            {
                EnsureWatching();
                return OperationResult<StartOutcome>.Success(StartOutcome.AlreadyRunning, "内置内核已在运行");
            }

            if (current == VpnRuntimeMode.ExternalClash || (takeOverExternal && GetRunningExternalProxyApps().Count > 0))
            {
                if (!takeOverExternal && current == VpnRuntimeMode.ExternalClash)
                    return OperationResult<StartOutcome>.Success(StartOutcome.ReusedExternal,
                        "正在复用外部 Clash：出口与规则不受本程序控制，将以审计结果为准");
                var taken = await TakeOverExternalAsync(ct).ConfigureAwait(false);
                if (!taken.Ok) return OperationResult<StartOutcome>.Fail(taken.Message);
            }

            // 检查是否仍有第三方商业 VPN 的外部 TUN 虚拟网卡占用默认路由，防止双 TUN 冲突断网
            var foreignTun = NetUtil.FindTunInterface();
            if (foreignTun is not null && !foreignTun.IsOurs)
            {
                await RestoreStoppedServicesAsync(ct).ConfigureAwait(false);
                return OperationResult<StartOutcome>.Fail(
                    $"检测到第三方 VPN 虚拟网卡（{foreignTun.Name} · {foreignTun.Description}）仍在接管系统路由。请先断开该外部 VPN 再开启纯净环境，以避免双 TUN 冲突。");
            }

            var yaml = await BuildActiveYamlAsync(ct).ConfigureAwait(false);
            if (!yaml.Ok)
            {
                await RestoreStoppedServicesAsync(ct).ConfigureAwait(false);
                return OperationResult<StartOutcome>.Fail(yaml.Message);
            }

            SetLifecycle(CoreLifecycle.Starting);
            var started = await privileged.StartCoreAsync(yaml.Value!, ct).ConfigureAwait(false);
            if (!started.Ok)
            {
                // Starting 阶段的退出只是"启动失败"：不触发 UnexpectedExit，不杀任何进程（修复 BUG-02）
                SetLifecycle(CoreLifecycle.Stopped);
                await RestoreStoppedServicesAsync(ct).ConfigureAwait(false);
                var tail = started.Value?.RecentOutput is { Count: > 0 } lines
                    ? System.Environment.NewLine + string.Join(System.Environment.NewLine, lines.TakeLast(5))
                    : "";
                logger.LogError("内置内核启动失败：{Message}", started.Message);
                return OperationResult<StartOutcome>.Fail(started.Message + tail);
            }

            // 控制器必须能用"我们的"密钥访问，才认定是我们的内核（必须先将 endpoint 切到 BuiltInCore 才会访问 19097！）
            endpoint.SetMode(VpnRuntimeMode.BuiltInCore);
            bool pingOk = false;
            for (int i = 0; i < 6 && !pingOk; i++)
            {
                pingOk = await api.PingAsync(ct).ConfigureAwait(false);
                if (!pingOk) await Task.Delay(250, ct).ConfigureAwait(false);
            }
            if (!pingOk)
            {
                await privileged.StopCoreAsync(ct).ConfigureAwait(false);
                SetLifecycle(CoreLifecycle.Stopped);
                SetMode(VpnRuntimeMode.Disconnected, null);
                await RestoreStoppedServicesAsync(ct).ConfigureAwait(false);
                return OperationResult<StartOutcome>.Fail(
                    $"内核已启动但控制器认证失败，请检查是否有其它程序占用 {Brand.ControllerPort} 端口");
            }

            lock (stateSync) runningGeneration = started.Value!.Generation;
            SetLifecycle(CoreLifecycle.Running);
            SetMode(VpnRuntimeMode.BuiltInCore, started.Value.StartedAt);
            EnsureWatching();
            logger.LogInformation("内置内核已启动（第 {Generation} 代）", started.Value.Generation);
            return OperationResult<StartOutcome>.Success(StartOutcome.StartedBuiltIn, "内核已就绪，正在审计出口");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "启动内核异常");
            SetLifecycle(CoreLifecycle.Stopped);
            return OperationResult<StartOutcome>.Fail("启动内核异常：" + ex.Message, ex);
        }
        finally { lifecycleGate.Release(); }
    }

    public async Task<OperationResult> StopAsync(CancellationToken ct = default)
    {
        await lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SetLifecycle(CoreLifecycle.Stopping);
            lock (stateSync) runningGeneration = 0;    // 之后观察到的退出都属于有意停止
            await StopWatchingAsync().ConfigureAwait(false);
            var r = await privileged.StopCoreAsync(ct).ConfigureAwait(false);
            lock (stoppedServices) stoppedServices.Clear();
            SetLifecycle(CoreLifecycle.Stopped);
            await RefreshModeAsync(ct).ConfigureAwait(false);
            return r;
        }
        finally { lifecycleGate.Release(); }
    }

    public async Task<OperationResult> ApplyActiveConfigAsync(CancellationToken ct = default)
    {
        await lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var yaml = await BuildActiveYamlAsync(ct).ConfigureAwait(false);
            if (!yaml.Ok) return yaml.AsUntyped();
            if (Mode != VpnRuntimeMode.BuiltInCore)
            {
                // 未运行：只做校验，下次启动时生效
                return await privileged.ValidateConfigAsync(yaml.Value!, ct).ConfigureAwait(false);
            }
            var applied = await privileged.StartCoreAsync(yaml.Value!, ct).ConfigureAwait(false);   // 运行中 = 热重载
            if (!applied.Ok) return OperationResult.Fail(applied.Message);
            lock (stateSync) runningGeneration = applied.Value!.Generation;   // 热重载失败回退重启时代数会变化
            await api.CloseAllConnectionsAsync(ct).ConfigureAwait(false);       // 避免旧连接继续走旧出口
            return OperationResult.Success(applied.Message);
        }
        finally { lifecycleGate.Release(); }
    }

    public async Task<OperationResult> SetRoutingModeAsync(RoutingMode routing, CancellationToken ct = default)
    {
        await settings.UpdateAsync(s => s with { RoutingMode = routing.ToString().ToLowerInvariant() }, ct).ConfigureAwait(false);
        if (Mode != VpnRuntimeMode.BuiltInCore) return OperationResult.Success("已保存，下次连接时生效");
        var r = await api.SetRoutingModeAsync(routing, ct).ConfigureAwait(false);
        if (r.Ok) await api.CloseAllConnectionsAsync(ct).ConfigureAwait(false);
        return r;
    }

    private async Task<OperationResult<string>> BuildActiveYamlAsync(CancellationToken ct)
    {
        var all = await repository.LoadAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return OperationResult<string>.Fail(all.Message);
        var active = all.Value!.FirstOrDefault(s => s.IsActive);
        if (active is null) return OperationResult<string>.Fail("尚未启用任何订阅，请先在「订阅与规则」页添加并启用");
        var nodes = await repository.LoadNodesAsync(active, ct).ConfigureAwait(false);
        if (!nodes.Ok) return OperationResult<string>.Fail(nodes.Message);
        if (nodes.Value!.Count == 0) return OperationResult<string>.Fail($"订阅「{active.Name}」中没有可用节点");
        var routing = Enum.TryParse<RoutingMode>(settings.Current.RoutingMode, true, out var m) ? m : RoutingMode.Rule;
        var rules = await customRules.LoadAsync(ct).ConfigureAwait(false);
        var assetStatus = assets.GetStatus();
        if (!assetStatus.Ready)
            return OperationResult<string>.Fail("内核或必需规则库未就绪，请先在概览页完成初始化：" + string.Join("、", assetStatus.MissingRequired));
        return builder.Build(new ConfigBuildRequest(nodes.Value, routing, rules, endpoint.Secret,
            assetStatus.InstalledDataAssets, settings.Current.AllowUnrecognizedAiExit));
    }

    private async Task<bool> DetectExternalAsync(CancellationToken ct)
    {
        if (!inspector.Any(_ => true, ExternalCoreProcessNames)) return false;
        return await NetUtil.IsPortOpenAsync(Brand.LoopbackHost, Brand.ExternalMixedPort, TimeSpan.FromMilliseconds(300), ct)
            .ConfigureAwait(false);
    }

    private async Task<OperationResult> TakeOverExternalAsync(CancellationToken ct)
    {
        // 1. 先优雅关闭外部代理图形界面（Clash Verge 正常退出时会自行停掉 verge-mihomo，同时保留 clash_verge_service 空闲待命，不破坏其服务模式！）
        var gui = inspector.Find(_ => true, ExternalGuiProcessNames);
        if (gui.Count > 0)
        {
            await inspector.TerminateAsync(gui, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            await Task.Delay(500, ct).ConfigureAwait(false);
        }

        // 2. 若外部内核进程仍在运行，直接优雅结束内核进程
        var cores = inspector.Find(_ => true, ExternalCoreProcessNames);
        if (cores.Count > 0)
        {
            await inspector.TerminateAsync(cores, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            await Task.Delay(400, ct).ConfigureAwait(false);
        }

        // 3. 仅当外部内核被服务守护拉起仍关不掉时，才作为最后兜底停止 clash_verge_service
        if (inspector.Any(_ => true, ExternalCoreProcessNames))
        {
            var stop = await privileged.StopServiceAsync(ExternalServiceName, ct).ConfigureAwait(false);
            if (stop.Ok && string.Equals(stop.Message, "stopped", StringComparison.Ordinal))
            {
                lock (stoppedServices) if (!stoppedServices.Contains(ExternalServiceName)) stoppedServices.Add(ExternalServiceName);
            }
            else if (!stop.Ok)
            {
                logger.LogWarning("停止 {Service} 失败：{Message}", ExternalServiceName, stop.Message);
            }

            cores = inspector.Find(_ => true, ExternalCoreProcessNames);
            if (cores.Count > 0)
                await inspector.TerminateAsync(cores, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            await Task.Delay(350, ct).ConfigureAwait(false);
        }

        var remaining = inspector.Find(_ => true, ExternalCoreProcessNames).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return remaining.Count > 0
            ? OperationResult.Fail($"外部代理内核（{string.Join("、", remaining)}）仍在运行（可能以服务或管理员身份运行），请先手动退出后再接管")
            : OperationResult.Success();
    }

    private async Task RestoreStoppedServicesAsync(CancellationToken ct)
    {
        string[] toRestore;
        lock (stoppedServices) { toRestore = stoppedServices.ToArray(); stoppedServices.Clear(); }
        foreach (var svc in toRestore)
        {
            var r = await privileged.StartServiceAsync(svc, ct).ConfigureAwait(false);
            if (!r.Ok) logger.LogWarning("恢复服务 {Service} 失败：{Message}", svc, r.Message);
        }
    }

    // ── 运行期观察：只在 Running 时轮询 Elevator（本地管道，开销约 1ms）──────────────────
    private void EnsureWatching()
    {
        lock (stateSync)
        {
            if (watchLoop is { IsCompleted: false }) return;
            watchCts = new CancellationTokenSource();
            var token = watchCts.Token;
            watchLoop = Task.Run(() => WatchAsync(token));
        }
    }

    private async Task StopWatchingAsync()
    {
        Task? loop;
        lock (stateSync) { watchCts?.Cancel(); loop = watchLoop; }
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        lock (stateSync) { watchCts?.Dispose(); watchCts = null; watchLoop = null; }
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(WatchInterval);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            var status = await privileged.GetCoreStatusAsync(ct).ConfigureAwait(false);
            long expected;
            lock (stateSync) expected = runningGeneration;
            if (expected == 0) continue;                       // 正在停止 / 已停止

            bool exitedUnexpectedly = !status.Running
                && status.Generation == expected
                && (status.LastExitUnexpected || status.State == CoreState.Exited);
            bool elevatorGone = status.Generation == 0 && status.LastError is not null;   // 提权助手本身退出

            if (!exitedUnexpectedly && !elevatorGone) continue;

            lock (stateSync) runningGeneration = 0;
            SetLifecycle(CoreLifecycle.Stopped);
            SetMode(VpnRuntimeMode.Disconnected, null);
            logger.LogError("内核意外退出（第 {Generation} 代，退出码 {Code}）：{Error}",
                expected, status.LastExitCode, status.LastError);
            UnexpectedExit?.Invoke(this, new CoreExitInfo(expected, status.LastExitCode, status.LastError, status.RecentOutput));
            return;
        }
    }

    private void SetLifecycle(CoreLifecycle next)
    {
        lock (stateSync) lifecycle = next;
    }

    private void SetMode(VpnRuntimeMode next, DateTimeOffset? startedAt)
    {
        bool changed;
        lock (stateSync)
        {
            connectedSince = next == VpnRuntimeMode.BuiltInCore ? startedAt : null;
            changed = mode != next;
            mode = next;
        }
        endpoint.SetMode(next);
        if (changed) ModeChanged?.Invoke(this, next);
    }

    public async ValueTask DisposeAsync()
    {
        await StopWatchingAsync().ConfigureAwait(false);
        lifecycleGate.Dispose();
    }
}
