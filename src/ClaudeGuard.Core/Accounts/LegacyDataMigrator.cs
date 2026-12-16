// src/ClaudeGuard.Core/Accounts/LegacyDataMigrator.cs
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Subscriptions;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

/// <summary>
/// 旧版 AppRoot\data 的一次性迁移。
/// - 自动：仅当新版 exe 旁边存在 data 目录（便携版覆盖升级）时执行；
/// - 手动：界面"导入旧版数据"选择旧目录后调用 MigrateFromAsync。
/// 迁移成功后把旧目录改名为 data.migrated-yyyyMMdd 并提示用户删除（其中有明文登录数据，SEC-13）；不自动删除。
/// pre-takeover-state.json 不迁移为可信快照（SEC-03：来源不可信），只把其中的值展示给用户人工核对。
/// </summary>
public sealed class LegacyDataMigrator(
    IAppPaths paths,
    ISecretStore secrets,
    AccountStateStore accountState,
    ISnapshotStore snapshots,
    ISubscriptionRepository subscriptions,
    SubscriptionParser parser,
    ICustomRuleStore customRules,
    IBaselineStore baselines,
    ISettingsStore settings,
    UsNodeMatcher usMatcher,
    ILogger<LegacyDataMigrator> logger)
{
    private static readonly byte[] LegacyEntropy = Encoding.UTF8.GetBytes("ClaudeGuardStudio.MihomoSecret.v1");
    private string MarkerFile => Path.Combine(paths.StateDir, "legacy-migration.json");

    public sealed record MigrationReport(bool Migrated, IReadOnlyList<string> Lines, string? LegacyTakeoverNotice)
    {
        public string Message => string.Join(Environment.NewLine, Lines);
    }

    public async Task<MigrationReport> MigrateIfNeededAsync(CancellationToken ct)
    {
        if (File.Exists(MarkerFile)) return new MigrationReport(false, [], null);
        var candidate = Path.Combine(AppContext.BaseDirectory, "data");
        return Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "native-state.json"))
            ? await MigrateFromAsync(candidate, ct).ConfigureAwait(false)
            : new MigrationReport(false, [], null);
    }

    public async Task<MigrationReport> MigrateFromAsync(string legacyDataDir, CancellationToken ct)
    {
        var lines = new List<string>();
        string? takeoverNotice = null;
        bool ok = true;

        async Task Step(string name, Func<Task<string>> action)
        {
            try { lines.Add($"✓ {name}：{await action().ConfigureAwait(false)}"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException or FormatException)
            {
                ok = false;
                lines.Add($"✕ {name}：{ex.Message}");
                logger.LogError(ex, "迁移 {Step} 失败", name);
            }
        }

        await Step("账号状态与标签", () => MigrateAccountStateAsync(legacyDataDir, ct));
        await Step("Claude 桌面版槽位", () => MigrateDesktopSlotsAsync(legacyDataDir, ct));
        await Step("Claude Code 槽位", () => MigrateClaudeCodeSlotsAsync(legacyDataDir, ct));
        await Step("网页隔离环境", () => MigrateBrowserProfilesAsync(legacyDataDir, ct));
        await Step("订阅", () => MigrateSubscriptionsAsync(legacyDataDir, ct));
        await Step("自定义规则", () => MigrateCustomRulesAsync(legacyDataDir, ct));
        await Step("账号出口基线", () => MigrateBaselinesAsync(legacyDataDir, ct));
        takeoverNotice = DescribeLegacyTakeover(legacyDataDir);

        if (ok)
        {
            await AtomicFile.WriteAllTextAsync(MarkerFile,
                JsonSerializer.Serialize(new { from = legacyDataDir, at = DateTimeOffset.Now }), ct).ConfigureAwait(false);
            try
            {
                var renamed = $"{legacyDataDir.TrimEnd('\\')}.migrated-{DateTime.Now:yyyyMMdd}";
                Directory.Move(legacyDataDir, renamed);
                lines.Add($"旧数据目录已改名为 {renamed}。其中含明文登录数据，确认新版工作正常后请手动删除。");
            }
            catch (IOException ex)
            {
                lines.Add($"旧数据目录未能改名（{ex.Message}）。其中含明文登录数据，确认新版工作正常后请手动删除。");
            }
        }
        else
        {
            lines.Add("部分项目迁移失败，旧目录保持不变，可修复后重新导入。");
        }
        return new MigrationReport(ok, lines, takeoverNotice);
    }

    // ───────── 各项迁移 ─────────

    private async Task<string> MigrateAccountStateAsync(string legacy, CancellationToken ct)
    {
        var file = Path.Combine(legacy, "native-state.json");
        if (!File.Exists(file)) return "无";
        var root = JsonNode.Parse(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false)) as JsonObject
                   ?? throw new JsonException("native-state.json 根不是对象");
        string? S(string key) => root[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : root[key]?.ToString();

        var map = new (AccountPlatformKind Kind, string ActiveKey, string LabelPrefix)[]
        {
            (AccountPlatformKind.ClaudeDesktop, "active", "label_"),
            (AccountPlatformKind.Web, "active_web", "label_web_"),
            (AccountPlatformKind.ClaudeCode, "active_claudecode", "label_claudecode_")
        };
        foreach (var (kind, activeKey, prefix) in map)
        {
            var active = S(activeKey);
            var labels = Brand.Slots
                .Select(slot => (slot, label: SlotNames.NormalizeLabel(S(prefix + slot))))
                .Where(x => x.label is not null)
                .ToDictionary(x => x.slot, x => x.label!);
            var r = await accountState.UpdateAsync(kind, _ => new PlatformState(SlotNames.IsValid(active) ? active : null, labels), ct).ConfigureAwait(false);
            if (!r.Ok) throw new IOException(r.Message);
        }
        if (bool.TryParse(S("autoConnectVpn"), out var auto))
            await settings.UpdateAsync(s => s with { AutoConnectOnStartup = auto }, ct).ConfigureAwait(false);
        return "已导入";
    }

    private async Task<string> MigrateDesktopSlotsAsync(string legacy, CancellationToken ct)
    {
        int n = 0;
        foreach (var slot in Brand.Slots)
        {
            var src = Path.Combine(legacy, "accounts", slot);
            if (!await snapshots.HasContentAsync(src, ct).ConfigureAwait(false)) continue;
            await snapshots.ReplaceDirectoryAsync(src, Path.Combine(paths.AccountsDir, "desktop", slot), SnapshotFilter.ClaudeDesktop, ct).ConfigureAwait(false);
            n++;
        }
        return $"{n} 个槽位";
    }

    private async Task<string> MigrateClaudeCodeSlotsAsync(string legacy, CancellationToken ct)
    {
        int n = 0;
        foreach (var slot in Brand.Slots)
        {
            var src = Path.Combine(legacy, "accounts", "claudecode", slot);
            if (!Directory.Exists(src)) continue;
            var dst = Path.Combine(paths.AccountsDir, "claude-code", slot);
            Directory.CreateDirectory(dst);

            byte[]? cred = await ReadLegacySecretAsync(Path.Combine(src, "credentials.dpapi"), ct).ConfigureAwait(false)
                           ?? await ReadPlainAsync(Path.Combine(src, "credentials.json"), ct).ConfigureAwait(false);
            if (cred is not null) await AtomicFile.WriteAllBytesAsync(Path.Combine(dst, "credentials.dpapi"), secrets.Protect(cred), ct).ConfigureAwait(false);

            var oauth = await ReadLegacySecretAsync(Path.Combine(src, "oauthAccount.dpapi"), ct).ConfigureAwait(false);
            if (oauth is not null) await AtomicFile.WriteAllBytesAsync(Path.Combine(dst, "oauthAccount.dpapi"), secrets.Protect(oauth), ct).ConfigureAwait(false);
            n++;
        }
        return $"{n} 个槽位";
    }

    private Task<string> MigrateBrowserProfilesAsync(string legacy, CancellationToken ct)
    {
        // 旧布局：data\browser-profiles\Profile（A）与 Profiles\Slot-X；或盘符根 US-Browser（同布局）
        var roots = new[] { Path.Combine(legacy, "browser-profiles"), Path.Combine(Path.GetPathRoot(legacy) ?? "", "US-Browser") }
            .Where(Directory.Exists).ToList();
        int n = 0;
        foreach (var root in roots)
        {
            foreach (var slot in Brand.Slots)
            {
                ct.ThrowIfCancellationRequested();
                var src = slot == "A" ? Path.Combine(root, "Profile") : Path.Combine(root, "Profiles", $"Slot-{slot}");
                var dst = Path.Combine(paths.BrowserProfilesDir, $"Slot-{slot}");
                if (!Directory.Exists(src) || Directory.Exists(dst)) continue;
                // 同一卷直接移动（Profile 可达数 GB）；跨卷时 Directory.Move 抛 IOException，由 Step 报告，用户可手动复制
                Directory.Move(src, dst);
                n++;
            }
        }
        return Task.FromResult(n == 0 ? "无" : $"{n} 个环境（已移动，未保留副本）");
    }

    private async Task<string> MigrateSubscriptionsAsync(string legacy, CancellationToken ct)
    {
        var index = Path.Combine(legacy, "subscriptions.json");
        if (!File.Exists(index)) return "无";
        var json = LegacyUnprotect(await File.ReadAllTextAsync(index, ct).ConfigureAwait(false))
                   ?? throw new CryptographicException("旧订阅列表无法解密（可能来自其他 Windows 账户）");
        var items = JsonNode.Parse(json) as JsonArray ?? throw new JsonException("旧订阅列表格式无效");

        int migrated = 0, skipped = 0;
        foreach (var item in items.OfType<JsonObject>())
        {
            string? Get(string k) => item[k]?.GetValue<string>();
            var id = Get("Id");
            if (string.IsNullOrEmpty(id)) { skipped++; continue; }
            var file = Path.Combine(legacy, "subs", Path.GetFileName(id) + ".yaml");   // 不信任旧索引中的 FilePath（可能指向任意位置）
            if (!File.Exists(file)) { skipped++; continue; }
            var content = LegacyUnprotect(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
            if (content is null) { skipped++; continue; }

            var report = parser.Parse(content, isLocalFile: false);
            if (report.Nodes.Count == 0) { skipped++; continue; }
            var newId = Guid.NewGuid().ToString("N");
            await subscriptions.SaveNodesAsync(newId, report.Nodes, ct).ConfigureAwait(false);
            bool isActive = item["IsActive"]?.GetValue<bool>() == true;
            var url = Get("Url");
            var saved = await subscriptions.UpdateAsync(list => [.. list.Select(s => isActive ? s with { IsActive = false } : s),
                new SubscriptionItem(newId, Get("Name") ?? "旧版订阅", string.IsNullOrWhiteSpace(url) ? null : url,
                    report.Format, DownloadRoute.Direct, report.Nodes.Count, report.Nodes.Count(n => usMatcher.IsUs(n.Name)),
                    null, null, null, DateTimeOffset.Now, isActive, ValidatedByCore: false)], ct).ConfigureAwait(false);
            if (!saved.Ok) throw new IOException(saved.Message);
            migrated++;
        }
        return skipped == 0 ? $"{migrated} 个" : $"{migrated} 个，跳过 {skipped} 个（文件缺失 / 无法解密 / 无可用节点）";
    }

    private async Task<string> MigrateCustomRulesAsync(string legacy, CancellationToken ct)
    {
        var file = Path.Combine(legacy, "custom-rules.txt");
        if (!File.Exists(file)) return "无";
        var raw = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
        var result = await customRules.SaveAsync(raw, ct).ConfigureAwait(false);
        if (result.IsValid) return $"{result.Rules.Count} 条";
        // 新校验器拒绝的规则（例如触及 Claude 域名的 DIRECT）不导入；原文另存供用户查看
        await AtomicFile.WriteAllTextAsync(Path.Combine(paths.StateDir, "custom-rules.legacy.txt"), raw, ct).ConfigureAwait(false);
        return $"有 {result.Issues.Count(i => i.IsError)} 条规则不符合新的安全校验，未导入；原文已保存为 state\\custom-rules.legacy.txt";
    }

    private async Task<string> MigrateBaselinesAsync(string legacy, CancellationToken ct)
    {
        var file = Path.Combine(legacy, "baselines.json");
        if (!File.Exists(file)) return "无";
        var count = await baselines.ImportLegacyAsync(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        return $"{count} 条";
    }

    private static string? DescribeLegacyTakeover(string legacy)
    {
        var file = Path.Combine(legacy, "pre-takeover-state.json");
        if (!File.Exists(file)) return null;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
            string V(string k) => root?[k]?.ToString() is { Length: > 0 and < 100 } s ? s : "（空）";
            return $"旧版在接管前记录的系统设置：时区 {V("timeZone")}，区域 {V("culture")}。" +
                   "新版不会自动套用这些值（旧文件没有完整性保护）。如需恢复，请在 Windows 设置 → 时间和语言 中手动核对。";
        }
        catch (JsonException)
        {
            return "旧版接管快照已损坏，请在 Windows 设置中手动核对时区与区域。";
        }
    }

    // ───────── 旧格式解密 ─────────

    /// <summary>旧 SecurityHelpers.ProtectString 格式："dpapi:" + Base64；无前缀视为明文。解密失败返回 null（不像旧代码返回空串）。</summary>
    private static string? LegacyUnprotect(string stored)
    {
        stored = stored.Trim();
        if (!stored.StartsWith("dpapi:", StringComparison.Ordinal)) return stored;
        try
        {
            var plain = ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), LegacyEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadLegacySecretAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        var text = LegacyUnprotect(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
        return text is null ? throw new CryptographicException($"{Path.GetFileName(path)} 无法解密") : Encoding.UTF8.GetBytes(text);
    }

    private static async Task<byte[]?> ReadPlainAsync(string path, CancellationToken ct) =>
        File.Exists(path) ? await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false) : null;
}
