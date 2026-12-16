// tests/ClaudeGuard.Core.Tests/RegionProfileTests.cs
using System.Text.Json.Nodes;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.SystemEnv;
using Xunit;

namespace ClaudeGuard.Core.Tests;

public sealed class RegionProfileTests
{
    [Theory]
    [InlineData("US", "America/Los_Angeles", "San Jose", "Pacific Standard Time", "en-US", "en-US,en", "en_US.UTF-8", 21843, "us", true)]
    [InlineData("US", "America/New_York", "New York", "Eastern Standard Time", "en-US", "en-US,en", "en_US.UTF-8", 21843, "us", true)]
    [InlineData("GB", "Europe/London", "London", "GMT Standard Time", "en-GB", "en-GB,en-US,en", "en_GB.UTF-8", 18242, "gb", true)]
    [InlineData("JP", "Asia/Tokyo", "Tokyo", "Tokyo Standard Time", "en-US", "en-US,en", "en_US.UTF-8", 19024, "jp", true)]
    [InlineData("SG", "Asia/Singapore", "Singapore", "Singapore Standard Time", "en-SG", "en-SG,en-US,en", "en_SG.UTF-8", 21319, "sg", true)]
    [InlineData("CN", "Asia/Shanghai", "Shanghai", "China Standard Time", "en-US", "en-US,en", "en_US.UTF-8", 17230, "cn", false)]
    [InlineData("HK", "Asia/Hong_Kong", "Hong Kong", "China Standard Time", "en-US", "en-US,en", "en_US.UTF-8", 18507, "hk", false)]
    public void Resolve_ProducesExactFullStackProfile(
        string cc, string iana, string city,
        string expectedWinTz, string expectedCulture, string expectedAccept, string expectedPosix,
        int expectedChromeId, string expectedVarCountry, bool expectedSupported)
    {
        var p = RegionProfileResolver.Resolve(cc, iana, city);
        Assert.Equal(expectedWinTz, p.WindowsTimeZoneId);
        Assert.Equal(expectedCulture, p.Culture);
        Assert.Equal(expectedAccept, p.AcceptLanguages);
        Assert.Equal(expectedPosix, p.PosixLocale);
        Assert.Equal(expectedChromeId, p.ChromeCountryId);
        Assert.Equal(expectedVarCountry, p.VariationsCountry);
        Assert.Equal(expectedSupported, p.IsClaudeSupported);
    }

    [Fact]
    public async Task ChromeProfileSeeder_DynamicallyMigratesRegionWithoutLosingUserKeys()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cg-profile-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var us = RegionProfileResolver.Resolve("US", "America/Los_Angeles", "San Jose");
            await ChromeProfileSeeder.SyncAsync(tempDir, "A", us, CancellationToken.None);

            // Inject custom user data into Preferences & Local State
            var prefsPath = Path.Combine(tempDir, "Default", "Preferences");
            var localStatePath = Path.Combine(tempDir, "Local State");
            var prefsNode = JsonNode.Parse(await File.ReadAllTextAsync(prefsPath))!.AsObject();
            prefsNode["user_bookmark_marker"] = "keep_me";
            await File.WriteAllTextAsync(prefsPath, prefsNode.ToJsonString());

            var stateNode = JsonNode.Parse(await File.ReadAllTextAsync(localStatePath))!.AsObject();
            stateNode["custom_key"] = 42;
            await File.WriteAllTextAsync(localStatePath, stateNode.ToJsonString());

            // Dynamically switch exit IP to London (GB)
            var gb = RegionProfileResolver.Resolve("GB", "Europe/London", "London");
            await ChromeProfileSeeder.SyncAsync(tempDir, "A", gb, CancellationToken.None);

            var updatedPrefs = JsonNode.Parse(await File.ReadAllTextAsync(prefsPath))!.AsObject();
            Assert.Equal("keep_me", updatedPrefs["user_bookmark_marker"]!.GetValue<string>());
            Assert.Equal(18242, updatedPrefs["countryid_at_install"]!.GetValue<int>());
            Assert.Equal("en-GB,en-US,en", updatedPrefs["intl"]!["accept_languages"]!.GetValue<string>());
            Assert.Equal("disable_non_proxied_udp", updatedPrefs["webrtc"]!["ip_handling_policy"]!.GetValue<string>());

            var updatedState = JsonNode.Parse(await File.ReadAllTextAsync(localStatePath))!.AsObject();
            Assert.Equal(42, updatedState["custom_key"]!.GetValue<int>());
            Assert.Equal("en-GB", updatedState["intl"]!["app_locale"]!.GetValue<string>());
            Assert.Equal("gb", updatedState["variations_country"]!.GetValue<string>());
            Assert.Equal("gb", updatedState["variations_permanent_overridden_country"]!.GetValue<string>());
            Assert.Equal("off", updatedState["dns_over_https"]!["mode"]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("US-San Jose 01", true)]
    [InlineData("日本 东京 01", true)]
    [InlineData("英国 伦敦 IEPL", true)]
    [InlineData("新加坡 狮城 SG-02", true)]
    [InlineData("德国 法兰克福 DE", true)]
    [InlineData("加拿大 多伦多 CA", true)]
    [InlineData("香港 HK-01", false)]
    [InlineData("中国 CN-Direct", false)]
    [InlineData("俄罗斯 RU-Moscow", false)]
    [InlineData("HK-US 中转专线", false)]
    [InlineData("剩余流量：100GB", false)]
    public void UsNodeMatcher_IncludesSupportedRegionsAndRejectsBlocked(string nodeName, bool expected)
    {
        var m = new ClaudeGuard.Core.Mihomo.UsNodeMatcher();
        Assert.Equal(expected, m.IsClaudeSupportedRegion(nodeName));
    }
}
