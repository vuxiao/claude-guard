// tests/ClaudeGuard.Core.Tests/AdversarialTests.cs
using System.Net;
using ClaudeGuard.Core.Accounts;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Audit.Checks;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.Subscriptions;
using ClaudeGuard.Core.Subscriptions.UriParsers;
using ClaudeGuard.Core.SystemEnv;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ClaudeGuard.Core.Tests;

public sealed class AdversarialTests
{
    private static SubscriptionParser CreateParser() =>
        new(
        [
            new VlessUriParser(),
            new VmessUriParser(),
            new TrojanUriParser(),
            new ShadowsocksUriParser(),
            new Hysteria2UriParser()
        ], new ProxyNodePolicy());

    [Fact]
    public void SubscriptionParser_SurvivesMalformedGarbageAndInjectionAttempts()
    {
        var parser = CreateParser();

        // 1. Empty / whitespace / garbage
        Assert.Empty(parser.Parse("", false).Nodes);
        Assert.Empty(parser.Parse("   \r\n\t ", false).Nodes);
        Assert.Empty(parser.Parse("not-a-valid-uri\nvless://\nvmess://!!!not-base64!!!\nss://broken", false).Nodes);

        // 2. YAML attempting to inject direct proxy / dangerous outbound / duplicate names
        var evilYaml = """
            external-controller: 0.0.0.0:9090
            dns:
              nameserver: [223.5.5.5]
            proxies:
              - name: DIRECT
                type: direct
              - name: EvilShell
                type: unknown-type
                server: 127.0.0.1
                port: 1
              - name: US-Node
                type: ss
                server: 1.2.3.4
                port: 443
                cipher: aes-128-gcm
                password: test-password
              - name: US-Node
                type: ss
                server: 1.2.3.5
                port: 443
                cipher: aes-128-gcm
                password: test-password
            """;
        var rep = parser.Parse(evilYaml, false);
        // Must drop DIRECT/unknown-type, keep only valid whitelisted nodes, and deduplicate names
        Assert.Equal(2, rep.Nodes.Count);
        Assert.Equal("US-Node", rep.Nodes[0].Name);
        Assert.Equal("US-Node #2", rep.Nodes[1].Name);
        Assert.True(rep.Skipped.Count >= 2);
    }

