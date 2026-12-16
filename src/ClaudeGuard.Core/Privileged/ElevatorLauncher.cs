// src/ClaudeGuard.Core/Privileged/ElevatorLauncher.cs
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Privileged;

/// <summary>按需以 UAC 拉起 Elevator（生产环境推荐安装为 Windows 服务，此类退化为"检测服务在线"）。</summary>
public sealed class ElevatorLauncher(IAppPaths paths, ILogger<ElevatorLauncher> logger)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<OperationResult> EnsureRunningAsync(CancellationToken ct)
    {
        if (await IsReachableAsync(ct).ConfigureAwait(false)) return OperationResult.Success();
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await IsReachableAsync(ct).ConfigureAwait(false)) return OperationResult.Success();
            if (!File.Exists(paths.ElevatorExe))
                return OperationResult.Fail($"未安装提权助手：{paths.ElevatorExe}（请重新运行安装程序）");
            if ((File.GetAttributes(paths.ElevatorExe) & FileAttributes.ReparsePoint) != 0)
                return OperationResult.Fail("安全拦截：拒绝执行符号链接形式的提权助手");

            var psi = new ProcessStartInfo(paths.ElevatorExe)
            {
                UseShellExecute = true,
                Verb = "runas",                       // 触发 UAC
                WorkingDirectory = paths.InstallDir
            };
            psi.ArgumentList.Add("--parent-pid");
            psi.ArgumentList.Add(System.Environment.ProcessId.ToString());
            try
            {
                using var _ = Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)   // ERROR_CANCELLED：用户拒绝 UAC
            {
                return OperationResult.Fail("已取消授权：启动 TUN 内核与修改系统网络设置需要管理员授权。");
            }

            for (int i = 0; i < 50; i++)
            {
                if (await IsReachableAsync(ct).ConfigureAwait(false)) return OperationResult.Success();
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            return OperationResult.Fail("提权助手启动超时");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "拉起提权助手失败");
            return OperationResult.Fail("拉起提权助手失败：" + ex.Message, ex);
        }
        finally { gate.Release(); }
    }

    public static async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try
        {
            await using var c = new NamedPipeClientStream(".", Brand.ElevatorPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await c.ConnectAsync(150, ct).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException) { return false; }
        catch (IOException) { return false; }
    }
}
