// src/ClaudeGuard.Core/Privileged/PipePrivilegedOperations.cs
using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using ClaudeGuard.Core.Common;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Privileged;

/// <summary>一次请求一条连接：长度前缀 + UTF-8 JSON。简单、无状态、易审计。</summary>
public sealed class PipePrivilegedOperations(ElevatorLauncher launcher, ILogger<PipePrivilegedOperations> logger)
    : IPrivilegedOperations
{
    public Task<OperationResult> ValidateConfigAsync(string yaml, CancellationToken ct = default) =>
        SendAsync(PrivilegedOp.ValidateConfig, new ConfigArgs(yaml), TimeSpan.FromSeconds(20), ct);

    public Task<OperationResult<CoreStatus>> StartCoreAsync(string yaml, CancellationToken ct = default) =>
        SendForPayloadAsync<ConfigArgs, CoreStatus>(PrivilegedOp.StartCore, new ConfigArgs(yaml), TimeSpan.FromSeconds(40), ct);

    public Task<OperationResult> StopCoreAsync(CancellationToken ct = default) =>
        SendAsync<object?>(PrivilegedOp.StopCore, null, TimeSpan.FromSeconds(15), ct, launchIfMissing: false);

    public async Task<CoreStatus> GetCoreStatusAsync(CancellationToken ct = default)
    {
        var r = await SendForPayloadAsync<object?, CoreStatus>(PrivilegedOp.GetCoreStatus, null,
            TimeSpan.FromSeconds(3), ct, launchIfMissing: false).ConfigureAwait(false);
        return r.Ok && r.Value is not null ? r.Value : CoreStatus.Unknown(r.Ok ? null : r.Message);
    }

    public Task<OperationResult<int?>> SetSmartNameResolutionAsync(int? value, CancellationToken ct = default) =>
        SendForPayloadAsync<SmhnrArgs, int?>(PrivilegedOp.SetSmartNameResolution, new SmhnrArgs(value), TimeSpan.FromSeconds(10), ct);

    public Task<OperationResult<IReadOnlyList<AdapterBinding>>> GetIpv6BindingsAsync(CancellationToken ct = default) =>
        SendForPayloadAsync<object?, IReadOnlyList<AdapterBinding>>(PrivilegedOp.GetIpv6Bindings, null, TimeSpan.FromSeconds(20), ct);

    public Task<OperationResult> SetIpv6BindingsAsync(IReadOnlyList<AdapterBinding> bindings, CancellationToken ct = default) =>
        SendAsync(PrivilegedOp.SetIpv6Bindings, new Ipv6BindingsArgs(bindings), TimeSpan.FromSeconds(30), ct);

    public Task<OperationResult> FlushDnsAsync(CancellationToken ct = default) =>
        SendAsync<object?>(PrivilegedOp.FlushDns, null, TimeSpan.FromSeconds(10), ct);

    public Task<OperationResult> StopServiceAsync(string serviceName, CancellationToken ct = default) =>
        SendAsync(PrivilegedOp.StopService, new ServiceArgs(serviceName), TimeSpan.FromSeconds(15), ct);

    public Task<OperationResult> StartServiceAsync(string serviceName, CancellationToken ct = default) =>
        SendAsync(PrivilegedOp.StartService, new ServiceArgs(serviceName), TimeSpan.FromSeconds(15), ct);

    public Task<OperationResult> InstallCoreBinaryAsync(string stagedZipPath, CancellationToken ct = default) =>
        SendAsync(PrivilegedOp.InstallCoreBinary, new InstallCoreArgs(stagedZipPath), TimeSpan.FromSeconds(60), ct);

    public Task<OperationResult> InstallDataAssetAsync(string assetName, string stagedPath, CancellationToken ct = default) =>
        SendAsync(PrivilegedOp.InstallDataAsset, new InstallDataAssetArgs(assetName, stagedPath), TimeSpan.FromSeconds(30), ct);

    public Task<OperationResult<KillSwitchStatus>> EnableKillSwitchAsync(KillSwitchArgs args, CancellationToken ct = default) =>
        SendForPayloadAsync<KillSwitchArgs, KillSwitchStatus>(PrivilegedOp.EnableKillSwitch, args, TimeSpan.FromSeconds(20), ct);

    public Task<OperationResult> DisableKillSwitchAsync(CancellationToken ct = default) =>
        SendAsync<object?>(PrivilegedOp.DisableKillSwitch, null, TimeSpan.FromSeconds(20), ct);

    public async Task<KillSwitchStatus?> GetKillSwitchStatusAsync(CancellationToken ct = default)
    {
        var r = await SendForPayloadAsync<object?, KillSwitchStatus>(PrivilegedOp.GetKillSwitchStatus, null,
            TimeSpan.FromSeconds(5), ct, launchIfMissing: false).ConfigureAwait(false);
        return r.Ok ? r.Value : null;
    }

    public Task<OperationResult> ReconcileKillSwitchAsync(CancellationToken ct = default) =>
        SendAsync<object?>(PrivilegedOp.ReconcileKillSwitch, null, TimeSpan.FromSeconds(20), ct, launchIfMissing: false);

    private async Task<OperationResult> SendAsync<TArgs>(PrivilegedOp op, TArgs args, TimeSpan timeout,
        CancellationToken ct, bool launchIfMissing = true)
    {
        var r = await SendForPayloadAsync<TArgs, JsonElement?>(op, args, timeout, ct, launchIfMissing).ConfigureAwait(false);
        return new OperationResult(r.Ok, r.Message, r.Error);
    }

    private async Task<OperationResult<TResult>> SendForPayloadAsync<TArgs, TResult>(
        PrivilegedOp op, TArgs args, TimeSpan timeout, CancellationToken ct, bool launchIfMissing = true)
    {
        if (launchIfMissing)
        {
            var ensured = await launcher.EnsureRunningAsync(ct).ConfigureAwait(false);
            if (!ensured.Ok) return OperationResult<TResult>.Fail(ensured.Message);
        }
        else if (!await ElevatorLauncher.IsReachableAsync(ct).ConfigureAwait(false))
        {
            return OperationResult<TResult>.Fail("提权助手未运行");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", Brand.ElevatorPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(cts.Token).ConfigureAwait(false);

            JsonElement? argElement = args is null ? null : JsonSerializer.SerializeToElement(args, PrivilegedJson.Options);
            var request = new PrivilegedRequest(Guid.NewGuid(), op, argElement);
            await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(request, PrivilegedJson.Options), cts.Token).ConfigureAwait(false);

            var frame = await ReadFrameAsync(pipe, cts.Token).ConfigureAwait(false);
            var response = JsonSerializer.Deserialize<PrivilegedResponse>(frame, PrivilegedJson.Options)
                           ?? throw new InvalidDataException("提权助手返回空响应");
            if (response.Id != request.Id) throw new InvalidDataException("提权助手响应 ID 不匹配");

            TResult? value = default;
            if (response.Payload is { } p && p.ValueKind != JsonValueKind.Null)
                value = p.Deserialize<TResult>(PrivilegedJson.Options);
            return response.Ok
                ? OperationResult<TResult>.Success(value!, response.Message)
                : new OperationResult<TResult>(false, response.Message, value);   // 失败时也携带载荷（例如 CoreStatus.RecentOutput）
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return OperationResult<TResult>.Fail($"提权操作 {op} 超时（{timeout.TotalSeconds:F0}s）");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "提权操作 {Op} 通信失败", op);
            return OperationResult<TResult>.Fail($"与提权助手通信失败：{ex.Message}", ex);
        }
    }

    internal static async Task WriteFrameAsync(Stream s, byte[] payload, CancellationToken ct)
    {
        if (payload.Length > PrivilegedJson.MaxMessageBytes) throw new InvalidDataException("消息过大");
        var len = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(len, payload.Length);
        await s.WriteAsync(len, ct).ConfigureAwait(false);
        await s.WriteAsync(payload, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<byte[]> ReadFrameAsync(Stream s, CancellationToken ct)
    {
        var len = new byte[4];
        await s.ReadExactlyAsync(len, ct).ConfigureAwait(false);
        int n = BinaryPrimitives.ReadInt32LittleEndian(len);
        if (n <= 0 || n > PrivilegedJson.MaxMessageBytes) throw new InvalidDataException($"非法帧长度 {n}");
        var buf = new byte[n];
        await s.ReadExactlyAsync(buf, ct).ConfigureAwait(false);
        return buf;
    }
}
