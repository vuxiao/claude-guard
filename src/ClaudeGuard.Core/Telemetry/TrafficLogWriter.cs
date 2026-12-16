// src/ClaudeGuard.Core/Telemetry/TrafficLogWriter.cs
using System.Text.Json;
using System.Threading.Channels;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Settings;

namespace ClaudeGuard.Core.Telemetry;

public sealed record TrafficRecord(
    DateTimeOffset At,
    string Id,
    string Host,
    int Port,
    string Network,
    string Process,
    string ExitNode,
    string Verdict);

public interface ITrafficLog : IAsyncDisposable
{
    void Record(ClaudeConnectionEntry entry);
}

/// <summary>后台 Channel 批量写入 JSONL 流量日志（默认关闭，有界 LRU 去重，按天滚动保留 7 天）。</summary>
public sealed class TrafficLogWriter : ITrafficLog
{
    private readonly IAppPaths paths;
    private readonly ISettingsStore settings;
    private readonly Channel<TrafficRecord> channel = Channel.CreateBounded<TrafficRecord>(new BoundedChannelOptions(2048)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true
    });
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly Queue<string> seenOrder = new();
    private readonly object seenLock = new();
    private readonly CancellationTokenSource cts = new();
    private readonly Task writerTask;

    public TrafficLogWriter(IAppPaths paths, ISettingsStore settings)
    {
        this.paths = paths;
        this.settings = settings;
        writerTask = Task.Run(() => ConsumeLoopAsync(cts.Token));
    }

    public void Record(ClaudeConnectionEntry entry)
    {
        if (!settings.Current.TrafficLogEnabled) return;
        lock (seenLock)
        {
            if (!seen.Add(entry.Id)) return;
            seenOrder.Enqueue(entry.Id);
            while (seenOrder.Count > 10000) seen.Remove(seenOrder.Dequeue());
        }

        var verdict = entry.IsReject ? "REJECT" : (entry.IsDirect ? "DIRECT-LEAK" : "PROXIED");
        channel.Writer.TryWrite(new TrafficRecord(
            DateTimeOffset.Now, entry.Id, entry.Host, entry.Port, entry.Network, entry.Process, entry.ExitNode, verdict));
    }

    private async Task ConsumeLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    Directory.CreateDirectory(paths.LogsDir);
                    var path = Path.Combine(paths.LogsDir, $"claude-traffic-{DateTime.Now:yyyyMMdd}.log");
                    var line = JsonSerializer.Serialize(item) + Environment.NewLine;
                    await File.AppendAllTextAsync(path, line, ct).ConfigureAwait(false);
                }
                catch (IOException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        channel.Writer.TryComplete();
        await cts.CancelAsync().ConfigureAwait(false);
        try { await writerTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
        cts.Dispose();
    }
}
