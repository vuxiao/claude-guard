// src/ClaudeGuard.Core/Mihomo/ControllerEndpoint.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.Mihomo;

public sealed record ControllerTarget(Uri BaseAddress, string? Secret, bool IsBuiltIn);

/// <summary>
/// "现在该访问哪个控制器"的唯一事实来源。由 CoreService.SetMode 切换，
/// 替代旧版每次请求都调用 IsBuiltInCoreRunning() 的做法（ClashController L43-50）。
/// </summary>
public sealed class ControllerEndpoint(ISecretStore secrets, ExternalClashConfigReader externalReader)
{
    private readonly Lazy<string> secret = new(secrets.GetOrCreateControllerSecret, LazyThreadSafetyMode.ExecutionAndPublication);
    private volatile int mode = (int)VpnRuntimeMode.Disconnected;

    /// <summary>内置内核的控制器密钥（DPAPI 保护，生成配置时写入 secret 字段）。</summary>
    public string Secret => secret.Value;

    public void SetMode(VpnRuntimeMode next) => mode = (int)next;

    public ControllerTarget Resolve()
    {
        if ((VpnRuntimeMode)mode == VpnRuntimeMode.ExternalClash)
        {
            var ext = externalReader.Read();
            return new ControllerTarget(new Uri($"http://{ext.HostPort}"), ext.Secret, IsBuiltIn: false);
        }
        // Disconnected 时也指向内置端点：PingAsync 会如实返回不可达
        return new ControllerTarget(new Uri($"http://{Brand.ControllerAddress}"), Secret, IsBuiltIn: true);
    }
}
