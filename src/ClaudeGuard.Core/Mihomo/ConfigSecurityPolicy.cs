// src/ClaudeGuard.Core/Mihomo/ConfigSecurityPolicy.cs
using System.Collections.Immutable;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Subscriptions;
using YamlDotNet.RepresentationModel;

namespace ClaudeGuard.Core.Mihomo;

/// <summary>Elevator 在写入 runtime 目录、调用 mihomo -t 之前执行；UI 侧在生成后也执行一次（便于早发现问题）。</summary>
public static class ConfigSecurityPolicy
{
    private static readonly ImmutableHashSet<string> AllowedTopLevelKeys = ImmutableHashSet.Create(StringComparer.Ordinal,
        "mixed-port", "bind-address", "allow-lan", "mode", "log-level", "ipv6", "unified-delay", "tcp-concurrent",
        "find-process-mode", "external-controller", "secret", "external-controller-cors", "profile",
        "tun", "sniffer", "dns", "proxies", "proxy-groups", "rule-providers", "rules");

    public static OperationResult Validate(string yaml)
    {
        if (yaml.Length > PrivilegedLimits.MaxConfigChars) return OperationResult.Fail("配置过大");
        YamlMappingNode root;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode m)
                return OperationResult.Fail("配置必须是单个 YAML 映射文档");
            root = m;
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            return OperationResult.Fail($"YAML 解析失败（第 {ex.Start.Line} 行）：{ex.Message}");
        }

        foreach (var key in root.Children.Keys)
        {
            var k = (key as YamlScalarNode)?.Value ?? "";
            if (!AllowedTopLevelKeys.Contains(k)) return OperationResult.Fail($"不允许的顶层键：{k}");
        }

        if (Scalar(root, "external-controller") != Brand.ControllerAddress)
            return OperationResult.Fail($"external-controller 必须是 {Brand.ControllerAddress}");
        if (Scalar(root, "allow-lan") is { } lan && lan != "false")
            return OperationResult.Fail("allow-lan 必须为 false");
        if (Scalar(root, "bind-address") is { } bind && bind != Brand.LoopbackHost)
            return OperationResult.Fail("bind-address 必须为 127.0.0.1");
        if (Scalar(root, "mixed-port") != Brand.MixedPort.ToString())
            return OperationResult.Fail($"mixed-port 必须为 {Brand.MixedPort}");
        if (string.IsNullOrEmpty(Scalar(root, "secret")))
            return OperationResult.Fail("控制器必须设置 secret");

        if (root.Children.TryGetValue(new YamlScalarNode("tun"), out var tunNode) && tunNode is YamlMappingNode tun
            && Scalar(tun, "device") != Brand.TunDeviceName)
            return OperationResult.Fail($"tun.device 必须为 {Brand.TunDeviceName}");

        if (root.Children.TryGetValue(new YamlScalarNode("rule-providers"), out var provNode) && provNode is YamlMappingNode providers)
        {
            foreach (var (_, value) in providers.Children)
            {
                if (value is not YamlMappingNode p) return OperationResult.Fail("rule-providers 条目格式错误");
                var path = Scalar(p, "path") ?? "";
                if (!path.StartsWith("ruleset/", StringComparison.Ordinal) || path.Contains("..") || Path.IsPathRooted(path)
                    || path.IndexOfAny(['\\', ':']) >= 0)
                    return OperationResult.Fail($"rule-provider 路径必须位于 ruleset/ 下：{path}");
                var url = Scalar(p, "url") ?? "";
                if (!url.StartsWith("https://", StringComparison.Ordinal))
                    return OperationResult.Fail("rule-provider 只允许 HTTPS 地址");
                if (Scalar(p, "type") is not ("http" or "file"))
                    return OperationResult.Fail("rule-provider 类型只允许 http / file");
            }
        }

        if (root.Children.TryGetValue(new YamlScalarNode("proxies"), out var proxiesNode))
        {
            if (proxiesNode is not YamlSequenceNode proxies) return OperationResult.Fail("proxies 必须是列表");
            foreach (var item in proxies.Children)
            {
                if (item is not YamlMappingNode px) return OperationResult.Fail("proxies 条目必须是映射");
                var check = ProxyNodePolicy.ValidateYaml(px);
                if (!check.Ok) return check;
            }
        }
        return OperationResult.Success();
    }

    private static string? Scalar(YamlMappingNode map, string key) =>
        map.Children.TryGetValue(new YamlScalarNode(key), out var n) && n is YamlScalarNode s ? s.Value : null;
}

public static class PrivilegedLimits
{
    public const int MaxConfigChars = 4 * 1024 * 1024;
}
