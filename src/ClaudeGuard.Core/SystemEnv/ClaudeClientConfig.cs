// src/ClaudeGuard.Core/SystemEnv/ClaudeClientConfig.cs
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.SystemEnv;

/// <summary>
/// 局部修改 Claude Desktop 的 config.json（locale）与 Preferences（intl.*）。
/// 替代 AccountManager.EnsureClaudeEnUsLocale（L625-675）：JsonNode 局部修改，保留未知字段与数值精度；
/// 无法解析时绝不覆盖；可读取原值供还原（修复"接管改了 locale、还原不改回"的不对称）。
/// </summary>
public sealed class ClaudeClientConfig(ClaudeInstallLocator locator)
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public async Task<ClaudeLocaleState?> ReadAsync(CancellationToken ct)
    {
        var dir = locator.FindDesktopDataDir();
        if (dir is null) return null;
        var cfg = await TryReadAsync(Path.Combine(dir, "config.json"), ct).ConfigureAwait(false);
        var pref = await TryReadAsync(Path.Combine(dir, "Preferences"), ct).ConfigureAwait(false);
        return new ClaudeLocaleState(
            cfg.Exists, Str(cfg.Node?["locale"]),
            pref.Exists, Str(pref.Node?["intl"]?["accept_languages"]),
            Str(pref.Node?["intl"]?["selected_languages"]));
    }

    /// <summary>值不是字符串时返回 null，而不是像 GetValue&lt;string&gt; 那样抛 InvalidOperationException。</summary>
    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public Task<OperationResult> ApplyAsync(string locale, CancellationToken ct) =>
        WriteAsync(new ClaudeLocaleState(true, locale, true, $"{locale},en", $"{locale},en"), ct);

    public Task<OperationResult> ApplyAsync(RegionProfile profile, CancellationToken ct) =>
        WriteAsync(new ClaudeLocaleState(true, profile.Culture, true, profile.AcceptLanguages, profile.AcceptLanguages), ct);

    /// <summary>按快照还原；原来不存在的键会被删除，而不是写成默认值。</summary>
    public Task<OperationResult> RestoreAsync(ClaudeLocaleState previous, CancellationToken ct) => WriteAsync(previous, ct);

    private async Task<OperationResult> WriteAsync(ClaudeLocaleState state, CancellationToken ct)
    {
        var dir = locator.FindDesktopDataDir();
        if (dir is null) return OperationResult.Success("未安装 Claude 桌面版，跳过");

        var cfgPath = Path.Combine(dir, "config.json");
        var cfg = await TryReadAsync(cfgPath, ct).ConfigureAwait(false);
        if (cfg.Exists && cfg.Node is null) return OperationResult.Fail("config.json 无法解析，为避免损坏未作修改");
        if (cfg.Exists || state.Locale is not null)
        {
            var node = cfg.Node ?? new JsonObject();
            if (state.Locale is null) node.Remove("locale"); else node["locale"] = state.Locale;
            await AtomicFile.WriteAllTextAsync(cfgPath, node.ToJsonString(WriteOptions), ct).ConfigureAwait(false);
        }

        var prefPath = Path.Combine(dir, "Preferences");
        var pref = await TryReadAsync(prefPath, ct).ConfigureAwait(false);
        if (pref.Exists && pref.Node is null) return OperationResult.Fail("Preferences 无法解析，为避免损坏未作修改（config.json 已更新）");
        if (pref.Exists || state.AcceptLanguages is not null)
        {
            var node = pref.Node ?? new JsonObject();
            var intl = node["intl"] as JsonObject ?? new JsonObject();
            if (state.AcceptLanguages is null) intl.Remove("accept_languages"); else intl["accept_languages"] = state.AcceptLanguages;
            if (state.SelectedLanguages is null) intl.Remove("selected_languages"); else intl["selected_languages"] = state.SelectedLanguages;
            node["intl"] = intl;
            // Chromium 的 Preferences 是紧凑 JSON，保持紧凑格式
            await AtomicFile.WriteAllTextAsync(prefPath, node.ToJsonString(), ct).ConfigureAwait(false);
        }
        return OperationResult.Success($"Claude 客户端语言：{state.Locale ?? "（客户端默认）"}，下次启动 Claude 生效");
    }

    private static async Task<(bool Exists, JsonObject? Node)> TryReadAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return (false, null);
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return (true, await JsonNode.ParseAsync(fs, cancellationToken: ct).ConfigureAwait(false) as JsonObject);
        }
        catch (JsonException)
        {
            return (true, null);
        }
    }
}
