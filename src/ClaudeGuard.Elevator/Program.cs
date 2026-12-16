// src/ClaudeGuard.Elevator/Program.cs
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Elevator;

internal static class Program
{
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint TokenQuery = 0x0008;

    public static async Task<int> Main(string[] args)
    {
        var paths = new AppPaths();
        using var coreHost = new MihomoHost(paths);
        var installer = new CoreInstaller(paths);
        var killSwitch = new FirewallKillSwitch();
        var network = new NetworkSettings();

        if (args.Any(a => a.Equals("--cleanup", StringComparison.OrdinalIgnoreCase)))
        {
            await coreHost.StopAsync().ConfigureAwait(false);
            killSwitch.Disable();
            network.SetSmartNameResolution(null);
            return 0;
        }

        using var mutex = new Mutex(true, @"Global\ClaudeGuard.Elevator.SingleInstance.v1", out bool createdNew);
        if (!createdNew) return 0;

        SecurityIdentifier? allowedSid = ResolveParentUserSid(args);
        var expectedDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        var handler = new PrivilegedHandler(coreHost, installer, killSwitch, network);
        var server = new PipeServer(handler, allowedSid, expectedDir);

        using var cts = new CancellationTokenSource();
        var idleMonitor = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
            {
                if (!coreHost.IsRunning && DateTimeOffset.UtcNow - server.LastActivityUtc > TimeSpan.FromMinutes(30))
                {
                    await cts.CancelAsync().ConfigureAwait(false);
                    break;
                }
            }
        });

        try { await server.RunAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        return 0;
    }

    private static SecurityIdentifier? ResolveParentUserSid(string[] args)
    {
        try
        {
            int idx = Array.FindIndex(args, a => a.Equals("--parent-pid", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out int pid))
            {
                using var p = Process.GetProcessById(pid);
                if (OpenProcessToken(p.Handle, TokenQuery, out IntPtr token))
                {
                    try
                    {
                        using var id = new WindowsIdentity(token);
                        return id.User;
                    }
                    finally { CloseHandle(token); }
                }
            }
        }
        catch { }
        return null;
    }
}
