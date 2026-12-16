// src/ClaudeGuard.Core/Accounts/ClaudeWebPlatform.cs
using System.Management;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

/// <summary>网页隔离环境：每个槽位是一个独立的 Chrome user-data-dir；切换 = 选择激活槽位（目录本身就是快照）。</summary>
public sealed class ClaudeWebPlatform(
    AccountStateStore state,
    ISnapshotStore snapshots,
    ProcessInspector inspector,
    IAppPaths paths,
    ILogger<ClaudeWebPlatform> logger) : AccountPlatformBase(state, snapshots)
{
    public override AccountPlatformKind Kind => AccountPlatformKind.Web;
    public override string DisplayName => "网页隔离环境";

    /// <summary>所有槽位统一为 Slot-X（修复 L253 槽位 A 布局不一致导致的运行检测失效）。</summary>
    public string ProfileDirectory(string slot) => Path.Combine(paths.BrowserProfilesDir, $"Slot-{slot}");
    protected override string SlotDirectory(string slot) => ProfileDirectory(slot);

    /// <summary>
    /// Chrome 运行时在 user-data-dir 下持有 "lockfile"（独占打开）。用 FileShare.ReadWrite 尝试只读打开：
    /// Chrome 持锁时同样失败，但本探测不会反过来让 Chrome 启动失败（原 L156 用 FileShare.None 有竞态）。
    /// </summary>
    public IReadOnlyList<string> RunningSlots() =>
        Brand.Slots.Where(s =>
        {
            var lockPath = Path.Combine(ProfileDirectory(s), "lockfile");
            if (!File.Exists(lockPath)) return false;
            try
            {
                using var _ = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return false;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }).ToList();

    public override bool IsRunning() => RunningSlots().Count > 0;

    public override async Task<int> StopProcessesAsync(CancellationToken ct = default)
    {
        var targets = await Task.Run(FindOurChromeProcesses, ct).ConfigureAwait(false);
        return targets.Count == 0 ? 0 : await inspector.TerminateAsync(targets, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
    }

    /// <summary>进程内 WMI 读取命令行，按 --user-data-dir 精确匹配本程序的 Profile 根目录（替代 L64 的 PowerShell 子串匹配）。</summary>
    private IReadOnlyList<ProcessInspector.ProcessRef> FindOurChromeProcesses()
    {
        var root = Path.GetFullPath(paths.BrowserProfilesDir).TrimEnd('\\') + "\\";
        var result = new List<ProcessInspector.ProcessRef>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name = 'chrome.exe'");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    var cmd = mo["CommandLine"] as string;
                    if (cmd is null) continue;
                    var dir = ExtractUserDataDir(cmd);
                    if (dir is null) continue;
                    var full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new ProcessInspector.ProcessRef(Convert.ToInt32(mo["ProcessId"]), "chrome", mo["ExecutablePath"] as string));
                }
            }
        }
        catch (ManagementException ex)
        {
            logger.LogWarning(ex, "查询 Chrome 进程失败");
        }
        return result;
    }

    private static string? ExtractUserDataDir(string commandLine)
    {
        const string flag = "--user-data-dir=";
        int i = commandLine.IndexOf(flag, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var rest = commandLine[(i + flag.Length)..];
        if (rest.StartsWith('"'))
        {
            int end = rest.IndexOf('"', 1);
            return end > 1 ? rest[1..end] : null;
        }
        int space = rest.IndexOf(' ');
        return space < 0 ? rest : rest[..space];
    }

    public override async Task<OperationResult> ArchiveActiveAsync(CancellationToken ct = default)
    {
        var slot = await ActiveSlotAsync(ct).ConfigureAwait(false);
        await ChromeProfileSeeder.SeedAsync(ProfileDirectory(slot), slot, ct).ConfigureAwait(false);
        return OperationResult.Success($"网页环境 {slot} 的数据始终保存在独立目录中，无需归档");
    }

    public override async Task<OperationResult> SwitchAsync(string targetSlot, CancellationToken ct = default)
    {
        if (!SlotNames.IsValid(targetSlot)) return OperationResult.Fail("无效槽位");
        await ChromeProfileSeeder.SeedAsync(ProfileDirectory(targetSlot), targetSlot, ct).ConfigureAwait(false);
        var set = await State.SetActiveAsync(Kind, targetSlot, ct).ConfigureAwait(false);
        return set.Ok ? OperationResult.Success($"已切换到网页环境 {targetSlot}") : set;
    }
}
