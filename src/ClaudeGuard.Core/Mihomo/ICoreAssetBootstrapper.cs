// src/ClaudeGuard.Core/Mihomo/ICoreAssetBootstrapper.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Mihomo;

public sealed record BootstrapProgress(string Message, int Percent);

public sealed record AssetFailure(string Name, bool Required, string Reason);

public sealed record BootstrapReport(bool CoreReady, IReadOnlyList<string> Installed, IReadOnlyList<AssetFailure> Failures)
{
    public bool AllRequiredReady => CoreReady && Failures.All(f => !f.Required);
}

public sealed record CoreAssetStatus(
    bool CoreInstalled,
    IReadOnlyList<string> MissingRequired,
    IReadOnlyList<string> MissingOptional,
    IReadOnlySet<string> InstalledDataAssets)
{
    public bool Ready => CoreInstalled && MissingRequired.Count == 0;
}

public interface ICoreAssetBootstrapper
{
    CoreAssetStatus GetStatus();
    /// <summary>下载缺失项并交给 Elevator 校验安装。逐项报告失败原因（旧版静默忽略并报告 100%）。</summary>
    Task<OperationResult<BootstrapReport>> EnsureAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct);
    /// <summary>强制拉取最新版的全部 .mrs 规则集与 Country.mmdb 地理库并校验替换。</summary>
    Task<OperationResult<BootstrapReport>> UpdateDataAssetsAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct);
}
