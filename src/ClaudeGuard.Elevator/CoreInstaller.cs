// src/ClaudeGuard.Elevator/CoreInstaller.cs
using System.IO.Compression;
using System.Security.Cryptography;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;

namespace ClaudeGuard.Elevator;

/// <summary>权威内核与规则集安装器：复制到受保护目录防 TOCTOU，再校验内置清单 SHA-256 并原子替换。</summary>
internal sealed class CoreInstaller(IAppPaths paths)
{
    public OperationResult InstallCoreBinary(string stagedZipPath)
    {
        if (string.IsNullOrWhiteSpace(stagedZipPath) || !File.Exists(stagedZipPath))
            return OperationResult.Fail("找不到暂存的内核压缩包");

        var full = Path.GetFullPath(stagedZipPath);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            return OperationResult.Fail("拒绝符号链接/重解析点文件");

        var manifest = CoreAssetManifest.Current;
        var stagingDir = Path.Combine(paths.RuntimeDir, "staging");
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(paths.CoreDir);

        var localZip = Path.Combine(stagingDir, $"mihomo-{Guid.NewGuid():N}.zip");
        var tmpExe = paths.CoreExe + ".new";
        try
        {
            File.Copy(full, localZip, overwrite: true);
            var fi = new FileInfo(localZip);
            if (fi.Length <= 0 || fi.Length > manifest.CoreZipMaxBytes)
                return OperationResult.Fail("内核压缩包大小超出清单限制");

            string actualHash;
            using (var fs = File.OpenRead(localZip))
                actualHash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();

            if (!string.Equals(actualHash, manifest.CoreZipSha256, StringComparison.OrdinalIgnoreCase))
                return OperationResult.Fail($"内核 SHA-256 校验失败（期望 {manifest.CoreZipSha256[..12]}…，实际 {actualHash[..12]}…）");

            using (var zip = ZipFile.OpenRead(localZip))
            {
                var entry = zip.GetEntry(manifest.CoreExeEntryName)
                            ?? zip.Entries.FirstOrDefault(e => e.Name.Equals(manifest.CoreExeEntryName, StringComparison.OrdinalIgnoreCase));
                if (entry is null) return OperationResult.Fail($"压缩包内未找到清单指定条目：{manifest.CoreExeEntryName}");
                entry.ExtractToFile(tmpExe, overwrite: true);
            }

            if (File.Exists(paths.CoreExe))
                File.Replace(tmpExe, paths.CoreExe, null);
            else
                File.Move(tmpExe, paths.CoreExe);

            return OperationResult.Success($"内核 {manifest.CoreVersion} 已校验并安全安装");
        }
        catch (Exception ex) { return OperationResult.Fail("安装内核失败：" + ex.Message, ex); }
        finally
        {
            try { if (File.Exists(localZip)) File.Delete(localZip); } catch { }
            try { if (File.Exists(tmpExe)) File.Delete(tmpExe); } catch { }
        }
    }

    public OperationResult InstallDataAsset(string assetName, string stagedPath)
    {
        var manifest = CoreAssetManifest.Current;
        var asset = manifest.FindAsset(assetName);
        if (asset is null) return OperationResult.Fail($"非清单内数据资源：{assetName}");
        if (string.IsNullOrWhiteSpace(stagedPath) || !File.Exists(stagedPath))
            return OperationResult.Fail("暂存数据文件不存在");

        var full = Path.GetFullPath(stagedPath);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            return OperationResult.Fail("拒绝符号链接/重解析点文件");

        try
        {
            var destDir = asset.Kind == DataAssetKind.Mmdb ? paths.RuntimeDir : paths.RulesetDir;
            Directory.CreateDirectory(destDir);
            var dest = Path.Combine(destDir, asset.Name);
            var tmp = dest + ".new";

            File.Copy(full, tmp, overwrite: true);
            var len = new FileInfo(tmp).Length;
            if (len < asset.MinBytes || len > asset.MaxBytes)
            {
                File.Delete(tmp);
                return OperationResult.Fail($"数据文件 {asset.Name} 大小异常（{len} 字节）");
            }

            if (File.Exists(dest)) File.Replace(tmp, dest, null);
            else File.Move(tmp, dest);

            return OperationResult.Success($"资源 {asset.Name} 已安装");
        }
        catch (Exception ex) { return OperationResult.Fail($"安装资源 {assetName} 失败：{ex.Message}", ex); }
    }
}
