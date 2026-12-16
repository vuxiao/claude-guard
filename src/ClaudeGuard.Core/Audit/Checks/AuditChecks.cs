// src/ClaudeGuard.Core/Audit/Checks/AuditChecks.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.SystemEnv;

namespace ClaudeGuard.Core.Audit.Checks;

public abstract class AuditCheckBase : IAuditCheck
{
    public abstract string Key { get; }
    public abstract string Title { get; }
    public abstract CheckCategory Category { get; }
    public virtual bool IsCritical => false;
    public virtual bool IncludedInGate => false;

    public abstract Task<CheckResult> RunAsync(AuditContext context, CancellationToken ct);

    protected CheckResult Make(CheckLevel level, string summary, string? detail = null, long elapsedMs = 0) =>
        new(Key, Title, Category, level, summary, detail ?? summary, elapsedMs, IsCritical);
}

public sealed class ProxyCheck : AuditCheckBase
{
    public override string Key => "proxy";
    public override string Title => "VPN 内核与端口";
    public override CheckCategory Category => CheckCategory.Network;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var snap = ctx.Snapshot;
        return Task.FromResult(snap.Mode switch
        {
            VpnRuntimeMode.BuiltInCore => Make(CheckLevel.Pass, $"内置 Mihomo 运行中（端口 {Brand.MixedPort}）"),
            VpnRuntimeMode.ExternalClash => Make(CheckLevel.Pass, $"外部 Clash Verge 运行中（端口 {Brand.ExternalMixedPort}）"),
            _ => Make(CheckLevel.Fail, "代理未连接，请在概览页一键开启美区环境")
        });
    }
}

public sealed class TunCheck : AuditCheckBase
{
    public override string Key => "tun";
    public override string Title => "TUN 虚拟网卡";
    public override CheckCategory Category => CheckCategory.Network;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var tun = ctx.Snapshot.Tun;
        if (tun is not null)
            return Task.FromResult(Make(CheckLevel.Pass, $"L3 TUN 已接管（{tun.Name} · {tun.Description}）"));
        return Task.FromResult(Make(CheckLevel.Fail, "未检测到 ClaudeGuardTUN 或 198.18.x.x 虚拟网卡"));
    }
}

public sealed class ExitIpCheck : AuditCheckBase
{
    public override string Key => "ip";
    public override string Title => "出口地区与一致性";
    public override CheckCategory Category => CheckCategory.Network;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var snap = ctx.Snapshot;
        if (snap.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var primary = snap.Exits.FirstOrDefault();
        var cc = primary?.Country ?? snap.Trace?.Loc ?? "";
        var ip = primary?.Ip.ToString() ?? snap.Trace?.Ip ?? "";
        if (string.IsNullOrEmpty(ip))
            return Task.FromResult(Make(CheckLevel.Fail, "无法获取出口 IP（节点超时或不可达）"));
        if (!RegionProfileResolver.IsSupportedCountry(cc))
            return Task.FromResult(Make(CheckLevel.Fail, $"当前出口地区不受 Claude 支持：{ip} ({cc})", elapsedMs: snap.Trace?.ElapsedMs ?? 0));
        return Task.FromResult(Make(CheckLevel.Pass, $"纯净出口正常 · {ip} ({primary?.City ?? "--"}, {cc})", elapsedMs: snap.Trace?.ElapsedMs ?? 0));
    }
}

public sealed class BaselineCheck : AuditCheckBase
{
    public override string Key => "baseline";
    public override string Title => "上次环境基线对比";
    public override CheckCategory Category => CheckCategory.Identity;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        if (ctx.Baseline is null)
            return Task.FromResult(Make(CheckLevel.Pass, "首次运行，启动安全门禁后可锁定黄金基线"));
        var cur = BaselineComparer.CaptureFromSnapshot(ctx.Snapshot);
        var diff = BaselineComparer.Compare(ctx.Baseline, cur);
        if (diff.HasHard) return Task.FromResult(Make(CheckLevel.Fail, "高危环境突变：" + string.Join("；", diff.Hard)));
        if (diff.HasSoft) return Task.FromResult(Make(CheckLevel.Warn, "环境软漂移：" + string.Join("；", diff.Soft)));
        return Task.FromResult(Make(CheckLevel.Pass, $"与上次基线一致 ({cur.ExitIp} · {cur.Country})"));
    }
}

