// src/ClaudeGuard.Core/SystemEnv/EnvironmentModels.cs
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;

namespace ClaudeGuard.Core.SystemEnv;

public sealed record EnvironmentStatus(
    string TimeZoneId,
    bool IsTargetTimeZone,
    string UserLocaleName,
    bool IsTargetLocale,
    int? SmartNameResolutionPolicy,           // null = 未配置；1 = 已禁用 SMHNR
    bool HasGlobalIpv6,
    bool WinInetProxyEnabled,
    VpnRuntimeMode VpnMode,
    KillSwitchStatus? KillSwitch,              // Elevator 未运行时为 null（不为查询弹 UAC）
    bool HasPendingRestore)
{
    public bool IsSmhnrDisabled => SmartNameResolutionPolicy == 1;
    public bool IsFullyTakenOver =>
        IsTargetTimeZone && IsTargetLocale && IsSmhnrDisabled && !HasGlobalIpv6
        && VpnMode != VpnRuntimeMode.Disconnected
        && KillSwitch?.State == KillSwitchState.Armed;
}

public sealed record TakeoverOptions(
    bool TakeOverExternalClash,
    bool EnableKillSwitch = true,
    bool IncludeClaudeCodeInKillSwitch = false,      // 与 AppSettings.KillSwitchIncludesClaudeCode 默认一致（SEC-21）
    bool SyncUserEnvProxy = false,                   // 与 AppSettings.SyncTerminalProxyEnv 默认一致（L3 TUN 透明接管无需写全局代理变量）
    bool AlignClaudeLocale = true,
    string? TargetTimeZoneId = null,
    string? TargetIanaTimeZone = null,
    string? TargetCulture = null);

public enum StepStatus { Ok, Skipped, Warning, Failed }

public sealed record StepResult(string Name, StepStatus Status, string Message)
{
    public string Icon => Status switch
    {
        StepStatus.Ok => "✓",
        StepStatus.Skipped => "·",
        StepStatus.Warning => "⚠",
        _ => "✕"
    };
    public override string ToString() => $"{Icon} {Name}：{Message}";
}

public sealed class StepReport
{
    private readonly List<StepResult> steps = [];
    public IReadOnlyList<StepResult> Steps => steps;
    public bool Aborted { get; private set; }
    public bool AllOk => !Aborted && steps.All(s => s.Status is StepStatus.Ok or StepStatus.Skipped);
    public bool AnyFailed => Aborted || steps.Any(s => s.Status == StepStatus.Failed);

    public StepResult Add(string name, StepStatus status, string message)
    {
        var r = new StepResult(name, status, message);
        steps.Add(r);
        return r;
    }

    public StepResult Add(string name, Common.OperationResult result, string okMessage, StepStatus failStatus = StepStatus.Failed) =>
        Add(name, result.Ok ? StepStatus.Ok : failStatus, result.Ok ? (result.Message.Length > 0 ? result.Message : okMessage) : result.Message);

    public void Abort(string name, string message)
    {
        Add(name, StepStatus.Failed, message);
        Aborted = true;
    }

    public override string ToString() => string.Join(Environment.NewLine, steps);
}

/// <summary>接管中被修改过的项目（每完成一步就持久化一次；还原只撤销这些）。</summary>
public enum TakeoverItem
{
    Core, KillSwitch, ExternalServices, Smhnr, Ipv6Bindings, TimeZone, Culture, WinInetProxy, UserEnvironment, ClaudeLocale
}

public sealed record ClaudeLocaleState(bool ConfigExisted, string? Locale, bool PreferencesExisted, string? AcceptLanguages, string? SelectedLanguages);

public sealed record EnvironmentSnapshot(
    int Version,
    DateTimeOffset SavedAt,
    string TimeZoneId,
    string UserLocaleName,
    int? SmartNameResolutionPolicy,
    IReadOnlyList<AdapterBinding> Ipv6Bindings,
    bool WinInetProxyEnabled,
    IReadOnlyDictionary<string, string?> UserEnvironment,
    ClaudeLocaleState? ClaudeLocale,
    IReadOnlyList<string> StoppedServices,
    HashSet<TakeoverItem> Applied)
{
    public const int CurrentVersion = 1;

    /// <summary>接管 / 还原会触碰的用户级环境变量（大小写两种写法都记录：curl、git、Python 读小写）。</summary>
    public static readonly string[] TrackedVariables =
        ["HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "no_proxy", "all_proxy", "TZ"];

    public EnvironmentSnapshot With(TakeoverItem item) => this with { Applied = new HashSet<TakeoverItem>(Applied) { item } };
    public EnvironmentSnapshot Without(TakeoverItem item)
    {
        var set = new HashSet<TakeoverItem>(Applied);
        set.Remove(item);
        return this with { Applied = set };
    }
}
