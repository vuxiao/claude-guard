// src/ClaudeGuard.Core/Mihomo/MihomoApi.cs
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Mihomo;

public sealed class MihomoApi(
    IHttpClientFactory httpFactory,
    ControllerEndpoint endpoint,
    ILogger<MihomoApi> logger) : IMihomoApi
{
    private const string DelayTestUrl = "http://cp.cloudflare.com/generate_204";
    private const int DelayTimeoutMs = 4500;
    private const long MaxResponseBytes = 32L * 1024 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(4);

    public async Task<bool> PingAsync(CancellationToken ct = default) =>
        (await GetVersionAsync(ct).ConfigureAwait(false)).Ok;

    public async Task<OperationResult<string>> GetVersionAsync(CancellationToken ct = default)
    {
        var r = await SendAsync(HttpMethod.Get, "/version", null, MihomoJsonContext.Default.VersionResponse,
            TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        return r.Ok ? OperationResult<string>.Success(r.Value!.Version) : OperationResult<string>.Fail(r.Message);
    }

    public async Task<OperationResult<IReadOnlyList<ProxyGroupInfo>>> GetGroupsAsync(CancellationToken ct = default)
    {
        var r = await SendAsync(HttpMethod.Get, "/proxies", null, MihomoJsonContext.Default.ProxiesResponse,
            DefaultTimeout, ct).ConfigureAwait(false);
        if (!r.Ok) return OperationResult<IReadOnlyList<ProxyGroupInfo>>.Fail(r.Message);

        var proxies = r.Value!.Proxies;
        // GLOBAL.all 保留配置文件中的组顺序（JSON 字典枚举顺序不可靠，旧版 L123）
        IEnumerable<string> order = proxies.TryGetValue("GLOBAL", out var global) && global.All is { } all
            ? all
            : proxies.Keys;

        var groups = new List<ProxyGroupInfo>();
        foreach (var name in order.Distinct(StringComparer.Ordinal))
        {
            if (name == "GLOBAL" || !proxies.TryGetValue(name, out var g)) continue;
            var kind = ParseKind(g.Type);
            if (kind == GroupKind.Other) continue;                     // 跳过单个节点、DIRECT、REJECT
            var nodes = (g.All ?? []).Select(n =>
            {
                proxies.TryGetValue(n, out var nd);
                int? delay = nd?.History is { Count: > 0 } h && h[^1].Delay > 0 ? h[^1].Delay : null;
                return new ProxyNodeInfo(n, nd?.Type ?? "", delay, n == g.Now);
            }).ToList();
            groups.Add(new ProxyGroupInfo(name, kind, g.Now, nodes, RuleCatalog.GroupOrder.Contains(name)));
        }

        // 本程序生成的组按 RuleCatalog.GroupOrder 排前，其余（外部 Clash 的组）保持配置顺序
        var ordered = groups
            .OrderBy(g => g.IsOwnedByClaudeGuard ? RuleCatalog.GroupOrder.IndexOf(g.Name) : int.MaxValue)
            .ToList();
        return OperationResult<IReadOnlyList<ProxyGroupInfo>>.Success(ordered);
    }

    public async Task<OperationResult> SelectNodeAsync(string group, string node, CancellationToken ct = default)
    {
        Guard.NotBlank(group, nameof(group));
        Guard.NotBlank(node, nameof(node));
        var body = new Dictionary<string, string> { ["name"] = node };
        var r = await SendAsync<object>(HttpMethod.Put, "/proxies/" + Uri.EscapeDataString(group),
            JsonContent.Create(body, MihomoJsonContext.Default.DictionaryStringString), null, DefaultTimeout, ct).ConfigureAwait(false);
        if (!r.Ok) return r.AsUntyped();
        // 只关闭经过该组的连接（旧版 L200-203 关闭所有应用的所有连接）
        await CloseConnectionsThroughAsync(group, ct).ConfigureAwait(false);
        return OperationResult.Success($"「{group}」已切换到「{node}」");
    }

    public async Task<DelayResult> TestDelayAsync(string node, CancellationToken ct = default)
    {
        var path = $"/proxies/{Uri.EscapeDataString(node)}/delay?timeout={DelayTimeoutMs}&url={Uri.EscapeDataString(DelayTestUrl)}";
        var r = await SendCoreAsync(HttpMethod.Get, path, null, TimeSpan.FromMilliseconds(DelayTimeoutMs + 1500), ct).ConfigureAwait(false);
        using var response = r.Response;
        if (response is null) return new DelayResult(null, r.Unreachable ? DelayError.Unreachable : DelayError.Timeout);
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var dto = await ReadJsonAsync(response, MihomoJsonContext.Default.DelayResponse, ct).ConfigureAwait(false);
                return dto is { Delay: > 0 } ? new DelayResult(dto.Delay, null) : new DelayResult(null, DelayError.Other);
            case HttpStatusCode.Unauthorized: return new DelayResult(null, DelayError.Unauthorized);
            case HttpStatusCode.NotFound: return new DelayResult(null, DelayError.NotFound);
            case HttpStatusCode.RequestTimeout:
            case HttpStatusCode.GatewayTimeout:
            case HttpStatusCode.ServiceUnavailable: return new DelayResult(null, DelayError.Timeout);   // mihomo 测速超时返回 408/504/503（需实测具体版本）
            default: return new DelayResult(null, DelayError.Other);
        }
    }

    public async Task<OperationResult<RoutingMode>> GetRoutingModeAsync(CancellationToken ct = default)
    {
        var r = await SendAsync(HttpMethod.Get, "/configs", null, MihomoJsonContext.Default.ConfigsResponse,
            TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        if (!r.Ok) return OperationResult<RoutingMode>.Fail(r.Message);   // 不再在失败时谎报 "rule"（旧版 L266/L275）
        return Enum.TryParse<RoutingMode>(r.Value!.Mode, ignoreCase: true, out var mode)
            ? OperationResult<RoutingMode>.Success(mode)
            : OperationResult<RoutingMode>.Fail($"未知的路由模式：{r.Value.Mode}");
    }

    public async Task<OperationResult> SetRoutingModeAsync(RoutingMode mode, CancellationToken ct = default)
    {
        var body = new Dictionary<string, string> { ["mode"] = mode.ToString().ToLowerInvariant() };
        var r = await SendAsync<object>(HttpMethod.Patch, "/configs",
            JsonContent.Create(body, MihomoJsonContext.Default.DictionaryStringString), null, DefaultTimeout, ct).ConfigureAwait(false);
        return r.AsUntyped();
    }

    public async Task<OperationResult<IReadOnlyList<RuleEntry>>> GetRulesAsync(int maxCount, CancellationToken ct = default)
    {
        var r = await SendAsync(HttpMethod.Get, "/rules", null, MihomoJsonContext.Default.RulesResponse,
            TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        if (!r.Ok) return OperationResult<IReadOnlyList<RuleEntry>>.Fail(r.Message);
        var list = r.Value!.Rules.Take(maxCount)
            .Select((x, i) => new RuleEntry(i, x.Type, x.Payload, x.Proxy))
            .ToList();
        return OperationResult<IReadOnlyList<RuleEntry>>.Success(list);
    }

    public async Task<OperationResult<ConnectionsSnapshot>> GetConnectionsAsync(CancellationToken ct = default)
    {
        var r = await SendAsync(HttpMethod.Get, "/connections", null, MihomoJsonContext.Default.ConnectionsResponse,
            TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        if (!r.Ok) return OperationResult<ConnectionsSnapshot>.Fail(r.Message);
        var dto = r.Value!;
        var views = (dto.Connections ?? []).Select(ToView).ToList();
        return OperationResult<ConnectionsSnapshot>.Success(
            new ConnectionsSnapshot(DateTimeOffset.Now, dto.UploadTotal, dto.DownloadTotal, views));
    }

    public async Task<OperationResult> CloseConnectionAsync(string id, CancellationToken ct = default)
    {
        Guard.NotBlank(id, nameof(id));
        var r = await SendAsync<object>(HttpMethod.Delete, "/connections/" + Uri.EscapeDataString(id), null, null,
            TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        return r.AsUntyped();
    }

    public async Task<OperationResult<int>> CloseConnectionsThroughAsync(string group, CancellationToken ct = default)
    {
        var snapshot = await GetConnectionsAsync(ct).ConfigureAwait(false);
        if (!snapshot.Ok) return OperationResult<int>.Fail(snapshot.Message);
        var targets = snapshot.Value!.Connections.Where(c => c.Chain.Contains(group, StringComparer.Ordinal)).ToList();
        int closed = 0;
        foreach (var c in targets)
        {
            if ((await CloseConnectionAsync(c.Id, ct).ConfigureAwait(false)).Ok) closed++;
        }
        return OperationResult<int>.Success(closed);
    }

    public async Task<OperationResult> CloseAllConnectionsAsync(CancellationToken ct = default)
    {
        var r = await SendAsync<object>(HttpMethod.Delete, "/connections", null, null, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        return r.AsUntyped();
    }

    public async IAsyncEnumerable<TrafficSample> StreamTrafficAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var target = endpoint.Resolve();
        var client = httpFactory.CreateClient(HttpClientNames.Controller);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(target.BaseAddress, "/traffic"));
        if (target.Secret is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Secret);

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(TimeSpan.FromSeconds(3));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();                    // 401 不再被当作 JSON 逐行解析（旧版 L764-832）

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);   // .NET 7+ 支持取消
            if (line is null) yield break;                                     // 内核关闭了流
            if (line.Length == 0) continue;
            var dto = JsonSerializer.Deserialize(line, MihomoJsonContext.Default.TrafficDto);
            if (dto is not null) yield return new TrafficSample(dto.Up, dto.Down);
        }
    }

    // ───────────────────── 内部 ─────────────────────

    private static GroupKind ParseKind(string type) => type switch
    {
        "Selector" => GroupKind.Selector,
        "URLTest" => GroupKind.UrlTest,
        "Fallback" => GroupKind.Fallback,
        "LoadBalance" => GroupKind.LoadBalance,
        _ => GroupKind.Other
    };

    private static ConnectionView ToView(ConnectionDto c)
    {
        var m = c.Metadata;
        var chain = c.Chains ?? [];
        string host = !string.IsNullOrEmpty(m.Host) ? m.Host!
            : !string.IsNullOrEmpty(m.SniffHost) ? m.SniffHost!
            : m.DestinationIp ?? "";
        string rule = string.IsNullOrEmpty(c.RulePayload) ? c.Rule ?? "" : $"{c.Rule}({c.RulePayload})";
        return new ConnectionView(
            c.Id,
            host.ToLowerInvariant(),
            string.IsNullOrEmpty(m.DestinationIp) ? null : m.DestinationIp,
            int.TryParse(m.DestinationPort, out var port) ? port : null,
            (m.Network ?? "").ToUpperInvariant(),
            string.IsNullOrEmpty(m.Process) ? "unknown" : m.Process!,
            string.IsNullOrEmpty(m.ProcessPath) ? null : m.ProcessPath,
            rule,
            chain.Count > 0 ? chain[0] : "",                    // mihomo 的 chains 由内到外：[0] 为实际出站节点
            chain,
            c.Upload,
            c.Download,
            c.Start);
    }

    private readonly record struct RawResult(HttpResponseMessage? Response, bool Unreachable, string Error);

    /// <summary>底层发送：只负责端点解析、认证头、超时；不解析响应。</summary>
    private async Task<RawResult> SendCoreAsync(HttpMethod method, string pathAndQuery, HttpContent? content,
        TimeSpan timeout, CancellationToken ct)
    {
        var target = endpoint.Resolve();
        var client = httpFactory.CreateClient(HttpClientNames.Controller);
        using var request = new HttpRequestMessage(method, new Uri(target.BaseAddress, pathAndQuery)) { Content = content };
        if (target.Secret is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Secret);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            return new RawResult(response, false, "");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new RawResult(null, false, $"控制器响应超时（{timeout.TotalSeconds:F0}s）");
        }
        catch (HttpRequestException ex)
        {
            logger.LogDebug(ex, "控制器不可达：{Method} {Path}", method, pathAndQuery);
            return new RawResult(null, true, "控制器不可达：" + ex.Message);
        }
    }

    private async Task<OperationResult<T>> SendAsync<T>(HttpMethod method, string pathAndQuery, HttpContent? content,
        JsonTypeInfo<T>? typeInfo, TimeSpan timeout, CancellationToken ct)
    {
        var raw = await SendCoreAsync(method, pathAndQuery, content, timeout, ct).ConfigureAwait(false);
        using var response = raw.Response;
        if (response is null) return OperationResult<T>.Fail(raw.Error);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            return OperationResult<T>.Fail("控制器认证失败（密钥不匹配：端口可能被其它 Clash 实例占用）");
        if (!response.IsSuccessStatusCode)
        {
            var text = await SafeReadTextAsync(response, ct).ConfigureAwait(false);
            return OperationResult<T>.Fail($"控制器返回 {(int)response.StatusCode}：{text}");
        }
        if (typeInfo is null) return OperationResult<T>.Success(default!);
        try
        {
            var value = await ReadJsonAsync(response, typeInfo, ct).ConfigureAwait(false);
            return value is null ? OperationResult<T>.Fail("控制器返回空响应") : OperationResult<T>.Success(value);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "控制器响应格式异常：{Path}", pathAndQuery);
            return OperationResult<T>.Fail("控制器响应格式异常：" + ex.Message, ex);
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
            throw new JsonException($"响应过大（{response.Content.Headers.ContentLength} 字节）");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, typeInfo, ct).ConfigureAwait(false);
    }

    private static async Task<string> SafeReadTextAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return text.Length > 300 ? text[..300] : text;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return "(无法读取响应体)";
        }
    }
}
