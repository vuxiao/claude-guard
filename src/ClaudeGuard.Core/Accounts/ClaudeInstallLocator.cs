// src/ClaudeGuard.Core/Accounts/ClaudeInstallLocator.cs
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace ClaudeGuard.Core.Accounts;

public enum ProcessKind { ClaudeDesktop, ClaudeDesktopHelper, ClaudeCodeCli, Unknown, Other }

/// <summary>
/// Claude 相关路径发现的唯一实现（替代 AccountManager L206-251、KernelFirewallGuard L50-140）。
/// 全部方法在标准令牌下可用；结果缓存 30 秒（安装 / 更新后最迟 30 秒刷新）。
/// </summary>
public sealed class ClaudeInstallLocator(ISettingsStore settings, ProcessInspector inspector, TimeProvider clock, ILogger<ClaudeInstallLocator> logger)
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);
    private readonly object sync = new();
    private (DateTimeOffset At, string? Value)? desktopExeCache;

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // ───────── Claude Desktop ─────────

    public string? FindDesktopExecutable()
    {
        lock (sync)
        {
            if (desktopExeCache is { } c && clock.GetUtcNow() - c.At < CacheTtl) return c.Value;
            var value = FindMsixExecutable() ?? FirstExisting(
                Path.Combine(LocalAppData, @"AnthropicClaude\claude.exe"),
                Path.Combine(LocalAppData, @"Programs\Claude\Claude.exe"));
            desktopExeCache = (clock.GetUtcNow(), value);
            return value;
        }
    }

    /// <summary>MSIX：通过包管理 API 定位安装目录（标准用户无法枚举 WindowsApps）。包族名可在设置中修改（需实测）。</summary>
    private string? FindMsixExecutable()
    {
        var family = settings.Current.ClaudePackageFamilyName;
        if (string.IsNullOrWhiteSpace(family)) return null;
        try
        {
            var pkg = new PackageManager().FindPackagesForUser(string.Empty, family)
                .OrderByDescending(p => new Version(p.Id.Version.Major, p.Id.Version.Minor, p.Id.Version.Build, p.Id.Version.Revision))
                .FirstOrDefault();
            if (pkg is null) return null;
            var exe = Path.Combine(pkg.InstalledLocation.Path, "app", "claude.exe");
            return File.Exists(exe) ? exe : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            logger.LogDebug(ex, "查询 MSIX 包 {Family} 失败", family);
            return null;
        }
    }

    /// <summary>
    /// Claude Desktop 数据目录。不存在时返回 null（原实现返回一个不存在的默认路径，调用方随后凭空创建目录）。
    /// 多个 Claude-Data\claude_* 候选时取最近修改的一个并记录警告。
    /// </summary>
    public string? FindDesktopDataDir()
    {
        var modern = Path.Combine(LocalAppData, "Claude-Data");
        if (Directory.Exists(modern))
        {
            var candidates = SafeEnumerateDirectories(modern, "claude_*")
                .Select(d => new DirectoryInfo(d))
                .OrderByDescending(d => d.LastWriteTimeUtc)
                .ToList();
            if (candidates.Count > 1)
                logger.LogWarning("发现 {Count} 个 Claude 数据目录，使用最近修改的 {Dir}", candidates.Count, candidates[0].FullName);
            if (candidates.Count > 0) return candidates[0].FullName;
        }

        var packages = Path.Combine(LocalAppData, "Packages");
        if (Directory.Exists(packages))
        {
            foreach (var d in SafeEnumerateDirectories(packages, "Claude_*"))
            {
                var roaming = Path.Combine(d, @"LocalCache\Roaming\Claude");
                if (Directory.Exists(roaming)) return roaming;
            }
        }

        var classic = Path.Combine(RoamingAppData, "Claude");
        return Directory.Exists(classic) ? classic : null;
    }

    public IReadOnlyList<string> FindBuiltInClaudeCodeExecutables()
    {
        var data = FindDesktopDataDir();
        if (data is null) return [];
        var root = Path.Combine(data, "claude-code");
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateFiles(root, "claude.exe", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).ToList();
    }

    public string? FindDesktopResource(string fileName)
    {
        var exe = FindDesktopExecutable();
        if (exe is null) return null;
        var p = Path.Combine(Path.GetDirectoryName(exe)!, "resources", fileName);
        return File.Exists(p) ? p : null;
    }

    // ───────── Claude Code CLI ─────────

    /// <summary>原生安装器位置；npm 全局安装（%APPDATA%\npm\claude.cmd → node.exe）无法按程序路径做防火墙规则，只报告不纳入断网锁。</summary>
    public string? FindCliExecutable() => FirstExisting(Path.Combine(UserProfile, @".local\bin\claude.exe"));

    public bool HasNpmCli() => File.Exists(Path.Combine(RoamingAppData, @"npm\claude.cmd"));

    /// <summary>Claude Code 配置目录：优先 CLAUDE_CONFIG_DIR（需实测 Windows 版本是否支持），否则 %USERPROFILE%\.claude。</summary>
    public string CliConfigDir =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } custom ? custom : Path.Combine(UserProfile, ".claude");

    public string CliCredentialsFile => Path.Combine(CliConfigDir, ".credentials.json");
    public string CliGlobalStateFile => Path.Combine(UserProfile, ".claude.json");

    // ───────── 断网锁目标 ─────────

    public IReadOnlyList<string> FindKillSwitchPrograms(bool includeClaudeCode)
    {
        var list = new List<string?>
        {
            FindDesktopExecutable(),
            FindDesktopResource("cowork-svc.exe"),
            FindDesktopResource("claude-ssh-proxy.exe")
        };
        if (includeClaudeCode)
        {
            list.Add(FindCliExecutable());
            list.AddRange(FindBuiltInClaudeCodeExecutables());
        }
        return list.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ───────── 进程归类（按映像路径，替代 L80-107 的按名称猜测） ─────────

    public ProcessKind Classify(ProcessInspector.ProcessRef p)
    {
        if (p.ImagePath is null)
            return p.Name.Equals("claude", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("claude-desktop", StringComparison.OrdinalIgnoreCase)
                ? ProcessKind.Unknown : ProcessKind.Other;

        var desktop = FindDesktopExecutable();
        if (desktop is not null)
        {
            if (p.ImagePath.Equals(desktop, StringComparison.OrdinalIgnoreCase)) return ProcessKind.ClaudeDesktop;
            var installDir = Path.GetDirectoryName(desktop)!;
            if (IsUnder(p.ImagePath, installDir)) return ProcessKind.ClaudeDesktopHelper;
        }
        if (p.ImagePath.EndsWith(@"\WindowsApps\claude-desktop.exe", StringComparison.OrdinalIgnoreCase)) return ProcessKind.ClaudeDesktop;
        if (FindCliExecutable() is { } cli && p.ImagePath.Equals(cli, StringComparison.OrdinalIgnoreCase)) return ProcessKind.ClaudeCodeCli;
        var data = FindDesktopDataDir();
        if (data is not null && IsUnder(p.ImagePath, Path.Combine(data, "claude-code"))) return ProcessKind.ClaudeCodeCli;
        return ProcessKind.Other;
    }

    public IReadOnlyList<ProcessInspector.ProcessRef> FindProcesses(params ProcessKind[] kinds) =>
        inspector.Find(p => kinds.Contains(Classify(p)), "claude", "claude-desktop", "cowork-svc", "claude-ssh-proxy");

    // ───────── Chrome ─────────

    public string? FindChrome()
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe");
            if (key?.GetValue(null) is string path && File.Exists(path)) return path;
        }
        return FirstExisting(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(LocalAppData, @"Google\Chrome\Application\chrome.exe"));
    }

    // ───────── 工具 ─────────

    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);

    private static bool IsUnder(string path, string dir) =>
        path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> SafeEnumerateDirectories(string root, string pattern) =>
        Directory.EnumerateDirectories(root, pattern, new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint });
}
