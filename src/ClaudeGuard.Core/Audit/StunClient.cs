// src/ClaudeGuard.Core/Audit/StunClient.cs
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace ClaudeGuard.Core.Audit;

/// <summary>RFC 5389 STUN Binding 客户端：CSPRNG 事务 ID + Magic Cookie 校验 + IPv4/IPv6 XOR-MAPPED-ADDRESS。</summary>
public sealed class StunClient
{
    private const uint MagicCookie = 0x2112A442;
    private static readonly (string Host, int Port)[] Servers =
    [
        ("stun.cloudflare.com", 3478),
        ("stun.l.google.com", 19302)
    ];

    public async Task<IPEndPoint?> ProbeAsync(CancellationToken ct)
    {
        foreach (var (host, port) in Servers)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(2));
                var addrs = await Dns.GetHostAddressesAsync(host, cts.Token).ConfigureAwait(false);
                var targetIp = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                               ?? addrs.FirstOrDefault();
                if (targetIp is null) continue;

                using var udp = new UdpClient(targetIp.AddressFamily);
                var req = new byte[20];
                BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(0, 2), 0x0001); // Binding Request
                BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(2, 2), 0);
                BinaryPrimitives.WriteUInt32BigEndian(req.AsSpan(4, 4), MagicCookie);
                RandomNumberGenerator.Fill(req.AsSpan(8, 12));

                await udp.SendAsync(req, new IPEndPoint(targetIp, port), cts.Token).ConfigureAwait(false);
                var recv = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                var mapped = ParseBindingResponse(recv.Buffer, req.AsSpan(8, 12));
                if (mapped is not null) return mapped;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 超时换下一个服务器或视为 STUN 已被阻断
            }
            catch (SocketException)
            {
            }
        }
        return null;
    }

    internal static IPEndPoint? ParseBindingResponse(ReadOnlySpan<byte> buf, ReadOnlySpan<byte> expectedTxId)
    {
        if (buf.Length < 20) return null;
        if (BinaryPrimitives.ReadUInt16BigEndian(buf[..2]) != 0x0101) return null; // Binding Success Response
        if (BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(4, 4)) != MagicCookie) return null;
        if (!buf.Slice(8, 12).SequenceEqual(expectedTxId)) return null;

        int msgLen = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(2, 2));
        int end = Math.Min(buf.Length, 20 + msgLen);
        int pos = 20;

        while (pos + 4 <= end)
        {
            ushort attrType = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(pos, 2));
            ushort attrLen = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(pos + 2, 2));
            pos += 4;
            if (pos + attrLen > end) break;

            if (attrType == 0x0020 && attrLen >= 8) // XOR-MAPPED-ADDRESS
            {
                byte family = buf[pos + 1];
                ushort xPort = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(pos + 2, 2)) ^ (MagicCookie >> 16));
                if (family == 0x01 && attrLen >= 8)
                {
                    Span<byte> ipBytes = stackalloc byte[4];
                    uint xAddr = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(pos + 4, 4)) ^ MagicCookie;
                    BinaryPrimitives.WriteUInt32BigEndian(ipBytes, xAddr);
                    return new IPEndPoint(new IPAddress(ipBytes), xPort);
                }
                if (family == 0x02 && attrLen >= 20)
                {
                    Span<byte> ipBytes = stackalloc byte[16];
                    Span<byte> mask = stackalloc byte[16];
                    BinaryPrimitives.WriteUInt32BigEndian(mask[..4], MagicCookie);
                    expectedTxId.CopyTo(mask[4..]);
                    for (int i = 0; i < 16; i++)
                        ipBytes[i] = (byte)(buf[pos + 4 + i] ^ mask[i]);
                    return new IPEndPoint(new IPAddress(ipBytes), xPort);
                }
            }
            pos += (attrLen + 3) & ~3; // 4 字节对齐
        }
        return null;
    }
}
