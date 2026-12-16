// src/ClaudeGuard.Elevator/MihomoHost.cs
using System.Diagnostics;
using System.Text;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;

namespace ClaudeGuard.Elevator;

/// <summary>
/// 提权侧内核宿主（第 19.2 节）：
/// 严格状态机 Stopped → Starting → Running → Stopping → Exited，
/// 持有 Job Object（Elevator 退出 → 内核退出；UI 崩溃 → 内核继续护航），
/// Starting 阶段退出不算意外退出（修复 BUG-02）。
/// </summary>
internal sealed class MihomoHost(IAppPaths paths) : IDisposable
{
    private readonly object sync = new();
    private readonly Queue<string> recentOutput = new();
    private readonly JobObject job = new();
    private Process? process;
    private CoreState state = CoreState.Stopped;
    private long generation;
    private DateTimeOffset? startedAt;
    private int? lastExitCode;
    private bool lastExitUnexpected;
    private string? lastError;

    public bool IsRunning { get { lock (sync) return state is CoreState.Starting or CoreState.Running; } }

    public CoreStatus GetStatus()
    {
        lock (sync)
        {
            return new CoreStatus(
                state, generation,
                process is { HasExited: false } p ? p.Id : null,
                startedAt, lastExitCode, lastExitUnexpected, lastError,
                recentOutput.ToList());
        }
    }

    public async Task<OperationResult> ValidateConfigAsync(string yaml, CancellationToken ct)
    {
        var policy = ConfigSecurityPolicy.Validate(yaml);
        if (!policy.Ok) return policy;
        if (!File.Exists(paths.CoreExe)) return OperationResult.Fail("未安装内置 Mihomo 内核");

        Directory.CreateDirectory(paths.RuntimeDir);
        var tmp = Path.Combine(paths.RuntimeDir, $"validate-{Guid.NewGuid():N}.yaml");
        try
        {
            await AtomicFile.WriteAllTextAsync(tmp, yaml, ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo(paths.CoreExe)
            {
                WorkingDirectory = paths.RuntimeDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(paths.RuntimeDir);
            psi.ArgumentList.Add("-t");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add(tmp);

            using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 mihomo 校验进程");
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            await p.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);

            if (p.ExitCode == 0) return OperationResult.Success("配置语法与安全策略校验通过");
            var errLine = (stdout + "\n" + stderr)
                .Split('\n')
                .FirstOrDefault(l => l.Contains("level=error", StringComparison.OrdinalIgnoreCase) || l.Contains("level=fatal", StringComparison.OrdinalIgnoreCase))
                ?? (stderr.Length > 0 ? stderr : stdout);
            return OperationResult.Fail("Mihomo 配置校验失败：" + errLine.Trim());
        }
        catch (Exception ex) { return OperationResult.Fail("执行内核配置校验异常：" + ex.Message, ex); }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    public async Task<OperationResult<CoreStatus>> StartAsync(string yaml, CancellationToken ct)
    {
        var check = await ValidateConfigAsync(yaml, ct).ConfigureAwait(false);
        if (!check.Ok) return OperationResult<CoreStatus>.Fail(check.Message);

        Directory.CreateDirectory(paths.RuntimeDir);
        var configPath = Path.Combine(paths.RuntimeDir, "config.yaml");
        await AtomicFile.WriteAllTextAsync(configPath, yaml, ct).ConfigureAwait(false);

        await StopAsync().ConfigureAwait(false);

        lock (sync)
        {
            generation++;
            state = CoreState.Starting;
            lastExitCode = null;
            lastExitUnexpected = false;
            lastError = null;
            recentOutput.Clear();
        }

        var psi = new ProcessStartInfo(paths.CoreExe)
        {
            WorkingDirectory = paths.RuntimeDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(paths.RuntimeDir);
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(configPath);

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendOutput(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendOutput("[ERR] " + e.Data); };

        long myGen;
        lock (sync) { myGen = generation; }
        p.Exited += (_, _) =>
        {
            lock (sync)
            {
                if (myGen != generation) return;
                try { lastExitCode = p.ExitCode; } catch { }
                // BUG-02: Only transitions from Running -> Exited count as unexpected!
                lastExitUnexpected = state == CoreState.Running;
                state = CoreState.Exited;
                if (lastExitUnexpected) lastError = $"内核意外退出（退出码 {lastExitCode}）";
            }
        };

        try
        {
            p.Start();
            job.Assign(p);
            lock (sync) { process = p; startedAt = DateTimeOffset.UtcNow; }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            bool ready = false;
            for (int i = 0; i < 40; i++)
            {
                if (p.HasExited)
                {
                    var st = GetStatus();
                    return OperationResult<CoreStatus>.Fail($"内核启动失败（退出码 {st.LastExitCode}）");
                }
                bool p1 = await NetUtil.IsPortOpenAsync(Brand.LoopbackHost, Brand.MixedPort, TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                bool p2 = p1 && await NetUtil.IsPortOpenAsync(Brand.LoopbackHost, Brand.ControllerPort, TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                if (p1 && p2) { ready = true; break; }
                await Task.Delay(200, ct).ConfigureAwait(false);
            }

            if (!ready)
            {
                await StopAsync().ConfigureAwait(false);
                return OperationResult<CoreStatus>.Fail($"内核启动超时（端口 {Brand.MixedPort}/{Brand.ControllerPort} 未就绪）");
            }

            lock (sync) { state = CoreState.Running; }
            return OperationResult<CoreStatus>.Success(GetStatus());
        }
        catch (Exception ex)
        {
            await StopAsync().ConfigureAwait(false);
            return OperationResult<CoreStatus>.Fail("启动内核失败：" + ex.Message, ex);
        }
    }

    public Task<OperationResult> StopAsync()
    {
        Process? toStop;
        lock (sync)
        {
            state = CoreState.Stopping;
            toStop = process;
            process = null;
        }
        if (toStop is not null)
        {
            try
            {
                if (!toStop.HasExited)
                {
                    toStop.Kill(entireProcessTree: true);
                    toStop.WaitForExit(3000);
                }
            }
            catch { }
            finally { toStop.Dispose(); }
        }
        lock (sync) { state = CoreState.Stopped; }
        return Task.FromResult(OperationResult.Success("内置内核已停止"));
    }

    private void AppendOutput(string line)
    {
        lock (sync)
        {
            recentOutput.Enqueue(line);
            while (recentOutput.Count > 200) recentOutput.Dequeue();
            if (line.Contains("level=error", StringComparison.OrdinalIgnoreCase) || line.Contains("level=fatal", StringComparison.OrdinalIgnoreCase))
                lastError = line;
        }
    }

    public void Dispose()
    {
        _ = StopAsync();
        job.Dispose();
    }
}
