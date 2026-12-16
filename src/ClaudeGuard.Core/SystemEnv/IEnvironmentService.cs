// src/ClaudeGuard.Core/SystemEnv/IEnvironmentService.cs
namespace ClaudeGuard.Core.SystemEnv;

public interface IEnvironmentService
{
    /// <summary>存在未还原的接管快照（含上次崩溃遗留）。</summary>
    bool HasPendingRestore { get; }
    /// <summary>接管 / 还原过程中为 true，供界面禁用按钮。</summary>
    bool IsBusy { get; }
    event EventHandler? StateChanged;

    Task<EnvironmentStatus> InspectAsync(CancellationToken ct = default);
    Task<StepReport> TakeOverAsync(TakeoverOptions options, IProgress<StepResult>? progress = null, CancellationToken ct = default);
    /// <summary>根据当前出口 IP 解析出的地区画像，一键智能对齐时区、区域、DNS、IPv6、系统代理与断网锁。</summary>
    Task<StepReport> RepairEnvironmentAsync(RegionProfile profile, bool enableKillSwitch = true, bool includeClaudeCode = false, IProgress<StepResult>? progress = null, CancellationToken ct = default);
    Task<StepReport> RestoreAsync(IProgress<StepResult>? progress = null, CancellationToken ct = default);
}
