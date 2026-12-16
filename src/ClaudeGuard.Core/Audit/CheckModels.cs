// src/ClaudeGuard.Core/Audit/CheckModels.cs
using System.Net;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;

namespace ClaudeGuard.Core.Audit;

public enum CheckLevel { Pass, Warn, Fail, Skipped, Error }

public enum CheckCategory { Network, Dns, Identity, Client, Rules }

public enum ProbeScope { Full, Gate, Local }

public sealed record CheckResult(
    string Key,
    string Title,
    CheckCategory Category,
    CheckLevel Level,
    string Summary,
    string? Detail = null,
    long ElapsedMs = 0,
    bool IsCritical = false);

public sealed record ExitInfo(
    IPAddress Ip,
    string Country,
    string? City,
    string? Asn,
    string? Org,
    string Source,
    bool? IsHosting = null,
    bool? IsProxy = null,
    string? TimeZone = null,
    long ElapsedMs = 0);

public sealed record CloudflareTrace(
    bool Ok,
    string? Ip,
    string? Loc,
    string? Colo,
    string? Tls,
    string? Kex,
    string? Warp,
    long ElapsedMs,
    string? Error = null);

public sealed record DnsEcho(
    bool Ok,
    string? Ip,
    string? Geo,
    string? Country,
    long ElapsedMs,
    string? Error = null);

public sealed record EdgeProbe(
    bool Reachable,
    int StatusCode,
    bool RegionBlocked,
    bool CfChallenged,
    string? CfRay,
    long ElapsedMs,
    string? Error = null);

public sealed record ProbeSnapshot(
    DateTimeOffset At,
    VpnRuntimeMode Mode,
    ProxyEndpoint? Endpoint,
    NetUtil.TunInterface? Tun,
    IReadOnlyList<ExitInfo> Exits,
    CloudflareTrace? Trace,
    DnsEcho? Dns,
    IPEndPoint? StunMapped,
    EdgeProbe? ClaudeWeb,
    EdgeProbe? AnthropicApi,
    IReadOnlyList<RuleEntry>? FirstRules,
    string TimeZoneId,
    string UserLocale,
    IReadOnlyList<string> GlobalIpv6,
    KillSwitchStatus? KillSwitch,
    bool WinInetProxyEnabled,
    string? DesktopVersion,
    string? CliVersion,
    IReadOnlyDictionary<string, string> ProbeErrors,
    long StunElapsedMs = 0);

public sealed record AuditContext(
    ProbeSnapshot Snapshot,
    AccountBaseline? Baseline,
    AppSettings Settings);

public sealed record BaselineKey(AccountPlatformKind Platform, string Slot)
{
    public override string ToString() => $"{Platform}:{Slot}";
}

public sealed record AccountBaseline(
    DateTimeOffset SavedAt,
    string Country,
    string TimeZoneId,
    string Locale,
    string DnsCountry,
    string ExitIp,
    string? City,
    string? Asn,
    string? Colo,
    string? MachineHash,
    string? ClientVersion);

public sealed record DriftReport(IReadOnlyList<string> Hard, IReadOnlyList<string> Soft)
{
    public bool IsClean => Hard.Count == 0 && Soft.Count == 0;
    public bool HasHard => Hard.Count > 0;
    public bool HasSoft => Soft.Count > 0;
}

public enum GateDecisionKind { Allow, AllowWithWarning, Block }

public sealed record GateDecision(
    GateDecisionKind Kind,
    IReadOnlyList<CheckResult> Checks,
    DriftReport? Drift,
    bool IsFirstBaseline,
    AccountBaseline? CandidateBaseline,
    string Summary,
    ProbeSnapshot? Snapshot = null);

public static class AuditScore
{
    public const int FailPenalty = 22;
    public const int WarnPenalty = 6;
    public const int ErrorPenalty = 10;

    public static int Compute(IEnumerable<CheckResult> results)
    {
        int score = 100;
        foreach (var r in results)
        {
            score -= r.Level switch
            {
                CheckLevel.Fail => FailPenalty,
                CheckLevel.Warn => WarnPenalty,
                CheckLevel.Error => ErrorPenalty,
                _ => 0
            };
        }
        return Math.Clamp(score, 0, 100);
    }
}
