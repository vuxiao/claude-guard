// src/ClaudeGuard.Elevator/NetworkSettings.cs
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Privileged;
using Microsoft.Win32;

namespace ClaudeGuard.Elevator;

internal sealed class NetworkSettings
{
    private const string DnsPolicyRegPath = @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient";
    private const string SmhnrValueName = "DisableSmartNameResolution";

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern uint DnsFlushResolverCache();

    public OperationResult<int?> SetSmartNameResolution(int? value)
    {
        try
        {
            int? previous = null;
            using (var readKey = Registry.LocalMachine.OpenSubKey(DnsPolicyRegPath, false))
            {
                if (readKey?.GetValue(SmhnrValueName) is object v)
                    previous = Convert.ToInt32(v);
            }

            using var writeKey = Registry.LocalMachine.CreateSubKey(DnsPolicyRegPath, true);
            if (writeKey is null) return OperationResult<int?>.Fail("无法打开 DNSClient 策略注册表项");

            if (value.HasValue)
                writeKey.SetValue(SmhnrValueName, value.Value, RegistryValueKind.DWord);
            else
                writeKey.DeleteValue(SmhnrValueName, throwOnMissingValue: false);

            DnsFlushResolverCache();
            return OperationResult<int?>.Success(previous);
        }
        catch (Exception ex) { return OperationResult<int?>.Fail("设置 SMHNR 失败：" + ex.Message, ex); }
    }

    public OperationResult<IReadOnlyList<AdapterBinding>> GetIpv6Bindings()
    {
        try
        {
            var result = new List<AdapterBinding>();
            var physMap = new Dictionary<string, (Guid Guid, string Name)>(StringComparer.OrdinalIgnoreCase);

            using (var adapterSearcher = new ManagementObjectSearcher(@"root\StandardCimv2",
                       "SELECT Name, InterfaceGuid, HardwareInterface FROM MSFT_NetAdapter WHERE HardwareInterface = True"))
            {
                foreach (ManagementObject obj in adapterSearcher.Get())
                {
                    using (obj)
                    {
                        var name = obj["Name"]?.ToString();
                        var guidStr = obj["InterfaceGuid"]?.ToString();
                        if (!string.IsNullOrEmpty(name) && Guid.TryParse(guidStr, out var g))
                            physMap[name] = (g, name);
                    }
                }
            }

            using (var bindSearcher = new ManagementObjectSearcher(@"root\StandardCimv2",
                       "SELECT Name, Enabled FROM MSFT_NetAdapterBindingSettingData WHERE ComponentID = 'ms_tcpip6'"))
            {
                foreach (ManagementObject obj in bindSearcher.Get())
                {
                    using (obj)
                    {
                        var name = obj["Name"]?.ToString();
                        if (name is null || !physMap.TryGetValue(name, out var info)) continue;
                        bool enabled = obj["Enabled"] is bool b && b;
                        result.Add(new AdapterBinding(info.Guid, info.Name, enabled));
                    }
                }
            }
            return OperationResult<IReadOnlyList<AdapterBinding>>.Success(result);
        }
        catch (Exception ex) { return OperationResult<IReadOnlyList<AdapterBinding>>.Fail("读取物理网卡 IPv6 绑定失败：" + ex.Message, ex); }
    }

