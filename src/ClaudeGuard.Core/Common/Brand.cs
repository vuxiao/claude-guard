// src/ClaudeGuard.Core/Common/Brand.cs
namespace ClaudeGuard.Core.Common;

/// <summary>全产品唯一的常量来源（替代旧代码中散落的 20+ 处端口、时区、名称字面量）。</summary>
public static class Brand
{
    public const string ProductName = "Claude Guard";
    public const string InternalName = "ClaudeGuard";
    public static readonly string Version =
        typeof(Brand).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static string UserAgent => $"{InternalName}/{Version}";

    public const string LoopbackHost = "127.0.0.1";
    // 内置内核使用专用端口，与 Clash Verge 默认的 7897 / 9097 互不冲突（HEAD ec77402 已采用 17897 / 19097）
    public const int MixedPort = 17897;
    public const int ControllerPort = 19097;
    public const int ExternalMixedPort = 7897;
    public const int ExternalControllerPort = 9097;
    public static string MixedProxyUri => $"http://{LoopbackHost}:{MixedPort}";
    public static string ExternalMixedProxyUri => $"http://{LoopbackHost}:{ExternalMixedPort}";
    public static string ControllerAddress => $"{LoopbackHost}:{ControllerPort}";

    public const string TunDeviceName = "ClaudeGuardTUN";
    public const string FakeIpPrefix = "198.18.";
    public const string FakeIpRange = "198.18.0.1/16";

    /// <summary>断网锁防火墙规则的分组名（INetFwRule.Grouping），按组枚举 / 删除，不依赖序号。</summary>
    public const string KillSwitchRuleGroup = "ClaudeGuard.KillSwitch";

    public const string TargetCountry = "US";
    public const string TargetTimeZoneId = "Pacific Standard Time";
    public const string TargetIanaTimeZone = "America/Los_Angeles";
    public const string TargetCulture = "en-US";

    public const string SingleInstanceMutex = @"Local\ClaudeGuard.SingleInstance.v3";
    public const string ActivationPipe = "ClaudeGuard.Activate.v3";
    public const string ElevatorPipe = "ClaudeGuard.Elevator.v1";

    public static readonly string[] Slots = ["A", "B", "C", "D"];
}