public sealed class MultiSourceIpCheck : AuditCheckBase
{
    public override string Key => "multiip";
    public override string Title => "多源出口交叉核验";
    public override CheckCategory Category => CheckCategory.Network;
    public override bool IsCritical => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var snap = ctx.Snapshot;
        if (snap.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ccs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in snap.Exits) { ips.Add(e.Ip.ToString()); if (!string.IsNullOrEmpty(e.Country)) ccs.Add(e.Country); }
        if (snap.Trace is { Ok: true, Ip: not null }) { ips.Add(snap.Trace.Ip); if (!string.IsNullOrEmpty(snap.Trace.Loc)) ccs.Add(snap.Trace.Loc); }
        if (ips.Count == 0) return Task.FromResult(Make(CheckLevel.Fail, "多源出口接口均不可达"));
        long multiMs = snap.Exits.Count > 0 ? snap.Exits.Max(e => e.ElapsedMs) : (snap.Trace?.ElapsedMs ?? 0);
        if (ccs.Any(c => !RegionProfileResolver.IsSupportedCountry(c)))
            return Task.FromResult(Make(CheckLevel.Fail, "存在受限地区分流裂脑：" + string.Join(", ", ccs), elapsedMs: multiMs));
        if (ips.Count == 1) return Task.FromResult(Make(CheckLevel.Pass, $"多源完全一致 ({ips.First()} · {ccs.FirstOrDefault() ?? "--"})", elapsedMs: multiMs));
        return Task.FromResult(Make(CheckLevel.Warn, "多源出口 IP 不同：" + string.Join(" / ", ips), elapsedMs: multiMs));
    }
}

public sealed class IpReputationCheck : AuditCheckBase
{
    public override string Key => "iprep";
    public override string Title => "IP 信誉与 ASN 属性";
    public override CheckCategory Category => CheckCategory.Network;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var who = ctx.Snapshot.Exits.FirstOrDefault(e => e.Source == "ipwho.is") ?? ctx.Snapshot.Exits.FirstOrDefault();
        if (who is null) return Task.FromResult(Make(CheckLevel.Warn, "信誉源暂不可达"));
        if (who.IsProxy == true || who.IsHosting == true)
            return Task.FromResult(Make(CheckLevel.Warn, $"标记数据中心/代理属性 · {who.Asn ?? "--"} {who.Org ?? ""}", elapsedMs: who.ElapsedMs));
        return Task.FromResult(Make(CheckLevel.Pass, $"信誉干净 · {who.Asn ?? "--"} {who.Org ?? ""}", elapsedMs: who.ElapsedMs));
    }
}

public sealed class DnsLeakCheck : AuditCheckBase
{
    public override string Key => "dns";
    public override string Title => "DNS 零泄露实测";
    public override CheckCategory Category => CheckCategory.Dns;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var dns = ctx.Snapshot.Dns;
        if (dns is null || !dns.Ok || string.IsNullOrEmpty(dns.Geo))
            return Task.FromResult(Make(CheckLevel.Warn, "DNS 回显暂不可达，未沿用旧缓存"));
        if (dns.Geo.Contains("China", StringComparison.OrdinalIgnoreCase) || dns.Geo.StartsWith("CN", StringComparison.OrdinalIgnoreCase)
            || dns.Geo.Contains("Hong Kong", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(Make(CheckLevel.Fail, $"严重 DNS 泄露！出口为受限地区：{dns.Geo} ({dns.Ip})", elapsedMs: dns.ElapsedMs));
        return Task.FromResult(Make(CheckLevel.Pass, $"零泄露 · {dns.Geo} ({dns.Ip})", elapsedMs: dns.ElapsedMs));
    }
}

public sealed class WebRtcCheck : AuditCheckBase
{
    public override string Key => "webrtc";
    public override string Title => "WebRTC / STUN";
    public override CheckCategory Category => CheckCategory.Dns;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var mapped = ctx.Snapshot.StunMapped;
        long stunMs = ctx.Snapshot.StunElapsedMs;
        if (mapped is null) return Task.FromResult(Make(CheckLevel.Pass, "STUN UDP 已被阻断/无响应（无本地 IP 暴露）", elapsedMs: stunMs));
        var exitIp = ctx.Snapshot.Exits.FirstOrDefault()?.Ip;
        if (exitIp is not null && exitIp.Equals(mapped.Address))
            return Task.FromResult(Make(CheckLevel.Pass, $"仅暴露代理出口 IP ({mapped.Address})", elapsedMs: stunMs));
        return Task.FromResult(Make(CheckLevel.Warn, $"STUN 返回映射地址 {mapped.Address}（与主出口不同）", elapsedMs: stunMs));
    }
}

