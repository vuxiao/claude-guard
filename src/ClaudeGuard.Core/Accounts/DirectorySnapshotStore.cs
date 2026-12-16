// src/ClaudeGuard.Core/Accounts/DirectorySnapshotStore.cs
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

public sealed class DirectorySnapshotStore(SwitchJournal journal, ILogger<DirectorySnapshotStore> logger) : ISnapshotStore
{
    private const int MaxDepth = 32;

    public async Task ReplaceDirectoryAsync(string source, string destination, SnapshotFilter filter, CancellationToken ct)
    {
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException(source);
        var parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("无效目标", nameof(destination));
        Directory.CreateDirectory(parent);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var staging = $"{destination}.staging_{tag}";
        var backup = $"{destination}.backup_{tag}";

        try
        {
            // 1. 复制到暂存目录（后台线程，可取消）
            int skipped = await Task.Run(() => CopyTree(source, staging, filter, depth: 0, ct), ct).ConfigureAwait(false);
            if (skipped > 0) logger.LogWarning("复制 {Source} 时跳过 {Count} 个符号链接 / 目录联接", source, skipped);

            // 2. 目标中需要保留的顶层项（例如 live 目录里的 claude-code）移入暂存目录
            if (Directory.Exists(destination))
            {
                foreach (var name in filter.PreserveInDestination)
                {
                    var from = Path.Combine(destination, name);
                    var to = Path.Combine(staging, name);
                    if (Directory.Exists(from))
                    {
                        if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
                        await Task.Run(() => CopyTree(from, to, new SnapshotFilter(), 0, ct), ct).ConfigureAwait(false);
                    }
                    else if (File.Exists(from))
                    {
                        File.Copy(from, to, overwrite: true);
                    }
                }
            }

            // 3. 记录日志后交换
            var entry = await journal.BeginAsync(destination, staging, backup, ct).ConfigureAwait(false);
            bool hadOld = Directory.Exists(destination);
            if (hadOld) Directory.Move(destination, backup);
            try
            {
                Directory.Move(staging, destination);
            }
            catch
            {
                if (hadOld && !Directory.Exists(destination)) Directory.Move(backup, destination);
                await journal.CompleteAsync(entry, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            // 4. 清理备份（失败只记录，日志条目保留由下次启动清理，不再静默累积）
            try
            {
                if (hadOld) await Task.Run(() => Directory.Delete(backup, recursive: true), CancellationToken.None).ConfigureAwait(false);
                await journal.CompleteAsync(entry, CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "删除备份 {Backup} 失败，将在下次启动时重试", backup);
            }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException ex) { logger.LogWarning(ex, "删除暂存目录 {Staging} 失败", staging); }
            }
        }
    }

    public Task ClearDirectoryAsync(string directory, SnapshotFilter filter, CancellationToken ct) => Task.Run(() =>
    {
        if (!Directory.Exists(directory)) return;
        var failures = new List<string>();
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            if (filter.PreserveInDestination.Contains(entry.Name)) continue;
            try
            {
                if (entry is DirectoryInfo d) d.Delete(recursive: true);
                else entry.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{entry.Name}：{ex.Message}");
            }
        }
        if (failures.Count > 0)
            throw new IOException($"清空 {directory} 时有 {failures.Count} 项未能删除：{string.Join("；", failures.Take(3))}");
    }, ct);

    public Task<SnapshotStats> MeasureAsync(string directory, CancellationToken ct) => Task.Run(() =>
    {
        if (!Directory.Exists(directory)) return SnapshotStats.Empty;
        long size = 0;
        int count = 0;
        DateTime latest = DateTime.MinValue;
        bool partial = false;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = MaxDepth
        };
        foreach (var f in new DirectoryInfo(directory).EnumerateFiles("*", options))
        {
            ct.ThrowIfCancellationRequested();
            size += f.Length;
            if (f.LastWriteTimeUtc > latest) latest = f.LastWriteTimeUtc;
            if (++count >= 200_000) { partial = true; break; }
        }
        return new SnapshotStats(count > 0, size, count, partial,
            latest == DateTime.MinValue ? null : new DateTimeOffset(latest, TimeSpan.Zero).ToLocalTime());
    }, ct);

    public Task<bool> HasContentAsync(string directory, CancellationToken ct) => Task.Run(() =>
        Directory.Exists(directory) &&
        Directory.EnumerateFiles(directory, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Any(), ct);

    /// <returns>跳过的重解析点数量。</returns>
    private static int CopyTree(string src, string dst, SnapshotFilter filter, int depth, CancellationToken ct)
    {
        if (depth > MaxDepth) throw new IOException($"目录层级超过 {MaxDepth}：{src}");
        Directory.CreateDirectory(dst);
        int skipped = 0;
        var dir = new DirectoryInfo(src);
        foreach (var f in dir.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            if ((f.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
            if (!filter.IncludeFile(f.Name)) continue;
            f.CopyTo(Path.Combine(dst, f.Name), overwrite: true);
        }
        foreach (var d in dir.EnumerateDirectories())
        {
            ct.ThrowIfCancellationRequested();
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
            if (!filter.IncludeDirectory(d.Name)) continue;
            skipped += CopyTree(d.FullName, Path.Combine(dst, d.Name), filter, depth + 1, ct);
        }
        return skipped;
    }
}
