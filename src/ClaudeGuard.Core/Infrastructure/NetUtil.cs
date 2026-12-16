// src/ClaudeGuard.Core/Infrastructure/NetUtil.cs
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.Infrastructure;

public static class NetUtil
{
    /// <summary>真正异步、超时后不留下未观察异常的端口探测（替代两份阻塞的 IsPortOpen）。</summary>
    public static async Task<bool> IsPortOpenAsync(string host, int port, TimeSpan timeout, CancellationToken ct = default)
    {
        using var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (SocketException) { return false; }
    }

    /// <summary>私有 / 保留地址判断（旧版只判断 172.16.，漏掉 172.17-31、CGNAT、链路本地、ULA）。</summary>
    public static bool IsPrivateOrReserved(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)   // CGNAT 100.64/10
                || (b[0] == 169 && b[1] == 254)                 // 链路本地
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19))  // 198.18/15 基准测试 / Fake-IP
                || b[0] == 0 || b[0] >= 224;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast
                || (b[0] & 0xFE) == 0xFC;                        // ULA fc00::/7
        }
        return false;
    }

    public static bool IsPrivateOrReserved(string? ip) =>
        ip is not null && IPAddress.TryParse(ip, out var addr) && IsPrivateOrReserved(addr);

    /// <summary>活动网卡上的公网 IPv6（旧版把家用路由下发的 ULA fd00::/8 误判为公网 → 关键项误报阻止启动）。</summary>
    public static IReadOnlyList<string> GetGlobalIpv6Addresses()
    {
        var list = new List<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                var a = ua.Address;
                if (a.AddressFamily == AddressFamily.InterNetworkV6 && !IsPrivateOrReserved(a) && !a.IsIPv6Teredo)
                    list.Add(a.ToString());
            }
        }
        return list;
    }

    /// <param name="IsOurs">网卡名等于本程序配置的 tun.device（ClaudeGuardTUN）。外部 Clash 的 TUN 也可能使用 198.18.0.0/15，但 IsOurs = false。</param>
    public sealed record TunInterface(string Name, string Description, string? FakeIp, bool IsOurs);

    /// <summary>TUN 网卡识别（合并旧版两份不同实现：一份按名称、一份按 198.18. 地址）。</summary>
    public static TunInterface? FindTunInterface()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            string? fake = null;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                    ua.Address.ToString().StartsWith(Brand.FakeIpPrefix, StringComparison.Ordinal))
                {
                    fake = ua.Address.ToString();
                    break;
                }
            }
            // 只按名称或 Fake-IP 网段判定：HEAD AuditEngine L695-698 用描述含 "Wintun" 判定，会把 WireGuard 等同样基于 Wintun 的
            // 隧道误认为本程序的 TUN（BUG-06）。
            bool ours = string.Equals(ni.Name, Brand.TunDeviceName, StringComparison.OrdinalIgnoreCase);
            if (ours || fake is not null) return new TunInterface(ni.Name, ni.Description, fake, ours);
        }
        return null;
    }

    public static bool HostMatchesSuffix(string host, IEnumerable<string> suffixes)
    {
        if (string.IsNullOrEmpty(host)) return false;
        foreach (var s in suffixes)
        {
            if (host.Equals(s, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + s, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
