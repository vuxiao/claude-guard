// src/ClaudeGuard.App/Program.cs
using System.Security.Principal;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            // 自测在线程池执行，避免 STA 线程上同步等待异步代码（旧 App.cs L27-33）
            return Task.Run(() => SelfTest.RunAsync(args)).GetAwaiter().GetResult();
        }

        // 互斥体名带用户 SID：同一用户的多个会话共享一个实例；不同用户互不干扰
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
        using var mutex = new Mutex(initiallyOwned: true, $"{Brand.SingleInstanceMutex}.{sid}", out bool createdNew);
        if (!createdNew)
        {
            // 第一个实例可能刚创建互斥体、尚未开始监听：带重试（修复 BUG-29）
            ActivationChannel.NotifyRunningInstance(retries: 5, delay: TimeSpan.FromMilliseconds(300));
            return 0;
        }

        try
        {
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
