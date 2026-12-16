// src/ClaudeGuard.Core/SystemEnv/RegionProfileResolver.cs
using ClaudeGuard.Core.Common;

namespace ClaudeGuard.Core.SystemEnv;

/// <summary>
/// 根据当前出口 IP 的国家代码与 IANA 时区，智能解析完整全栈环境画像：
/// Windows 时区、IANA TZ、系统/客户端区域、Accept-Language、POSIX LANG、Chromium countryid_at_install 与 variations_country。
/// </summary>
public sealed record RegionProfile(
    string CountryCode,
    string WindowsTimeZoneId,
    string IanaTimeZone,
    string Culture,
    string AcceptLanguages,
    string PosixLocale,
    int ChromeCountryId,
    string VariationsCountry,
    string DisplayName,
    bool IsClaudeSupported);

public static class RegionProfileResolver
{
    private static readonly HashSet<string> BlockedCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        "CN", "HK", "MO", "RU", "BY", "KP", "IR", "SY", "CU"
    };

    private static readonly Dictionary<string, (string WinTz, string Iana, string Culture, string Label)> CountryDefaults =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["US"] = ("Pacific Standard Time", "America/Los_Angeles", "en-US", "美国"),
            ["CA"] = ("Eastern Standard Time", "America/Toronto", "en-CA", "加拿大"),
            ["GB"] = ("GMT Standard Time", "Europe/London", "en-GB", "英国"),
            ["UK"] = ("GMT Standard Time", "Europe/London", "en-GB", "英国"),
            ["JP"] = ("Tokyo Standard Time", "Asia/Tokyo", "en-US", "日本"),
            ["SG"] = ("Singapore Standard Time", "Asia/Singapore", "en-SG", "新加坡"),
            ["AU"] = ("AUS Eastern Standard Time", "Australia/Sydney", "en-AU", "澳大利亚"),
            ["KR"] = ("Korea Standard Time", "Asia/Seoul", "en-US", "韩国"),
            ["TW"] = ("Taipei Standard Time", "Asia/Taipei", "en-US", "台湾"),
            ["DE"] = ("W. Europe Standard Time", "Europe/Berlin", "en-US", "德国"),
            ["FR"] = ("Romance Standard Time", "Europe/Paris", "en-US", "法国"),
            ["NL"] = ("W. Europe Standard Time", "Europe/Amsterdam", "en-US", "荷兰"),
            ["IE"] = ("GMT Standard Time", "Europe/Dublin", "en-IE", "爱尔兰"),
            ["CH"] = ("W. Europe Standard Time", "Europe/Zurich", "en-US", "瑞士"),
            ["SE"] = ("W. Europe Standard Time", "Europe/Stockholm", "en-US", "瑞典"),
        };

    public static bool IsSupportedCountry(string? countryCode) =>
        !string.IsNullOrWhiteSpace(countryCode) && !BlockedCountries.Contains(countryCode.Trim());

    public static int ComputeChromeCountryId(string countryCode)
    {
        var cc = (countryCode ?? "US").Trim().ToUpperInvariant();
        if (cc.Length < 2) cc = "US";
        return (cc[0] << 8) | cc[1];
    }

    public static RegionProfile Resolve(string? countryCode, string? ianaTimeZone, string? city = null)
    {
        var cc = (countryCode ?? "").Trim().ToUpperInvariant();
        if (cc == "UK") cc = "GB";
        if (string.IsNullOrEmpty(cc)) cc = Brand.TargetCountry;

        bool supported = !BlockedCountries.Contains(cc);
        CountryDefaults.TryGetValue(cc, out var def);
        string culture = !string.IsNullOrEmpty(def.Culture) ? def.Culture : Brand.TargetCulture;
        string label = !string.IsNullOrEmpty(def.Label) ? def.Label : cc;
        if (!string.IsNullOrWhiteSpace(city)) label = $"{label} · {city}";

        string winTz = !string.IsNullOrEmpty(def.WinTz) ? def.WinTz : Brand.TargetTimeZoneId;
        string iana = !string.IsNullOrEmpty(def.Iana) ? def.Iana : Brand.TargetIanaTimeZone;

        if (!string.IsNullOrWhiteSpace(ianaTimeZone))
        {
            var trimmedIana = ianaTimeZone.Trim();
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmedIana, out var converted) && !string.IsNullOrEmpty(converted))
            {
                winTz = converted;
                iana = trimmedIana;
            }
        }

        string acceptLang = culture.Equals("en-US", StringComparison.OrdinalIgnoreCase)
            ? "en-US,en"
            : $"{culture},en-US,en";
        string posix = culture.Replace('-', '_') + ".UTF-8";
        int chromeCountryId = ComputeChromeCountryId(cc);
        string variationsCountry = cc.ToLowerInvariant();

        return new RegionProfile(
            cc, winTz, iana, culture, acceptLang, posix, chromeCountryId, variationsCountry, label, supported);
    }
}
