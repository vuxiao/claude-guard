// src/ClaudeGuard.Core/Accounts/ChromeProfileSeeder.cs
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.SystemEnv;

namespace ClaudeGuard.Core.Accounts;

/// <summary>
/// 网页隔离环境的 Chrome 首选项动态同步器：
/// 采用 JsonNode 局部合并写入，按当前出口 IP 的 RegionProfile 实时同步国家 ID、语言头、拼写字典、WebRTC 防泄露与 Variations 国家，
/// 同时完整保留用户的 Cookie、书签、登录态与扩展设置。
/// </summary>
public static class ChromeProfileSeeder
{
    public static Task SeedAsync(string profileDir, string slot, CancellationToken ct) =>
        SyncAsync(profileDir, slot, RegionProfileResolver.Resolve(null, null), ct);

    public static async Task SyncAsync(string profileDir, string slot, RegionProfile profile, CancellationToken ct)
    {
        var defaultDir = Path.Combine(profileDir, "Default");
        Directory.CreateDirectory(defaultDir);

        var prefsPath = Path.Combine(defaultDir, "Preferences");
        var prefs = await ReadOrCreateAsync(prefsPath, ct).ConfigureAwait(false);
        if (prefs is not null)
        {
            prefs["countryid_at_install"] = profile.ChromeCountryId;
            var intl = prefs["intl"] as JsonObject ?? new JsonObject();
            intl["accept_languages"] = profile.AcceptLanguages;
            intl["selected_languages"] = profile.AcceptLanguages;
            prefs["intl"] = intl;

            var spell = prefs["spellcheck"] as JsonObject ?? new JsonObject();
            spell["dictionaries"] = new JsonArray(profile.Culture);
            prefs["spellcheck"] = spell;

            var translate = prefs["translate"] as JsonObject ?? new JsonObject();
            translate["enabled"] = false;
            prefs["translate"] = translate;

            var webrtc = prefs["webrtc"] as JsonObject ?? new JsonObject();
            webrtc["ip_handling_policy"] = "disable_non_proxied_udp";
            webrtc["multiple_routes_enabled"] = false;
            webrtc["nonproxied_udp_enabled"] = false;
            prefs["webrtc"] = webrtc;

            var prof = prefs["profile"] as JsonObject ?? new JsonObject();
            if (prof["name"] is null) prof["name"] = $"ClaudeGuard-{slot}";
            var content = prof["default_content_setting_values"] as JsonObject ?? new JsonObject();
            content["geolocation"] = 2;
            prof["default_content_setting_values"] = content;
            prefs["profile"] = prof;

            var browser = prefs["browser"] as JsonObject ?? new JsonObject();
            browser["check_default_browser"] = false;
            prefs["browser"] = browser;

            await AtomicFile.WriteAllTextAsync(prefsPath, prefs.ToJsonString(), ct).ConfigureAwait(false);
        }

        var localStatePath = Path.Combine(profileDir, "Local State");
        var localState = await ReadOrCreateAsync(localStatePath, ct).ConfigureAwait(false);
        if (localState is not null)
        {
            var doh = localState["dns_over_https"] as JsonObject ?? new JsonObject();
            doh["mode"] = "off"; // DNS 全部经 SOCKS5 远端解析，防止浏览器走本地 DoH 泄露
            localState["dns_over_https"] = doh;

            var intl = localState["intl"] as JsonObject ?? new JsonObject();
            intl["app_locale"] = profile.Culture;
            localState["intl"] = intl;

            localState["variations_country"] = profile.VariationsCountry;
            localState["variations_permanent_overridden_country"] = profile.VariationsCountry;

            await AtomicFile.WriteAllTextAsync(localStatePath, localState.ToJsonString(), ct).ConfigureAwait(false);
        }
    }

    private static async Task<JsonObject?> ReadOrCreateAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return new JsonObject();
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return await JsonNode.ParseAsync(fs, cancellationToken: ct).ConfigureAwait(false) as JsonObject;
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }
}
