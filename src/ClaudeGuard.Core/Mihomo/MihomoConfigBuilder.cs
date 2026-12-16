// src/ClaudeGuard.Core/Mihomo/MihomoConfigBuilder.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Subscriptions;
using YamlDotNet.RepresentationModel;
using static ClaudeGuard.Core.Mihomo.YamlNodes;
using G = ClaudeGuard.Core.Mihomo.RuleCatalog.Groups;

namespace ClaudeGuard.Core.Mihomo;

public sealed class MihomoConfigBuilder(UsNodeMatcher usMatcher) : IConfigBuilder
{
    public OperationResult<string> Build(ConfigBuildRequest request)
    {
        var usable = request.Nodes.Where(n => !usMatcher.IsInformational(n.Name)).ToList();
        if (usable.Count == 0)
            return OperationResult<string>.Fail("订阅中没有可用节点：拒绝生成配置（旧版会把所有 AI 组设为 DIRECT）");

        var duplicate = usable.GroupBy(n => n.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            return OperationResult<string>.Fail($"节点名重复：「{duplicate.Key}」（订阅解析阶段应已去重）");

        var names = usable.Select(n => n.Name).ToList();
        var usNames = names.Where(usMatcher.IsUs).ToList();
        var supportedNames = usNames
            .Concat(names.Where(n => !usMatcher.IsUs(n) && usMatcher.IsClaudeSupportedRegion(n)))
            .ToList();
        List<string> aiCandidates;
        if (supportedNames.Count > 0) aiCandidates = supportedNames;
        else if (request.AllowUnrecognizedAiExit) aiCandidates = names;
        else aiCandidates = [];          // → AI 组只有 REJECT

        var root = new YamlMappingNode();
        AddGeneral(root, request);
        AddTun(root);
        AddSniffer(root);
        AddDns(root);
        root.Add(Plain("proxies"), SeqOf(usable.Select(n => FromJson(n.Raw))));
        root.Add(Plain("proxy-groups"), BuildGroups(names, aiCandidates));

        var ruleSets = RuleCatalog.RuleSets.Where(r => request.AvailableRuleSets.Contains(r.FileName)).ToList();
        if (ruleSets.Count > 0) root.Add(Plain("rule-providers"), BuildProviders(ruleSets));
        root.Add(Plain("rules"), Seq(BuildRules(request.CustomRules, ruleSets)));

        var yaml = Serialize(root);
        var message = aiCandidates.Count == 0
            ? "警告：订阅中识别不到 Claude 支持地区节点，AI 相关流量将被阻断"
            : supportedNames.Count == 0 ? "已按你的确认使用全部节点作为 AI 出口" : $"已识别 {supportedNames.Count} 个纯净 AI 节点（含 {usNames.Count} 个美国节点）";
        return OperationResult<string>.Success(yaml, message);
    }

    private static readonly string[] UpstreamBypassProcesses =
    [
        "xray.exe", "v2ray.exe", "sing-box.exe", "verge-mihomo.exe", "mihomo-party.exe",
        "clash-meta.exe", "FlClashCore.exe", "clash-nyanpasu.exe", "v2rayN.exe", "nekobox_core.exe"
    ];

    public OperationResult<string> BuildUpstreamChain(int upstreamPort, RoutingMode routing,
        IReadOnlyList<CustomRule> customRules, string controllerSecret, IReadOnlySet<string> availableRuleSets)
    {
        if (upstreamPort is <= 0 or > 65535 || upstreamPort == Brand.MixedPort)
            return OperationResult<string>.Fail($"无效的本地上游代理端口：{upstreamPort}");

        const string upstreamName = "本地上游代理";
        var request = new ConfigBuildRequest([], routing, customRules, controllerSecret, availableRuleSets);
        var root = new YamlMappingNode();
        AddGeneral(root, request);
        AddTun(root);
        AddSniffer(root);
        AddDns(root);

        var proxyNode = Map(
            ("name", Str(upstreamName)),
            ("type", Plain("socks5")),
            ("server", Str(Brand.LoopbackHost)),
            ("port", Num(upstreamPort)),
            ("udp", Bool(true)));
        root.Add(Plain("proxies"), new YamlSequenceNode(proxyNode));

        var single = new List<string> { upstreamName };
        root.Add(Plain("proxy-groups"), BuildGroups(single, single));

        var ruleSets = RuleCatalog.RuleSets.Where(r => availableRuleSets.Contains(r.FileName)).ToList();
        if (ruleSets.Count > 0) root.Add(Plain("rule-providers"), BuildProviders(ruleSets));

        // 进程放行规则放在最顶部，防止上游代理自身出站流量回环进 ClaudeGuardTUN！
        var bypass = UpstreamBypassProcesses.Select(p => $"PROCESS-NAME,{p},DIRECT");
        root.Add(Plain("rules"), Seq(bypass.Concat(BuildRules(customRules, ruleSets))));

        var yaml = Serialize(root);
        var check = ConfigSecurityPolicy.Validate(yaml);
        return check.Ok
            ? OperationResult<string>.Success(yaml, $"已生成内核级 TUN 串联配置（上游 127.0.0.1:{upstreamPort}）")
            : OperationResult<string>.Fail(check.Message);
    }

    public RuleStats ComputeStats(ConfigBuildRequest request)
    {
        var ruleSets = RuleCatalog.RuleSets.Where(r => request.AvailableRuleSets.Contains(r.FileName)).ToList();
        int total = BuildRules(request.CustomRules, ruleSets).Count();
        var names = request.Nodes.Select(n => n.Name).Where(n => !usMatcher.IsInformational(n)).ToList();
        return new RuleStats(
            ClaudePinned: RuleCatalog.PinnedClaudeDomains.Length + RuleCatalog.PinnedStunPorts.Length + RuleCatalog.ClaudeExtraDomains.Length,
            Gemini: RuleCatalog.GeminiAntigravityDomains.Length + RuleCatalog.GeminiKeywords.Length,
            OpenAi: RuleCatalog.OpenAiDomains.Length,
            Grok: RuleCatalog.GrokXaiDomains.Length,
            CodingAi: RuleCatalog.CodingAndCreativeAiDomains.Length,
            AntiLeakReject: RuleCatalog.AntiLeakRejectRules.Length,
            RuleSets: ruleSets.Count,
            Custom: request.CustomRules.Count,
            Total: total,                                       // 实际生成的条数（旧版 GetStats 用 "+10" 估算）
            UsNodes: names.Count(usMatcher.IsUs),
            TotalNodes: names.Count);
    }

    // ───────────────────────── 配置段 ─────────────────────────

    private static void AddGeneral(YamlMappingNode root, ConfigBuildRequest request)
    {
        root.Add(Plain("mixed-port"), Num(Brand.MixedPort));
        root.Add(Plain("bind-address"), Str(Brand.LoopbackHost));
        root.Add(Plain("allow-lan"), Bool(false));
        root.Add(Plain("mode"), Plain(request.Routing.ToString().ToLowerInvariant()));
        root.Add(Plain("log-level"), Plain("warning"));
        root.Add(Plain("ipv6"), Bool(false));
        root.Add(Plain("unified-delay"), Bool(true));
        root.Add(Plain("tcp-concurrent"), Bool(true));
        root.Add(Plain("find-process-mode"), Plain("strict"));
        root.Add(Plain("external-controller"), Str(Brand.ControllerAddress));
        root.Add(Plain("secret"), Str(request.ControllerSecret));
        root.Add(Plain("external-controller-cors"), Map(
            ("allow-origins", new YamlSequenceNode()),
            ("allow-private-network", Bool(false))));
        root.Add(Plain("profile"), Map(
            ("store-selected", Bool(true)),
            ("store-fake-ip", Bool(true))));
    }

    private static void AddTun(YamlMappingNode root) =>
        root.Add(Plain("tun"), Map(
            ("enable", Bool(true)),
            ("device", Str(Brand.TunDeviceName)),
            ("stack", Plain("system")),
            ("auto-route", Bool(true)),
            ("auto-detect-interface", Bool(true)),
            ("strict-route", Bool(true)),
            ("mtu", Num(1500)),
            ("dns-hijack", Seq(["any:53", "tcp://any:53"]))));

    private static void AddSniffer(YamlMappingNode root) =>
        root.Add(Plain("sniffer"), Map(
            ("enable", Bool(true)),
            ("force-dns-mapping", Bool(true)),
            ("parse-pure-ip", Bool(true)),
            ("sniff", Map(
                ("HTTP", Map(("ports", Seq(["80", "8080-8880"])), ("override-destination", Bool(true)))),
                ("TLS", Map(("ports", Seq(["443", "8443"])))),
                ("QUIC", Map(("ports", Seq(["443", "8443"]))))))));

    private static void AddDns(YamlMappingNode root) =>
        root.Add(Plain("dns"), Map(
            ("enable", Bool(true)),
            ("ipv6", Bool(false)),
            ("enhanced-mode", Plain("fake-ip")),
            ("fake-ip-range", Str(Brand.FakeIpRange)),
            ("fake-ip-filter", Seq(["*.lan", "*.local", "localhost.ptlogin2.qq.com", "+.msftconnecttest.com", "+.msftncsi.com"])),
            ("respect-rules", Bool(true)),
            ("default-nameserver", Seq(["223.5.5.5", "119.29.29.29"])),
            ("proxy-server-nameserver", Seq(["https://223.5.5.5/dns-query", "https://119.29.29.29/dns-query"])),
            ("direct-nameserver", Seq(["https://223.5.5.5/dns-query", "https://119.29.29.29/dns-query"])),
            ("nameserver", Seq(["https://1.1.1.1/dns-query", "https://8.8.8.8/dns-query"])),
            ("fallback", new YamlSequenceNode())));

    private static YamlSequenceNode BuildGroups(IReadOnlyList<string> allNames, IReadOnlyList<string> aiCandidates)
    {
        // AI 组：美国节点（或用户确认的全部节点）；为空时只有 REJECT（SEC-06：绝不回退 DIRECT）
        IReadOnlyList<string> ai = aiCandidates.Count > 0 ? aiCandidates : ["REJECT"];

        var groups = new List<YamlNode>
        {
            Select(G.AiMain, [G.UsPool, .. ai]),
            Select(G.Claude, [G.AiMain, .. ai]),
            Select(G.OpenAi, [G.AiMain, .. ai]),
            Select(G.GeminiAgy, [G.AiMain, .. ai]),
            Select(G.Grok, [G.AiMain, .. ai]),
            Select(G.CodingAi, [G.AiMain, .. ai]),
            Select(G.Finance, [G.AiMain, .. allNames]),
            Select(G.Global, [G.AiMain, G.UsPool, .. allNames, "DIRECT"]),
            Map(
                ("name", Str(G.UsPool)),
                ("type", Plain("fallback")),
                ("url", Str(RuleCatalog.HealthCheckUrl)),
                ("interval", Num(120)),
                ("proxies", Seq(ai)))
        };
        return SeqOf(groups);

        static YamlMappingNode Select(string name, IEnumerable<string> proxies) => Map(
            ("name", Str(name)),
            ("type", Plain("select")),
            ("proxies", Seq(proxies.Distinct(StringComparer.Ordinal))));
    }

    private static YamlMappingNode BuildProviders(IEnumerable<RuleCatalog.RuleSetDef> ruleSets)
    {
        var providers = new YamlMappingNode();
        foreach (var r in ruleSets)
        {
            var asset = CoreAssetManifest.Current.FindAsset(r.FileName);
            providers.Add(Plain(r.ProviderName), Map(
                ("type", Plain("http")),
                ("behavior", Plain(r.Behavior)),
                ("format", Plain("mrs")),
                ("path", Str("ruleset/" + r.FileName)),
                ("url", Str(asset?.Url ?? "")),
                ("interval", Num(86400)),
                ("proxy", Str(G.Global))));            // 规则集更新经代理（需实测：内核版本支持 rule-provider 的 proxy 字段）
        }
        return providers;
    }

    /// <summary>规则顺序见 9.2 节。返回规则字符串（由序列化器加引号与转义）。</summary>
    internal static IEnumerable<string> BuildRules(IReadOnlyList<CustomRule> custom, IReadOnlyList<RuleCatalog.RuleSetDef> ruleSets)
    {
        bool Has(string provider) => ruleSets.Any(r => r.ProviderName == provider);
        string RuleSet(string provider)
        {
            var r = ruleSets.First(x => x.ProviderName == provider);
            return $"RULE-SET,{r.ProviderName},{r.Target}" + (r.NoResolve ? ",no-resolve" : "");
        }

        foreach (var r in RuleCatalog.LanDirectRules) yield return r;                                       // 1
        foreach (var r in RuleCatalog.TopHardRejectRules) yield return r;                                   // 2
        foreach (var (type, value) in RuleCatalog.AuditProbeRules) yield return $"{type},{value},{G.Claude}"; // 3
        foreach (var d in RuleCatalog.PinnedClaudeDomains) yield return $"DOMAIN-SUFFIX,{d},{G.Claude}";     // 4
        foreach (var p in RuleCatalog.PinnedStunPorts) yield return $"DST-PORT,{p},{G.AiMain}";
        foreach (var r in RuleCatalog.AntiLeakRejectRules) yield return r;                                  // 5
        foreach (var d in RuleCatalog.ClaudeExtraDomains) yield return $"DOMAIN-SUFFIX,{d},{G.Claude}";      // 6
        if (Has("mrs_anthropic")) yield return RuleSet("mrs_anthropic");
        foreach (var c in custom) yield return c.Text;                                                     // 7
        foreach (var d in RuleCatalog.FinanceDomains) yield return $"DOMAIN-SUFFIX,{d},{G.Finance}";        // 8
        foreach (var d in RuleCatalog.OpenAiDomains) yield return $"DOMAIN-SUFFIX,{d},{G.OpenAi}";          // 9
        if (Has("mrs_openai")) yield return RuleSet("mrs_openai");
        foreach (var d in RuleCatalog.GeminiAntigravityDomains) yield return $"DOMAIN-SUFFIX,{d},{G.GeminiAgy}";
        foreach (var k in RuleCatalog.GeminiKeywords) yield return $"DOMAIN-KEYWORD,{k},{G.GeminiAgy}";
        if (Has("mrs_gemini")) yield return RuleSet("mrs_gemini");
        foreach (var d in RuleCatalog.GrokXaiDomains) yield return $"DOMAIN-SUFFIX,{d},{G.Grok}";
        if (Has("mrs_xai")) yield return RuleSet("mrs_xai");
        foreach (var d in RuleCatalog.CodingAndCreativeAiDomains) yield return $"DOMAIN-SUFFIX,{d},{G.CodingAi}";
        if (Has("mrs_perplexity")) yield return RuleSet("mrs_perplexity");
        if (Has("mrs_ai_all")) yield return RuleSet("mrs_ai_all");
        foreach (var cidr in RuleCatalog.TelegramCidrs) yield return $"IP-CIDR,{cidr},{G.Global},no-resolve"; // 10
        foreach (var d in RuleCatalog.GlobalProxyDomains) yield return $"DOMAIN-SUFFIX,{d},{G.Global}";
        foreach (var d in RuleCatalog.DirectCnDomains) yield return $"DOMAIN-SUFFIX,{d},DIRECT";            // 11
        if (Has("mrs_cn_domains")) yield return RuleSet("mrs_cn_domains");
        if (Has("mrs_cn_ip")) yield return RuleSet("mrs_cn_ip");
        yield return "GEOIP,CN,DIRECT,no-resolve";
        yield return $"MATCH,{G.Global}";                                                                  // 12
    }
}
