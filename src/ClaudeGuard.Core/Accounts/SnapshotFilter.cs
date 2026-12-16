// src/ClaudeGuard.Core/Accounts/SnapshotFilter.cs
using System.Collections.Immutable;

namespace ClaudeGuard.Core.Accounts;

/// <summary>快照复制规则（修复 BUG-05：不再复制 / 覆盖 / 删除 Desktop 内置的 claude-code）。</summary>
public sealed class SnapshotFilter
{
    public ImmutableHashSet<string> ExcludedDirectories { get; init; } = ImmutableHashSet<string>.Empty;
    public ImmutableHashSet<string> ExcludedFileNames { get; init; } = ImmutableHashSet<string>.Empty;
    public ImmutableArray<string> ExcludedExtensions { get; init; } = [];
    /// <summary>替换 / 清空目标目录时保留目标中这些顶层项（文件或目录）。</summary>
    public ImmutableHashSet<string> PreserveInDestination { get; init; } = ImmutableHashSet<string>.Empty;

    public static readonly SnapshotFilter ClaudeDesktop = new()
    {
        ExcludedDirectories = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
            "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "ShaderCache",
            "Crashpad", "logs", "claude-code", "Service Worker", "blob_storage", "VideoDecodeStats"),
        ExcludedFileNames = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
            "LOCK", "lockfile", "SingletonLock", "SingletonCookie", "SingletonSocket"),
        ExcludedExtensions = [".log", ".lock", ".tmp"],
        PreserveInDestination = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase,
            "claude-code", "config.json", "claude_desktop_config.json")
    };

    public bool IncludeDirectory(string name) => !ExcludedDirectories.Contains(name);

    public bool IncludeFile(string name) =>
        !ExcludedFileNames.Contains(name) && !ExcludedExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
}
