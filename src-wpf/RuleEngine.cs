using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeGuardStudio
{
    public class BuiltInRuleStats
    {
        public int ClaudePinnedCount;
        public int AntigravityGeminiCount;
        public int OpenAiCount;
        public int GrokCount;
        public int CodingAiCount;
        public int AntiLeakRejectCount;
        public int MrsRuleSetCount;
        public int CustomRulesCount;
        public int TotalRules;
    }

    public static class RuleEngine
    {
        public static readonly string CustomRulesFile = Path.Combine(CoreManager.AppRoot, "data", "custom-rules.txt");
        public static readonly string RulesetDir = Path.Combine(CoreManager.AppRoot, "core", "ruleset");

        // Clean Apple-style group names (clear, no clutter)
        public const string GroupAiMain     = "AI 总主力";
        public const string GroupClaude     = "Claude 专属";
        public const string GroupOpenAi     = "OpenAI / GPT";
        public const string GroupGeminiAgy  = "Gemini 与反重力";
        public const string GroupGrok       = "Grok / xAI";
        public const string GroupCodingAi   = "AI 编程与创作";
        public const string GroupUsPool     = "美国节点容灾池";
        public const string GroupFinance    = "金融支付防风控";
        public const string GroupGlobal     = "全球代理";

        // Shared watched domains for live sentinel leak inspection (single source of truth)
        public static readonly string[] ClaudeWatchedDomains = new string[]
        {
            "claude.ai", "claude.com", "anthropic.com", "claudeusercontent.com", "claude.fedstart.com",
            "clau.de", "claude.dev", "ant.dev", "anthropic.team",
            "challenges.cloudflare.com", "hcaptcha.com", "newassets.hcaptcha.com",
            "datadoghq.com", "segment.io", "stripe.com", "stripe.network", "stripecdn.com",
            "intercom.io", "intercomcdn.com", "intercomassets.com",
            "statsig.anthropic.com", "statsigapi.net", "featuregates.org", "sentry.io", "sentry.dev"
        };

        // Audit probe domains pinned to GroupClaude so health checks measure Claude's exact exit
        public static readonly string[] AuditProbeDomains = new string[]
        {
            "ipinfo.io", "ipwho.is", "ip-api.com", "cloudflare.com", "peeringdb.com"
        };
        public static readonly string[] PinnedClaudeDomains = new string[]
        {
            "claude.ai", "claude.com", "anthropic.com", "claudeusercontent.com",
            "challenges.cloudflare.com", "datadoghq.com", "segment.io", "stripe.com",
            "stripe.network", "stripecdn.com", "intercom.io", "intercomcdn.com", "intercomassets.com"
        };
        public static readonly string[] PinnedStunPorts = new string[] { "3478", "5349", "19302" };

        // Hard protocol-level blockers pinned at the VERY TOP of rules (before all domain rules!)
        public static readonly string[] TopHardRejectRules = new string[]
        {
            "IP-CIDR6,::/0,REJECT,no-resolve",
            "AND,((NETWORK,UDP),(DST-PORT,443)),REJECT",
            "DST-PORT,853,REJECT"
        };

        // Anti-leak REJECT rules (domains & HTTPDNS)
        public static readonly string[] AntiLeakRejectRules = new string[]
        {
            "DOMAIN-SUFFIX,gs-loc.apple.com,REJECT",
            "DOMAIN-SUFFIX,gs-loc-cn.apple.com,REJECT",
            "DOMAIN-REGEX,^stun\\.,REJECT",
            "DOMAIN-SUFFIX,cloudflareinsights.com,REJECT",
            "DOMAIN-SUFFIX,dns.alidns.com,REJECT",
            "DOMAIN-SUFFIX,doh.pub,REJECT",
            "DOMAIN-SUFFIX,doh.360.cn,REJECT",
            "DOMAIN-SUFFIX,httpdns.alicdn.com,REJECT",
            "DOMAIN,httpdns.danuoyi.tbcache.com,REJECT",
            "DOMAIN,httpdns.n.netease.com,REJECT",
            "DOMAIN,httpdns.push.oppomobile.com,REJECT",
            "DOMAIN,dns.weixin.qq.com.cn,REJECT",
            "IP-CIDR,119.29.29.98/32,REJECT,no-resolve",
            "IP-CIDR,119.29.29.99/32,REJECT,no-resolve",
            "IP-CIDR,203.107.1.33/32,REJECT,no-resolve",
            "IP-CIDR,203.107.1.34/32,REJECT,no-resolve"
        };

        // 1. Anthropic / Claude extra domains (complete 2026-12 v19.9903.1 app.asar + ion-dist.asar audit)
        public static readonly string[] ClaudeExtraDomains = new string[]
        {
            "clau.de", "claude.dev", "ant.dev", "anthropic.team",
            "claude.fedstart.com", "claude.findahelpline.com",
            "hcaptcha.com", "newassets.hcaptcha.com",
            "statsig.anthropic.com", "statsigapi.net", "featuregates.org",
            "sentry.io", "sentry.dev", "servd-anthropic-website.b-cdn.net"
        };

        // 2. OpenAI / ChatGPT / Sora / Codex full domains
        public static readonly string[] OpenAiDomains = new string[]
        {
            "openai.com", "chatgpt.com", "chat.com", "sora.com", "ai.com",
            "oaistatic.com", "oaiusercontent.com", "oaistatsig.com",
            "auth0.openai.com", "openai-api.arkoselabs.com",
            "livekit.cloud", "livekit.io", "identrust.com", "chatgpt.site"
        };

        // 3. Google Antigravity (反重力) + Gemini + AI Studio + Jules + NotebookLM
        public static readonly string[] GeminiAntigravityDomains = new string[]
        {
            // Antigravity (反重力) Core & Cloud Code Assist APIs
            "antigravity.google", "antigravity-unleash.goog", "antigravity.com",
            "cloudcode-pa.googleapis.com", "daily-cloudcode-pa.googleapis.com",
            "daily-cloudcode-pa.sandbox.googleapis.com", "sandbox.googleapis.com",
            "businessaicode.googleapis.com", "aicode.googleapis.com", "aida.googleapis.com",
            "aiplatform.googleapis.com", "alkalimakersuite-pa.clients6.google.com",
            // Gemini / AI Studio / DeepMind / Labs / NotebookLM / Jules
            "gemini.google.com", "bard.google.com", "aistudio.google.com",
            "makersuite.google.com", "ai.google.dev", "generativeai.google",
            "generativelanguage.googleapis.com", "deepmind.com", "deepmind.google",
            "notebooklm.google.com", "labs.google", "jules.google.com", "opal.withgoogle.com",
            // Required Google Auth & Binary Delivery for Antigravity
            "accounts.google.com", "oauth2.googleapis.com", "edgedl.me.gvt1.com"
        };

        // 4. xAI / Grok + X (required for Grok integrated auth/media)
        public static readonly string[] GrokXaiDomains = new string[]
        {
            "grok.com", "x.ai", "grokbot.com",
            "x.com", "twitter.com", "twimg.com", "t.co"
        };

        // 5. AI Coding, Search, Creative & Anti-Bot Captcha ecosystem
        public static readonly string[] CodingAndCreativeAiDomains = new string[]
        {
            // AI IDEs & Coding Agents
            "cursor.com", "cursor.sh", "cursorapi.com",
            "windsurf.ai", "codeium.com", "exafunction.com",
            "githubcopilot.com", "copilot.github.com",
            "kiro.dev", "trae.ai", "augmentcode.com", "devin.ai", "cognition.ai",
            "replit.com", "v0.dev", "v0.app", "lovable.dev", "bolt.new", "stackblitz.com",
            // General AI, Search & Agents
            "perplexity.ai", "manus.im", "manus.ai", "poe.com",
            "mistral.ai", "cohere.ai", "cohere.com", "groq.com", "together.ai", "openrouter.ai",
            "huggingface.co", "hf.co", "replicate.com", "fireworks.ai", "cerebras.ai",
            // Creative AI (Image / Video / Audio)
            "midjourney.com", "suno.com", "suno.ai", "udio.com",
            "elevenlabs.io", "runwayml.com", "pika.art", "luma.ai", "lumalabs.ai", "ideogram.ai",
            // Shared Auth & Anti-Bot Captcha (must share exact AI exit IP!)
            "auth0.com", "recaptcha.net", "arkoselabs.com", "funcaptcha.com",
            "datadome.co", "fingerprintjs.com", "fpjs.io",
            "apple-relay.cloudflare.com", "apple-relay.fastly-edge.com",
            "guzzoni.apple.com", "smoot.apple.com", "gspe1-ssl.ls.apple.com"
        };

        // 6. Finance & Payment anti-risk
        public static readonly string[] FinanceDomains = new string[]
        {
            "paypal.com", "paypalobjects.com", "wise.com", "coinbase.com",
            "biyapay.com", "biyapay.io", "bybit.com", "bytick.com", "bycsi.com",
            "okx.com", "okex.com", "oklink.com", "gate.io", "gateio.ws", "gatedata.org",
            "giffgaff.com", "bnesim.com", "saily.com", "kitesim.com"
        };

        // 7. Global international services
        public static readonly string[] GlobalProxyDomains = new string[]
        {
            "google.com", "googleapis.com", "googleusercontent.com", "gstatic.com",
            "bing.com", "bingapis.com",
            "youtube.com", "ytimg.com", "googlevideo.com",
            "github.com", "githubusercontent.com", "githubassets.com",
            "facebook.com", "fbcdn.net", "fbsbx.com", "meta.com", "instagram.com", "cdninstagram.com", "threads.net",
            "whatsapp.com", "whatsapp.net", "wa.me",
            "discord.com", "discordapp.com", "discordapp.net", "discord.gg", "discord.media",
            "reddit.com", "redd.it", "redditmedia.com", "redditstatic.com",
            "telegram.org", "t.me", "tdesktop.com",
            "cloudflare.com", "netflix.com", "nflxvideo.net", "spotify.com", "twitch.tv",
            "linux.do", "termius.com", "testflight.apple.com"
        };

        // 8. High-frequency CN Direct domains (plus official cn-domains.mrs 530KB!)
        public static readonly string[] DirectCnDomains = new string[]
        {
            "cmbchina.com", "cmbimg.com", "icbc.com.cn", "icbc-ltd.com", "abchina.com", "abchina.com.cn",
            "alipay.com", "alipayobjects.com", "taobao.com", "tmall.com", "goofish.com", "cainiao.com", "alicdn.com", "aliyun.com",
            "jd.com", "360buyimg.com", "pinduoduo.com", "yangkeduo.com", "pddpic.com",
            "dewu.com", "poizon.com", "weidian.com", "geilicdn.com", "zhuanzhuan.com", "meituan.com",
            "deepseek.com", "doubao.com", "volces.com",
            "qq.com", "weixin.qq.com", "wechat.com", "tencent.com", "qpic.cn", "gtimg.cn", "qlogo.cn",
            "douyin.com", "douyinvod.com", "douyinpic.com", "bytedance.com", "byteimg.com", "snssdk.com",
            "xiaohongshu.com", "xhscdn.com", "weibo.com", "weibo.cn", "weibocdn.com",
            "huya.com", "msstatic.com", "163.com", "126.net", "bilibili.com", "bilivideo.com", "hdslb.com",
            "baidu.com", "baidupcs.com", "bdstatic.com", "zhihu.com", "amap.com",
            "icloud.com.cn", "apple.com.cn", "cdn-apple.com", "push.apple.com",
            "cn"
        };

        public static List<string> LoadCustomRules()
        {
            var list = new List<string>();
            try
            {
                if (File.Exists(CustomRulesFile))
                {
                    foreach (var raw in File.ReadAllLines(CustomRulesFile, Encoding.UTF8))
                    {
                        string s = raw.Trim();
                        if (string.IsNullOrEmpty(s) || s.StartsWith("#")) continue;
                        list.Add(s);
                    }
                }
            }
            catch { }
            return list;
        }

        private static readonly Regex RuleLinePattern = new Regex(
            @"^(DOMAIN|DOMAIN-SUFFIX|DOMAIN-KEYWORD|DOMAIN-REGEX|IP-CIDR|IP-CIDR6|GEOIP|DST-PORT|SRC-PORT|PROCESS-NAME|RULE-SET|AND|OR|NOT),.+,.+$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly HashSet<string> AllowedRuleTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DIRECT", "REJECT",
            GroupAiMain, GroupClaude, GroupOpenAi, GroupGeminiAgy, GroupGrok,
            GroupCodingAi, GroupFinance, GroupGlobal, GroupUsPool
        };

        public static bool ValidateCustomRules(string content, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(content)) return true;
            var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            for (int i = 0; i < lines.Length; i++)
            {
                string s = lines[i].Trim();
                if (string.IsNullOrEmpty(s) || s.StartsWith("#")) continue;
                if (s.StartsWith("MATCH,", StringComparison.OrdinalIgnoreCase))
                {
                    error = string.Format("第 {0} 行不允许自定义 MATCH 规则（会覆盖全局兜底分流）", i + 1);
                    return false;
                }
                if (!RuleLinePattern.IsMatch(s))
                {
                    error = string.Format("第 {0} 行规则格式无效：{1}（示例：DOMAIN-SUFFIX,example.com,Claude 专属）", i + 1, s);
                    return false;
                }
                // SEC-16: Validate target policy and prevent routing Claude watched domains to DIRECT
                var parts = s.Split(',');
                string target = parts[parts.Length - 1].Trim();
                if (string.Equals(target, "no-resolve", StringComparison.OrdinalIgnoreCase) && parts.Length >= 3)
                    target = parts[parts.Length - 2].Trim();
                if (!AllowedRuleTargets.Contains(target))
                {
                    error = string.Format("第 {0} 行目标策略无效：{1}（仅允许 DIRECT / REJECT 或内置策略组名）", i + 1, target);
                    return false;
                }
                if (parts.Length >= 2 && !string.Equals(target, GroupClaude, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(target, GroupAiMain, StringComparison.OrdinalIgnoreCase))
                {
                    string val = parts[1].Trim().ToLowerInvariant();
                    bool hitsClaude = PinnedClaudeDomains.Any(d => val == d || val.EndsWith("." + d)) ||
                                      ClaudeExtraDomains.Any(d => val == d || val.EndsWith("." + d));
                    if (hitsClaude)
                    {
                        error = string.Format("第 {0} 行禁止将 Claude 核心域名（{1}）路由到 {2}（防泄露保护）", i + 1, val, target);
                        return false;
                    }
                }
            }
            return true;
        }

        public static void SaveCustomRules(string content)
        {
            SecurityHelpers.AtomicWriteAllText(CustomRulesFile, content ?? "");
        }

        public static BuiltInRuleStats GetStats()
        {
            var custom = LoadCustomRules();
            int mrsCount = 0;
            try
            {
                if (Directory.Exists(RulesetDir))
                    mrsCount = Directory.GetFiles(RulesetDir, "*.mrs").Length;
            }
            catch { }

            int pinned = PinnedClaudeDomains.Length + PinnedStunPorts.Length;
            int total = pinned + AntiLeakRejectRules.Length + ClaudeExtraDomains.Length +
                        OpenAiDomains.Length + GeminiAntigravityDomains.Length + GrokXaiDomains.Length +
                        CodingAndCreativeAiDomains.Length + FinanceDomains.Length + GlobalProxyDomains.Length +
                        DirectCnDomains.Length + custom.Count + mrsCount + 10;

            return new BuiltInRuleStats
            {
                ClaudePinnedCount = pinned + ClaudeExtraDomains.Length,
                AntigravityGeminiCount = GeminiAntigravityDomains.Length,
                OpenAiCount = OpenAiDomains.Length,
                GrokCount = GrokXaiDomains.Length,
                CodingAiCount = CodingAndCreativeAiDomains.Length,
                AntiLeakRejectCount = AntiLeakRejectRules.Length,
                MrsRuleSetCount = mrsCount,
                CustomRulesCount = custom.Count,
                TotalRules = total
            };
        }

        private static readonly Regex UsNodeRegex = new Regex(
            @"(美国|美國|美西|美东|美東|硅谷|圣何塞|聖何塞|洛杉矶|洛杉磯|西雅图|西雅圖|纽约|紐約|芝加哥|达拉斯|達拉斯|凤凰城|鳳凰城|俄勒冈|俄勒岡|华盛顿|邁阿密|迈阿密|亚特兰大|丹佛|拉斯维加斯|🇺🇸|(?<![A-Za-z])US(?![A-Za-z])|\bUSA\b|United\s*States|San\s*Jose|Los\s*Angeles|Silicon\s*Valley|California|Seattle|New\s*York|Chicago|Virginia|Ashburn|Miami|Atlanta|Denver|Las\s*Vegas|Washington|Dallas|Oregon|Phoenix)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NonUsAmericaRegex = new Regex(
            @"(South\s*America|Latin\s*America|南美|拉美|(?:HK|SG|JP|TW|KR|香港|新加坡|日本|台湾|韓國)\s*[-–—→>]\s*(?:US|美国|美國))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsUsNodeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (NonUsAmericaRegex.IsMatch(name)) return false;
            return UsNodeRegex.IsMatch(name);
        }

        public static string BuildStandaloneConfig(string rawProxiesBlock, List<string> proxyNames, string routingMode)
        {
            if (string.IsNullOrEmpty(routingMode)) routingMode = "rule";
            var sb = new StringBuilder();

            // 1. Core + Zero-Leak TUN + Sniffer + Zero-Leak DNS (dedicated 17897/19097 ports — zero conflict with Clash Verge)
            sb.AppendLine("mixed-port: " + CoreManager.BuiltInMixedPort);
            sb.AppendLine("allow-lan: false");
            sb.AppendLine("mode: " + routingMode);
            sb.AppendLine("log-level: warning");
            sb.AppendLine("ipv6: false");
            sb.AppendLine("unified-delay: true");
            sb.AppendLine("tcp-concurrent: true");
            sb.AppendLine("find-process-mode: strict");
            sb.AppendLine("external-controller: " + CoreManager.BuiltInEndpoint);
            sb.AppendLine("secret: " + YamlQuote(CoreManager.GetBuiltInSecret()));
            sb.AppendLine("external-controller-cors:");
            sb.AppendLine("  allow-origins: []");
            sb.AppendLine("  allow-private-network: false");
            sb.AppendLine("profile:");
            sb.AppendLine("  store-selected: true");
            sb.AppendLine("  store-fake-ip: true");
            sb.AppendLine();
            sb.AppendLine("tun:");
            sb.AppendLine("  enable: true");
            sb.AppendLine("  device: ClaudeGuardTUN");
            sb.AppendLine("  stack: system");
            sb.AppendLine("  auto-route: true");
            sb.AppendLine("  auto-detect-interface: true");
            sb.AppendLine("  strict-route: true");
            sb.AppendLine("  mtu: 1500");
            sb.AppendLine("  dns-hijack:");
            sb.AppendLine("    - any:53");
            sb.AppendLine("    - tcp://any:53");
            sb.AppendLine();
            sb.AppendLine("sniffer:");
            sb.AppendLine("  enable: true");
            sb.AppendLine("  force-dns-mapping: true");
            sb.AppendLine("  parse-pure-ip: true");
            sb.AppendLine("  sniff:");
            sb.AppendLine("    HTTP:");
            sb.AppendLine("      ports: [80, 8080-8880]");
            sb.AppendLine("      override-destination: true");
            sb.AppendLine("    TLS:");
            sb.AppendLine("      ports: [443, 8443]");
            sb.AppendLine("    QUIC:");
            sb.AppendLine("      ports: [443, 8443]");
            sb.AppendLine();
            sb.AppendLine("dns:");
            sb.AppendLine("  enable: true");
            sb.AppendLine("  ipv6: false");
            sb.AppendLine("  enhanced-mode: fake-ip");
            sb.AppendLine("  fake-ip-range: 198.18.0.1/16");
            sb.AppendLine("  fake-ip-filter:");
            sb.AppendLine("    - '*.lan'");
            sb.AppendLine("    - '*.local'");
            sb.AppendLine("    - localhost.ptlogin2.qq.com");
            sb.AppendLine("    - '+.msftconnecttest.com'");
            sb.AppendLine("    - '+.msftncsi.com'");
            sb.AppendLine("  respect-rules: true");
            sb.AppendLine("  default-nameserver:");
            sb.AppendLine("    - 223.5.5.5");
            sb.AppendLine("    - 119.29.29.29");
            sb.AppendLine("  proxy-server-nameserver:");
            sb.AppendLine("    - https://223.5.5.5/dns-query");
            sb.AppendLine("    - https://119.29.29.29/dns-query");
            sb.AppendLine("  direct-nameserver:");
            sb.AppendLine("    - https://223.5.5.5/dns-query");
            sb.AppendLine("    - https://119.29.29.29/dns-query");
            sb.AppendLine("  nameserver:");
            sb.AppendLine("    - https://1.1.1.1/dns-query");
            sb.AppendLine("    - https://8.8.8.8/dns-query");
            sb.AppendLine("  fallback: []");
            sb.AppendLine();

            // 2. Proxies block
            sb.AppendLine(rawProxiesBlock.TrimEnd());
            sb.AppendLine();

            // 3. Smart Proxy Groups (SEC-06: Fail-Closed! NEVER fall back to DIRECT or non-US nodes silently)
            var usNodes = proxyNames.Where(IsUsNodeName).ToList();
            var otherNodes = proxyNames.Where(n => !IsUsNodeName(n)).ToList();
            var ordered = new List<string>();
            foreach (var n in usNodes) ordered.Add(n);
            foreach (var n in otherNodes) ordered.Add(n);
            if (ordered.Count == 0) ordered.Add("REJECT");
            var usPool = usNodes.Count > 0 ? usNodes : new List<string> { "REJECT" };

            sb.AppendLine("proxy-groups:");
            AppendSelectGroup(sb, GroupAiMain, ordered, new string[] { GroupUsPool });
            AppendSelectGroup(sb, GroupClaude, new string[] { GroupAiMain }, ordered);
            AppendSelectGroup(sb, GroupOpenAi, new string[] { GroupAiMain }, ordered);
            AppendSelectGroup(sb, GroupGeminiAgy, new string[] { GroupAiMain }, ordered);
            AppendSelectGroup(sb, GroupGrok, new string[] { GroupAiMain }, ordered);
            AppendSelectGroup(sb, GroupCodingAi, new string[] { GroupAiMain }, ordered);
            AppendSelectGroup(sb, GroupFinance, new string[] { GroupAiMain }, ordered);
            AppendSelectGroup(sb, GroupGlobal, new string[] { GroupAiMain, GroupUsPool }, ordered, true);

            sb.AppendLine("  - name: " + YamlQuote(GroupUsPool));
            sb.AppendLine("    type: fallback");
            sb.AppendLine("    url: http://cp.cloudflare.com/generate_204");
            sb.AppendLine("    interval: 120");
            sb.AppendLine("    proxies:");
            foreach (var n in usPool) sb.AppendLine("      - " + YamlQuote(n));
            sb.AppendLine();

            // 4. Official MetaCubeX MRS Rule Providers (local cached + daily auto-update!)
            bool hasOpenAiMrs  = File.Exists(Path.Combine(RulesetDir, "openai.mrs"));
            bool hasAnthMrs    = File.Exists(Path.Combine(RulesetDir, "anthropic.mrs"));
            bool hasGeminiMrs  = File.Exists(Path.Combine(RulesetDir, "gemini.mrs"));
            bool hasXaiMrs     = File.Exists(Path.Combine(RulesetDir, "xai.mrs"));
            bool hasPerpMrs    = File.Exists(Path.Combine(RulesetDir, "perplexity.mrs"));
            bool hasAiAllMrs   = File.Exists(Path.Combine(RulesetDir, "ai-all.mrs"));
            bool hasCnDomMrs   = File.Exists(Path.Combine(RulesetDir, "cn-domains.mrs"));
            bool hasCnIpMrs    = File.Exists(Path.Combine(RulesetDir, "cn-ip.mrs"));

            if (hasOpenAiMrs || hasAnthMrs || hasGeminiMrs || hasXaiMrs || hasPerpMrs || hasAiAllMrs || hasCnDomMrs || hasCnIpMrs)
            {
                sb.AppendLine("rule-providers:");
                if (hasAnthMrs)   AppendMrsProvider(sb, "mrs_anthropic",  "domain", "ruleset/anthropic.mrs",  "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/anthropic.mrs");
                if (hasOpenAiMrs) AppendMrsProvider(sb, "mrs_openai",     "domain", "ruleset/openai.mrs",     "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/openai.mrs");
                if (hasGeminiMrs) AppendMrsProvider(sb, "mrs_gemini",     "domain", "ruleset/gemini.mrs",     "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/google-gemini.mrs");
                if (hasXaiMrs)    AppendMrsProvider(sb, "mrs_xai",        "domain", "ruleset/xai.mrs",        "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/xai.mrs");
                if (hasPerpMrs)   AppendMrsProvider(sb, "mrs_perplexity", "domain", "ruleset/perplexity.mrs", "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/perplexity.mrs");
                if (hasAiAllMrs)  AppendMrsProvider(sb, "mrs_ai_all",     "domain", "ruleset/ai-all.mrs",     "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/category-ai-!cn.mrs");
                if (hasCnDomMrs)  AppendMrsProvider(sb, "mrs_cn_domains", "domain", "ruleset/cn-domains.mrs", "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/cn.mrs");
                if (hasCnIpMrs)   AppendMrsProvider(sb, "mrs_cn_ip",      "ipcidr", "ruleset/cn-ip.mrs",      "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geoip/cn.mrs");
                sb.AppendLine();
            }

            // 5. Complete Granular 2026 Rules (BUG-25: LAN DIRECT before UDP/443 REJECT; SEC-16: CustomRules AFTER security rules!)
            sb.AppendLine("rules:");
            // LAN Private IPs DIRECT first so LAN services / local QUIC are never blocked
            sb.AppendLine("  - \"IP-CIDR,192.168.0.0/16,DIRECT,no-resolve\"");
            sb.AppendLine("  - \"IP-CIDR,10.0.0.0/8,DIRECT,no-resolve\"");
            sb.AppendLine("  - \"IP-CIDR,172.16.0.0/12,DIRECT,no-resolve\"");
            sb.AppendLine("  - \"IP-CIDR,127.0.0.0/8,DIRECT,no-resolve\"");
            sb.AppendLine("  - \"IP-CIDR,100.64.0.0/10,DIRECT,no-resolve\"");
            // Hard protocol-level blockers (forces pure TCP TLS 1.3, blocks public QUIC UDP/443, IPv6 & DoT)
            foreach (var hr in TopHardRejectRules)
                sb.AppendLine("  - " + YamlQuote(hr));
            // Audit probe domains pinned to GroupClaude so health checks measure Claude's exact exit
            foreach (var d in AuditProbeDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupClaude));
            // Top 16 pinned rules (Claude + STUN)
            foreach (var d in PinnedClaudeDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupClaude));
            foreach (var p in PinnedStunPorts)
                sb.AppendLine("  - " + YamlQuote("DST-PORT," + p + "," + GroupAiMain));

            // Anti-leak REJECT rules (pinned BEFORE custom rules!)
            foreach (var r in AntiLeakRejectRules)
                sb.AppendLine("  - " + YamlQuote(r));

            // Claude extra + official MRS (pinned BEFORE custom rules so custom rules cannot override Claude!)
            foreach (var d in ClaudeExtraDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupClaude));
            if (hasAnthMrs) sb.AppendLine("  - " + YamlQuote("RULE-SET,mrs_anthropic," + GroupClaude));

            // User custom rules (safe position: after all security & Claude pinned rules)
            foreach (var cr in LoadCustomRules())
                sb.AppendLine("  - " + YamlQuote(cr));

            // Finance anti-risk
            foreach (var d in FinanceDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupFinance));

            // OpenAI / ChatGPT / Sora + official MRS
            foreach (var d in OpenAiDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupOpenAi));
            if (hasOpenAiMrs) sb.AppendLine("  - " + YamlQuote("RULE-SET,mrs_openai," + GroupOpenAi));

            // Google Antigravity (反重力) + Gemini + AI Studio + official MRS
            foreach (var d in GeminiAntigravityDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupGeminiAgy));
            sb.AppendLine("  - " + YamlQuote("DOMAIN-KEYWORD,cloudcode-pa," + GroupGeminiAgy));
            sb.AppendLine("  - " + YamlQuote("DOMAIN-KEYWORD,antigravity," + GroupGeminiAgy));
            if (hasGeminiMrs) sb.AppendLine("  - " + YamlQuote("RULE-SET,mrs_gemini," + GroupGeminiAgy));

            // Grok / xAI + official MRS
            foreach (var d in GrokXaiDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupGrok));
            if (hasXaiMrs) sb.AppendLine("  - " + YamlQuote("RULE-SET,mrs_xai," + GroupGrok));

            // Coding / Creative AI + Perplexity + All non-CN AI MRS
            foreach (var d in CodingAndCreativeAiDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupCodingAi));
            if (hasPerpMrs) sb.AppendLine("  - " + YamlQuote("RULE-SET,mrs_perplexity," + GroupCodingAi));
            if (hasAiAllMrs) sb.AppendLine("  - " + YamlQuote("RULE-SET,mrs_ai_all," + GroupAiMain));

            // Telegram IP ranges
            sb.AppendLine("  - " + YamlQuote("IP-CIDR,91.108.4.0/22," + GroupGlobal + ",no-resolve"));
            sb.AppendLine("  - " + YamlQuote("IP-CIDR,91.108.8.0/22," + GroupGlobal + ",no-resolve"));
            sb.AppendLine("  - " + YamlQuote("IP-CIDR,91.108.56.0/22," + GroupGlobal + ",no-resolve"));
            sb.AppendLine("  - " + YamlQuote("IP-CIDR,149.154.160.0/20," + GroupGlobal + ",no-resolve"));

            // Global services
            foreach (var d in GlobalProxyDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + "," + GroupGlobal));

            // CN Direct domains + Official CN MRS
            foreach (var d in DirectCnDomains)
                sb.AppendLine("  - " + YamlQuote("DOMAIN-SUFFIX," + d + ",DIRECT"));
            if (hasCnDomMrs) sb.AppendLine("  - \"RULE-SET,mrs_cn_domains,DIRECT\"");
            if (hasCnIpMrs)  sb.AppendLine("  - \"RULE-SET,mrs_cn_ip,DIRECT,no-resolve\"");
            sb.AppendLine("  - \"GEOIP,CN,DIRECT\"");

            // Whitelist fallback to Global Proxy
            sb.AppendLine("  - " + YamlQuote("MATCH," + GroupGlobal));

            return sb.ToString();
        }

        private static void AppendSelectGroup(StringBuilder sb, string groupName, IEnumerable<string> head, IEnumerable<string> tail, bool addDirect = false)
        {
            sb.AppendLine("  - name: " + YamlQuote(groupName));
            sb.AppendLine("    type: select");
            sb.AppendLine("    proxies:");
            var seen = new HashSet<string>();
            foreach (var n in head) { if (seen.Add(n)) sb.AppendLine("      - " + YamlQuote(n)); }
            foreach (var n in tail) { if (seen.Add(n)) sb.AppendLine("      - " + YamlQuote(n)); }
            if (addDirect && seen.Add("DIRECT")) sb.AppendLine("      - DIRECT");
        }

        private static void AppendMrsProvider(StringBuilder sb, string name, string behavior, string relPath, string url)
        {
            sb.AppendLine("  " + name + ":");
            sb.AppendLine("    type: http");
            sb.AppendLine("    behavior: " + behavior);
            sb.AppendLine("    format: mrs");
            sb.AppendLine("    path: " + relPath);
            sb.AppendLine("    url: " + YamlQuote(url));
            sb.AppendLine("    interval: 86400");
        }

        public static string YamlQuote(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder(s.Length + 4);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"':  sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (char.IsSurrogate(c))
                        {
                            // Preserve valid surrogate pairs (e.g. emoji flags 🇺🇸), skip unpaired surrogates (SEC-24)
                            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                            {
                                sb.Append(c);
                                sb.Append(s[++i]);
                            }
                        }
                        else if (c < 0x20 || c == 0x7F || (c >= 0x80 && c <= 0x9F) || c == '\u2028' || c == '\u2029')
                        {
                            sb.AppendFormat("\\u{0:X4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