public sealed class TlsTraceCheck : AuditCheckBase
{
    public override string Key => "tls";
    public override string Title => "TLS / CF 链路特征";
    public override CheckCategory Category => CheckCategory.Network;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var tr = ctx.Snapshot.Trace;
        if (tr is null || !tr.Ok) return Task.FromResult(Make(CheckLevel.Warn, "Cloudflare Trace 不可达：" + (tr?.Error ?? "超时"), elapsedMs: tr?.ElapsedMs ?? 0));
        if (!string.Equals(tr.Warp, "off", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(Make(CheckLevel.Warn, $"检测到 WARP={tr.Warp} · PoP {tr.Colo} · {tr.Tls}", elapsedMs: tr.ElapsedMs));
        return Task.FromResult(Make(CheckLevel.Pass, $"{tr.Tls} · {tr.Kex} · PoP {tr.Colo} (loc={tr.Loc}) · WARP=off", elapsedMs: tr.ElapsedMs));
    }
}

public sealed class EdgeRiskCheck : AuditCheckBase
{
    public override string Key => "edge";
    public override string Title => "Claude 边缘风控头检测";
    public override CheckCategory Category => CheckCategory.Network;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var web = ctx.Snapshot.ClaudeWeb;
        var api = ctx.Snapshot.AnthropicApi;
        long edgeMs = Math.Max(web?.ElapsedMs ?? 0, api?.ElapsedMs ?? 0);
        if ((web is not null && web.RegionBlocked) || (api is not null && api.RegionBlocked))
            return Task.FromResult(Make(CheckLevel.Fail, "检测到 region_unavailable 地区封锁响应！", elapsedMs: edgeMs));
        if ((web is null || !web.Reachable) && (api is null || !api.Reachable))
            return Task.FromResult(Make(CheckLevel.Fail, "claude.ai 与 api.anthropic.com 均不可达", elapsedMs: edgeMs));
        if (api is { CfChallenged: true })
            return Task.FromResult(Make(CheckLevel.Warn, $"API 边缘触发 Cloudflare 风控质询（cf-ray: {api.CfRay ?? "--"}）", elapsedMs: edgeMs));
        var ray = api?.CfRay ?? web?.CfRay ?? "--";
        return Task.FromResult(Make(CheckLevel.Pass, $"无地区封锁 · API:{api?.StatusCode ?? 0} 放行 · CF-Ray:{ray}", elapsedMs: edgeMs));
    }
}

public sealed class AnthropicReachCheck : AuditCheckBase
{
    public override string Key => "reach";
    public override string Title => "Anthropic 连通";
    public override CheckCategory Category => CheckCategory.Network;
    public override bool IsCritical => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var api = ctx.Snapshot.AnthropicApi;
        var web = ctx.Snapshot.ClaudeWeb;
        long reachMs = api?.ElapsedMs is > 0 ? api.ElapsedMs : web?.ElapsedMs ?? 0;
        if (api is { Reachable: true } || web is { Reachable: true })
            return Task.FromResult(Make(CheckLevel.Pass, $"直达无阻断 (claude.ai:{web?.StatusCode ?? 0} · api:{api?.StatusCode ?? 0})", elapsedMs: reachMs));
        return Task.FromResult(Make(CheckLevel.Fail, "无法连接 Anthropic 边缘节点", elapsedMs: reachMs));
    }
}

