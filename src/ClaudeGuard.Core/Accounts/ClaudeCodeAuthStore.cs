// src/ClaudeGuard.Core/Accounts/ClaudeCodeAuthStore.cs
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.Accounts;

/// <summary>
/// Claude Code 凭据快照（替代 L529-606）：
/// - .credentials.json 整体 DPAPI 加密保存；
/// - ~/.claude.json 只读取 / 替换 oauthAccount 一个键（JsonNode，无 10MB 限制，保留其余内容与格式之外的一切）；
/// - 写入前比对文件状态，CLI 并发写入时重试（乐观并发）；
/// - 任何解密失败都中止，不静默"成功"。
/// </summary>
public sealed class ClaudeCodeAuthStore(ClaudeInstallLocator locator, ISecretStore secrets)
{
    private const string CredFile = "credentials.dpapi";
    private const string OauthFile = "oauthAccount.dpapi";
    private const string NoOauthMarker = "oauthAccount.none";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public async Task<OperationResult> SaveAsync(string slotDir, CancellationToken ct)
    {
        Directory.CreateDirectory(slotDir);
        var credPath = locator.CliCredentialsFile;
        if (File.Exists(credPath))
        {
            var raw = await File.ReadAllBytesAsync(credPath, ct).ConfigureAwait(false);
            await AtomicFile.WriteAllBytesAsync(Path.Combine(slotDir, CredFile), secrets.Protect(raw), ct).ConfigureAwait(false);
        }
        else
        {
            DeleteIfExists(Path.Combine(slotDir, CredFile));
        }

        var state = await ReadGlobalStateAsync(ct).ConfigureAwait(false);
        if (state.Error is not null) return OperationResult.Fail(state.Error);
        if (state.Root?["oauthAccount"] is JsonNode oauth)
        {
            var bytes = Encoding.UTF8.GetBytes(oauth.ToJsonString());
            await AtomicFile.WriteAllBytesAsync(Path.Combine(slotDir, OauthFile), secrets.Protect(bytes), ct).ConfigureAwait(false);
            DeleteIfExists(Path.Combine(slotDir, NoOauthMarker));
        }
        else
        {
            DeleteIfExists(Path.Combine(slotDir, OauthFile));
            await File.WriteAllTextAsync(Path.Combine(slotDir, NoOauthMarker), "", ct).ConfigureAwait(false);
        }
        return OperationResult.Success();
    }

    public async Task<OperationResult> RestoreAsync(string slotDir, CancellationToken ct)
    {
        // 1. 先全部解密到内存：任何一项失败都不改动现有文件（修复 L568 静默失败导致的串号）
        byte[]? cred = null;
        var credSnap = Path.Combine(slotDir, CredFile);
        if (File.Exists(credSnap))
        {
            try { cred = secrets.Unprotect(await File.ReadAllBytesAsync(credSnap, ct).ConfigureAwait(false)); }
            catch (System.Security.Cryptography.CryptographicException ex)
            {
                return OperationResult.Fail("目标槽位的 Claude Code 凭据无法解密（可能来自其他电脑或 Windows 账户），已取消切换", ex);
            }
        }
        JsonNode? oauth = null;
        bool hasOauthInfo = File.Exists(Path.Combine(slotDir, OauthFile)) || File.Exists(Path.Combine(slotDir, NoOauthMarker));
        if (File.Exists(Path.Combine(slotDir, OauthFile)))
        {
            try
            {
                var plain = secrets.Unprotect(await File.ReadAllBytesAsync(Path.Combine(slotDir, OauthFile), ct).ConfigureAwait(false));
                oauth = JsonNode.Parse(plain);
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException)
            {
                return OperationResult.Fail("目标槽位的账号信息无法读取，已取消切换", ex);
            }
        }

        // 2. 凭据文件
        var credPath = locator.CliCredentialsFile;
        if (cred is not null)
        {
            await AtomicFile.WriteAllBytesAsync(credPath, cred, ct).ConfigureAwait(false);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(cred);
        }
        else
        {
            DeleteIfExists(credPath);   // 目标槽位从未登录：切换后应处于未登录状态（当前凭据已在 SaveAsync 中归档）
        }

        // 3. ~/.claude.json 只替换 oauthAccount（乐观并发，最多 3 次）
        if (!hasOauthInfo) return OperationResult.Success();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var state = await ReadGlobalStateAsync(ct).ConfigureAwait(false);
            if (state.Error is not null) return OperationResult.Fail(state.Error);
            if (state.Root is null) return OperationResult.Success();   // 文件不存在：CLI 首次运行时会自行创建
            if (oauth is null) state.Root.Remove("oauthAccount");
            else state.Root["oauthAccount"] = oauth.DeepClone();

            var info = new FileInfo(locator.CliGlobalStateFile);
            if (info.LastWriteTimeUtc != state.LastWrite || info.Length != state.Length) continue;   // 期间被 CLI 改写：重读
            await AtomicFile.WriteAllTextAsync(locator.CliGlobalStateFile, state.Root.ToJsonString(Indented), ct).ConfigureAwait(false);
            return OperationResult.Success();
        }
        return OperationResult.Fail("~/.claude.json 正在被频繁写入（Claude Code 可能仍在运行），未能更新账号信息");
    }

    private async Task<(JsonObject? Root, DateTime LastWrite, long Length, string? Error)> ReadGlobalStateAsync(CancellationToken ct)
    {
        var path = locator.CliGlobalStateFile;
        if (!File.Exists(path)) return (null, default, 0, null);
        var info = new FileInfo(path);
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var node = await JsonNode.ParseAsync(fs, cancellationToken: ct).ConfigureAwait(false);
            return node is JsonObject obj
                ? (obj, info.LastWriteTimeUtc, info.Length, null)
                : (null, default, 0, "~/.claude.json 根节点不是对象，为避免损坏未作修改");
        }
        catch (JsonException ex)
        {
            return (null, default, 0, "~/.claude.json 无法解析，为避免损坏未作修改：" + ex.Message);
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
