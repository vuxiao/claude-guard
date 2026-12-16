// src/ClaudeGuard.Core/Mihomo/RuleCatalog.cs
using System.Collections.Immutable;

namespace ClaudeGuard.Core.Mihomo;

/// <summary>全部内置分流数据的唯一来源（原 RuleEngine L29-199）。只放数据，不放逻辑。</summary>
public static class RuleCatalog
{
    public static class Groups
    {
        public const string AiMain = "AI 总主力";
        public const string Claude = "Claude 专属";
        public const string OpenAi = "OpenAI / GPT";
        public const string GeminiAgy = "Gemini 与反重力";
        public const string Grok = "Grok / xAI";
        public const string CodingAi = "AI 编程与创作";
        public const string UsPool = "纯净节点容灾池";
        public const string Finance = "金融支付防风控";
        public const string Global = "全球代理";
    }

    /// <summary>节点页展示顺序（替代 ClashController L130-132 的子串猜测）。</summary>
    public static readonly ImmutableArray<string> GroupOrder =
    [
        Groups.Claude, Groups.AiMain, Groups.UsPool, Groups.OpenAi, Groups.GeminiAgy,
        Groups.Grok, Groups.CodingAi, Groups.Finance, Groups.Global
    ];

    /// <summary>只允许美国出口的组。</summary>
    public static readonly ImmutableHashSet<string> AiGroups = ImmutableHashSet.Create(StringComparer.Ordinal,
        Groups.AiMain, Groups.Claude, Groups.OpenAi, Groups.GeminiAgy, Groups.Grok, Groups.CodingAi, Groups.UsPool);

    public const string HealthCheckUrl = "http://cp.cloudflare.com/generate_204";

    /// <summary>审计探针域名：精确固定到 Claude 组，使探针测得的出口与 Claude 一致。</summary>
    public static readonly ImmutableArray<(string Type, string Value)> AuditProbeRules =
    [
        ("DOMAIN-SUFFIX", "ipinfo.io"),
        ("DOMAIN-SUFFIX", "ipwho.is"),
        ("DOMAIN-SUFFIX", "ip-api.com"),          // 含 edns.ip-api.com（DNS 泄露探针）
        ("DOMAIN", "www.cloudflare.com"),        // /cdn-cgi/trace；不再用 DOMAIN-SUFFIX,cloudflare.com（BUG-24）
        ("DOMAIN-SUFFIX", "peeringdb.com")
    ];

    public static readonly ImmutableArray<string> PinnedClaudeDomains =
    [
        "claude.ai", "claude.com", "anthropic.com", "claudeusercontent.com",
        "challenges.cloudflare.com", "datadoghq.com", "segment.io", "stripe.com",
        "stripe.network", "stripecdn.com", "intercom.io", "intercomcdn.com", "intercomassets.com"
    ];

    public static readonly ImmutableArray<int> PinnedStunPorts = [3478, 5349, 19302];

    public static readonly ImmutableArray<string> TopHardRejectRules =
    [
        "IP-CIDR6,::/0,REJECT,no-resolve",
        "AND,((NETWORK,UDP),(DST-PORT,443)),REJECT",
        "DST-PORT,853,REJECT"
    ];

    public static readonly ImmutableArray<string> LanDirectRules =
    [
        "IP-CIDR,127.0.0.0/8,DIRECT,no-resolve",
        "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve",
        "IP-CIDR,172.16.0.0/12,DIRECT,no-resolve",
        "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve",
        "IP-CIDR,100.64.0.0/10,DIRECT,no-resolve"
    ];

    public static readonly ImmutableArray<string> AntiLeakRejectRules =
    [
        "DOMAIN-SUFFIX,gs-loc.apple.com,REJECT",
        "DOMAIN-SUFFIX,gs-loc-cn.apple.com,REJECT",
        @"DOMAIN-REGEX,^stun[0-9-]*\.,REJECT",            // 原 DOMAIN-KEYWORD,stun.（误伤任何含 "stun." 的域名）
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
    ];

    public static readonly ImmutableArray<string> ClaudeExtraDomains =
    [
        "clau.de", "claude.dev", "ant.dev", "anthropic.team",
        "claude.fedstart.com", "claude.findahelpline.com",
        "hcaptcha.com", "newassets.hcaptcha.com",
        "statsig.anthropic.com", "statsigapi.net", "featuregates.org",
        "sentry.io", "sentry.dev", "servd-anthropic-website.b-cdn.net"
    ];

    /// <summary>实时哨兵监控的域名 = 固定域名 ∪ 额外域名（原 L40-48 手工维护的第三份列表）。</summary>
    public static readonly ImmutableArray<string> ClaudeWatchedDomains =
        PinnedClaudeDomains.Concat(ClaudeExtraDomains).Distinct(StringComparer.OrdinalIgnoreCase).ToImmutableArray();

