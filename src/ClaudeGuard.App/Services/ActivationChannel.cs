// src/ClaudeGuard.App/Services/ActivationChannel.cs
using System.IO;
using System.IO.Pipes;
using System.Text;
using ClaudeGuard.Core.Common;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.App.Services;

/// <summary>
/// 第二个实例通过命名管道通知第一个实例显示窗口（替代旧版 Local\ 事件对象，SEC-22）。
/// 管道使用 CurrentUserOnly：只有同一用户的进程能连接。
/// </summary>
public static class ActivationChannel
{
    private const string ActivateMessage = "activate";

    public static void NotifyRunningInstance(int retries, TimeSpan delay)
    {
        for (int attempt = 0; attempt <= retries; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", Brand.ActivationPipe, PipeDirection.Out,
                    PipeOptions.CurrentUserOnly);
                client.Connect(1000);
                var bytes = Encoding.UTF8.GetBytes(ActivateMessage);
                client.Write(bytes, 0, bytes.Length);
                client.Flush();
                return;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                if (attempt < retries) Thread.Sleep(delay);
            }
        }
        // 已有实例持续无响应：不弹窗干扰（第一个实例的日志会记录其自身状态）
    }

    /// <summary>在第一个实例中循环监听，直到 ct 取消。单次异常只记录，不终止监听（修复 CC-15）。</summary>
    public static async Task ListenAsync(Action onActivate, ILogger logger, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Brand.ActivationPipe, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var buf = new byte[32];
                int n = await server.ReadAsync(buf, ct).ConfigureAwait(false);
                if (Encoding.UTF8.GetString(buf, 0, n) == ActivateMessage) onActivate();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "激活通道单次连接异常，继续监听");
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }
}