    public OperationResult SetIpv6Bindings(IReadOnlyList<AdapterBinding> bindings)
    {
        try
        {
            var guidToName = new Dictionary<Guid, string>();
            using (var adapterSearcher = new ManagementObjectSearcher(@"root\StandardCimv2",
                       "SELECT Name, InterfaceGuid FROM MSFT_NetAdapter WHERE HardwareInterface = True"))
            {
                foreach (ManagementObject obj in adapterSearcher.Get())
                {
                    using (obj)
                    {
                        var name = obj["Name"]?.ToString();
                        if (!string.IsNullOrEmpty(name) && Guid.TryParse(obj["InterfaceGuid"]?.ToString(), out var g))
                            guidToName[g] = name;
                    }
                }
            }

            var targetByName = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in bindings)
            {
                if (guidToName.TryGetValue(b.InterfaceGuid, out var name))
                    targetByName[name] = b.Ipv6Enabled;
            }

            using (var bindSearcher = new ManagementObjectSearcher(@"root\StandardCimv2",
                       "SELECT * FROM MSFT_NetAdapterBindingSettingData WHERE ComponentID = 'ms_tcpip6'"))
            {
                foreach (ManagementObject obj in bindSearcher.Get())
                {
                    using (obj)
                    {
                        var name = obj["Name"]?.ToString();
                        if (name is null || !targetByName.TryGetValue(name, out var wantEnabled)) continue;
                        bool current = obj["Enabled"] is bool cb && cb;
                        if (current == wantEnabled) continue;
                        obj.InvokeMethod(wantEnabled ? "Enable" : "Disable", null);
                    }
                }
            }
            DnsFlushResolverCache();
            return OperationResult.Success("物理网卡 IPv6 绑定已更新");
        }
        catch (Exception ex) { return OperationResult.Fail("修改 IPv6 绑定失败：" + ex.Message, ex); }
    }

    public OperationResult FlushDns()
    {
        uint r = DnsFlushResolverCache();
        return r != 0 ? OperationResult.Success("DNS 缓存已刷新") : OperationResult.Fail("DnsFlushResolverCache 返回失败");
    }

    public OperationResult ControlService(string serviceName, bool start)
    {
        if (!PrivilegedJson.AllowedServices.Contains(serviceName))
            return OperationResult.Fail($"安全策略拒绝操作非白名单服务：{serviceName}");
        try
        {
            using var sc = new ServiceController(serviceName);
            if (start)
            {
                if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
                    return OperationResult.Success();
                if (string.Equals(serviceName, "clash_verge_service", StringComparison.OrdinalIgnoreCase))
                    SetClashVergeDesiredCoreStopped();
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
            }
            else
            {
                if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
                    return OperationResult.Success("already-stopped");
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                if (string.Equals(serviceName, "clash_verge_service", StringComparison.OrdinalIgnoreCase))
                    SetClashVergeDesiredCoreStopped();
                return OperationResult.Success("stopped");
            }
            return OperationResult.Success();
        }
        catch (InvalidOperationException) { return OperationResult.Success("服务不存在，已跳过"); }
        catch (Exception ex) { return OperationResult.Fail($"操作服务 {serviceName} 失败：{ex.Message}", ex); }
    }

    /// <summary>
    /// 将 Clash Verge Service 的 desired-state.json 中 core_should_be_running 置为 false（无 BOM UTF-8）。
    /// 这样 clash_verge_service 启动后进入纯空闲待命状态（不自启 verge-mihomo、不占 7897 端口），
    /// 同时保留 IPC 管道就绪，用户下次打开 Clash Verge GUI 时可直接以正常服务模式启动，无需手动重启服务或降级备用模式。
    /// </summary>
    private static void SetClashVergeDesiredCoreStopped()
    {
        try
        {
            var usersRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "clash-verge-service", "users");
            if (!Directory.Exists(usersRoot)) return;

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

            foreach (var stateFile in Directory.EnumerateFiles(usersRoot, "desired-state.json", SearchOption.AllDirectories))
            {
                try
                {
                    var raw = File.ReadAllText(stateFile, Encoding.UTF8).TrimStart('\uFEFF');
                    if (JsonNode.Parse(raw) is not JsonObject obj) continue;
                    obj["core_should_be_running"] = false;
                    var updated = obj.ToJsonString(jsonOpts);
                    var tmp = stateFile + ".cg-tmp";
                    File.WriteAllText(tmp, updated, utf8NoBom);
                    File.Move(tmp, stateFile, overwrite: true);
                }
                catch { /* 单个用户目录异常不影响服务控制 */ }
            }
        }
        catch { /* 忽略目录访问异常 */ }
    }
}
