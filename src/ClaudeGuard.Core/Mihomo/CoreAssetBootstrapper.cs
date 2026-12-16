// src/ClaudeGuard.Core/Mihomo/CoreAssetBootstrapper.cs
using System.Buffers;
using System.Security.Cryptography;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Privileged;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Mihomo;

public sealed class CoreAssetBootstrapper(
    IAppPaths paths,
    IHttpClientFactory httpFactory,
    IPrivilegedOperations privileged,
    ILogger<CoreAssetBootstrapper> logger) : ICoreAssetBootstrapper
{
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);     // 连续 30 秒无数据视为停滞
    private static readonly TimeSpan OverallTimeout = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim gate = new(1, 1);
    private CoreAssetManifest Manifest => CoreAssetManifest.Current;

    public CoreAssetStatus GetStatus()
    {
        bool core = File.Exists(paths.CoreExe) && new FileInfo(paths.CoreExe).Length > 1024 * 1024;
        var missingRequired = new List<string>();
        var missingOptional = new List<string>();
        var installed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in Manifest.DataAssets)
        {
            var dir = a.Kind == DataAssetKind.Mmdb ? paths.RuntimeDir : paths.RulesetDir;
            var f = new FileInfo(Path.Combine(dir, a.Name));   // runtime 与 runtime\ruleset 对普通用户只读可见
            if (f.Exists && f.Length >= a.MinBytes) { installed.Add(a.Name); continue; }
            (a.Required ? missingRequired : missingOptional).Add(a.Name);
        }
        return new CoreAssetStatus(core, missingRequired, missingOptional, installed);
    }

    public async Task<OperationResult<BootstrapReport>> EnsureAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var status = GetStatus();
            var installed = new List<string>();
            var failures = new List<AssetFailure>();
            Directory.CreateDirectory(paths.DownloadsDir);

            // 1. 内核：官方 GitHub 优先；直连失败时自动回退镜像，但每一路都强制校验内置 64 位 SHA-256（防篡改零妥协）
            if (!status.CoreInstalled)
            {
                var staged = Path.Combine(paths.DownloadsDir, $"mihomo-{Manifest.CoreVersion}.zip");
                var coreUrls = new[] { Manifest.CoreZipUrl }
                    .Concat(Manifest.DataMirrorPrefixes.Select(p => p + Manifest.CoreZipUrl))
                    .ToList();
                bool coreOk = false;
                var coreErrors = new List<string>();

                foreach (var url in coreUrls)
                {
                    var host = new Uri(url).Host;
                    progress?.Report(new($"正在下载 Mihomo 内核 {Manifest.CoreVersion}（{host}）…", 5));
                    var dl = await DownloadAsync(url, staged, Manifest.CoreZipMaxBytes, computeSha256: true,
                        p => progress?.Report(new($"正在下载 Mihomo 内核（{host}）… {p}%", 5 + p * 45 / 100)), ct).ConfigureAwait(false);
                    if (!dl.Ok)
                    {
                        coreErrors.Add($"{host}：{dl.Message}");
                        continue;
                    }
                    if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(dl.Value!), Convert.FromHexString(Manifest.CoreZipSha256)))
                    {
                        TryDelete(staged);
                        coreErrors.Add($"{host}：SHA-256 校验不符（已拒绝并删除）");
                        continue;
                    }

                    progress?.Report(new("正在校验并安装内核（需要管理员授权）…", 52));
                    var install = await privileged.InstallCoreBinaryAsync(staged, ct).ConfigureAwait(false);
                    TryDelete(staged);
                    if (install.Ok)
                    {
                        installed.Add("mihomo " + Manifest.CoreVersion);
                        coreOk = true;
                        break;
                    }
                    coreErrors.Add(install.Message);
                    break;
                }

                if (!coreOk)
                    failures.Add(new AssetFailure("mihomo", true, string.Join("；", coreErrors)));
            }

            // 2. 数据文件：官方地址优先，镜像兜底；只装缺失项
            var missing = Manifest.DataAssets
                .Where(a => status.MissingRequired.Contains(a.Name) || status.MissingOptional.Contains(a.Name))
                .ToList();
            for (int i = 0; i < missing.Count; i++)
            {
                var asset = missing[i];
                int pct = 55 + i * 43 / Math.Max(1, missing.Count);
                progress?.Report(new($"正在下载规则与地理库：{asset.Name}（{i + 1}/{missing.Count}）", pct));
                var result = await DownloadDataAssetAsync(asset, ct).ConfigureAwait(false);
                if (result.Ok) installed.Add(asset.Name);
                else failures.Add(new AssetFailure(asset.Name, asset.Required, result.Message));
            }

            var finalStatus = GetStatus();
            var report = new BootstrapReport(finalStatus.CoreInstalled, installed, failures);
            progress?.Report(new(report.AllRequiredReady ? "内核与规则库已就绪" : "部分资源未就绪，详见失败列表", 100));
            foreach (var f in failures)
                logger.LogWarning("资源 {Name}（{Required}）安装失败：{Reason}", f.Name, f.Required ? "必需" : "可选", f.Reason);

            return report.AllRequiredReady
                ? OperationResult<BootstrapReport>.Success(report, failures.Count == 0 ? "全部资源已就绪" : $"必需资源已就绪，{failures.Count} 个可选资源失败")
                : new OperationResult<BootstrapReport>(false,
                    "必需资源未就绪：" + string.Join("；", failures.Where(f => f.Required).Select(f => $"{f.Name}：{f.Reason}")), report);
        }
        finally { gate.Release(); }
    }

    public async Task<OperationResult<BootstrapReport>> UpdateDataAssetsAsync(IProgress<BootstrapProgress>? progress, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var installed = new List<string>();
            var failures = new List<AssetFailure>();
            Directory.CreateDirectory(paths.DownloadsDir);

            var all = Manifest.DataAssets;
            for (int i = 0; i < all.Count; i++)
            {
                var asset = all[i];
                int pct = (i + 1) * 100 / Math.Max(1, all.Count);
                progress?.Report(new($"正在更新规则与地理库：{asset.Name}（{i + 1}/{all.Count}）", pct));
                var res = await DownloadDataAssetAsync(asset, ct).ConfigureAwait(false);
                if (res.Ok) installed.Add(asset.Name);
                else failures.Add(new AssetFailure(asset.Name, asset.Required, res.Message));
            }

            var finalStatus = GetStatus();
            var report = new BootstrapReport(finalStatus.CoreInstalled, installed, failures);
            return failures.Count == 0
                ? OperationResult<BootstrapReport>.Success(report, $"已更新全部 {installed.Count} 个规则集与地理库")
                : new OperationResult<BootstrapReport>(installed.Count > 0,
                    $"已更新 {installed.Count} 个，{failures.Count} 个失败：" + string.Join("；", failures.Take(3).Select(f => f.Name)), report);
        }
        finally { gate.Release(); }
    }

    private async Task<OperationResult> DownloadDataAssetAsync(DataAsset asset, CancellationToken ct)
    {
        var staged = Path.Combine(paths.DownloadsDir, asset.Name + ".download");
        var errors = new List<string>();
        foreach (var url in new[] { asset.Url }.Concat(Manifest.DataMirrorPrefixes.Select(p => p + asset.Url)))
        {
            var dl = await DownloadAsync(url, staged, asset.MaxBytes, computeSha256: false, null, ct).ConfigureAwait(false);
            if (!dl.Ok) { errors.Add($"{new Uri(url).Host}：{dl.Message}"); continue; }

            var format = CheckFormat(staged, asset);
            if (!format.Ok) { TryDelete(staged); errors.Add($"{new Uri(url).Host}：{format.Message}"); continue; }

            var install = await privileged.InstallDataAssetAsync(asset.Name, staged, ct).ConfigureAwait(false);
            TryDelete(staged);
            return install.Ok ? OperationResult.Success() : OperationResult.Fail("安装失败：" + install.Message);
        }
        return OperationResult.Fail(string.Join("；", errors));
    }

    /// <summary>流式下载：总超时 + 停滞检测 + Content-Length 校验 + 大小上限；可选同时计算 SHA-256。</summary>
    private async Task<OperationResult<string>> DownloadAsync(string url, string destination, long maxBytes,
        bool computeSha256, Action<int>? onPercent, CancellationToken ct)
    {
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(OverallTimeout);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
        var tmp = destination + ".part";
        try
        {
            var client = httpFactory.CreateClient(await PickClientAsync(overall.Token).ConfigureAwait(false));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            stall.CancelAfter(StallTimeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return OperationResult<string>.Fail($"HTTP {(int)response.StatusCode}");

            long? expected = response.Content.Headers.ContentLength;
            if (expected > maxBytes) return OperationResult<string>.Fail($"文件过大（{expected} 字节）");

            using var hash = computeSha256 ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            await using (var src = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    long total = 0;
                    int lastPct = -1;
                    while (true)
                    {
                        stall.CancelAfter(StallTimeout);                       // 每收到一块数据就重置停滞计时
                        int n = await src.ReadAsync(buffer.AsMemory(0, 81920), stall.Token).ConfigureAwait(false);
                        if (n == 0) break;
                        total += n;
                        if (total > maxBytes) return OperationResult<string>.Fail("文件超过大小上限");
                        hash?.AppendData(buffer, 0, n);
                        await dst.WriteAsync(buffer.AsMemory(0, n), overall.Token).ConfigureAwait(false);
                        if (onPercent is not null && expected > 0)
                        {
                            int pct = (int)(total * 100 / expected.Value);
                            if (pct != lastPct) { lastPct = pct; onPercent(pct); }
                        }
                    }
                    if (expected.HasValue && total != expected.Value)
                        return OperationResult<string>.Fail($"下载不完整（{total}/{expected} 字节）");
                    await dst.FlushAsync(overall.Token).ConfigureAwait(false);
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }

            File.Move(tmp, destination, overwrite: true);
            return OperationResult<string>.Success(hash is null ? "" : Convert.ToHexString(hash.GetHashAndReset()));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return OperationResult<string>.Fail(overall.IsCancellationRequested ? "下载总时长超过 5 分钟" : "下载停滞超过 30 秒");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return OperationResult<string>.Fail(ex.Message, ex);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    /// <summary>格式标记校验：防止镜像返回 HTML 错误页 / 截断文件被当作规则库安装。</summary>
    private static OperationResult CheckFormat(string file, DataAsset asset)
    {
        var info = new FileInfo(file);
        if (info.Length < asset.MinBytes) return OperationResult.Fail($"文件过小（{info.Length} 字节）");
        if (info.Length > asset.MaxBytes) return OperationResult.Fail("文件过大");

        using var fs = File.OpenRead(file);
        switch (asset.Kind)
        {
            case DataAssetKind.Mrs:
            {
                // mihomo 的 .mrs 以 "MRS" 魔数开头（需实测：以 mihomo 源码 rules/provider/mrs_*.go 为准）
                Span<byte> head = stackalloc byte[3];
                fs.ReadExactly(head);
                return head.SequenceEqual("MRS"u8) ? OperationResult.Success() : OperationResult.Fail("不是有效的 MRS 规则集");
            }
            case DataAssetKind.Mmdb:
            {
                // MaxMind DB 的元数据段以固定标记开始，位于文件末尾 128KB 内
                long tailLen = Math.Min(info.Length, 128 * 1024);
                fs.Seek(-tailLen, SeekOrigin.End);
                var tail = new byte[tailLen];
                fs.ReadExactly(tail);
                return tail.AsSpan().LastIndexOf(MmdbMarker) >= 0 ? OperationResult.Success() : OperationResult.Fail("不是有效的 MMDB 数据库");
            }
            default:
                return OperationResult.Fail("未知资源类型");
        }
    }

    private static ReadOnlySpan<byte> MmdbMarker =>
        [0xAB, 0xCD, 0xEF, (byte)'M', (byte)'a', (byte)'x', (byte)'M', (byte)'i', (byte)'n', (byte)'d', (byte)'.', (byte)'c', (byte)'o', (byte)'m'];

    /// <summary>首次安装时本机通常还没有代理：外部 Clash 在运行就借用它，否则遵循系统代理设置。</summary>
    private static async Task<string> PickClientAsync(CancellationToken ct) =>
        await NetUtil.IsPortOpenAsync(Brand.LoopbackHost, Brand.MixedPort, TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false)
            ? HttpClientNames.ViaProxy
            : await NetUtil.IsPortOpenAsync(Brand.LoopbackHost, Brand.ExternalMixedPort, TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false)
                ? HttpClientNames.ViaExternalProxy
                : HttpClientNames.SystemDefault;

    private void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException ex) { logger.LogDebug(ex, "清理临时文件失败：{Path}", path); }
        catch (UnauthorizedAccessException ex) { logger.LogDebug(ex, "清理临时文件失败：{Path}", path); }
    }
}
