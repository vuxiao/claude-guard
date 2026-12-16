// src/ClaudeGuard.Elevator/PrivilegedHandler.cs
using System.Text.Json;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Privileged;

namespace ClaudeGuard.Elevator;

internal sealed class PrivilegedHandler(
    MihomoHost coreHost,
    CoreInstaller installer,
    FirewallKillSwitch killSwitch,
    NetworkSettings network)
{
    public async Task<PrivilegedResponse> HandleAsync(PrivilegedRequest req, CancellationToken ct)
    {
        try
        {
            return req.Op switch
            {
                PrivilegedOp.ValidateConfig => FromResult(req.Id,
                    await coreHost.ValidateConfigAsync(Deser<ConfigArgs>(req).Yaml, ct).ConfigureAwait(false)),

                PrivilegedOp.StartCore => FromPayload(req.Id,
                    await coreHost.StartAsync(Deser<ConfigArgs>(req).Yaml, ct).ConfigureAwait(false)),

                PrivilegedOp.StopCore => FromResult(req.Id,
                    await coreHost.StopAsync().ConfigureAwait(false)),

                PrivilegedOp.GetCoreStatus => FromPayload(req.Id,
                    OperationResult<CoreStatus>.Success(coreHost.GetStatus())),

                PrivilegedOp.SetSmartNameResolution => FromPayload(req.Id,
                    network.SetSmartNameResolution(Deser<SmhnrArgs>(req).Value)),

                PrivilegedOp.GetIpv6Bindings => FromPayload(req.Id,
                    network.GetIpv6Bindings()),

                PrivilegedOp.SetIpv6Bindings => FromResult(req.Id,
                    network.SetIpv6Bindings(Deser<Ipv6BindingsArgs>(req).Bindings)),

                PrivilegedOp.FlushDns => FromResult(req.Id,
                    network.FlushDns()),

                PrivilegedOp.StopService => FromResult(req.Id,
                    network.ControlService(Deser<ServiceArgs>(req).ServiceName, start: false)),

                PrivilegedOp.StartService => FromResult(req.Id,
                    network.ControlService(Deser<ServiceArgs>(req).ServiceName, start: true)),

                PrivilegedOp.InstallCoreBinary => FromResult(req.Id,
                    installer.InstallCoreBinary(Deser<InstallCoreArgs>(req).StagedZipPath)),

                PrivilegedOp.InstallDataAsset => FromResult(req.Id,
                    installer.InstallDataAsset(Deser<InstallDataAssetArgs>(req).AssetName, Deser<InstallDataAssetArgs>(req).StagedPath)),

                PrivilegedOp.EnableKillSwitch => FromPayload(req.Id,
                    killSwitch.Enable(Deser<KillSwitchArgs>(req))),

                PrivilegedOp.DisableKillSwitch => FromResult(req.Id,
                    killSwitch.Disable()),

                PrivilegedOp.GetKillSwitchStatus => FromPayload(req.Id,
                    OperationResult<KillSwitchStatus>.Success(killSwitch.GetStatus())),

                PrivilegedOp.ReconcileKillSwitch => FromResult(req.Id,
                    killSwitch.Reconcile()),

                _ => new PrivilegedResponse(req.Id, false, $"未知命令：{req.Op}", null)
            };
        }
        catch (Exception ex)
        {
            return new PrivilegedResponse(req.Id, false, ex.Message, null);
        }
    }

    private static T Deser<T>(PrivilegedRequest req)
    {
        if (req.Args is null) throw new InvalidOperationException($"命令 {req.Op} 缺少参数");
        return req.Args.Value.Deserialize<T>(PrivilegedJson.Options)
               ?? throw new InvalidOperationException($"命令 {req.Op} 参数反序列化为空");
    }

    private static PrivilegedResponse FromResult(Guid id, OperationResult res) =>
        new(id, res.Ok, res.Message, null);

    private static PrivilegedResponse FromPayload<T>(Guid id, OperationResult<T> res) =>
        new(id, res.Ok, res.Message, res.Ok ? JsonSerializer.SerializeToElement(res.Value, PrivilegedJson.Options) : null);
}
