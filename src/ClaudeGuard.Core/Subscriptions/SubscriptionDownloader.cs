// src/ClaudeGuard.Core/Subscriptions/SubscriptionDownloader.cs
using System.Net;
using System.Text;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Settings;

namespace ClaudeGuard.Core.Subscriptions;

public sealed record DownloadedSubscription(string Body, SubscriptionUserInfo? UserInfo, DownloadRoute RouteUsed);

/// <summary>替代 L376-408：共享客户端、HTTPS 强制、禁止降级重定向、10MB 上限、30 秒超时、如实 UA。</summary>
public sealed class SubscriptionDownloader(IHttpClientFactory httpFactory, ISettingsStore settings, ICoreService core)
{
    public const long MaxBytes = 10 * 1024 * 1024;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>含 "mihomo" 以让机场返回 Clash 格式；同时如实标识本程序（原 L396 冒充 clash-verge/v2.2.0）。</summary>
    public static string UserAgent => $"{Brand.InternalName}/{Brand.Version} mihomo/1.19";

    public async Task<OperationResult<DownloadedSubscription>> DownloadAsync(string url, DownloadRoute route, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return OperationResult<DownloadedSubscription>.Fail("订阅地址必须是 http(s) 链接");
        if (uri.Scheme == Uri.UriSchemeHttp && !settings.Current.AllowPlainHttpSubscription)
            return OperationResult<DownloadedSubscription>.Fail("出于安全考虑默认拒绝 http:// 明文订阅（节点密码会在网络上明文传输）。如确需使用，请在设置中开启。");

        var first = await TryDownloadAsync(uri, route, ct).ConfigureAwait(false);
        if (first.Ok || route == DownloadRoute.ViaProxy) return first;

        // 只允许"直连失败 → 改走代理"这一安全方向的自动回退（绝不从代理降级为直连）
        if (core.ActiveProxyEndpoint is null) return first;
        var second = await TryDownloadAsync(uri, DownloadRoute.ViaProxy, ct).ConfigureAwait(false);
        return second.Ok ? second : OperationResult<DownloadedSubscription>.Fail($"直连：{first.Message}；经代理：{second.Message}");
    }

    private async Task<OperationResult<DownloadedSubscription>> TryDownloadAsync(Uri uri, DownloadRoute route, CancellationToken ct)
    {
        string clientName = route == DownloadRoute.Direct
            ? HttpClientNames.Direct
            : core.ActiveProxyEndpoint?.HttpClientName ?? HttpClientNames.ViaProxy;
        var client = httpFactory.CreateClient(clientName);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        try
        {
            var current = uri;
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.UserAgent.Clear();
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);

                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (current.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                        return OperationResult<DownloadedSubscription>.Fail("订阅服务器试图把 HTTPS 重定向到明文 HTTP，已拒绝");
                    current = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    return OperationResult<DownloadedSubscription>.Fail($"HTTP {(int)response.StatusCode}");
                if (response.Content.Headers.ContentLength > MaxBytes)
                    return OperationResult<DownloadedSubscription>.Fail("订阅内容超过 10MB");

                var body = await ReadLimitedAsync(response, cts.Token).ConfigureAwait(false);
                if (body is null) return OperationResult<DownloadedSubscription>.Fail("订阅内容超过 10MB");
                var info = response.Headers.TryGetValues("subscription-userinfo", out var values)
                    ? SubscriptionUserInfo.TryParse(values.FirstOrDefault())
                    : null;
                return OperationResult<DownloadedSubscription>.Success(new DownloadedSubscription(body, info, route));
            }
            return OperationResult<DownloadedSubscription>.Fail("重定向次数过多");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return OperationResult<DownloadedSubscription>.Fail("下载超时（30 秒）");
        }
        catch (HttpRequestException ex)
        {
            return OperationResult<DownloadedSubscription>.Fail(ex.Message, ex);
        }
    }

    private static async Task<string?> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + n > MaxBytes) return null;
            buffer.Write(chunk, 0, n);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
