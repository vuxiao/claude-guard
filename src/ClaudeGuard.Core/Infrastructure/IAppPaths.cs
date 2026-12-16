// src/ClaudeGuard.Core/Infrastructure/IAppPaths.cs
namespace ClaudeGuard.Core.Infrastructure;

public interface IAppPaths
{
    string DataRoot { get; }
    string LogsDir { get; }
    string SubscriptionsDir { get; }
    string AccountsDir { get; }
    string BrowserProfilesDir { get; }
    string StateDir { get; }
    string SettingsFile { get; }
    string SubscriptionIndexFile { get; }
    string BaselinesFile { get; }
    string AccountStateFile { get; }
    string CustomRulesFile { get; }
    string EnvironmentSnapshotFile { get; }
    string SwitchJournalFile { get; }
    string ControllerSecretFile { get; }
    string SnapshotKeyFile { get; }        // 快照 HMAC 密钥（DPAPI），见第 11 章 SnapshotIntegrity
    string DownloadsDir { get; }           // 内核 / 规则集下载暂存（用户目录，安装由 Elevator 完成）
    string CrashLogFile { get; }
    string RuntimeDir { get; }
    string RulesetDir { get; }
    string InstallDir { get; }
    string ElevatorExe { get; }
    string CoreDir { get; }
    string CoreExe { get; }
    void EnsureUserDirectories();
}
