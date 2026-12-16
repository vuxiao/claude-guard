// src/ClaudeGuard.Core/Infrastructure/ProcessRunner.cs
using System.Diagnostics;
using System.Text;

namespace ClaudeGuard.Core.Infrastructure;

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessRunResult> RunAsync(string exePath, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken ct = default, string? workingDirectory = null)
    {
        if (!Path.IsPathFullyQualified(exePath))
            throw new ArgumentException($"必须使用绝对路径启动进程（防二进制植入）：{exePath}", nameof(exePath));

        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(exePath)!
        };
        foreach (var a in args) psi.ArgumentList.Add(a);   // ArgumentList 自动正确转义，杜绝命令拼接注入

        using var process = new Process { StartInfo = psi };
        process.Start();
        // 两路输出并行读取，避免缓冲区写满造成的死锁
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested;
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* 已退出 */ }
            if (!timedOut) throw;
        }

        string o = "", e = "";
        try { o = await stdout.ConfigureAwait(false); e = await stderr.ConfigureAwait(false); }
        catch (OperationCanceledException) when (timedOut) { }
        return new ProcessRunResult(timedOut ? -1 : process.ExitCode, o, e, timedOut);
    }
}
