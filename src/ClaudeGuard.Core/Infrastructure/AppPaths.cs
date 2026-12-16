// src/ClaudeGuard.Core/Infrastructure/AppPaths.cs
using System.Security.AccessControl;
using System.Security.Principal;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Infrastructure;

public sealed class AppPaths : IAppPaths
{
    public AppPaths(string? dataRootOverride = null)
    {
        DataRoot = dataRootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Brand.InternalName);

        // 支持任意自定义安装目录：若当前程序目录存在提权助手（或处于已安装的自定义目录），直接使用它；否则回退到 Program Files
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var defaultInstall = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Brand.InternalName);
        InstallDir = File.Exists(Path.Combine(baseDir, "ClaudeGuard.Elevator.exe"))
            ? baseDir
            : defaultInstall;

        RuntimeDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Brand.InternalName, "runtime");
    }

    public string DataRoot { get; }
    public string LogsDir => Path.Combine(DataRoot, "logs");
    public string SubscriptionsDir => Path.Combine(DataRoot, "subscriptions");
    public string AccountsDir => Path.Combine(DataRoot, "accounts");
    public string BrowserProfilesDir => Path.Combine(DataRoot, "browser-profiles");
    public string StateDir => Path.Combine(DataRoot, "state");
    public string SettingsFile => Path.Combine(StateDir, "settings.json");
    public string SubscriptionIndexFile => Path.Combine(StateDir, "subscriptions.json");
    public string BaselinesFile => Path.Combine(StateDir, "baselines.json");
    public string AccountStateFile => Path.Combine(StateDir, "accounts.json");
    public string CustomRulesFile => Path.Combine(StateDir, "custom-rules.txt");
    public string EnvironmentSnapshotFile => Path.Combine(StateDir, "env-snapshot.json");
    public string SwitchJournalFile => Path.Combine(StateDir, "switch-journal.json");
    public string ControllerSecretFile => Path.Combine(StateDir, "controller.secret");
    public string SnapshotKeyFile => Path.Combine(StateDir, "snapshot.key");
    public string DownloadsDir => Path.Combine(DataRoot, "downloads");
    public string CrashLogFile => Path.Combine(LogsDir, "crash.log");

    public string RuntimeDir { get; }
    public string RulesetDir => Path.Combine(RuntimeDir, "ruleset");
    public string InstallDir { get; }
    public string ElevatorExe => Path.Combine(InstallDir, "ClaudeGuard.Elevator.exe");
    public string CoreDir => Path.Combine(InstallDir, "core");
    public string CoreExe => Path.Combine(CoreDir, "mihomo.exe");

    public void EnsureUserDirectories()
    {
        foreach (var dir in new[] { DataRoot, LogsDir, SubscriptionsDir, AccountsDir, BrowserProfilesDir, StateDir, DownloadsDir })
            Directory.CreateDirectory(dir);
        RestrictToCurrentUser(AccountsDir);
        RestrictToCurrentUser(BrowserProfilesDir);
        RestrictToCurrentUser(StateDir);
    }

    /// <summary>
    /// %LOCALAPPDATA% 本身已只对当前用户开放；这里对含凭据的目录再显式断开继承，
    /// 防止用户把数据根改到其它盘符后继承到宽松 ACL（SEC-13）。
    /// </summary>
    private static void RestrictToCurrentUser(string dir)
    {
        var info = new DirectoryInfo(dir);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var user = WindowsIdentity.GetCurrent().User!;
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }
}