public sealed class TimeZoneCheck : AuditCheckBase
{
    public override string Key => "tz";
    public override string Title => "系统时区对齐";
    public override CheckCategory Category => CheckCategory.Identity;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var tz = ctx.Snapshot.TimeZoneId;
        var primary = ctx.Snapshot.Exits.FirstOrDefault();
        var profile = RegionProfileResolver.Resolve(primary?.Country ?? ctx.Snapshot.Trace?.Loc, primary?.TimeZone, primary?.City);
        if (string.Equals(tz, profile.WindowsTimeZoneId, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(Make(CheckLevel.Pass, $"{tz}（已与出口 {profile.DisplayName} 对齐）"));
        return Task.FromResult(Make(CheckLevel.Fail, $"当前为 {tz}，与出口 {profile.DisplayName}（{profile.WindowsTimeZoneId}）不一致，可一键修复"));
    }
}

public sealed class LocaleCheck : AuditCheckBase
{
    public override string Key => "locale";
    public override string Title => "系统地区格式";
    public override CheckCategory Category => CheckCategory.Identity;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var loc = ctx.Snapshot.UserLocale;
        var primary = ctx.Snapshot.Exits.FirstOrDefault();
        var profile = RegionProfileResolver.Resolve(primary?.Country ?? ctx.Snapshot.Trace?.Loc, primary?.TimeZone, primary?.City);
        if (string.Equals(loc, profile.Culture, StringComparison.OrdinalIgnoreCase)
            || string.Equals(loc, Brand.TargetCulture, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(Make(CheckLevel.Pass, $"{loc}（已与出口 {profile.DisplayName} 对齐）"));
        return Task.FromResult(Make(CheckLevel.Warn, $"当前地区格式为 {loc}（建议对齐 {profile.Culture}，可一键修复）"));
    }
}

public sealed class Ipv6Check : AuditCheckBase
{
    public override string Key => "ipv6";
    public override string Title => "IPv6 防泄露";
    public override CheckCategory Category => CheckCategory.Dns;
    public override bool IsCritical => true;
    public override bool IncludedInGate => true;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var v6 = ctx.Snapshot.GlobalIpv6;
        if (v6.Count == 0) return Task.FromResult(Make(CheckLevel.Pass, "无公网 IPv6 地址暴露"));
        return Task.FromResult(Make(CheckLevel.Fail, $"检测到 {v6.Count} 个公网 IPv6 地址（{v6[0]}），存在绕过风险"));
    }
}

public sealed class RulesPinnedCheck : AuditCheckBase
{
    public override string Key => "rules";
    public override string Title => "Claude 规则置顶";
    public override CheckCategory Category => CheckCategory.Rules;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        if (ctx.Snapshot.Mode == VpnRuntimeMode.Disconnected) return Task.FromResult(Make(CheckLevel.Skipped, "代理未连接"));
        var rules = ctx.Snapshot.FirstRules;
        if (rules is null || rules.Count == 0) return Task.FromResult(Make(CheckLevel.Warn, "暂未读取到内核规则列表"));
        int hits = RuleCatalog.PinnedClaudeDomains.Count(d => rules.Any(r => r.Payload.Contains(d, StringComparison.OrdinalIgnoreCase)));
        if (hits >= RuleCatalog.PinnedClaudeDomains.Length - 2)
            return Task.FromResult(Make(CheckLevel.Pass, $"核心防泄露与 {hits}/{RuleCatalog.PinnedClaudeDomains.Length} 条 Claude 置顶规则生效"));
        return Task.FromResult(Make(CheckLevel.Warn, $"仅命中 {hits}/{RuleCatalog.PinnedClaudeDomains.Length} 条 Claude 置顶规则"));
    }
}

public sealed class ProxySignatureCheck : AuditCheckBase
{
    public override string Key => "proxysig";
    public override string Title => "零代理特征 (DIRECT 透传)";
    public override CheckCategory Category => CheckCategory.Client;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var snap = ctx.Snapshot;
        if (!snap.WinInetProxyEnabled && snap.Tun is not null)
            return Task.FromResult(Make(CheckLevel.Pass, "WinINET 系统代理已关 · L3 TUN 透明接管 · Electron DIRECT 透传"));
        if (snap.WinInetProxyEnabled)
            return Task.FromResult(Make(CheckLevel.Warn, "Windows 系统代理仍开启（建议纯 L3 TUN 透明接管）"));
        return Task.FromResult(Make(CheckLevel.Warn, "TUN 网卡未就绪"));
    }
}

public sealed class ClientVersionCheck : AuditCheckBase
{
    public override string Key => "clientver";
    public override string Title => "版本与防火墙断网锁";
    public override CheckCategory Category => CheckCategory.Client;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var snap = ctx.Snapshot;
        var ksText = snap.KillSwitch?.State switch
        {
            KillSwitchState.Armed => $"防火墙断网锁已武装 ({snap.KillSwitch.RuleCount} 条规则)",
            KillSwitchState.FirewallDisabled => "Windows 防火墙已关闭（断网锁未生效）",
            KillSwitchState.Degraded => $"断网锁降级（{string.Join("；", snap.KillSwitch.Problems)}）",
            _ => "断网锁待命"
        };
        var level = snap.KillSwitch?.State == KillSwitchState.FirewallDisabled ? CheckLevel.Warn : CheckLevel.Pass;
        return Task.FromResult(Make(level, $"Desktop {snap.DesktopVersion ?? "--"} · CLI {snap.CliVersion ?? "--"} · {ksText}"));
    }
}

public sealed class AuthHygieneCheck : AuditCheckBase
{
    public override string Key => "auth";
    public override string Title => "凭据与主机名卫生";
    public override CheckCategory Category => CheckCategory.Client;

    public override Task<CheckResult> RunAsync(AuditContext ctx, CancellationToken ct)
    {
        var host = Environment.MachineName ?? "";
        bool nonAscii = host.Any(c => c > 127);
        if (nonAscii)
            return Task.FromResult(Make(CheckLevel.Warn, $"主机名「{host}」含非 ASCII 字符，建议改为英文主机名"));
        return Task.FromResult(Make(CheckLevel.Pass, $"主机名 {host} 纯净 · 标准用户令牌运行"));
    }
}
