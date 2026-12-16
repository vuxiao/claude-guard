// src/ClaudeGuard.Core/Privileged/PrivilegedProtocol.cs
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeGuard.Core.Privileged;

public enum CoreState { Stopped, Starting, Running, Stopping, Exited }

/// <param name="Generation">每次 StartCore 递增；UI 用它判断一次退出属于哪一次启动。</param>
/// <param name="LastExitUnexpected">进程在 Running 状态下退出且不是 StopCore 引起的。</param>
public sealed record CoreStatus(
    CoreState State,
    long Generation,
    int? ProcessId,
    DateTimeOffset? StartedAt,
    int? LastExitCode,
    bool LastExitUnexpected,
    string? LastError,
    IReadOnlyList<string> RecentOutput)
{
    public bool Running => State == CoreState.Running;
    public static CoreStatus Unknown(string? error) =>
        new(CoreState.Stopped, 0, null, null, null, false, error, []);
}

/// <summary>网卡按 InterfaceGuid 定位（旧版按显示名，网卡改名后无法还原）。</summary>
public sealed record AdapterBinding(Guid InterfaceGuid, string DisplayName, bool Ipv6Enabled);

public enum KillSwitchState
{
    Disabled,
    Armed,
    /// <summary>规则已写入，但部分目标程序未找到或部分规则写入失败。</summary>
    Degraded,
    /// <summary>规则存在，但 Windows Defender 防火墙在当前配置文件下处于关闭状态：规则不生效。</summary>
    FirewallDisabled
}

public sealed record KillSwitchStatus(
    KillSwitchState State,
    int RuleCount,
    IReadOnlyList<string> ProtectedPrograms,
    IReadOnlyList<string> Problems);

public enum PrivilegedOp
{
    ValidateConfig, StartCore, StopCore, GetCoreStatus,
    SetSmartNameResolution, GetIpv6Bindings, SetIpv6Bindings,
    FlushDns, StopService, StartService,
    InstallCoreBinary, InstallDataAsset,
    EnableKillSwitch, DisableKillSwitch, GetKillSwitchStatus, ReconcileKillSwitch
}

public sealed record PrivilegedRequest(Guid Id, PrivilegedOp Op, JsonElement? Args);

public sealed record PrivilegedResponse(Guid Id, bool Ok, string Message, JsonElement? Payload);

// 各命令参数（强类型，服务端逐一校验）
public sealed record ConfigArgs(string Yaml);
public sealed record SmhnrArgs(int? Value);                    // null = 删除该注册表值（恢复"未配置"）
public sealed record Ipv6BindingsArgs(IReadOnlyList<AdapterBinding> Bindings);
public sealed record ServiceArgs(string ServiceName);
/// <summary>UI 下载到用户目录的内核压缩包；Elevator 先复制到受保护目录再计算哈希（避免校验后被替换的 TOCTOU）。</summary>
public sealed record InstallCoreArgs(string StagedZipPath);
public sealed record InstallDataAssetArgs(string AssetName, string StagedPath);
/// <param name="ProgramPaths">需要锁定的程序完整路径；Elevator 会校验存在性并自行补充 Claude Desktop 的当前版本路径。</param>
public sealed record KillSwitchArgs(IReadOnlyList<string> ProgramPaths, bool IncludeClaudeCode);

public static class PrivilegedJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        MaxDepth = 16
    };

    /// <summary>服务端允许操作的服务白名单（防止被当作"任意停服务"接口）。</summary>
    public static readonly IReadOnlySet<string> AllowedServices =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "clash_verge_service" };

    public const int MaxMessageBytes = 4 * 1024 * 1024;   // 配置最大 4MB
    public const int MaxKillSwitchPrograms = 16;
}
