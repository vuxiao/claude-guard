// src/ClaudeGuard.Core/Audit/ProbeHub.cs
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.SystemEnv;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Audit;

public interface IProbeHub
{
    Task<ProbeSnapshot> CaptureAsync(ProbeScope scope, CancellationToken ct);
}

public sealed class ProbeHub(
    ICoreService core,
    IMihomoApi mihomo,
    IPrivilegedOperations privileged,
    IHttpClientFactory httpFactory,
    StunClient stun,
    ClaudeInstallLocator locator,
    TimeProvider clock,
    ILogger<ProbeHub> logger) : IProbeHub
{
    public async Task<ProbeSnapshot> CaptureAsync(ProbeScope scope, CancellationToken ct)
    {
        var errors = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var mode = await core.RefreshModeAsync(ct).ConfigureAwait(false);
        var endpoint = core.ActiveProxyEndpoint;
        var tun = NetUtil.FindTunInterface();

        TimeZoneInfo.ClearCachedData();
        CultureInfo.CurrentCulture.ClearCachedData();
        var tzId = TimeZoneInfo.Local.Id;
        var locale = CultureInfo.CurrentCulture.Name;
        var ipv6 = NetUtil.GetGlobalIpv6Addresses();
        var winInet = WinInetProxy.IsEnabled();

        // SEC-04: Read versions via PE FileVersionInfo ONLY — NEVER execute claude.exe!
        var (desktopVer, cliVer) = ReadClientVersions();

        KillSwitchStatus? ksStatus = null;
        try
        {
            ksStatus = await privileged.GetKillSwitchStatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) { errors["killswitch"] = ex.Message; }

        if (scope == ProbeScope.Local || mode == VpnRuntimeMode.Disconnected || endpoint is null)
        {
            return new ProbeSnapshot(
                clock.GetUtcNow(), mode, endpoint, tun,
                Array.Empty<ExitInfo>(), null, null, null, null, null, null,
                tzId, locale, ipv6, ksStatus, winInet, desktopVer, cliVer, errors);
        }

        // All external probes run via proxy client ONLY (SEC-14: never direct!)
        var http = httpFactory.CreateClient(endpoint.HttpClientName);

        var tIpInfo = ProbeIpInfoAsync(http, errors, ct);
        var tIpWho  = scope == ProbeScope.Full ? ProbeIpWhoAsync(http, errors, ct) : Task.FromResult<ExitInfo?>(null);
        var tTrace  = ProbeCloudflareTraceAsync(http, errors, ct);
        var tDns    = ProbeDnsEchoAsync(http, errors, ct);
        var tStun   = scope == ProbeScope.Full ? ProbeStunSafeAsync(errors, ct) : Task.FromResult<(IPEndPoint? Ep, long Ms)>((null, 0));
        var tWeb    = ProbeEdgeAsync(http, "https://claude.ai/login", "claude_web", errors, ct);
        var tApi    = ProbeEdgeAsync(http, "https://api.anthropic.com/v1/messages", "anthropic_api", errors, ct);
        var tRules  = scope == ProbeScope.Full ? ProbeRulesAsync(errors, ct) : Task.FromResult<IReadOnlyList<RuleEntry>?>(null);

        await Task.WhenAll(tIpInfo, tIpWho, tTrace, tDns, tStun, tWeb, tApi, tRules).ConfigureAwait(false);

        var exits = new List<ExitInfo>(2);
        if (tIpInfo.Result is not null) exits.Add(tIpInfo.Result);
        if (tIpWho.Result is not null) exits.Add(tIpWho.Result);

        return new ProbeSnapshot(
            clock.GetUtcNow(), mode, endpoint, tun,
            exits, tTrace.Result, tDns.Result, tStun.Result.Ep,
            tWeb.Result, tApi.Result, tRules.Result,
            tzId, locale, ipv6, ksStatus, winInet, desktopVer, cliVer, errors, tStun.Result.Ms);
    }

    private (string? Desktop, string? Cli) ReadClientVersions()
    {
        string? desktopVer = null;
        string? cliVer = null;
        try
        {
            var desktop = locator.FindDesktopExecutable();
            if (!string.IsNullOrEmpty(desktop) && File.Exists(desktop))
            {
                var fvi = FileVersionInfo.GetVersionInfo(desktop);
                desktopVer = !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion.Trim() : fvi.FileVersion?.Trim();
            }
        }
        catch (Exception ex) { logger.LogDebug(ex, "读取桌面端版本失败"); }

        try
        {
            var cli = locator.FindCliExecutable();
            if (!string.IsNullOrEmpty(cli) && File.Exists(cli))
            {
                var fvi = FileVersionInfo.GetVersionInfo(cli);
                cliVer = !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion.Trim() : fvi.FileVersion?.Trim();
            }
        }
        catch (Exception ex) { logger.LogDebug(ex, "读取 CLI 版本失败"); }

        return (desktopVer, cliVer);
    }

    private static async Task<string> GetSmallStringAsync(HttpClient http, string url, int timeoutSec, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int total = 0;
        const int maxBytes = 64 * 1024;
        int n;
        while ((n = await stream.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
        {
            total += n;
            if (total > maxBytes) break;
            ms.Write(buf, 0, n);
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task<ExitInfo?> ProbeIpInfoAsync(HttpClient http, ConcurrentDictionary<string, string> errors, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var json = await GetSmallStringAsync(http, "https://ipinfo.io/json", 5, ct).ConfigureAwait(false);
            sw.Stop();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var ipStr = root.TryGetProperty("ip", out var pIp) ? pIp.GetString() : null;
            if (!IPAddress.TryParse(ipStr, out var ip)) return null;
            var country = root.TryGetProperty("country", out var pC) ? pC.GetString() ?? "" : "";
            var city = root.TryGetProperty("city", out var pCity) ? pCity.GetString() : null;
            var org = root.TryGetProperty("org", out var pOrg) ? pOrg.GetString() : null;
            var tz = root.TryGetProperty("timezone", out var pTz) ? pTz.GetString() : null;
            string? asn = org is not null && org.StartsWith("AS", StringComparison.OrdinalIgnoreCase)
                ? org.Split(' ')[0] : null;
            return new ExitInfo(ip, country, city, asn, org, "ipinfo.io", TimeZone: tz, ElapsedMs: sw.ElapsedMilliseconds);
        }
        catch (Exception ex) { errors["ipinfo"] = ex.Message; return null; }
    }

    private static async Task<ExitInfo?> ProbeIpWhoAsync(HttpClient http, ConcurrentDictionary<string, string> errors, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var json = await GetSmallStringAsync(http, "https://ipwho.is/", 5, ct).ConfigureAwait(false);
            sw.Stop();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var pOk) && pOk.ValueKind == JsonValueKind.False) return null;
            var ipStr = root.TryGetProperty("ip", out var pIp) ? pIp.GetString() : null;
            if (!IPAddress.TryParse(ipStr, out var ip)) return null;
            var cc = root.TryGetProperty("country_code", out var pC) ? pC.GetString() ?? "" : "";
            var city = root.TryGetProperty("city", out var pCity) ? pCity.GetString() : null;
            string? asn = null;
            string? org = null;
            if (root.TryGetProperty("connection", out var conn) && conn.ValueKind == JsonValueKind.Object)
            {
                if (conn.TryGetProperty("asn", out var pAsn)) asn = "AS" + pAsn.ToString();
                if (conn.TryGetProperty("org", out var pOrg)) org = pOrg.GetString();
            }
            bool? hosting = null, proxy = null;
            if (root.TryGetProperty("security", out var sec) && sec.ValueKind == JsonValueKind.Object)
            {
                if (sec.TryGetProperty("hosting", out var pH) && pH.ValueKind is JsonValueKind.True or JsonValueKind.False) hosting = pH.GetBoolean();
                if (sec.TryGetProperty("proxy", out var pP) && pP.ValueKind is JsonValueKind.True or JsonValueKind.False) proxy = pP.GetBoolean();
            }
            string? tz = null;
            if (root.TryGetProperty("timezone", out var pTz) && pTz.ValueKind == JsonValueKind.Object && pTz.TryGetProperty("id", out var pTzId))
                tz = pTzId.GetString();
            return new ExitInfo(ip, cc, city, asn, org, "ipwho.is", hosting, proxy, tz, sw.ElapsedMilliseconds);
        }
        catch (Exception ex) { errors["ipwho"] = ex.Message; return null; }
    }

    private static async Task<CloudflareTrace> ProbeCloudflareTraceAsync(HttpClient http, ConcurrentDictionary<string, string> errors, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var text = await GetSmallStringAsync(http, "https://www.cloudflare.com/cdn-cgi/trace", 5, ct).ConfigureAwait(false);
            sw.Stop();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                var eq = line.IndexOf('=');
                if (eq > 0) map[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            return new CloudflareTrace(
                Ok: map.ContainsKey("ip"),
                Ip: map.GetValueOrDefault("ip"),
                Loc: map.GetValueOrDefault("loc"),
                Colo: map.GetValueOrDefault("colo"),
                Tls: map.GetValueOrDefault("tls"),
                Kex: map.GetValueOrDefault("kex"),
                Warp: map.GetValueOrDefault("warp"),
                ElapsedMs: sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            errors["cf_trace"] = ex.Message;
            return new CloudflareTrace(false, null, null, null, null, null, null, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    private static async Task<DnsEcho> ProbeDnsEchoAsync(HttpClient http, ConcurrentDictionary<string, string> errors, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            // SEC-15: Full 32-hex nonce (edns.ip-api.com returns 404 for shorter prefixes!) defeats DNS caching
            var nonce = Guid.NewGuid().ToString("N");
            var json = await GetSmallStringAsync(http, $"http://{nonce}.edns.ip-api.com/json", 5, ct).ConfigureAwait(false);
            sw.Stop();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("dns", out var dns) && dns.ValueKind == JsonValueKind.Object)
            {
                var geo = dns.TryGetProperty("geo", out var pG) ? pG.GetString() : null;
                var ip = dns.TryGetProperty("ip", out var pI) ? pI.GetString() : null;
                var country = geo is not null && geo.Contains(" - ") ? geo[..geo.IndexOf(" - ", StringComparison.Ordinal)].Trim() : geo;
                return new DnsEcho(!string.IsNullOrEmpty(geo), ip, geo, country, sw.ElapsedMilliseconds);
            }
            return new DnsEcho(false, null, null, null, sw.ElapsedMilliseconds, "响应缺少 dns 字段");
        }
        catch (Exception ex)
        {
            sw.Stop();
            errors["dns"] = ex.Message;
            return new DnsEcho(false, null, null, null, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    private async Task<(IPEndPoint? Ep, long Ms)> ProbeStunSafeAsync(ConcurrentDictionary<string, string> errors, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var ep = await stun.ProbeAsync(ct).ConfigureAwait(false);
            sw.Stop();
            return (ep, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            errors["stun"] = ex.Message;
            return (null, sw.ElapsedMilliseconds);
        }
    }

    private static async Task<EdgeProbe> ProbeEdgeAsync(HttpClient http, string url, string key, ConcurrentDictionary<string, string> errors, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            sw.Stop();

            var status = (int)resp.StatusCode;
            var cfRay = resp.Headers.TryGetValues("cf-ray", out var rays) ? rays.FirstOrDefault() : null;
            var cfMit = resp.Headers.TryGetValues("cf-mitigated", out var mits) ? mits.FirstOrDefault() : null;
            bool challenged = string.Equals(cfMit, "challenge", StringComparison.OrdinalIgnoreCase);

            var snippet = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (snippet.Length > 2048) snippet = snippet[..2048];
            bool regionBlocked = snippet.Contains("region_unavailable", StringComparison.OrdinalIgnoreCase) ||
                                 snippet.Contains("not available in your country", StringComparison.OrdinalIgnoreCase);
            if (!challenged && status == 403 && snippet.Contains("Just a moment", StringComparison.OrdinalIgnoreCase))
                challenged = true;

            return new EdgeProbe(true, status, regionBlocked, challenged, cfRay, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            errors[key] = ex.Message;
            return new EdgeProbe(false, 0, false, false, null, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    private async Task<IReadOnlyList<RuleEntry>?> ProbeRulesAsync(ConcurrentDictionary<string, string> errors, CancellationToken ct)
    {
        try
        {
            var res = await mihomo.GetRulesAsync(64, ct).ConfigureAwait(false);
            return res.Ok ? res.Value : null;
        }
        catch (Exception ex) { errors["rules"] = ex.Message; return null; }
    }
}
