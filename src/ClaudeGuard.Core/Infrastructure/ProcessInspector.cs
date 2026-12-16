// src/ClaudeGuard.Core/Infrastructure/ProcessInspector.cs
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeGuard.Core.Infrastructure;

/// <summary>按"镜像完整路径"而不是"进程名"识别进程。所有 Process 对象在本类内释放。</summary>
public sealed partial class ProcessInspector
{
    public sealed record ProcessRef(int Id, string Name, string? ImagePath);

    public IReadOnlyList<ProcessRef> Find(Func<ProcessRef, bool> predicate, params string[] processNames)
    {
        var result = new List<ProcessRef>();
        foreach (var name in processNames)
        {
            var procs = Process.GetProcessesByName(name);
            try
            {
                foreach (var p in procs)
                {
                    var r = new ProcessRef(p.Id, p.ProcessName, TryGetImagePath(p.Id));
                    if (predicate(r)) result.Add(r);
                }
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }
        return result;
    }

    public bool Any(Func<ProcessRef, bool> predicate, params string[] processNames) =>
        Find(predicate, processNames).Count > 0;

    /// <summary>先 CloseMainWindow，再等待，超时后结束整个进程树。返回实际结束的进程数（已退出的不计）。</summary>
    public async Task<int> TerminateAsync(IReadOnlyList<ProcessRef> targets, TimeSpan graceful, CancellationToken ct = default)
    {
        var handles = new List<Process>();
        try
        {
            foreach (var t in targets)
            {
                try { handles.Add(Process.GetProcessById(t.Id)); }
                catch (ArgumentException) { /* 已退出 */ }
            }
            foreach (var p in handles)
            {
                try { p.CloseMainWindow(); } catch (InvalidOperationException) { }
            }

            int terminated = 0;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(graceful);
            foreach (var p in handles)
            {
                try
                {
                    await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                    terminated++;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    try
                    {
                        p.Kill(entireProcessTree: true);
                        await p.WaitForExitAsync(ct).ConfigureAwait(false);
                        terminated++;
                    }
                    catch (InvalidOperationException) { terminated++; }   // 恰在此刻退出
                    catch (Win32Exception) { /* 无权限：不计数，由调用方检查剩余进程 */ }
                }
            }
            return terminated;
        }
        finally
        {
            foreach (var p in handles) p.Dispose();
        }
    }

    public static string? TryGetImagePath(int pid)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
