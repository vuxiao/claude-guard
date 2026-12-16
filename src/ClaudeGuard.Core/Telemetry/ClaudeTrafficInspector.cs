// src/ClaudeGuard.Core/Telemetry/ClaudeTrafficInspector.cs
using System.Diagnostics;
using System.Net;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;

namespace ClaudeGuard.Core.Telemetry;

public sealed record ClaudeConnectionEntry(
    string Id,
    string Host,
    int Port,
    string Network,
    string Process,
    string Rule,
    string ExitNode,
    bool IsDirect,
    bool IsReject,
    long UploadBytes,
    long DownloadBytes);

public sealed record LeakFindings(
    IReadOnlyList<ClaudeConnectionEntry> ActiveConnections,
    IReadOnlyList<string> LeakedConnectionIds,
    IReadOnlyList<string> LeakedHosts,
    int OsTunSockets,
    int OsSuspectDirectSockets,
    bool ConfirmedLeak);

public interface IClaudeTrafficInspector
{
    LeakFindings Evaluate(IReadOnlyList<TcpConnection> osTable, IReadOnlyList<ConnectionView> mihomoConns);
}

public sealed class ClaudeTrafficInspector(ClaudeInstallLocator locator) : IClaudeTrafficInspector
{
    private int consecutiveOsSuspectTicks;

    public LeakFindings Evaluate(IReadOnlyList<TcpConnection> osTable, IReadOnlyList<ConnectionView> mihomoConns)
    {
        var active = new List<ClaudeConnectionEntry>();
        var leakIds = new List<string>();
        var leakHosts = new List<string>();

        foreach (var c in mihomoConns)
        {
            var host = !string.IsNullOrEmpty(c.Host) ? c.Host : c.DestinationIp;
            if (string.IsNullOrEmpty(host)) continue;
            if (string.IsNullOrEmpty(c.Host) && IPAddress.TryParse(c.DestinationIp, out var ipOnly) && NetUtil.IsPrivateOrReserved(ipOnly))
                continue;

            bool isClaudeDomain = RuleCatalog.ClaudeWatchedDomains.Any(d =>
                host.Equals(d, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));
            bool isClaudeProc = !string.IsNullOrEmpty(c.ProcessPath)
                ? locator.Classify(new ProcessInspector.ProcessRef(0, c.ProcessName, c.ProcessPath)) != ProcessKind.Other
                : c.ProcessName.Contains("claude", StringComparison.OrdinalIgnoreCase);

            if (!isClaudeDomain && !isClaudeProc) continue;

            var tail = c.Chain.Count > 0 ? c.Chain[^1] : "";
            bool isReject = c.IsReject;
            bool isDirect = c.IsDirect;

            active.Add(new ClaudeConnectionEntry(
                c.Id, host, c.DestinationPort ?? 0, c.Network.ToUpperInvariant(),
                string.IsNullOrEmpty(c.ProcessName) ? "unknown" : c.ProcessName,
                c.Rule, string.IsNullOrEmpty(tail) ? "--" : tail,
                isDirect, isReject, c.UploadBytes, c.DownloadBytes));

            if (isDirect && !isReject)
            {
                leakIds.Add(c.Id);
                if (!leakHosts.Any(h => h.Equals(host, StringComparison.OrdinalIgnoreCase)))
                    leakHosts.Add(host);
            }
        }

        // OS TCP table as secondary corroboration (BUG-07: 3-tick debounce prevents false positives on non-Fake-IP TUN routes)
        var claudePids = new HashSet<int>();
        foreach (var name in new[] { "claude", "claude-desktop", "cowork-svc", "claude-ssh-proxy" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p) { claudePids.Add(p.Id); }
            }
        }

        int osTun = 0, osSuspect = 0;
        foreach (var sock in osTable)
        {
            if (!claudePids.Contains(sock.Pid)) continue;
            var addr = sock.Remote.Address;
            if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
            var bytes = addr.GetAddressBytes();
            if (bytes.Length == 4 && bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19))
            {
                osTun++;
                continue;
            }
            if (NetUtil.IsPrivateOrReserved(addr)) continue;

            bool matchedInMihomo = mihomoConns.Any(m =>
                m.DestinationPort == sock.Remote.Port &&
                string.Equals(m.DestinationIp, addr.ToString(), StringComparison.OrdinalIgnoreCase));
            if (!matchedInMihomo) osSuspect++;
        }

        if (osSuspect > 0) consecutiveOsSuspectTicks++;
        else consecutiveOsSuspectTicks = 0;

        bool confirmedLeak = leakIds.Count > 0 || consecutiveOsSuspectTicks >= 3;
        return new LeakFindings(active, leakIds, leakHosts, osTun, osSuspect, confirmedLeak);
    }
}
