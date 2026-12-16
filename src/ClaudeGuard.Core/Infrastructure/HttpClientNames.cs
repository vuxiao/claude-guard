// src/ClaudeGuard.Core/Infrastructure/HttpClientNames.cs
namespace ClaudeGuard.Core.Infrastructure;

public static class HttpClientNames
{
    public const string ViaProxy = "via-proxy";                  // 经内置内核 mixed-port 17897，不跟随重定向
    public const string ViaExternalProxy = "via-external-proxy"; // 经外部 Clash mixed-port 7897（复用外部 Clash 时）
    public const string Direct = "direct";                       // 不走任何代理（仅用于明确需要直连的场景）
    public const string SystemDefault = "system-default";        // 遵循系统代理设置（首次下载内核时本机尚无代理）
    public const string Controller = "controller";               // 127.0.0.1 控制器，不走代理

    /// <summary>按当前运行模式选择经代理的客户端名（替代 HEAD 中每次请求都枚举进程的 GetActiveProxyPort）。</summary>
    public static string ProxyFor(bool externalClash) => externalClash ? ViaExternalProxy : ViaProxy;
}
