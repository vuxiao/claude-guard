// src/ClaudeGuard.Core/Accounts/AppLauncher.cs
using System.Diagnostics;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.SystemEnv;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Accounts;

public interface IAppLauncher
{
    Task<OperationResult> LaunchAsync(AccountPlatformKind kind, string slot, Uri? startUrl = null, RegionProfile? profile = null, CancellationToken ct = default);
}

/// <summary>
/// UI 进程本身是标准令牌（asInvoker），直接 Process.Start 即为非提权启动——
/// 不再需要复制 explorer 令牌（原 SecurityHelpers.LaunchUnelevated，失败时会静默以管理员身份启动）。
/// 调用前由 LaunchCoordinator 执行 PreLaunchGate（第 13、18 章）。
/// </summary>
public sealed class AppLauncher(
    ClaudeInstallLocator locator,
    ClaudeWebPlatform web,
    ClaudeClientConfig claudeConfig,
    ICoreService core,
    ILogger<AppLauncher> logger) : IAppLauncher
{
    /// <summary>可能让 Claude 绕过 TUN / 改变 TLS 校验 / 注入代码的变量：一律从子进程环境中移除。</summary>
    private static readonly string[] StrippedVariables =
    [
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "all_proxy", "no_proxy",
        "NODE_OPTIONS", "ELECTRON_RUN_AS_NODE", "NODE_EXTRA_CA_CERTS", "SSL_CERT_FILE", "SSL_CERT_DIR", "NODE_TLS_REJECT_UNAUTHORIZED",
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"
    ];

    private const string NoProxyList = "localhost,127.0.0.1,::1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,169.254.0.0/16,.local";

    public Task<OperationResult> LaunchAsync(AccountPlatformKind kind, string slot, Uri? startUrl = null, RegionProfile? profile = null, CancellationToken ct = default)
    {
        var p = profile ?? RegionProfileResolver.Resolve(null, null);
        return kind switch
        {
            AccountPlatformKind.ClaudeDesktop => LaunchDesktopAsync(p, ct),
            AccountPlatformKind.Web => LaunchWebAsync(slot, startUrl ?? new Uri("https://claude.ai/"), p, ct),
            AccountPlatformKind.ClaudeCode => Task.FromResult(LaunchCodeTerminal(p)),
            _ => Task.FromResult(OperationResult.Fail("未知平台"))
        };
    }

    private async Task<OperationResult> LaunchDesktopAsync(RegionProfile profile, CancellationToken ct)
    {
        var exe = locator.FindDesktopExecutable();
        if (exe is null) return OperationResult.Fail("未找到 Claude 桌面版，请先安装");

        // 只在 Claude 未运行时按当前出口 IP 画像改写其配置，避免与 Claude 自身写入竞争
        if (locator.FindProcesses(ProcessKind.ClaudeDesktop).Count == 0)
        {
            var locale = await claudeConfig.ApplyAsync(profile, ct).ConfigureAwait(false);
            if (!locale.Ok) logger.LogWarning("设置 Claude 语言失败：{Message}", locale.Message);
        }

        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        psi.ArgumentList.Add($"--lang={profile.Culture}");
        Sanitize(psi);
        psi.Environment["TZ"] = profile.IanaTimeZone;
        psi.Environment["LANG"] = profile.PosixLocale;
        psi.Environment["LC_ALL"] = profile.PosixLocale;
        return Start(psi, $"Claude 桌面版（{profile.DisplayName}）");
    }

    private async Task<OperationResult> LaunchWebAsync(string slot, Uri startUrl, RegionProfile profile, CancellationToken ct)
    {
        if (!SlotNames.IsValid(slot)) return OperationResult.Fail("无效槽位");
        if (startUrl.Scheme != Uri.UriSchemeHttps) return OperationResult.Fail("只允许打开 https 链接");
        var chrome = locator.FindChrome();
        if (chrome is null) return OperationResult.Fail("未找到 Google Chrome");
        if (core.ActiveProxyEndpoint is not { } ep) return OperationResult.Fail("VPN 未连接：网页隔离环境只能经代理打开");

        var profileDir = web.ProfileDirectory(slot);
        await ChromeProfileSeeder.SyncAsync(profileDir, slot, profile, ct).ConfigureAwait(false);

        var psi = new ProcessStartInfo(chrome) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(chrome)! };
        foreach (var arg in new[]
        {
            $"--user-data-dir={profileDir}",
            $"--lang={profile.Culture}",
            $"--accept-lang={profile.AcceptLanguages}",
            $"--proxy-server={ep.Socks5Uri}",
            "--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1",        // 一切 DNS 经 SOCKS5 远端解析
            "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
            "--disable-quic",
            "--no-first-run",
            "--no-default-browser-check",
            startUrl.AbsoluteUri
        }) psi.ArgumentList.Add(arg);
        Sanitize(psi);
        psi.Environment["TZ"] = profile.IanaTimeZone;
        psi.Environment["LANG"] = profile.PosixLocale;
        return Start(psi, $"网页隔离环境 {slot}（{profile.DisplayName}）");
    }

    private OperationResult LaunchCodeTerminal(RegionProfile profile) =>
        core.ActiveProxyEndpoint is { } ep
            ? StartTerminalWithEnvironment(ep, profile, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            : OperationResult.Fail("VPN 未连接，无法打开 Claude Code 终端");

    /// <summary>新控制台窗口 + 自定义环境：UseShellExecute=false + CREATE_NEW_CONSOLE。</summary>
    private OperationResult StartTerminalWithEnvironment(ProxyEndpoint ep, RegionProfile profile, string home)
    {
        var psi = new ProcessStartInfo(SystemTools.PowerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = home
        };
        psi.ArgumentList.Add("-NoExit");
        psi.ArgumentList.Add("-NoLogo");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add($"Write-Host '[Claude Code 终端 · 已对齐 {profile.DisplayName} ({profile.IanaTimeZone} / {profile.Culture})，输入 claude 启动]' -ForegroundColor Green");
        Sanitize(psi);
        foreach (var (k, v) in new Dictionary<string, string>
        {
            ["HTTP_PROXY"] = ep.HttpUri, ["HTTPS_PROXY"] = ep.HttpUri, ["ALL_PROXY"] = ep.Socks5Uri, ["NO_PROXY"] = NoProxyList,
            ["http_proxy"] = ep.HttpUri, ["https_proxy"] = ep.HttpUri, ["all_proxy"] = ep.Socks5Uri, ["no_proxy"] = NoProxyList,
            ["TZ"] = profile.IanaTimeZone, ["LANG"] = profile.PosixLocale, ["LC_ALL"] = profile.PosixLocale
        }) psi.Environment[k] = v;
        return Start(psi, $"Claude Code 终端（{profile.DisplayName}）");
    }

    private static void Sanitize(ProcessStartInfo psi)
    {
        foreach (var name in StrippedVariables) psi.Environment.Remove(name);
    }

    private OperationResult Start(ProcessStartInfo psi, string what)
    {
        try
        {
            using var p = Process.Start(psi);
            return p is null ? OperationResult.Fail($"启动{what}失败") : OperationResult.Success($"已启动{what}");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            logger.LogError(ex, "启动 {What} 失败", what);
            return OperationResult.Fail($"启动{what}失败：{ex.Message}", ex);
        }
    }
}
