// src/ClaudeGuard.Core/Mihomo/MihomoDtos.cs
using System.Text.Json.Serialization;

namespace ClaudeGuard.Core.Mihomo;

// ───── 控制器原始响应（只声明用到的字段；未知字段忽略）─────

public sealed record ProxiesResponse(
    [property: JsonPropertyName("proxies")] Dictionary<string, ProxyDto> Proxies);

public sealed record ProxyDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("now")] string? Now,
    [property: JsonPropertyName("all")] IReadOnlyList<string>? All,
    [property: JsonPropertyName("history")] IReadOnlyList<DelayHistoryDto>? History);

public sealed record DelayHistoryDto(
    [property: JsonPropertyName("time")] DateTimeOffset Time,
    [property: JsonPropertyName("delay")] int Delay);

public sealed record DelayResponse([property: JsonPropertyName("delay")] int Delay);

public sealed record ConfigsResponse([property: JsonPropertyName("mode")] string Mode);

public sealed record VersionResponse(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("meta")] bool Meta);

public sealed record TrafficDto(
    [property: JsonPropertyName("up")] long Up,
    [property: JsonPropertyName("down")] long Down);

public sealed record RulesResponse([property: JsonPropertyName("rules")] IReadOnlyList<RuleDto> Rules);

public sealed record RuleDto(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("payload")] string Payload,
    [property: JsonPropertyName("proxy")] string Proxy);

public sealed record ConnectionsResponse(
    [property: JsonPropertyName("downloadTotal")] long DownloadTotal,
    [property: JsonPropertyName("uploadTotal")] long UploadTotal,
    [property: JsonPropertyName("connections")] IReadOnlyList<ConnectionDto>? Connections);

public sealed record ConnectionDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("metadata")] ConnectionMetadataDto Metadata,
    [property: JsonPropertyName("upload")] long Upload,
    [property: JsonPropertyName("download")] long Download,
    [property: JsonPropertyName("start")] DateTimeOffset Start,
    [property: JsonPropertyName("chains")] IReadOnlyList<string>? Chains,
    [property: JsonPropertyName("rule")] string? Rule,
    [property: JsonPropertyName("rulePayload")] string? RulePayload);

public sealed record ConnectionMetadataDto(
    [property: JsonPropertyName("network")] string? Network,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("sourceIP")] string? SourceIp,
    [property: JsonPropertyName("destinationIP")] string? DestinationIp,
    [property: JsonPropertyName("destinationPort")] string? DestinationPort,
    [property: JsonPropertyName("host")] string? Host,
    [property: JsonPropertyName("sniffHost")] string? SniffHost,
    [property: JsonPropertyName("process")] string? Process,
    [property: JsonPropertyName("processPath")] string? ProcessPath);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(ProxiesResponse))]
[JsonSerializable(typeof(DelayResponse))]
[JsonSerializable(typeof(ConfigsResponse))]
[JsonSerializable(typeof(VersionResponse))]
[JsonSerializable(typeof(TrafficDto))]
[JsonSerializable(typeof(RulesResponse))]
[JsonSerializable(typeof(ConnectionsResponse))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class MihomoJsonContext : JsonSerializerContext;

// ───── 面向业务层的模型 ─────

public enum GroupKind { Selector, UrlTest, Fallback, LoadBalance, Other }

public sealed record ProxyNodeInfo(string Name, string Type, int? LastDelayMs, bool IsSelected);

public sealed record ProxyGroupInfo(string Name, GroupKind Kind, string? Current, IReadOnlyList<ProxyNodeInfo> Nodes, bool IsOwnedByClaudeGuard)
{
    public bool IsSelectable => Kind == GroupKind.Selector;
}

public enum DelayError { Timeout, Unauthorized, NotFound, Unreachable, Other }

public sealed record DelayResult(int? Milliseconds, DelayError? Error)
{
    public bool Ok => Milliseconds.HasValue;
}

public sealed record RuleEntry(int Index, string Type, string Payload, string Target);

public sealed record ConnectionView(
    string Id,
    string Host,
    string? DestinationIp,
    int? DestinationPort,
    string Network,
    string ProcessName,
    string? ProcessPath,
    string Rule,
    string ExitNode,
    IReadOnlyList<string> Chain,
    long UploadBytes,
    long DownloadBytes,
    DateTimeOffset Start)
{
    public bool IsDirect => Chain.Any(c => c.Equals("DIRECT", StringComparison.OrdinalIgnoreCase));
    public bool IsReject => Chain.Any(c => c.StartsWith("REJECT", StringComparison.OrdinalIgnoreCase));
}

public sealed record ConnectionsSnapshot(DateTimeOffset CapturedAt, long UploadTotal, long DownloadTotal, IReadOnlyList<ConnectionView> Connections);
