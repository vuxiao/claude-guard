// src/ClaudeGuard.Core/Accounts/ISnapshotStore.cs
namespace ClaudeGuard.Core.Accounts;

public interface ISnapshotStore
{
    /// <summary>用 source 的内容原子替换 destination（暂存 → 日志 → 交换 → 清理）。destination 中 PreserveInDestination 的项保留。</summary>
    Task ReplaceDirectoryAsync(string source, string destination, SnapshotFilter filter, CancellationToken ct);
    /// <summary>清空目录，保留 PreserveInDestination 的项（替代 ClearLiveExceptConfig）。</summary>
    Task ClearDirectoryAsync(string directory, SnapshotFilter filter, CancellationToken ct);
    Task<SnapshotStats> MeasureAsync(string directory, CancellationToken ct);
    Task<bool> HasContentAsync(string directory, CancellationToken ct);
}
