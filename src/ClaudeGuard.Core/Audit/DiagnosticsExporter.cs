// src/ClaudeGuard.Core/Audit/DiagnosticsExporter.cs
using System.Text;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.Audit;

public sealed class DiagnosticsExporter(IAppPaths paths)
{
    public async Task<string> ExportAsync(
        ProbeSnapshot? snap,
        IReadOnlyList<CheckResult> results,
        bool includeSensitiveDetails,
        CancellationToken ct)
    {
        Directory.CreateDirectory(paths.LogsDir);
        var outPath = Path.Combine(paths.LogsDir, $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        var sb = new StringBuilder();
        sb.AppendLine($"=== {Brand.ProductName} {Brand.Version} 诊断报告 ===");
        sb.AppendLine($"生成时间: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"脱敏模式: {(includeSensitiveDetails ? "原文（含完整 IP）" : "已脱敏")}");

        if (snap is not null)
        {
            var primary = snap.Exits.FirstOrDefault();
            var ipText = primary?.Ip.ToString() ?? snap.Trace?.Ip ?? "--";
            if (!includeSensitiveDetails) ipText = RedactIp(ipText);
            sb.AppendLine($"模式: {snap.Mode} | 出口: {ipText} ({primary?.Country ?? snap.Trace?.Loc ?? "--"}) | CF PoP: {snap.Trace?.Colo ?? "--"}");
            sb.AppendLine($"时区: {snap.TimeZoneId} | 区域: {snap.UserLocale} | WinINET代理: {(snap.WinInetProxyEnabled ? "开" : "关")}");
        }

        sb.AppendLine();
        sb.AppendLine($"--- {results.Count} 项体检明细 ---");
        foreach (var r in results)
        {
            var detail = r.Detail ?? r.Summary;
            if (!includeSensitiveDetails) detail = RedactText(detail);
            sb.AppendLine($"[{r.Level,-7}] {r.Title,-14} ({r.ElapsedMs,4}ms) | {detail}");
        }

        await AtomicFile.WriteAllTextAsync(outPath, sb.ToString(), ct).ConfigureAwait(false);
        return outPath;
    }

    internal static string RedactIp(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.*.*" : "***";
    }

    private static string RedactText(string s)
    {
        var user = Environment.UserName;
        if (!string.IsNullOrEmpty(user))
            s = s.Replace(user, "<USER>", StringComparison.OrdinalIgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(
            s, @"\b(\d{1,3}\.\d{1,3})\.\d{1,3}\.\d{1,3}\b", "$1.*.*");
    }
}
