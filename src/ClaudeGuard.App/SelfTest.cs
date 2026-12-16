// src/ClaudeGuard.App/SelfTest.cs
using System.IO;
using System.Text;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Subscriptions;
using ClaudeGuard.Core.SystemEnv;
using Microsoft.Extensions.DependencyInjection;

namespace ClaudeGuard.App;

public static class SelfTest
{
    /// <returns>0 = 无 Fail；1 = 存在 Fail；2 = 自测本身异常</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            await using var provider = Bootstrapper.BuildServices(includeUi: false);
            var sb = new StringBuilder();
            bool testTakeover = args.Contains("--test-takeover", StringComparer.OrdinalIgnoreCase);

            if (testTakeover)
            {
                var assets = provider.GetRequiredService<ICoreAssetBootstrapper>();
                var subs = provider.GetRequiredService<ISubscriptionService>();
                var env = provider.GetRequiredService<IEnvironmentService>();
                var core = provider.GetRequiredService<ICoreService>();

                var st = assets.GetStatus();
                sb.AppendLine($"[ASSETS] Ready={st.Ready} Core={st.CoreInstalled} MissingReq=[{string.Join(",", st.MissingRequired)}]");
                if (await subs.GetActiveAsync().ConfigureAwait(false) is null)
                {
                    var imp = await subs.AutoImportFromLocalAsync().ConfigureAwait(false);
                    sb.AppendLine($"[AUTO-IMPORT] Ok={imp.Ok} Msg={imp.Message}");
                }

                var preMode = await core.RefreshModeAsync().ConfigureAwait(false);
                sb.AppendLine($"[PRE-MODE] {preMode}");

                var takeover = await env.TakeOverAsync(new TakeoverOptions(
                    TakeOverExternalClash: preMode == VpnRuntimeMode.ExternalClash,
                    EnableKillSwitch: true,
                    IncludeClaudeCodeInKillSwitch: true,
                    SyncUserEnvProxy: true)).ConfigureAwait(false);
                sb.AppendLine($"[TAKEOVER] AllOk={takeover.AllOk}");
                sb.AppendLine(takeover.ToString());

                if (takeover.AllOk)
                {
                    await Task.Delay(2500).ConfigureAwait(false);
                    var runner2 = provider.GetRequiredService<AuditRunner>();
                    var res2 = await runner2.RunAllAsync(progress: null, CancellationToken.None).ConfigureAwait(false);
                    sb.AppendLine($"[BUILTIN-AUDIT] Fail={res2.Count(r => r.Level == CheckLevel.Fail)} Warn={res2.Count(r => r.Level == CheckLevel.Warn)} Pass={res2.Count(r => r.Level == CheckLevel.Pass)}");
                    foreach (var r in res2)
                        sb.AppendLine($"  [{r.Level,-4}] {r.Key,-10} ({r.ElapsedMs,5}ms) | {r.Detail}");
                }

                var restore = await env.RestoreAsync().ConfigureAwait(false);
                sb.AppendLine($"[RESTORE] AllOk={restore.AllOk}");
                sb.AppendLine(restore.ToString());

                var reportText = sb.ToString();
                Console.WriteLine(reportText);
                await WriteOutIfRequestedAsync(args, reportText).ConfigureAwait(false);
                return takeover.AllOk && restore.AllOk ? 0 : 1;
            }

            var runner = provider.GetRequiredService<AuditRunner>();
            var results = await runner.RunAllAsync(progress: null, CancellationToken.None).ConfigureAwait(false);

            var lines = results.Select(r => $"[{r.Level,-4}] {r.Key,-10} ({r.ElapsedMs,5}ms) | {r.Detail}").ToList();
            var report = string.Join(Environment.NewLine, lines);
            Console.WriteLine(report);
            await WriteOutIfRequestedAsync(args, report).ConfigureAwait(false);
            return results.Any(r => r.Level == CheckLevel.Fail) ? 1 : 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            await WriteOutIfRequestedAsync(args, ex.ToString()).ConfigureAwait(false);
            return 2;
        }
    }

    private static async Task WriteOutIfRequestedAsync(string[] args, string content)
    {
        var outIdx = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        if (outIdx >= 0 && outIdx + 1 < args.Length)
        {
            var path = Path.GetFullPath(args[outIdx + 1]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content).ConfigureAwait(false);
        }
    }
}
