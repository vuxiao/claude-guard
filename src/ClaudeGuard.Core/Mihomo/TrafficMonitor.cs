// src/ClaudeGuard.Core/Mihomo/TrafficMonitor.cs
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Mihomo;

/// <summary>单一循环任务；Start 幂等；Stop 等待循环真正结束（修复旧版只取消不等待的孤儿循环）。</summary>
public sealed class TrafficMonitor(IMihomoApi api, ICoreService core, ILogger<TrafficMonitor> logger) : ITrafficMonitor
{
    private readonly object sync = new();
    private CancellationTokenSource? cts;
    private Task? loop;

    public event EventHandler<TrafficSample>? Sample;

    public void Start()
    {
        lock (sync)
        {
            if (loop is { IsCompleted: false }) return;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            loop = Task.Run(() => RunAsync(token));
        }
    }

    public async Task StopAsync()
    {
        Task? toAwait;
        lock (sync)
        {
            cts?.Cancel();
            toAwait = loop;
        }
        if (toAwait is not null)
        {
            try { await toAwait.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        lock (sync)
        {
            cts?.Dispose();
            cts = null;
            loop = null;
        }
        Sample?.Invoke(this, default);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            if (core.Mode == VpnRuntimeMode.Disconnected)
            {
                Sample?.Invoke(this, default);
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                continue;
            }
            try
            {
                await foreach (var s in api.StreamTrafficAsync(ct).ConfigureAwait(false))
                {
                    Sample?.Invoke(this, s);
                    backoff = TimeSpan.FromSeconds(1);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException or System.Text.Json.JsonException)
            {
                logger.LogDebug(ex, "流量流中断，{Delay}s 后重连", backoff.TotalSeconds);
                Sample?.Invoke(this, default);
            }
            await Task.Delay(backoff, ct).ConfigureAwait(false);
            backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));   // 指数退避
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