    [Theory]
    [InlineData("DOMAIN-SUFFIX,claude.ai,DIRECT")]
    [InlineData("DOMAIN-SUFFIX,anthropic.com,DIRECT")]
    [InlineData("MATCH,DIRECT")]
    [InlineData("MATCH,PROXY")]
    [InlineData("DOMAIN,example.com,PROXY\nexternal-controller: 0.0.0.0:9090")]
    public void CustomRuleValidator_BlocksBypassAndInjectionPayloads(string payload)
    {
        var result = new CustomRuleValidator().Validate(payload);
        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task EnvironmentSnapshotStore_DetectsHmacTamperingAndQuarantines()
    {
        var root = Path.Combine(Path.GetTempPath(), "cg-adv-snap-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root);
            paths.EnsureUserDirectories();
            var secrets = new DpapiSecretStore(paths);
            var integrity = new SnapshotIntegrity(paths, secrets);
            var store = new EnvironmentSnapshotStore(paths, integrity, NullLogger<EnvironmentSnapshotStore>.Instance);

            var snap = new EnvironmentSnapshot(
                EnvironmentSnapshot.CurrentVersion,
                DateTimeOffset.Now,
                "China Standard Time",
                "zh-CN",
                null,
                [],
                false,
                new Dictionary<string, string?>(),
                null,
                [],
                new HashSet<TakeoverItem> { TakeoverItem.TimeZone });

            await store.SaveAsync(snap, CancellationToken.None);
            var ok = await store.LoadAsync(CancellationToken.None);
            Assert.Equal(SnapshotLoadState.Valid, ok.State);

            // Tamper with a real byte inside the Base64 payload to guarantee HMAC mismatch
            var raw = await File.ReadAllTextAsync(paths.EnvironmentSnapshotFile);
            var marker = "\"payload\":";
            var idx = raw.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            Assert.True(idx >= 0);
            var quoteStart = raw.IndexOf('"', idx + marker.Length) + 1;
            var chars = raw.ToCharArray();
            chars[quoteStart] = chars[quoteStart] == 'A' ? 'B' : 'A';
            await File.WriteAllTextAsync(paths.EnvironmentSnapshotFile, new string(chars));

            var loaded = await store.LoadAsync(CancellationToken.None);
            Assert.Equal(SnapshotLoadState.Tampered, loaded.State);
            Assert.Null(loaded.Snapshot);
            Assert.False(string.IsNullOrEmpty(loaded.QuarantinedTo));
            Assert.True(File.Exists(loaded.QuarantinedTo));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ChromeProfileSeeder_SurvivesCorruptedJsonWithoutThrowingOrOverwriting()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cg-adv-chrome-" + Guid.NewGuid().ToString("N"));
        try
        {
            var defDir = Path.Combine(dir, "Default");
            Directory.CreateDirectory(defDir);
            var prefsPath = Path.Combine(defDir, "Preferences");
            var brokenContent = "{ this is truncated invalid json";
            await File.WriteAllTextAsync(prefsPath, brokenContent);

            var jp = RegionProfileResolver.Resolve("JP", "Asia/Tokyo", "Tokyo");
            await ChromeProfileSeeder.SyncAsync(dir, "A", jp, CancellationToken.None);

            // Must not throw and must not destroy the broken Preferences file
            Assert.Equal(brokenContent, await File.ReadAllTextAsync(prefsPath));
            // Local State (which didn't exist) should still be created cleanly
            Assert.True(File.Exists(Path.Combine(dir, "Local State")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task BaselineStore_HandlesHighConcurrencyWithoutCorruption()
    {
        var root = Path.Combine(Path.GetTempPath(), "cg-adv-base-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root);
            paths.EnsureUserDirectories();
            var store = new BaselineStore(paths, NullLogger<BaselineStore>.Instance);

            var tasks = Enumerable.Range(0, 20).Select(async i =>
            {
                var key = new BaselineKey(AccountPlatformKind.ClaudeDesktop, i % 2 == 0 ? "A" : "B");
                var b = new AccountBaseline(
                    DateTimeOffset.Now, "US", "Pacific Standard Time", "en-US", "US",
                    $"204.202.1.{i}", "San Jose", "AS2914", "SJC", "HOST", "1.0");
                await store.SaveAsync(key, b);
                var read = await store.GetAsync(key);
                Assert.NotNull(read);
            });
            await Task.WhenAll(tasks);

            var all = await store.GetAllAsync();
            Assert.Equal(2, all.Count);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("", "", "")]
    [InlineData("   ", "Mars/Olympus", "Nowhere")]
    [InlineData("ZZ", "Invalid/Zone", "Unknown")]
    [InlineData("UK", "Europe/London", "London")]
    [InlineData("us", "America/Chicago", "Chicago")]
    public void RegionProfileResolver_AlwaysReturnsValidWindowsTimeZoneOnGarbageInput(string? cc, string? iana, string? city)
    {
        var p = RegionProfileResolver.Resolve(cc, iana, city);
        Assert.False(string.IsNullOrWhiteSpace(p.WindowsTimeZoneId));
        var tz = TimeZoneInfo.FindSystemTimeZoneById(p.WindowsTimeZoneId);
        Assert.NotNull(tz);
        Assert.True(p.ChromeCountryId > 0);
    }

    [Fact]
    public async Task AuditChecks_CatchChinaDnsLeakRegionBlockAndMismatchTimeZone()
    {
        var badSnap = new ProbeSnapshot(
            DateTimeOffset.UtcNow,
            VpnRuntimeMode.BuiltInCore,
            ProxyEndpoint.BuiltIn,
            new NetUtil.TunInterface("ClaudeGuardTUN", "Meta Tunnel", "198.18.0.1", IsOurs: true),
            [new ExitInfo(IPAddress.Parse("198.51.100.42"), "US", "San Jose", "AS2914", "NTT", "ipinfo.io", TimeZone: "America/Los_Angeles", ElapsedMs: 120)],
            new CloudflareTrace(true, "198.51.100.42", "US", "SJC", "TLSv1.3", "X25519", "off", 100),
            new DnsEcho(true, "114.114.114.114", "China - China Telecom", "CN", 50),
            null,
            new EdgeProbe(true, 403, RegionBlocked: true, CfChallenged: false, "ray-1", 80),
            new EdgeProbe(true, 405, RegionBlocked: false, CfChallenged: false, "ray-2", 90),
            null,
            "China Standard Time",
            "zh-CN",
            ["240e:1234::1"],
            null,
            WinInetProxyEnabled: true,
            "19.0",
            "2.1",
            new Dictionary<string, string>(),
            StunElapsedMs: 40);

        var ctx = new AuditContext(badSnap, null, new AppSettings());

        Assert.Equal(CheckLevel.Fail, (await new DnsLeakCheck().RunAsync(ctx, CancellationToken.None)).Level);
        Assert.Equal(CheckLevel.Fail, (await new EdgeRiskCheck().RunAsync(ctx, CancellationToken.None)).Level);
        Assert.Equal(CheckLevel.Fail, (await new TimeZoneCheck().RunAsync(ctx, CancellationToken.None)).Level);
        Assert.Equal(CheckLevel.Warn, (await new LocaleCheck().RunAsync(ctx, CancellationToken.None)).Level);
        Assert.Equal(CheckLevel.Fail, (await new Ipv6Check().RunAsync(ctx, CancellationToken.None)).Level);
        Assert.Equal(CheckLevel.Warn, (await new ProxySignatureCheck().RunAsync(ctx, CancellationToken.None)).Level);
    }

    [Fact]
    public void UpstreamChainConfig_PassesSecurityPolicyAndPreventsRoutingLoops()
    {
        var builder = new MihomoConfigBuilder(new UsNodeMatcher());
        var res = builder.BuildUpstreamChain(
            upstreamPort: 10808,
            routing: RoutingMode.Rule,
            customRules: [],
            controllerSecret: "test-secret-123",
            availableRuleSets: new HashSet<string>());

        Assert.True(res.Ok, res.Message);
        var yaml = res.Value!;
        Assert.True(ConfigSecurityPolicy.Validate(yaml).Ok);
        Assert.Contains("ClaudeGuardTUN", yaml);
        Assert.Contains("PROCESS-NAME,xray.exe,DIRECT", yaml);
        Assert.Contains("PROCESS-NAME,verge-mihomo.exe,DIRECT", yaml);
        Assert.Contains("DOMAIN-SUFFIX,claude.ai,Claude 专属", yaml);
        Assert.Contains("10808", yaml);

        // Reject invalid ports (including our own MixedPort 17897 which would self-loop!)
        Assert.False(builder.BuildUpstreamChain(17897, RoutingMode.Rule, [], "secret", new HashSet<string>()).Ok);
        Assert.False(builder.BuildUpstreamChain(0, RoutingMode.Rule, [], "secret", new HashSet<string>()).Ok);
    }
}
