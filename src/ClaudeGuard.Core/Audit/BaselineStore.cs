// src/ClaudeGuard.Core/Audit/BaselineStore.cs
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Audit;

public interface IBaselineStore
{
    Task<AccountBaseline?> GetAsync(BaselineKey key, CancellationToken ct = default);
    Task SaveAsync(BaselineKey key, AccountBaseline baseline, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, AccountBaseline>> GetAllAsync(CancellationToken ct = default);
    Task<int> ImportLegacyAsync(string legacyJson, CancellationToken ct = default);
}

public sealed class BaselineStore : IBaselineStore
{
    private readonly JsonFileStore<Dictionary<string, AccountBaseline>> store;

    public BaselineStore(IAppPaths paths, ILogger<BaselineStore> logger)
    {
        store = new JsonFileStore<Dictionary<string, AccountBaseline>>(
            paths.BaselinesFile,
            () => new Dictionary<string, AccountBaseline>(StringComparer.OrdinalIgnoreCase),
            logger);
    }

    public async Task<AccountBaseline?> GetAsync(BaselineKey key, CancellationToken ct = default)
    {
        var all = await store.ReadAsync(ct).ConfigureAwait(false);
        return all.TryGetValue(key.ToString(), out var b) ? b : null;
    }

    public Task SaveAsync(BaselineKey key, AccountBaseline baseline, CancellationToken ct = default) =>
        store.UpdateAsync(all =>
        {
            var next = new Dictionary<string, AccountBaseline>(all, StringComparer.OrdinalIgnoreCase)
            {
                [key.ToString()] = baseline
            };
            return next;
        }, ct);

    public async Task<IReadOnlyDictionary<string, AccountBaseline>> GetAllAsync(CancellationToken ct = default)
    {
        var all = await store.ReadAsync(ct).ConfigureAwait(false);
        return new Dictionary<string, AccountBaseline>(all, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<int> ImportLegacyAsync(string legacyJson, CancellationToken ct = default)
    {
        var root = JsonNode.Parse(legacyJson) as JsonObject;
        if (root is null) return 0;

        int count = 0;
        await store.UpdateAsync(existing =>
        {
            var next = new Dictionary<string, AccountBaseline>(existing, StringComparer.OrdinalIgnoreCase);
            foreach (var (rawKey, node) in root)
            {
                if (node is not JsonObject obj) continue;
                var mapped = MapLegacyKey(rawKey);
                if (mapped is null || next.ContainsKey(mapped.ToString())) continue;

                string S(string k) => obj[k]?.GetValue<string>() ?? "";
                var exitIp = S("ExitIp");
                if (string.IsNullOrWhiteSpace(exitIp)) continue;

                next[mapped.ToString()] = new AccountBaseline(
                    SavedAt: DateTimeOffset.Now,
                    Country: S("Country"),
                    TimeZoneId: S("TimeZone"),
                    Locale: S("Culture"),
                    DnsCountry: S("DnsCountry"),
                    ExitIp: exitIp,
                    City: S("City"),
                    Asn: S("Asn"),
                    Colo: S("CfColo"),
                    MachineHash: S("MachineHash"),
                    ClientVersion: S("ClientVersion"));
                count++;
            }
            return next;
        }, ct).ConfigureAwait(false);

        return count;
    }

    private static BaselineKey? MapLegacyKey(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey)) return null;
        if (rawKey.Length == 1) return new BaselineKey(AccountPlatformKind.ClaudeDesktop, rawKey.ToUpperInvariant());
        var idx = rawKey.IndexOf(':');
        if (idx <= 0 || idx + 1 >= rawKey.Length) return null;
        var plat = rawKey[..idx].ToLowerInvariant();
        var slot = rawKey[(idx + 1)..].ToUpperInvariant();
        return plat switch
        {
            "claude" or "claudedesktop" => new BaselineKey(AccountPlatformKind.ClaudeDesktop, slot),
            "web" or "weballai" => new BaselineKey(AccountPlatformKind.Web, slot),
            "claudecode" => new BaselineKey(AccountPlatformKind.ClaudeCode, slot),
            _ => null
        };
    }
}

public static class BaselineComparer
{
    public static DriftReport Compare(AccountBaseline prev, AccountBaseline cur)
    {
        var hard = new List<string>();
        var soft = new List<string>();

        if (!string.Equals(prev.Country, cur.Country, StringComparison.OrdinalIgnoreCase))
            hard.Add($"出口国家变更：{prev.Country} → {cur.Country}");
        if (!string.Equals(prev.TimeZoneId, cur.TimeZoneId, StringComparison.OrdinalIgnoreCase))
            hard.Add($"系统时区变更：{prev.TimeZoneId} → {cur.TimeZoneId}");
        if (!string.Equals(prev.Locale, cur.Locale, StringComparison.OrdinalIgnoreCase))
            hard.Add($"系统区域变更：{prev.Locale} → {cur.Locale}");
        if (!string.IsNullOrEmpty(prev.DnsCountry) && !string.IsNullOrEmpty(cur.DnsCountry) &&
            !string.Equals(prev.DnsCountry, cur.DnsCountry, StringComparison.OrdinalIgnoreCase))
            hard.Add($"DNS 国家变更：{prev.DnsCountry} → {cur.DnsCountry}");

        if (!string.Equals(prev.ExitIp, cur.ExitIp, StringComparison.OrdinalIgnoreCase))
            soft.Add($"出口 IP 漂移：{prev.ExitIp} → {cur.ExitIp}");
        if (!string.IsNullOrEmpty(prev.City) && !string.IsNullOrEmpty(cur.City) &&
            !string.Equals(prev.City, cur.City, StringComparison.OrdinalIgnoreCase))
            soft.Add($"出口城市变化：{prev.City} → {cur.City}");
        if (!string.IsNullOrEmpty(prev.Asn) && !string.IsNullOrEmpty(cur.Asn) &&
            !string.Equals(prev.Asn, cur.Asn, StringComparison.OrdinalIgnoreCase))
            soft.Add($"ASN 运营商变化：{prev.Asn} → {cur.Asn}");
        if (!string.IsNullOrEmpty(prev.ClientVersion) && !string.IsNullOrEmpty(cur.ClientVersion) &&
            !string.Equals(prev.ClientVersion, cur.ClientVersion, StringComparison.OrdinalIgnoreCase))
            soft.Add($"客户端版本变化：{prev.ClientVersion} → {cur.ClientVersion}");

        return new DriftReport(hard, soft);
    }

    public static AccountBaseline CaptureFromSnapshot(ProbeSnapshot snap)
    {
        var primary = snap.Exits.FirstOrDefault();
        return new AccountBaseline(
            SavedAt: snap.At,
            Country: primary?.Country ?? snap.Trace?.Loc ?? "",
            TimeZoneId: snap.TimeZoneId,
            Locale: snap.UserLocale,
            DnsCountry: snap.Dns?.Country ?? "",
            ExitIp: primary?.Ip.ToString() ?? snap.Trace?.Ip ?? "",
            City: primary?.City,
            Asn: primary?.Asn,
            Colo: snap.Trace?.Colo,
            MachineHash: Environment.MachineName,
            ClientVersion: snap.DesktopVersion);
    }
}
