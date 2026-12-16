// src/ClaudeGuard.Core/Infrastructure/HttpRegistration.cs
using System.Net;
using ClaudeGuard.Core.Common;
using Microsoft.Extensions.DependencyInjection;

namespace ClaudeGuard.Core.Infrastructure;

public static class HttpRegistration
{
    public static IServiceCollection AddClaudeGuardHttp(this IServiceCollection services)
    {
        services.AddHttpClient(HttpClientNames.ViaProxy, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan;          // 超时一律由调用方 CancellationToken 控制
                c.DefaultRequestHeaders.UserAgent.ParseAdd(Brand.UserAgent);   // 如实标识（SEC-34）
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                Proxy = new WebProxy(Brand.MixedProxyUri),
                UseProxy = true,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),   // 切换节点后连接会被尽快淘汰
                ConnectTimeout = TimeSpan.FromSeconds(5)
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

        services.AddHttpClient(HttpClientNames.ViaExternalProxy, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan;
                c.DefaultRequestHeaders.UserAgent.ParseAdd(Brand.UserAgent);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                Proxy = new WebProxy(Brand.ExternalMixedProxyUri),
                UseProxy = true,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(5)
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

        services.AddHttpClient(HttpClientNames.SystemDefault, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan;
                c.DefaultRequestHeaders.UserAgent.ParseAdd(Brand.UserAgent);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseProxy = true,                                   // Proxy 为 null 时使用系统代理（HttpClient.DefaultProxy）
                AllowAutoRedirect = true,                          // GitHub release 下载会 302 到 objects.githubusercontent.com
                MaxAutomaticRedirections = 5,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(10)
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

        services.AddHttpClient(HttpClientNames.Direct, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan;
                c.DefaultRequestHeaders.UserAgent.ParseAdd(Brand.UserAgent);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,                          // 重定向由调用方逐跳检查（订阅下载禁止 HTTPS→HTTP 降级）
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(5)
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

        services.AddHttpClient(HttpClientNames.Controller, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(2)
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

        return services;
    }
}
