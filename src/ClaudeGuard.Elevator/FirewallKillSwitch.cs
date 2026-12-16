// src/ClaudeGuard.Elevator/FirewallKillSwitch.cs
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Privileged;

namespace ClaudeGuard.Elevator;

/// <summary>
/// 基于 COM INetFwPolicy2（HNetCfg.FwPolicy2）的防火墙断网锁（第 15.2 节）：
/// 零 netsh 进程启动、按 Grouping 分组原子管理、真实检测各 Profile 防火墙开启状态。
/// </summary>
internal sealed class FirewallKillSwitch
{
    private const string BlockedPublicIpv4 =
        "0.0.0.0-9.255.255.255,11.0.0.0-126.255.255.255,128.0.0.0-172.15.255.255," +
        "172.32.0.0-192.167.255.255,192.169.0.0-198.17.255.255,198.20.0.0-223.255.255.255";
    private const string BlockedGlobalIpv6 = "2000::/3";

    private const int NetFwRuleDirOut = 2;
    private const int NetFwActionBlock = 0;
    private const int NetFwProfile2All = 0x7FFFFFFF;
    private const int NetFwIpProtocolAny = 256;

    public OperationResult<KillSwitchStatus> Enable(KillSwitchArgs args) => RunOnSta(() =>
    {
        if (args.ProgramPaths.Count > PrivilegedJson.MaxKillSwitchPrograms)
            return OperationResult<KillSwitchStatus>.Fail("锁定程序数量超过上限");

        var validPrograms = new List<string>();
        var problems = new List<string>();
        foreach (var raw in args.ProgramPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith(@"\\", StringComparison.Ordinal) ||
                !Path.IsPathRooted(raw) || !raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.Exists(raw)) validPrograms.Add(Path.GetFullPath(raw));
            else problems.Add($"目标不存在：{Path.GetFileName(raw)}");
        }

        TryEnsureFirewallServiceRunning();
        dynamic policy = CreatePolicy();
        RemoveGroupRules(policy);

        if (validPrograms.Count == 0)
            return OperationResult<KillSwitchStatus>.Fail("未找到任何可锁定的 Claude 可执行文件");

        var addedNames = new List<string>();
        try
        {
            foreach (var exe in validPrograms)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(exe.ToLowerInvariant())))[..8];
                AddBlockRule(policy, $"{Brand.KillSwitchRuleGroup}:{hash}:v4", exe, BlockedPublicIpv4);
                addedNames.Add($"{Brand.KillSwitchRuleGroup}:{hash}:v4");
                AddBlockRule(policy, $"{Brand.KillSwitchRuleGroup}:{hash}:v6", exe, BlockedGlobalIpv6);
                addedNames.Add($"{Brand.KillSwitchRuleGroup}:{hash}:v6");
            }
        }
        catch (Exception ex)
        {
            // 原子回滚：不留半套规则
            foreach (var n in addedNames) { try { policy.Rules.Remove(n); } catch { } }
            return OperationResult<KillSwitchStatus>.Fail("写入防火墙规则失败：" + ex.Message, ex);
        }

        // 若系统防火墙当前处于关闭状态，一键自动尝试开启各网络配置文件（被组策略或精简系统禁止时优雅降级为哨兵急停）
        try
        {
            foreach (int p in new[] { 1, 2, 4 })
            {
                if (!(bool)policy.FirewallEnabled[p])
                    policy.FirewallEnabled[p] = true;
            }
        }
        catch { /* 组策略托管或精简系统：保留规则，由 ReadStatusInternal 如实上报并交由哨兵兜底 */ }

        var status = ReadStatusInternal(policy, problems);
        return OperationResult<KillSwitchStatus>.Success(status);
    });

    private static void TryEnsureFirewallServiceRunning()
    {
        try
        {
            using var svc = new ServiceController("MpsSvc");
            if (svc.Status == ServiceControllerStatus.Stopped)
            {
                svc.Start();
                svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
            }
        }
        catch { /* 精简系统已删除 MpsSvc 或受限：非致命，交由上层优雅降级 */ }
    }

    public OperationResult Disable() => RunOnSta(() =>
    {
        TryEnsureFirewallServiceRunning();
        dynamic policy = CreatePolicy();
        RemoveGroupRules(policy);
        return OperationResult.Success("防火墙断网锁规则已全部清除");
    });

    public KillSwitchStatus GetStatus() => RunOnSta(() =>
    {
        dynamic policy = CreatePolicy();
        return ReadStatusInternal(policy, new List<string>());
    });

    public OperationResult Reconcile() => RunOnSta(() =>
    {
        dynamic policy = CreatePolicy();
        var toRemove = new List<string>();
        foreach (dynamic rule in policy.Rules)
        {
            if (!string.Equals((string?)rule.Grouping, Brand.KillSwitchRuleGroup, StringComparison.Ordinal)) continue;
            string? app = rule.ApplicationName;
            if (string.IsNullOrEmpty(app) || !File.Exists(app))
                toRemove.Add((string)rule.Name);
        }
        foreach (var name in toRemove) { try { policy.Rules.Remove(name); } catch { } }
        return OperationResult.Success(toRemove.Count > 0 ? $"已清理 {toRemove.Count} 条失效断网锁规则" : "断网锁规则状态正常");
    });

    private static KillSwitchStatus ReadStatusInternal(dynamic policy, List<string> extraProblems)
    {
        var problems = new List<string>(extraProblems);
        var programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int ruleCount = 0;

        foreach (dynamic rule in policy.Rules)
        {
            if (!string.Equals((string?)rule.Grouping, Brand.KillSwitchRuleGroup, StringComparison.Ordinal)) continue;
            ruleCount++;
            string? app = rule.ApplicationName;
            if (!string.IsNullOrEmpty(app))
            {
                programs.Add(app);
                if (!File.Exists(app)) problems.Add($"规则指向的旧版本已不存在：{Path.GetFileName(app)}");
            }
        }

        if (ruleCount == 0)
            return new KillSwitchStatus(KillSwitchState.Disabled, 0, [], problems);

        int activeProfiles = (int)policy.CurrentProfileTypes;
        bool anyEnabled = false;
        foreach (int p in new[] { 1, 2, 4 })
        {
            if ((activeProfiles & p) != 0 && (bool)policy.FirewallEnabled[p])
                anyEnabled = true;
        }

        if (!anyEnabled)
        {
            problems.Add("Windows Defender 防火墙在当前网络配置文件下已关闭，断网锁规则不生效");
            return new KillSwitchStatus(KillSwitchState.FirewallDisabled, ruleCount, programs.ToList(), problems);
        }

        var state = problems.Count > 0 ? KillSwitchState.Degraded : KillSwitchState.Armed;
        return new KillSwitchStatus(state, ruleCount, programs.ToList(), problems);
    }

    private static dynamic CreatePolicy()
    {
        var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2")
                   ?? throw new InvalidOperationException("系统缺少 HNetCfg.FwPolicy2 COM 组件");
        return Activator.CreateInstance(type)!;
    }

    private static void AddBlockRule(dynamic policy, string name, string exePath, string remoteAddresses)
    {
        var ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule")
                       ?? throw new InvalidOperationException("系统缺少 HNetCfg.FWRule COM 组件");
        dynamic rule = Activator.CreateInstance(ruleType)!;
        rule.Name = name;
        rule.Grouping = Brand.KillSwitchRuleGroup;
        rule.Description = "Claude Guard Kill-Switch outbound public IP block";
        rule.Direction = NetFwRuleDirOut;
        rule.Action = NetFwActionBlock;
        rule.ApplicationName = exePath;
        rule.RemoteAddresses = remoteAddresses;
        rule.Profiles = NetFwProfile2All;
        rule.Protocol = NetFwIpProtocolAny;
        rule.Enabled = true;
        policy.Rules.Add(rule);
    }

    private static void RemoveGroupRules(dynamic policy)
    {
        var names = new List<string>();
        foreach (dynamic rule in policy.Rules)
        {
            var name = (string?)rule.Name;
            if (string.Equals((string?)rule.Grouping, Brand.KillSwitchRuleGroup, StringComparison.Ordinal)
                || (name is not null && name.StartsWith("ClaudeGuard_KernelKillSwitch_", StringComparison.OrdinalIgnoreCase)))
            {
                if (!string.IsNullOrEmpty(name)) names.Add(name);
            }
        }
        foreach (var n in names) { try { policy.Rules.Remove(n); } catch { } }
    }

    private static T RunOnSta<T>(Func<T> func)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return func();
        T? result = default;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
        return result!;
    }
}
