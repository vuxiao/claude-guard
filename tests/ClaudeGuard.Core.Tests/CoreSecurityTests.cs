// tests/ClaudeGuard.Core.Tests/CoreSecurityTests.cs
using System.Buffers.Binary;
using System.Net;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Subscriptions;
using Xunit;

namespace ClaudeGuard.Core.Tests;

public sealed class CoreSecurityTests
{
    [Fact]
    public void CoreManifest_HasValidOfficialUrlAndRealSha256()
    {
        var m = CoreAssetManifest.Current;
        Assert.Equal(64, m.CoreZipSha256.Length);
        Assert.All(m.CoreZipSha256, c => Assert.True(Uri.IsHexDigit(c)));
        Assert.StartsWith("https://github.com/MetaCubeX/mihomo/releases/download/", m.CoreZipUrl);
        Assert.EndsWith(".exe", m.CoreExeEntryName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UsNodeMatcher_MatchesUsVariantsAndRejectsTransit()
    {
        var matcher = new UsNodeMatcher();
        Assert.True(matcher.IsUs("US01 - Silicon Valley"));
        Assert.True(matcher.IsUs("Ashburn-02"));
        Assert.True(matcher.IsUs("🇺🇸 San Jose"));
        Assert.False(matcher.IsUs("HK-US Transit"));
        Assert.False(matcher.IsUs("South America 01"));
    }

    [Fact]
    public void CustomRuleValidator_BlocksMatchAndClaudeDirectBypass()
    {
        var validator = new CustomRuleValidator();
        var r1 = validator.Validate("MATCH,DIRECT");
        Assert.False(r1.IsValid);

        var r2 = validator.Validate("DOMAIN-SUFFIX,claude.ai,DIRECT");
        Assert.False(r2.IsValid);

        var r3 = validator.Validate("DOMAIN-SUFFIX,example.com,DIRECT");
        Assert.True(r3.IsValid);
    }

    [Fact]
    public void ConfigSecurityPolicy_RejectsDangerousKeysAndDirectProxy()
    {
        var bad1 = "mixed-port: 17897\nallow-lan: true\nexternal-controller: 127.0.0.1:19097\n";
        Assert.False(ConfigSecurityPolicy.Validate(bad1).Ok);

        var bad2 = "mixed-port: 17897\nallow-lan: false\nexternal-controller: 0.0.0.0:19097\n";
        Assert.False(ConfigSecurityPolicy.Validate(bad2).Ok);

        var bad3 = "mixed-port: 17897\nallow-lan: false\nexternal-controller: 127.0.0.1:19097\nproxies:\n  - name: spoof\n    type: direct\n";
        Assert.False(ConfigSecurityPolicy.Validate(bad3).Ok);
    }

    [Fact]
    public void StunClient_ParsesXorMappedIpv4AndRejectsWrongTxId()
    {
        byte[] txId = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        byte[] buf = new byte[32];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), 0x0101);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), 12);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4, 4), 0x2112A442);
        txId.CopyTo(buf, 8);
        // XOR-MAPPED-ADDRESS attr (0x0020), len 8
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(20, 2), 0x0020);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(22, 2), 8);
        buf[25] = 0x01; // IPv4
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(26, 2), (ushort)(54321 ^ (0x2112A442 >> 16)));
        uint ip = 0x01020304; // 1.2.3.4
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(28, 4), ip ^ 0x2112A442);

        var ep = StunClient.ParseBindingResponse(buf, txId);
        Assert.NotNull(ep);
        Assert.Equal(IPAddress.Parse("1.2.3.4"), ep!.Address);
        Assert.Equal(54321, ep.Port);

        byte[] wrongTx = [9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9];
        Assert.Null(StunClient.ParseBindingResponse(buf, wrongTx));
    }

    [Fact]
    public void BaselineComparer_DistinguishesHardAndSoftDrift()
    {
        var prev = new AccountBaseline(DateTimeOffset.UtcNow, "US", Brand.TargetTimeZoneId, "en-US", "United States", "1.2.3.4", "San Jose", "AS2914", "SJC", "HOST1", "19.0");
        var soft = prev with { ExitIp = "5.6.7.8", City = "Los Angeles" };
        var dSoft = BaselineComparer.Compare(prev, soft);
        Assert.False(dSoft.HasHard);
        Assert.True(dSoft.HasSoft);

        var hard = prev with { Country = "HK" };
        var dHard = BaselineComparer.Compare(prev, hard);
        Assert.True(dHard.HasHard);
    }

    [Fact]
    public void DiagnosticsExporter_RedactsIpv4LastTwoOctets()
    {
        Assert.Equal("198.51.*.*", DiagnosticsExporter.RedactIp("198.51.100.42"));
    }

    [Fact]
    public void AuditScore_ComputesExpectedPenalties()
    {
        var results = new[]
        {
            new CheckResult("a", "A", CheckCategory.Network, CheckLevel.Pass, "ok"),
            new CheckResult("b", "B", CheckCategory.Network, CheckLevel.Warn, "warn"),
            new CheckResult("c", "C", CheckCategory.Network, CheckLevel.Fail, "fail")
        };
        Assert.Equal(100 - AuditScore.WarnPenalty - AuditScore.FailPenalty, AuditScore.Compute(results));
    }
}