    public static readonly ImmutableArray<string> OpenAiDomains =
    [
        "openai.com", "chatgpt.com", "chat.com", "sora.com", "ai.com",
        "oaistatic.com", "oaiusercontent.com", "oaistatsig.com",
        "auth0.openai.com", "openai-api.arkoselabs.com",
        "livekit.cloud", "livekit.io", "identrust.com", "chatgpt.site"
    ];

    public static readonly ImmutableArray<string> GeminiAntigravityDomains =
    [
        // Antigravity（反重力）核心与 Cloud Code Assist API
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
        // Antigravity 依赖的 Google 登录与二进制分发
        "accounts.google.com", "oauth2.googleapis.com", "edgedl.me.gvt1.com"
    ];

    public static readonly ImmutableArray<string> GeminiKeywords = ["cloudcode-pa", "antigravity"];

    public static readonly ImmutableArray<string> GrokXaiDomains =
    [
        "grok.com", "x.ai", "grokbot.com",
        "x.com", "twitter.com", "twimg.com", "t.co"
    ];

    public static readonly ImmutableArray<string> CodingAndCreativeAiDomains =
    [
        // AI IDE 与编程代理
        "cursor.com", "cursor.sh", "cursorapi.com",
        "windsurf.ai", "codeium.com", "exafunction.com",
        "githubcopilot.com", "copilot.github.com",
        "kiro.dev", "trae.ai", "augmentcode.com", "devin.ai", "cognition.ai",
        "replit.com", "v0.dev", "v0.app", "lovable.dev", "bolt.new", "stackblitz.com",
        // 通用 AI、搜索与代理
        "perplexity.ai", "manus.im", "manus.ai", "poe.com",
        "mistral.ai", "cohere.ai", "cohere.com", "groq.com", "together.ai", "openrouter.ai",
        "huggingface.co", "hf.co", "replicate.com", "fireworks.ai", "cerebras.ai",
        // 创作类 AI（图像 / 视频 / 音频）
        "midjourney.com", "suno.com", "suno.ai", "udio.com",
        "elevenlabs.io", "runwayml.com", "pika.art", "luma.ai", "lumalabs.ai", "ideogram.ai",
        // 共享登录与人机验证（必须与 AI 出口一致）
        "auth0.com", "recaptcha.net", "arkoselabs.com", "funcaptcha.com",
        "datadome.co", "fingerprintjs.com", "fpjs.io",
        "apple-relay.cloudflare.com", "apple-relay.fastly-edge.com",
        "guzzoni.apple.com", "smoot.apple.com", "gspe1-ssl.ls.apple.com"
    ];

    public static readonly ImmutableArray<string> FinanceDomains =
    [
        "paypal.com", "paypalobjects.com", "wise.com", "coinbase.com",
        "biyapay.com", "biyapay.io", "bybit.com", "bytick.com", "bycsi.com",
        "okx.com", "okex.com", "oklink.com", "gate.io", "gateio.ws", "gatedata.org",
        "giffgaff.com", "bnesim.com", "saily.com", "kitesim.com"
    ];

    public static readonly ImmutableArray<string> TelegramCidrs =
    [
        "91.108.4.0/22", "91.108.8.0/22", "91.108.56.0/22", "149.154.160.0/20"
    ];

    public static readonly ImmutableArray<string> GlobalProxyDomains =
    [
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
    ];

    public static readonly ImmutableArray<string> DirectCnDomains =
    [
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
    ];

    /// <summary>规则集定义：名称、行为、文件名（与 core-manifest.json 的 dataAssets 对应）、目标组。</summary>
    public sealed record RuleSetDef(string ProviderName, string Behavior, string FileName, string Target, bool NoResolve = false);

    public static readonly ImmutableArray<RuleSetDef> RuleSets =
    [
        new("mrs_anthropic", "domain", "anthropic.mrs", Groups.Claude),
        new("mrs_openai", "domain", "openai.mrs", Groups.OpenAi),
        new("mrs_gemini", "domain", "gemini.mrs", Groups.GeminiAgy),
        new("mrs_xai", "domain", "xai.mrs", Groups.Grok),
        new("mrs_perplexity", "domain", "perplexity.mrs", Groups.CodingAi),
        new("mrs_ai_all", "domain", "ai-all.mrs", Groups.AiMain),
        new("mrs_cn_domains", "domain", "cn-domains.mrs", "DIRECT"),
        new("mrs_cn_ip", "ipcidr", "cn-ip.mrs", "DIRECT", NoResolve: true)
    ];
}
