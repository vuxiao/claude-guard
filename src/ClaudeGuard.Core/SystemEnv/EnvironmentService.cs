// src/ClaudeGuard.Core/SystemEnv/EnvironmentService.cs
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace ClaudeGuard.Core.SystemEnv;

public sealed class EnvironmentService(
    IPrivilegedOperations privileged,
    ICoreService core,
    IAccountService accounts,
    IAppPaths paths,
    ClaudeInstallLocator locator,
    ClaudeClientConfig claudeConfig,
    RegionalSettings regional,
    EnvironmentSnapshotStore snapshots,
    TimeProvider clock,
    ILogger<EnvironmentService> logger) : IEnvironmentService
{
    private const string DnsPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient";
    private const string SmhnrValue = "DisableSmartNameResolution";
    private const string NoProxyList = "localhost,127.0.0.1,::1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,169.254.0.0/16,.local";

    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile bool busy;

    public bool HasPendingRestore => snapshots.Exists;
    public bool IsBusy => busy;
    public event EventHandler? StateChanged;

    // ───────────────────────── 状态 ─────────────────────────

    public async Task<EnvironmentStatus> InspectAsync(CancellationToken ct = default)
    {
        var tz = RegionalSettings.CurrentTimeZoneId();
        var locale = RegionalSettings.CurrentUserLocaleName();
        var ipv6 = await Task.Run(() => NetUtil.GetGlobalIpv6Addresses().Count > 0, ct).ConfigureAwait(false);
        var mode = await core.RefreshModeAsync(ct).ConfigureAwait(false);
        var ks = await privileged.GetKillSwitchStatusAsync(ct).ConfigureAwait(false);   // launchIfMissing:false，不弹 UAC
        return new EnvironmentStatus(
            tz, tz.Equals(Brand.TargetTimeZoneId, StringComparison.OrdinalIgnoreCase),
            locale, locale.Equals(Brand.TargetCulture, StringComparison.OrdinalIgnoreCase),
            ReadSmhnrPolicy(), ipv6, WinInetProxy.IsEnabled(), mode, ks, HasPendingRestore);
    }

    /// <summary>HKLM 策略键对普通用户可读。</summary>
    private static int? ReadSmhnrPolicy()
    {
        using var key = Registry.LocalMachine.OpenSubKey(DnsPolicyKey, writable: false);
        return key?.GetValue(SmhnrValue) is int v ? v : null;
    }

    // ───────────────────────── 接管 ─────────────────────────

    public async Task<StepReport> TakeOverAsync(TakeoverOptions options, IProgress<StepResult>? progress = null, CancellationToken ct = default)
    {
        var report = new StepReport();
        if (!await gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            report.Abort("接管", "另一个接管 / 还原操作正在进行");
            return report;
        }
        busy = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            void Report(StepResult r) => progress?.Report(r);

            // 0. 快照：已有未还原快照时沿用（它记录的才是"接管前"的原始状态）；失败即中止（修复 BUG-11）
            var loaded = await snapshots.LoadAsync(ct).ConfigureAwait(false);
            if (loaded.State == SnapshotLoadState.Tampered)
            {
                report.Abort("系统快照", $"上次的环境快照校验失败（已隔离为 {Path.GetFileName(loaded.QuarantinedTo)}）。请先执行一次还原并手动检查时区 / 区域后再接管。");
                Report(report.Steps[^1]);
                return report;
            }
            EnvironmentSnapshot snap;
            if (loaded.Snapshot is { } existing)
            {
                snap = existing;
                Report(report.Add("系统快照", StepStatus.Ok, $"沿用 {existing.SavedAt:yyyy-MM-dd HH:mm} 的接管前快照"));
            }
            else
            {
                var captured = await CaptureSnapshotAsync(ct).ConfigureAwait(false);
                if (!captured.Ok)
                {
                    report.Abort("系统快照", "无法记录当前系统设置，已停止接管以免无法还原：" + captured.Message);
                    Report(report.Steps[^1]);
                    return report;
                }
                snap = captured.Value!;
                await snapshots.SaveAsync(snap, ct).ConfigureAwait(false);
                Report(report.Add("系统快照", StepStatus.Ok, "已记录接管前的系统设置"));
            }

            // 1. VPN：失败即中止，不改动任何系统设置（修复 SEC-17）
            var start = await core.StartAsync(options.TakeOverExternalClash, ct).ConfigureAwait(false);
            if (!start.Ok)
            {
                report.Abort("连接 VPN", start.Message);
                Report(report.Steps[^1]);
                if (snap.Applied.Count == 0) snapshots.Delete();   // 什么都没改，不留快照
                return report;
            }
            snap = snap.With(TakeoverItem.Core) with
            {
                StoppedServices = snap.StoppedServices.Union(core.StoppedExternalServices).ToList()
            };
            if (core.StoppedExternalServices.Count > 0) snap = snap.With(TakeoverItem.ExternalServices);
            await snapshots.SaveAsync(snap, ct).ConfigureAwait(false);
            Report(report.Add("连接 VPN", StepStatus.Ok, start.Value switch
            {
                StartOutcome.ReusedExternal => "已复用外部 Clash 内核",
                StartOutcome.AlreadyRunning => "内置内核已在运行",
                _ => "内置内核已启动"
            }));

            // 2. 断网锁：紧随 VPN（原实现放在最后，见 11.1 L240 ⑩）
            if (options.EnableKillSwitch)
            {
                var targets = locator.FindKillSwitchPrograms(options.IncludeClaudeCodeInKillSwitch);
                if (targets.Count == 0)
                {
                    Report(report.Add("断网锁", StepStatus.Warning, "未找到 Claude 程序，断网锁未启用"));
                }
                else
                {
                    var ks = await privileged.EnableKillSwitchAsync(new KillSwitchArgs(targets, options.IncludeClaudeCodeInKillSwitch), ct).ConfigureAwait(false);
                    if (ks.Ok)
                    {
                        snap = snap.With(TakeoverItem.KillSwitch);
                        await snapshots.SaveAsync(snap, ct).ConfigureAwait(false);
                        Report(report.Add("断网锁", ks.Value!.State == KillSwitchState.Armed ? StepStatus.Ok : StepStatus.Warning,
                            ks.Value.State switch
                            {
                                KillSwitchState.Armed => $"已为 {ks.Value.ProtectedPrograms.Count} 个程序启用（{ks.Value.RuleCount} 条规则）",
                                KillSwitchState.FirewallDisabled => "Windows 防火墙处于关闭状态，规则不会生效",
                                _ => "部分规则未生效：" + string.Join("；", ks.Value.Problems)
                            }));
                    }
                    else
                    {
                        Report(report.Add("断网锁", StepStatus.Warning, "启用失败：" + ks.Message));
                    }
                }
            }
            else
            {
                Report(report.Add("断网锁", StepStatus.Skipped, "已按设置跳过"));
            }

            // 3. SMHNR（Elevator，类型化参数）
            var smhnr = await privileged.SetSmartNameResolutionAsync(1, ct).ConfigureAwait(false);
            if (smhnr.Ok) snap = await MarkAsync(snap, TakeoverItem.Smhnr, ct).ConfigureAwait(false);
            Report(report.Add("禁用多网卡并发 DNS", smhnr.AsUntyped(), "DisableSmartNameResolution=1", StepStatus.Warning));

            // 4. 物理网卡 IPv6（按 InterfaceGuid，不拼脚本）
            var toDisable = snap.Ipv6Bindings.Where(b => b.Ipv6Enabled).Select(b => b with { Ipv6Enabled = false }).ToList();
            if (toDisable.Count == 0)
            {
                Report(report.Add("关闭物理网卡 IPv6", StepStatus.Skipped, "没有启用 IPv6 的物理网卡"));
            }
            else
            {
                var v6 = await privileged.SetIpv6BindingsAsync(toDisable, ct).ConfigureAwait(false);
                if (v6.Ok) snap = await MarkAsync(snap, TakeoverItem.Ipv6Bindings, ct).ConfigureAwait(false);
                Report(report.Add("关闭物理网卡 IPv6", v6, $"已关闭 {toDisable.Count} 块网卡的 IPv6 绑定", StepStatus.Warning));
            }

            // 5. DNS 缓存
            Report(report.Add("刷新 DNS 缓存", await privileged.FlushDnsAsync(ct).ConfigureAwait(false), "已刷新", StepStatus.Warning));

            var targetTzId = !string.IsNullOrWhiteSpace(options.TargetTimeZoneId) ? options.TargetTimeZoneId : Brand.TargetTimeZoneId;
            var targetIanaTz = !string.IsNullOrWhiteSpace(options.TargetIanaTimeZone) ? options.TargetIanaTimeZone : Brand.TargetIanaTimeZone;
            var targetCulture = !string.IsNullOrWhiteSpace(options.TargetCulture) ? options.TargetCulture : Brand.TargetCulture;

            // 6. 时区（用户态：按出口 IP 智能对齐）
            var tz = await regional.SetTimeZoneAsync(targetTzId, ct).ConfigureAwait(false);
            if (tz.Ok) snap = await MarkAsync(snap, TakeoverItem.TimeZone, ct).ConfigureAwait(false);
            Report(report.Add("系统时区", tz, "", StepStatus.Failed));

            // 7. 区域（用户态 HKCU：按出口 IP 智能对齐）
            var culture = await regional.SetUserCultureAsync(targetCulture, ct).ConfigureAwait(false);
            if (culture.Ok) snap = await MarkAsync(snap, TakeoverItem.Culture, ct).ConfigureAwait(false);
            Report(report.Add("用户区域", culture, "", StepStatus.Warning));

            // 8. WinINET：只有内置 TUN 承载全部流量时才关闭系统代理（修复 SEC-17 后半）
            if (core.Mode == VpnRuntimeMode.BuiltInCore && snap.WinInetProxyEnabled)
            {
                var wi = WinInetProxy.SetEnabled(false);
                if (wi.Ok) snap = await MarkAsync(snap, TakeoverItem.WinInetProxy, ct).ConfigureAwait(false);
                Report(report.Add("系统代理开关", wi, "", StepStatus.Warning));
            }
            else
            {
                Report(report.Add("系统代理开关", StepStatus.Skipped,
                    core.Mode == VpnRuntimeMode.ExternalClash ? "复用外部 Clash：保持系统代理原状" : "原本未开启"));
            }

            // 9. 终端环境变量：默认仅同步 TZ 并清理残留代理变量（L3 TUN 透明接管无需全局 HTTP_PROXY/ALL_PROXY，避免国内软件受影响）
            if (options.SyncUserEnvProxy && core.ActiveProxyEndpoint is { } ep)
            {
                if (!await NetUtil.IsPortOpenAsync(ep.Host, ep.Port, TimeSpan.FromSeconds(1), ct).ConfigureAwait(false))
                {
                    Report(report.Add("终端代理变量", StepStatus.Warning, $"代理端口 {ep.Port} 未在监听，未写入"));
                }
                else
                {
                    var env = UserEnvironment.Apply(new Dictionary<string, string?>
                    {
                        ["HTTP_PROXY"] = ep.HttpUri, ["HTTPS_PROXY"] = ep.HttpUri, ["ALL_PROXY"] = ep.Socks5Uri, ["NO_PROXY"] = NoProxyList,
                        ["http_proxy"] = ep.HttpUri, ["https_proxy"] = ep.HttpUri, ["all_proxy"] = ep.Socks5Uri, ["no_proxy"] = NoProxyList,
                        ["TZ"] = targetIanaTz
                    });
                    if (env.Ok) snap = await MarkAsync(snap, TakeoverItem.UserEnvironment, ct).ConfigureAwait(false);
                    Report(report.Add("终端代理变量", env, "", StepStatus.Warning));
                }
            }
            else
            {
                var env = UserEnvironment.Apply(new Dictionary<string, string?>
                {
                    ["HTTP_PROXY"] = null, ["HTTPS_PROXY"] = null, ["ALL_PROXY"] = null, ["NO_PROXY"] = null,
                    ["http_proxy"] = null, ["https_proxy"] = null, ["all_proxy"] = null, ["no_proxy"] = null,
                    ["TZ"] = targetIanaTz
                });
                if (env.Ok) snap = await MarkAsync(snap, TakeoverItem.UserEnvironment, ct).ConfigureAwait(false);
                Report(report.Add("终端环境变量", env, "L3 TUN 透明接管（未写全局代理变量，国内软件直连不受影响）", StepStatus.Warning));
            }

            // 10. Claude 客户端语言（可选）
            if (options.AlignClaudeLocale)
            {
                var cl = await claudeConfig.ApplyAsync(targetCulture, ct).ConfigureAwait(false);
                if (cl.Ok && snap.ClaudeLocale is not null) snap = await MarkAsync(snap, TakeoverItem.ClaudeLocale, ct).ConfigureAwait(false);
                Report(report.Add("Claude 客户端语言", cl, "", StepStatus.Warning));
            }
            return report;
        }
        catch (OperationCanceledException)
        {
            report.Abort("接管", "已取消。已完成的步骤记录在快照中，可执行还原撤销。");
            return report;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "接管过程中出现未预期的异常");
            report.Abort("接管", "出现未预期的错误：" + ex.Message + "。已完成的步骤记录在快照中，可执行还原撤销。");
            return report;
        }
        finally
        {
            busy = false;
            gate.Release();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<EnvironmentSnapshot> MarkAsync(EnvironmentSnapshot snap, TakeoverItem item, CancellationToken ct)
    {
        var next = snap.With(item);
        await snapshots.SaveAsync(next, ct).ConfigureAwait(false);
        return next;
    }

    private async Task<OperationResult<EnvironmentSnapshot>> CaptureSnapshotAsync(CancellationToken ct)
    {
        try
        {
            var bindings = await privileged.GetIpv6BindingsAsync(ct).ConfigureAwait(false);
            if (!bindings.Ok) return OperationResult<EnvironmentSnapshot>.Fail("读取网卡 IPv6 状态失败：" + bindings.Message);
            var claude = await claudeConfig.ReadAsync(ct).ConfigureAwait(false);
            return OperationResult<EnvironmentSnapshot>.Success(new EnvironmentSnapshot(
                Version: EnvironmentSnapshot.CurrentVersion,
                SavedAt: clock.GetLocalNow(),
                TimeZoneId: RegionalSettings.CurrentTimeZoneId(),
                UserLocaleName: RegionalSettings.CurrentUserLocaleName(),
                SmartNameResolutionPolicy: ReadSmhnrPolicy(),
                Ipv6Bindings: bindings.Value!,
                WinInetProxyEnabled: WinInetProxy.IsEnabled(),
                UserEnvironment: UserEnvironment.Read(EnvironmentSnapshot.TrackedVariables),
                ClaudeLocale: claude,
                StoppedServices: [],
                Applied: new HashSet<TakeoverItem>()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return OperationResult<EnvironmentSnapshot>.Fail(ex.Message, ex);
        }
    }

    // ───────────────────────── 一键智能修复（按当前出口 IP 地区） ─────────────────────────

    public async Task<StepReport> RepairEnvironmentAsync(RegionProfile profile, bool enableKillSwitch = true, bool includeClaudeCode = false,
        IProgress<StepResult>? progress = null, CancellationToken ct = default)
    {
        var report = new StepReport();
        if (!await gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            report.Abort("一键修复", "另一个接管 / 还原操作正在进行");
            return report;
        }
        busy = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            void Report(StepResult r) => progress?.Report(r);

            var loaded = await snapshots.LoadAsync(ct).ConfigureAwait(false);
            EnvironmentSnapshot? snap = loaded.Snapshot;
            if (snap is null && loaded.State != SnapshotLoadState.Tampered)
            {
                var cap = await CaptureSnapshotAsync(ct).ConfigureAwait(false);
                if (cap.Ok)
                {
                    snap = cap.Value!;
                    await snapshots.SaveAsync(snap, ct).ConfigureAwait(false);
                    Report(report.Add("系统快照", StepStatus.Ok, "已记录修复前的原始设置（可随时一键还原）"));
                }
            }

            // 1. 按出口 IP 所在地区智能对齐时区
            var curTz = RegionalSettings.CurrentTimeZoneId();
            if (!string.Equals(curTz, profile.WindowsTimeZoneId, StringComparison.OrdinalIgnoreCase))
            {
                var tz = await regional.SetTimeZoneAsync(profile.WindowsTimeZoneId, ct).ConfigureAwait(false);
                if (tz.Ok && snap is not null) snap = await MarkAsync(snap, TakeoverItem.TimeZone, ct).ConfigureAwait(false);
                Report(report.Add($"时区对齐 ({profile.DisplayName})", tz, $"已对齐为 {profile.WindowsTimeZoneId}", StepStatus.Warning));
            }
            else
            {
                Report(report.Add("系统时区", StepStatus.Skipped, $"已与出口地区对齐（{curTz}）"));
            }

            // 2. 按出口 IP 所在地区智能对齐区域格式
            var curLocale = RegionalSettings.CurrentUserLocaleName();
            if (!string.Equals(curLocale, profile.Culture, StringComparison.OrdinalIgnoreCase))
            {
                var loc = await regional.SetUserCultureAsync(profile.Culture, ct).ConfigureAwait(false);
                if (loc.Ok && snap is not null) snap = await MarkAsync(snap, TakeoverItem.Culture, ct).ConfigureAwait(false);
                Report(report.Add("地区格式", loc, $"已对齐为 {profile.Culture}", StepStatus.Warning));
            }
            else
            {
                Report(report.Add("地区格式", StepStatus.Skipped, $"已对齐（{curLocale}）"));
            }

            // 3. 禁用多网卡 DNS 并发泄露（SMHNR）
            if (ReadSmhnrPolicy() != 1)
            {
                var smhnr = await privileged.SetSmartNameResolutionAsync(1, ct).ConfigureAwait(false);
                if (smhnr.Ok && snap is not null) snap = await MarkAsync(snap, TakeoverItem.Smhnr, ct).ConfigureAwait(false);
                Report(report.Add("DNS 防泄露策略", smhnr.AsUntyped(), "DisableSmartNameResolution=1", StepStatus.Warning));
            }

            // 4. 关闭物理网卡 IPv6（若存在公网 IPv6）
            if (NetUtil.GetGlobalIpv6Addresses().Count > 0 && snap is not null)
            {
                var toDisable = snap.Ipv6Bindings.Where(b => b.Ipv6Enabled).Select(b => b with { Ipv6Enabled = false }).ToList();
                if (toDisable.Count > 0)
                {
                    var v6 = await privileged.SetIpv6BindingsAsync(toDisable, ct).ConfigureAwait(false);
                    if (v6.Ok) snap = await MarkAsync(snap, TakeoverItem.Ipv6Bindings, ct).ConfigureAwait(false);
                    Report(report.Add("IPv6 防泄露", v6, $"已关闭 {toDisable.Count} 块网卡的 IPv6", StepStatus.Warning));
                }
            }

            // 5. 刷新 DNS 缓存
            Report(report.Add("刷新 DNS 缓存", await privileged.FlushDnsAsync(ct).ConfigureAwait(false), "已刷新", StepStatus.Warning));

            // 6. 零代理特征（若 L3 TUN 已接管且 WinINET 系统代理开着，关闭系统代理）
            if (NetUtil.FindTunInterface() is not null && WinInetProxy.IsEnabled())
            {
                var wi = WinInetProxy.SetEnabled(false);
                if (wi.Ok && snap is not null) snap = await MarkAsync(snap, TakeoverItem.WinInetProxy, ct).ConfigureAwait(false);
                Report(report.Add("系统代理开关", wi, "已关闭 WinINET 系统代理（L3 TUN 透明接管）", StepStatus.Warning));
            }

            // 7. 防火墙断网锁
            if (enableKillSwitch)
            {
                var ksStatus = await privileged.GetKillSwitchStatusAsync(ct).ConfigureAwait(false);
                if (ksStatus?.State != KillSwitchState.Armed)
                {
                    var targets = locator.FindKillSwitchPrograms(includeClaudeCode);
                    if (targets.Count > 0)
                    {
                        var ks = await privileged.EnableKillSwitchAsync(new KillSwitchArgs(targets, includeClaudeCode), ct).ConfigureAwait(false);
                        if (ks.Ok && snap is not null) snap = await MarkAsync(snap, TakeoverItem.KillSwitch, ct).ConfigureAwait(false);
                        Report(report.Add("防火墙断网锁", ks.Ok ? StepStatus.Ok : StepStatus.Warning,
                            ks.Ok ? $"已武装 ({ks.Value!.RuleCount} 条规则)" : ks.Message));
                    }
                }
            }

            // 8. Claude 客户端语言、所有网页隔离浏览器配置与终端 TZ 环境变量
            var cl = await claudeConfig.ApplyAsync(profile, ct).ConfigureAwait(false);
            if (cl.Ok && snap is not null && snap.ClaudeLocale is not null)
                snap = await MarkAsync(snap, TakeoverItem.ClaudeLocale, ct).ConfigureAwait(false);
            Report(report.Add("Claude 客户端语言", cl, $"已对齐为 {profile.Culture}", StepStatus.Warning));

            int syncedProfiles = 0;
            if (Directory.Exists(paths.BrowserProfilesDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(paths.BrowserProfilesDir))
                {
                    var slotName = Path.GetFileName(dir);
                    await ChromeProfileSeeder.SyncAsync(dir, slotName, profile, ct).ConfigureAwait(false);
                    syncedProfiles++;
                }
            }
            if (syncedProfiles > 0)
                Report(report.Add("隔离浏览器画像", StepStatus.Ok, $"已同步 {syncedProfiles} 个浏览器槽位至 {profile.DisplayName}（{profile.VariationsCountry.ToUpperInvariant()} / {profile.Culture}）"));

            UserEnvironment.Apply(new Dictionary<string, string?>
            {
                ["TZ"] = profile.IanaTimeZone,
                ["LANG"] = profile.PosixLocale
            });
            return report;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "一键修复异常");
            report.Abort("一键修复", ex.Message);
            return report;
        }
        finally
        {
            busy = false;
            gate.Release();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ───────────────────────── 还原 ─────────────────────────

    public async Task<StepReport> RestoreAsync(IProgress<StepResult>? progress = null, CancellationToken ct = default)
    {
        var report = new StepReport();
        await gate.WaitAsync(ct).ConfigureAwait(false);   // 还原必须执行：排队等待正在进行的接管结束
        busy = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            void Report(StepResult r) => progress?.Report(r);
            var loaded = await snapshots.LoadAsync(ct).ConfigureAwait(false);
            var snap = loaded.Snapshot;

            // 1. 先结束 Claude：此时断网锁仍在，结束前不会直连泄露
            int stopped = await accounts.Get(AccountPlatformKind.ClaudeDesktop).StopProcessesAsync(ct).ConfigureAwait(false);
            Report(report.Add("关闭 Claude", StepStatus.Ok, stopped > 0 ? $"已关闭 {stopped} 个 Claude 进程" : "Claude 未在运行"));

            // 2. 停内核（无论有无快照都执行）
            var stop = await core.StopAsync(ct).ConfigureAwait(false);
            Report(report.Add("断开 VPN", stop, "已断开", StepStatus.Failed));
            if (stop.Ok && snap is not null) snap = snap.Without(TakeoverItem.Core);

            // 3. 撤断网锁
            var ks = await privileged.DisableKillSwitchAsync(ct).ConfigureAwait(false);
            Report(report.Add("撤销断网锁", ks, "已删除防火墙规则", StepStatus.Failed));
            if (ks.Ok && snap is not null) snap = snap.Without(TakeoverItem.KillSwitch);

            if (snap is null)
            {
                Report(report.Add("系统设置", loaded.State == SnapshotLoadState.Tampered ? StepStatus.Warning : StepStatus.Skipped,
                    loaded.State == SnapshotLoadState.Tampered
                        ? $"快照校验失败（已隔离为 {Path.GetFileName(loaded.QuarantinedTo)}），未改动时区 / 区域 / 网卡，请在 Windows 设置中手动检查"
                        : "没有接管快照，时区 / 区域 / 网卡保持现状"));
                return report;
            }

            // 4. 将接管期间停止的外部服务恢复为「空闲待命」状态（不拉起后台代理内核，下次手动打开 Clash Verge 可直接服务模式运行）
            if (snap.Applied.Contains(TakeoverItem.ExternalServices))
            {
                bool allOk = true;
                foreach (var svc in snap.StoppedServices)
                {
                    var r = await privileged.StartServiceAsync(svc, ct).ConfigureAwait(false);
                    if (!r.Ok) allOk = false;
                    Report(report.Add($"恢复 {svc} 待命", r, "已恢复空闲待命（不启动后台代理）", StepStatus.Warning));
                }
                if (allOk) snap = snap.Without(TakeoverItem.ExternalServices);
            }

            // 5. SMHNR
            if (snap.Applied.Contains(TakeoverItem.Smhnr))
            {
                var r = await privileged.SetSmartNameResolutionAsync(snap.SmartNameResolutionPolicy is 0 or 1 ? snap.SmartNameResolutionPolicy : null, ct)
                                        .ConfigureAwait(false);
                Report(report.Add("恢复 DNS 策略", r.AsUntyped(), "已恢复", StepStatus.Warning));
                if (r.Ok) snap = snap.Without(TakeoverItem.Smhnr);
            }

            // 6. IPv6 绑定
            if (snap.Applied.Contains(TakeoverItem.Ipv6Bindings))
            {
                var r = await privileged.SetIpv6BindingsAsync(snap.Ipv6Bindings, ct).ConfigureAwait(false);
                Report(report.Add("恢复网卡 IPv6", r, "已恢复", StepStatus.Warning));
                if (r.Ok) snap = snap.Without(TakeoverItem.Ipv6Bindings);
            }

            // 7. DNS 缓存
            Report(report.Add("刷新 DNS 缓存", await privileged.FlushDnsAsync(ct).ConfigureAwait(false), "已刷新", StepStatus.Warning));

            // 8. 时区（快照值先校验）
            if (snap.Applied.Contains(TakeoverItem.TimeZone))
            {
                var r = await regional.SetTimeZoneAsync(snap.TimeZoneId, ct).ConfigureAwait(false);
                Report(report.Add("恢复时区", r, "", StepStatus.Warning));
                if (r.Ok) snap = snap.Without(TakeoverItem.TimeZone);
            }

            // 9. 区域（快照值先校验）
            if (snap.Applied.Contains(TakeoverItem.Culture))
            {
                var r = await regional.SetUserCultureAsync(snap.UserLocaleName, ct).ConfigureAwait(false);
                Report(report.Add("恢复区域", r, "", StepStatus.Warning));
                if (r.Ok) snap = snap.Without(TakeoverItem.Culture);
            }

            // 10. WinINET
            if (snap.Applied.Contains(TakeoverItem.WinInetProxy))
            {
                var r = WinInetProxy.SetEnabled(snap.WinInetProxyEnabled);
                Report(report.Add("恢复系统代理开关", r, "", StepStatus.Warning));
                if (r.Ok) snap = snap.Without(TakeoverItem.WinInetProxy);
            }

            // 11. 环境变量（原值为空 → 删除，而不是写默认值）
            if (snap.Applied.Contains(TakeoverItem.UserEnvironment))
            {
                var r = UserEnvironment.Apply(snap.UserEnvironment);
                Report(report.Add("恢复终端环境变量", r, "", StepStatus.Warning));
                if (r.Ok) snap = snap.Without(TakeoverItem.UserEnvironment);
            }

            // 12. Claude 客户端语言
            if (snap.Applied.Contains(TakeoverItem.ClaudeLocale) && snap.ClaudeLocale is { } cl)
            {
                var r = await claudeConfig.RestoreAsync(cl, ct).ConfigureAwait(false);
                Report(report.Add("恢复 Claude 客户端语言", r, "", StepStatus.Warning));
                if (r.Ok) snap = snap.Without(TakeoverItem.ClaudeLocale);
            }

            // 全部撤销才删除快照；否则保存剩余项以便重试（修复 BUG-12）
            if (snap.Applied.Count == 0)
            {
                snapshots.Delete();
            }
            else
            {
                await snapshots.SaveAsync(snap, ct).ConfigureAwait(false);
                Report(report.Add("快照", StepStatus.Warning, $"仍有 {snap.Applied.Count} 项未还原（{string.Join("、", snap.Applied)}），快照已保留，可再次执行还原"));
            }
            return report;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "还原过程中出现未预期的异常");
            report.Abort("还原", "出现未预期的错误：" + ex.Message + "。快照已保留。");
            return report;
        }
        finally
        {
            busy = false;
            gate.Release();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
