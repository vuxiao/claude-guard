// src/ClaudeGuard.Core/Accounts/SwitchJournal.cs
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

/// <summary>目录交换的事务日志：崩溃 / 断电后由 RecoverAsync 恢复（修复 L476 ④）。</summary>
public sealed class SwitchJournal(IAppPaths paths, ILogger<SwitchJournal> logger)
{
    public sealed record Entry(string Id, string Destination, string Staging, string Backup, DateTimeOffset StartedAt);
    private sealed record JournalFile(List<Entry> Entries);

    private readonly JsonFileStore<JournalFile> store = new(paths.SwitchJournalFile, () => new JournalFile([]), logger);

    public async Task<Entry> BeginAsync(string destination, string staging, string backup, CancellationToken ct)
    {
        var e = new Entry(Guid.NewGuid().ToString("N"), destination, staging, backup, DateTimeOffset.Now);
        await store.UpdateAsync(f => f with { Entries = [.. f.Entries, e] }, ct).ConfigureAwait(false);
        return e;
    }

    public Task CompleteAsync(Entry entry, CancellationToken ct) =>
        store.UpdateAsync(f => f with { Entries = f.Entries.Where(x => x.Id != entry.Id).ToList() }, ct);

    /// <summary>启动时调用。返回恢复了多少条未完成的交换。</summary>
    public async Task<int> RecoverAsync(CancellationToken ct)
    {
        var file = await store.ReadAsync(ct).ConfigureAwait(false);
        int recovered = 0;
        foreach (var e in file.Entries)
        {
            try
            {
                if (!Directory.Exists(e.Destination) && Directory.Exists(e.Backup))
                {
                    // 崩溃发生在 "dst→backup" 与 "staging→dst" 之间：live 目录消失，移回备份
                    Directory.Move(e.Backup, e.Destination);
                    logger.LogWarning("已从 {Backup} 恢复未完成交换的目录 {Dest}", e.Backup, e.Destination);
                    recovered++;
                }
                else if (Directory.Exists(e.Destination) && Directory.Exists(e.Backup))
                {
                    // 交换已完成，只是没来得及删除备份
                    Directory.Delete(e.Backup, recursive: true);
                }
                if (Directory.Exists(e.Staging)) Directory.Delete(e.Staging, recursive: true);
                await CompleteAsync(e, ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                logger.LogError(ex, "恢复目录交换 {Dest} 失败，保留日志以便下次重试", e.Destination);
            }
            catch (UnauthorizedAccessException ex)
            {
                logger.LogError(ex, "恢复目录交换 {Dest} 失败（权限），保留日志以便下次重试", e.Destination);
            }
        }
        return recovered;
    }
}
