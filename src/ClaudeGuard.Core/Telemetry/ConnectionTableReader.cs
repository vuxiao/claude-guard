// src/ClaudeGuard.Core/Telemetry/ConnectionTableReader.cs
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace ClaudeGuard.Core.Telemetry;

public sealed record TcpConnection(int Pid, IPEndPoint Local, IPEndPoint Remote, TcpState State);

public interface IConnectionTableReader
{
    IReadOnlyList<TcpConnection> Snapshot();
}

/// <summary>P/Invoke iphlpapi.dll 读取 IPv4 + IPv6 活跃 TCP 表（仅 ESTABLISHED / SYN_SENT，自动重试缓冲）。</summary>
public sealed class ConnectionTableReader : IConnectionTableReader
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] LocalAddr;
        public uint LocalScopeId;
        public uint LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] RemoteAddr;
        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }

    public IReadOnlyList<TcpConnection> Snapshot()
    {
        var list = new List<TcpConnection>();
        ReadV4(list);
        ReadV6(list);
        return list;
    }

    private static void ReadV4(List<TcpConnection> output)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
        if (size <= 0) return;

        IntPtr buf = IntPtr.Zero;
        uint ret = ErrorInsufficientBuffer;
        for (int i = 0; i < 3 && ret == ErrorInsufficientBuffer; i++)
        {
            if (buf != IntPtr.Zero) { Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; }
            size += 4096;
            buf = Marshal.AllocHGlobal(size);
            ret = GetExtendedTcpTable(buf, ref size, false, AfInet, TcpTableOwnerPidAll, 0);
        }
        if (buf == IntPtr.Zero) return;
        try
        {
            if (ret != 0) return;
            int count = Marshal.ReadInt32(buf);
            int rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
            IntPtr ptr = buf + 4;
            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(ptr);
                ptr += rowSize;
                if (row.State is not (3 or 5)) continue; // SYN_SENT or ESTABLISHED
                var local = new IPEndPoint(new IPAddress(row.LocalAddr), ToPort(row.LocalPort));
                var remote = new IPEndPoint(new IPAddress(row.RemoteAddr), ToPort(row.RemotePort));
                output.Add(new TcpConnection((int)row.OwningPid, local, remote, (TcpState)row.State));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void ReadV6(List<TcpConnection> output)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet6, TcpTableOwnerPidAll, 0);
        if (size <= 0) return;

        IntPtr buf = IntPtr.Zero;
        uint ret = ErrorInsufficientBuffer;
        for (int i = 0; i < 3 && ret == ErrorInsufficientBuffer; i++)
        {
            if (buf != IntPtr.Zero) { Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; }
            size += 4096;
            buf = Marshal.AllocHGlobal(size);
            ret = GetExtendedTcpTable(buf, ref size, false, AfInet6, TcpTableOwnerPidAll, 0);
        }
        if (buf == IntPtr.Zero) return;
        try
        {
            if (ret != 0) return;
            int count = Marshal.ReadInt32(buf);
            int rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();
            IntPtr ptr = buf + 4;
            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(ptr);
                ptr += rowSize;
                if (row.State is not (3 or 5)) continue;
                var local = new IPEndPoint(new IPAddress(row.LocalAddr), ToPort(row.LocalPort));
                var remote = new IPEndPoint(new IPAddress(row.RemoteAddr), ToPort(row.RemotePort));
                output.Add(new TcpConnection((int)row.OwningPid, local, remote, (TcpState)row.State));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static int ToPort(uint raw) => (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));
}
