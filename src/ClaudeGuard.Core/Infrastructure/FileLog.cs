// src/ClaudeGuard.Core/Infrastructure/FileLog.cs
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Infrastructure;

public sealed record LogEntry(DateTimeOffset Time, LogLevel Level, string Category, string Message, string? Exception);

/// <summary>后台单写线程的文件日志：调用方只入队，从不阻塞。按天滚动，单文件超过 4MB 再分片，保留 14 天。</summary>
public sealed class FileLogProvider : ILoggerProvider
{
    private readonly Channel<LogEntry> channel = Channel.CreateBounded<LogEntry>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly string dir;
    private readonly Task writer;
    private readonly ConcurrentDictionary<string, FileLogger> loggers = new();

    public event Action<LogEntry>? Written;   // UI 日志面板订阅

    public FileLogProvider(IAppPaths paths)
    {
        dir = paths.LogsDir;
        Directory.CreateDirectory(dir);
        writer = Task.Run(WriteLoopAsync);
        PurgeOld();
    }

    public ILogger CreateLogger(string categoryName) => loggers.GetOrAdd(categoryName, n => new FileLogger(n, this));

    internal void Enqueue(LogEntry e)
    {
        channel.Writer.TryWrite(e);
        Written?.Invoke(e);
    }

    public IReadOnlyList<LogEntry> ReadRecent(int max)
    {
        var file = CurrentFile(0);
        if (!File.Exists(file)) return [];
        var lines = new LinkedList<string>();
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sr = new StreamReader(fs))
        {
            string? line;
            while ((line = sr.ReadLine()) is not null)
            {
                lines.AddLast(line);
                if (lines.Count > max) lines.RemoveFirst();
            }
        }
        var result = new List<LogEntry>(lines.Count);
        foreach (var l in lines)
        {
            try { if (JsonSerializer.Deserialize<LogEntry>(l) is { } e) result.Add(e); }
            catch (JsonException) { /* 跳过半行 */ }
        }
        return result;
    }

    private string CurrentFile(int part) =>
        Path.Combine(dir, part == 0 ? $"claude-guard-{DateTime.Now:yyyyMMdd}.log" : $"claude-guard-{DateTime.Now:yyyyMMdd}.{part}.log");

    private async Task WriteLoopAsync()
    {
        int part = 0;
        await foreach (var e in channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                var file = CurrentFile(part);
                if (File.Exists(file) && new FileInfo(file).Length > 4 * 1024 * 1024) file = CurrentFile(++part);
                await File.AppendAllTextAsync(file, JsonSerializer.Serialize(e) + Environment.NewLine, AtomicFile.Utf8NoBom)
                          .ConfigureAwait(false);
            }
            catch (IOException)
            {
                // 日志写入失败不能影响业务；下一条重试
            }
        }
    }

    private void PurgeOld()
    {
        foreach (var f in Directory.EnumerateFiles(dir, "claude-guard-*.log"))
        {
            if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14))
            {
                try { File.Delete(f); } catch (IOException) { }
            }
        }
    }

    public void Dispose()
    {
        channel.Writer.TryComplete();
        writer.Wait(TimeSpan.FromSeconds(2));
    }

    private sealed class FileLogger(string category, FileLogProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
        {
            if (!IsEnabled(level)) return;
            owner.Enqueue(new LogEntry(DateTimeOffset.Now, level, category, fmt(state, ex), ex?.ToString()));
        }
    }
}
