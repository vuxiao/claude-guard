// src/ClaudeGuard.Core/Mihomo/UsNodeMatcher.cs
using System.Text.RegularExpressions;

namespace ClaudeGuard.Core.Mihomo;

public sealed partial class UsNodeMatcher
{
    // "US" / "USA" 前后不能紧邻英文字母：匹配 US01、US-1、[US]、🇺🇸US，不匹配 AUS、RUS、USDT、BUS
    [GeneratedRegex(
        @"(美国|美國|美西|美东|硅谷|圣何塞|洛杉矶|西雅图|纽约|芝加哥|达拉斯|凤凰城|俄勒冈|弗吉尼亚|迈阿密|亚特兰大|丹佛|拉斯维加斯|华盛顿|波士顿|休斯顿|费利蒙|圣克拉拉|🇺🇸|" +
        @"(?<![A-Za-z])USA?(?![A-Za-z])|United\s*States|America|San\s*Jose|Los\s*Angeles|California|Seattle|New\s*York|" +
        @"Chicago|Dallas|Oregon|Phoenix|Virginia|Ashburn|Miami|Atlanta|Denver|Las\s*Vegas|Washington|Silicon\s*Valley|" +
        @"Fremont|Santa\s*Clara|Boston|Houston|Kansas)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsPattern();

    [GeneratedRegex(@"(South\s*America|Latin\s*America|Central\s*America|南美|拉美|中美洲|(?:HK|SG|JP|TW|KR|香港|新加坡|日本|台湾|韓國)\s*[-–—→>]\s*(?:US|美国|美國))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NonUsAmericaPattern();

    /// <summary>机场常用的"信息占位节点"：选中后无法联网，不应进入任何组。</summary>
    [GeneratedRegex(@"(剩余流量|流量剩余|到期|过期|套餐|官网|重置|距离下次|Traffic\s*Left|Expire)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InformationalPattern();

    /// <summary>Claude 明确受限/不支持地区（中国大陆/港澳/俄罗斯/白俄/伊朗/朝鲜等）：绝不放入 AI 策略组。</summary>
    [GeneratedRegex(
        @"(香港|中國|中国|澳门|澳門|俄罗斯|俄羅斯|白俄|伊朗|朝鲜|朝鮮|🇭🇰|🇨🇳|🇲🇴|🇷🇺|" +
        @"(?<![A-Za-z])(HK|CN|MO|RU|BY|IR|KP)(?![A-Za-z])|Hong\s*Kong|China|Macau|Russia)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockedRegionPattern();

    /// <summary>Claude 官方支持的其他纯净地区（日/英/新/加/德/法/荷/澳/韩/台/爱尔兰/瑞士/瑞典等）。</summary>
    [GeneratedRegex(
        @"(日本|东京|東京|大阪|英国|英國|伦敦|倫敦|新加坡|狮城|獅城|加拿大|多伦多|温哥华|德国|德國|法兰克福|法国|法國|巴黎|荷兰|荷蘭|阿姆斯特丹|澳大利亚|澳洲|悉尼|韩国|韓國|首尔|台湾|台灣|台北|爱尔兰|瑞士|瑞典|🇯🇵|🇬🇧|🇸🇬|🇨🇦|🇩🇪|🇫🇷|🇳🇱|🇦🇺|🇰🇷|🇹🇼|" +
        @"(?<![A-Za-z])(JP|GB|UK|SG|CA|DE|FR|NL|AU|KR|TW|IE|CH|SE)(?![A-Za-z])|" +
        @"Japan|Tokyo|Osaka|United\s*Kingdom|Britain|London|Singapore|Canada|Toronto|Vancouver|Germany|Frankfurt|France|Paris|Netherlands|Amsterdam|Australia|Sydney|Korea|Seoul|Taiwan|Taipei|Ireland|Dublin|Switzerland|Sweden)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherSupportedRegionPattern();

    public bool IsInformational(string name) => InformationalPattern().IsMatch(name);

    public bool IsBlockedRegion(string name) => !string.IsNullOrWhiteSpace(name) && BlockedRegionPattern().IsMatch(name);

    public bool IsUs(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || IsInformational(name)) return false;
        if (NonUsAmericaPattern().IsMatch(name)) return false;
        return UsPattern().IsMatch(name);
    }

    /// <summary>是否为 Claude 支持的纯净地区节点（美/日/英/新/加/欧/澳/韩/台，且自动剔除港澳/大陆/俄及中转节点）。</summary>
    public bool IsClaudeSupportedRegion(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || IsInformational(name)) return false;
        if (IsBlockedRegion(name)) return false;
        if (NonUsAmericaPattern().IsMatch(name)) return false;
        return UsPattern().IsMatch(name) || OtherSupportedRegionPattern().IsMatch(name);
    }
}
