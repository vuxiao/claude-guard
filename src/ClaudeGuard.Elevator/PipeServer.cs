// src/ClaudeGuard.Elevator/PipeServer.cs
using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Privileged;

namespace ClaudeGuard.Elevator;

internal sealed class PipeServer(PrivilegedHandler handler, SecurityIdentifier? allowedUserSid, string expectedClientDir)
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);

    public DateTimeOffset LastActivityUtc { get; private set; } = DateTimeOffset.UtcNow;

    public async Task RunAsync(CancellationToken ct)
    {
        var security = BuildPipeSecurity(allowedUserSid);
        while (!ct.IsCancellationRequested)
        {
            await using var server = NamedPipeServerStreamAcl.Create(
                Brand.ElevatorPipe,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                inBufferSize: 65536,
                outBufferSize: 65536,
                pipeSecurity: security);

            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                LastActivityUtc = DateTimeOffset.UtcNow;

                if (!VerifyClient(server))
                    continue;

                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(30));

                var req = await ReadFrameAsync(server, reqCts.Token).ConfigureAwait(false);
                if (req is null) continue; // Health probe connection

                var resp = await handler.HandleAsync(req, ct).ConfigureAwait(false);
                await WriteFrameAsync(server, resp, ct).ConfigureAwait(false);
                LastActivityUtc = DateTimeOffset.UtcNow;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (IOException) { }
            catch (Exception) { }
        }
    }

    private bool VerifyClient(NamedPipeServerStream server)
    {
        try
        {
            if (!GetNamedPipeClientProcessId(server.SafePipeHandle.DangerousGetHandle(), out uint pid) || pid == 0)
                return false;
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            var path = proc.MainModule?.FileName;
            if (string.IsNullOrEmpty(path)) return false;
            var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
            return dir.Equals(expectedClientDir, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static PipeSecurity BuildPipeSecurity(SecurityIdentifier? userSid)
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        if (userSid is not null)
        {
            ps.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }
        else
        {
            ps.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }
        return ps;
    }

    private static async Task<PrivilegedRequest?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var lenBuf = new byte[4];
        int got = await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false);
        if (got == 0) return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len <= 0 || len > PrivilegedJson.MaxMessageBytes)
            throw new InvalidDataException("管道帧长度超出限制");
        var body = new byte[len];
        await ReadExactAsync(stream, body, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<PrivilegedRequest>(body, PrivilegedJson.Options);
    }

    private static async Task WriteFrameAsync(Stream stream, PrivilegedResponse resp, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(resp, PrivilegedJson.Options);
        var lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, body.Length);
        await stream.WriteAsync(lenBuf, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) return total;
            total += n;
        }
        return total;
    }
}
