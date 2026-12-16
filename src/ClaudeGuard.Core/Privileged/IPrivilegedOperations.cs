// src/ClaudeGuard.Core/Privileged/IPrivilegedOperations.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Privileged;

public interface IPrivilegedOperations
{
    /// <summary>在 Elevator 中执行 ConfigSecurityPolicy + mihomo -t。</summary>
    Task<OperationResult> ValidateConfigAsync(string yaml, CancellationToken ct = default);
    /// <summary>校验 → 写入受保护的 runtime 目录 → 未运行则启动，已运行则热重载（失败回退重启）→ 等待就绪（控制器 + TUN）。</summary>
    Task<OperationResult<CoreStatus>> StartCoreAsync(string yaml, CancellationToken ct = default);
    Task<OperationResult> StopCoreAsync(CancellationToken ct = default);
    /// <summary>只在 Elevator 已运行时查询，不会为此弹出 UAC。</summary>
    Task<CoreStatus> GetCoreStatusAsync(CancellationToken ct = default);
    /// <returns>Value = 修改前的原值（null 表示原来不存在），供快照还原。</returns>
    Task<OperationResult<int?>> SetSmartNameResolutionAsync(int? value, CancellationToken ct = default);
    Task<OperationResult<IReadOnlyList<AdapterBinding>>> GetIpv6BindingsAsync(CancellationToken ct = default);
    Task<OperationResult> SetIpv6BindingsAsync(IReadOnlyList<AdapterBinding> bindings, CancellationToken ct = default);
    Task<OperationResult> FlushDnsAsync(CancellationToken ct = default);
    Task<OperationResult> StopServiceAsync(string serviceName, CancellationToken ct = default);
    Task<OperationResult> StartServiceAsync(string serviceName, CancellationToken ct = default);
    Task<OperationResult> InstallCoreBinaryAsync(string stagedZipPath, CancellationToken ct = default);
    Task<OperationResult> InstallDataAssetAsync(string assetName, string stagedPath, CancellationToken ct = default);
    Task<OperationResult<KillSwitchStatus>> EnableKillSwitchAsync(KillSwitchArgs args, CancellationToken ct = default);
    Task<OperationResult> DisableKillSwitchAsync(CancellationToken ct = default);
    /// <summary>Elevator 未运行时返回 null（调用方可退回只读的 FirewallRuleReader）。</summary>
    Task<KillSwitchStatus?> GetKillSwitchStatusAsync(CancellationToken ct = default);
    /// <summary>对账：删除孤儿规则、按当前 Claude 版本路径重建。只在 Elevator 已运行时执行，不弹 UAC。</summary>
    Task<OperationResult> ReconcileKillSwitchAsync(CancellationToken ct = default);
}
