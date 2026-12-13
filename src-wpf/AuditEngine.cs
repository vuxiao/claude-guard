using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClaudeGuardStudio
{
    public enum CheckLevel
    {
        Pending,
        Ok,
        Warn,
        Fail
    }

    public class CheckResult
    {
        public string Key;
        public string Title;
        public CheckLevel Level;
        public string Detail;
        public long ElapsedMs;
        public bool IsCritical;

        public CheckResult(string key, string title, bool isCritical)
        {
            Key = key;
            Title = title;
            IsCritical = isCritical;
            Level = CheckLevel.Pending;
            Detail = "检测中...";
            ElapsedMs = 0;
        }
    }

    public class AuditSnapshot
    {
        public string ExitIp = "";
        public string ExitCountry = "";
        public string ExitCity = "";
        public string ExitOrg = "";
        public string ExitAsn = "";
        public string DnsGeo = "";
        public string DnsIp = "";
        public string CfColo = "";
        public string CfTls = "";
        public string CfWarp = "";
        public string CfIp = "";
        public string CfLoc = "";
        public string EdgeCfRay = "";
        public string EdgeErrorCode = "";
        public string EdgeCfMitigated = "";
        public int EdgeWebStatus = 0;
        public int EdgeApiStatus = 0;
        public long EdgeElapsedMs = 0;
        public string ClaudeDesktopVersion = "";
        public string ClaudeElectronVersion = "";
        public string ClaudeCliVersion = "";
        public string MachineHashShort = "";
        public bool ProxyPortUp = false;
        public bool TunUp = false;
    }

    public static partial class AuditEngine
    {
        public const string ProxyHost = "127.0.0.1";
        public static int ProxyPort { get { return CoreManager.GetActiveProxyPort(); } }
        public const string TargetCountry = "US";
        public const string TargetTimeZone = "Pacific Standard Time";
        public const string TargetCulture = "en-US";
        public static readonly string DataDir = Path.Combine(CoreManager.AppRoot, "data");
        public static readonly string LogDir = Path.Combine(DataDir, "logs");
        public static readonly string StudioLogPath = Path.Combine(LogDir, "studio-audit.log");
        public static readonly string ClaudeTrafficLogPath = Path.Combine(LogDir, "claude-traffic.log");
        public static readonly string BaselinesFile = Path.Combine(DataDir, "baselines.json");

        public class AccountBaseline
        {
            public string Slot;
            public string ExitIp = "";
            public string Country = "";
            public string City = "";
            public string Asn = "";
            public string CfColo = "";
            public string TimeZone = "";
            public string Culture = "";
            public string DnsCountry = "";
            public string MachineHash = "";
            public string ClientVersion = "";
            public string UpdatedAt = "";
        }

        public class BaselineDiffResult
        {
            public bool IsFirstTime;
            public bool HasHardDrift;  // country / tz / locale / dns country changed -> hard block
            public bool HasSoftDrift;  // IP / city / ASN / colo changed within US -> warn & require explicit confirm
            public AccountBaseline Previous;
            public AccountBaseline Current;
            public List<string> Diffs = new List<string>();
        }

        public static Dictionary<string, AccountBaseline> LoadBaselines()
        {
            var dict = new Dictionary<string, AccountBaseline>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(BaselinesFile))
                {
                    var jss = new JavaScriptSerializer();
                    var loaded = jss.Deserialize<Dictionary<string, AccountBaseline>>(File.ReadAllText(BaselinesFile, Encoding.UTF8));
                    if (loaded != null) dict = new Dictionary<string, AccountBaseline>(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch
            {
                SecurityHelpers.BackupCorruptFile(BaselinesFile);
            }
            return dict;
        }

        public static AccountBaseline GetBaselineForSlot(string slot)
        {
            var all = LoadBaselines();
            AccountBaseline b;
            return all.TryGetValue(slot ?? "A", out b) ? b : null;
        }

        public static void SaveBaselineForSlot(string slot, AccountBaseline b)
        {
            if (b == null) return;
            b.Slot = slot ?? "A";
            b.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            var all = LoadBaselines();
            all[b.Slot] = b;
            try
            {
                var jss = new JavaScriptSerializer();
                SecurityHelpers.AtomicWriteAllText(BaselinesFile, jss.Serialize(all));
            }
            catch { }
        }

        public static AccountBaseline CaptureBaselineFromSnapshot(string slot, AuditSnapshot snap)
        {
            TimeZoneInfo.ClearCachedData();
            CultureInfo.CurrentCulture.ClearCachedData();
            string dnsCountry = "";
            if (!string.IsNullOrEmpty(snap.DnsGeo))
            {
                int dash = snap.DnsGeo.IndexOf(" - ");
                dnsCountry = dash > 0 ? snap.DnsGeo.Substring(0, dash).Trim() : snap.DnsGeo.Trim();
            }
            string asnNum = ExtractAsnNumber(snap.ExitAsn);
            return new AccountBaseline
            {
                Slot = slot ?? "A",
                ExitIp = snap.ExitIp ?? "",
                Country = snap.ExitCountry ?? "",
                City = snap.ExitCity ?? "",
                Asn = string.IsNullOrEmpty(asnNum) ? (snap.ExitOrg ?? "") : ("AS" + asnNum),
                CfColo = snap.CfColo ?? "",
                TimeZone = TimeZoneInfo.Local.Id,
                Culture = CultureInfo.CurrentCulture.Name,
                DnsCountry = dnsCountry,
                MachineHash = string.IsNullOrEmpty(snap.MachineHashShort) ? GetReadOnlyMachineGuidHash() : snap.MachineHashShort,
                ClientVersion = snap.ClaudeDesktopVersion ?? "",
                UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            };
        }

        public static BaselineDiffResult CompareWithBaseline(string slot, AuditSnapshot snap)
        {
            var cur = CaptureBaselineFromSnapshot(slot, snap);
            var prev = GetBaselineForSlot(slot);
            var res = new BaselineDiffResult { Current = cur, Previous = prev };
            if (prev == null || string.IsNullOrEmpty(prev.ExitIp))
            {
                res.IsFirstTime = true;
                return res;
            }

            if (string.IsNullOrEmpty(cur.ExitIp))
            {
                res.HasHardDrift = true;
                res.Diffs.Add(string.Format("当前节点未获取到出口 IP（节点超时或 502），上次基线为 {0} ({1}, {2})",
                    prev.ExitIp, prev.City, prev.Country));
                return res;
            }

            if (!string.Equals(prev.Country, cur.Country, StringComparison.OrdinalIgnoreCase))
            {
                res.HasHardDrift = true;
                res.Diffs.Add(string.Format("出口国家变更：上次 {0} → 本次 {1}", prev.Country, string.IsNullOrEmpty(cur.Country) ? "未知" : cur.Country));
            }
            if (!string.Equals(prev.TimeZone, cur.TimeZone, StringComparison.OrdinalIgnoreCase))
            {
                res.HasHardDrift = true;
                res.Diffs.Add(string.Format("系统时区变更：上次 {0} → 本次 {1}", prev.TimeZone, cur.TimeZone));
            }
            if (!string.Equals(prev.Culture, cur.Culture, StringComparison.OrdinalIgnoreCase))
            {
                res.HasHardDrift = true;
                res.Diffs.Add(string.Format("系统区域变更：上次 {0} → 本次 {1}", prev.Culture, cur.Culture));
            }
            if (!string.IsNullOrEmpty(prev.DnsCountry) && !string.IsNullOrEmpty(cur.DnsCountry) &&
                !string.Equals(prev.DnsCountry, cur.DnsCountry, StringComparison.OrdinalIgnoreCase))
            {
                res.HasHardDrift = true;
                res.Diffs.Add(string.Format("DNS 国家变更：上次 {0} → 本次 {1}", prev.DnsCountry, cur.DnsCountry));
            }
            if (!string.Equals(prev.ExitIp, cur.ExitIp, StringComparison.OrdinalIgnoreCase))
            {
                res.HasSoftDrift = true;
                res.Diffs.Add(string.Format("出口 IP 漂移：上次 {0} → 本次 {1}", prev.ExitIp, cur.ExitIp));
            }
            if (!string.IsNullOrEmpty(prev.City) && !string.IsNullOrEmpty(cur.City) &&
                !string.Equals(prev.City, cur.City, StringComparison.OrdinalIgnoreCase))
            {
                res.HasSoftDrift = true;
                res.Diffs.Add(string.Format("出口城市漂移：上次 {0} → 本次 {1}", prev.City, cur.City));
            }
            if (!string.IsNullOrEmpty(prev.Asn) && !string.IsNullOrEmpty(cur.Asn) &&
                !string.Equals(prev.Asn, cur.Asn, StringComparison.OrdinalIgnoreCase))
            {
                res.HasSoftDrift = true;
                res.Diffs.Add(string.Format("运营商 ASN 变化：上次 {0} → 本次 {1}", prev.Asn, cur.Asn));
            }
            if (!string.IsNullOrEmpty(prev.CfColo) && !string.IsNullOrEmpty(cur.CfColo) &&
                !string.Equals(prev.CfColo, cur.CfColo, StringComparison.OrdinalIgnoreCase))
            {
                res.HasSoftDrift = true;
                res.Diffs.Add(string.Format("Cloudflare 节点变化：上次 {0} → 本次 {1}", prev.CfColo, cur.CfColo));
            }
            return res;
        }

        private static readonly object LogLock = new object();

        private static readonly string[] PinnedDomains = new string[]
        {
            "claude.ai", "claude.com", "anthropic.com", "claudeusercontent.com",
            "challenges.cloudflare.com", "datadoghq.com", "segment.io", "stripe.com",
            "stripe.network", "stripecdn.com", "intercom.io", "intercomcdn.com", "intercomassets.com"
        };

        private static readonly string[] PinnedPorts = new string[] { "3478", "5349", "19302" };

        static AuditEngine()
        {
            // Enable TLS 1.3 (0x3000) + TLS 1.2 explicitly (needed for csc.exe .NET 4.8 apps without app.config; never enables TLS 1.0/1.1)
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)0x3000 | SecurityProtocolType.Tls12; }
            catch { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
            ServicePointManager.DefaultConnectionLimit = 48;
        }

        public static void AppendClaudeTrafficLog(string message)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(LogDir);
                    if (File.Exists(ClaudeTrafficLogPath))
                    {
                        var fi = new FileInfo(ClaudeTrafficLogPath);
                        if (fi.Length > 512 * 1024)
                        {
                            string bak = ClaudeTrafficLogPath + ".1";
                            if (File.Exists(bak)) File.Delete(bak);
                            File.Move(ClaudeTrafficLogPath, bak);
                        }
                    }
                    string line = string.Format("{0} {1}{2}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), message, Environment.NewLine);
                    File.AppendAllText(ClaudeTrafficLogPath, line, Encoding.UTF8);
                }
            }
            catch { }
        }

        public static void AppendPersistentLog(string tag, string message)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(LogDir);
                    if (File.Exists(StudioLogPath))
                    {
                        var fi = new FileInfo(StudioLogPath);
                        if (fi.Length > 512 * 1024)
                        {
                            string bak = StudioLogPath + ".1";
                            if (File.Exists(bak)) File.Delete(bak);
                            File.Move(StudioLogPath, bak);
                        }
                    }
                    string line = string.Format("{0} [{1,-11}] {2}{3}",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), tag, message, Environment.NewLine);
                    File.AppendAllText(StudioLogPath, line, Encoding.UTF8);
                }
            }
            catch { }
        }

        public static string LoadRecentPersistentLogs(int maxLines)
        {
            try
            {
                if (!File.Exists(StudioLogPath)) return "";
                var lines = File.ReadAllLines(StudioLogPath, Encoding.UTF8);
                int start = Math.Max(0, lines.Length - maxLines);
                var sb = new StringBuilder();
                for (int i = start; i < lines.Length; i++) sb.AppendLine(lines[i]);
                return sb.ToString();
            }
            catch { return ""; }
        }

        public static string ExportDiagnosticsReport(AuditSnapshot snap, Dictionary<string, CheckResult> results)
        {
            Directory.CreateDirectory(LogDir);
            string outPath = Path.Combine(LogDir, "diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
            var sb = new StringBuilder();
            sb.AppendLine("=== Claude Guard Studio 诊断报告 (2026.12 Spec) ===");
            sb.AppendLine("生成时间 (Local): " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            sb.AppendLine("系统时区: " + TimeZoneInfo.Local.Id + " | 区域格式: " + CultureInfo.CurrentCulture.Name);
            sb.AppendLine(string.Format("出口概要: {0} ({1}, {2}) | {3}", snap.ExitIp, snap.ExitCountry, snap.ExitCity, snap.ExitOrg));
            sb.AppendLine(string.Format("Cloudflare: colo={0} | loc={1} | tls={2} | warp={3}", snap.CfColo, snap.CfLoc, snap.CfTls, snap.CfWarp));
            sb.AppendLine(string.Format("DNS 出口: {0} ({1})", snap.DnsGeo, snap.DnsIp));
            sb.AppendLine();
            sb.AppendLine(string.Format("--- {0} 项环境体检明细 ---", results.Count));
            foreach (var kv in results)
            {
                var r = kv.Value;
                sb.AppendLine(string.Format("[{0,-4}] {1,-16} ({2,4}ms) | {3}", r.Level, r.Title, r.ElapsedMs, r.Detail));
            }
            sb.AppendLine();
            sb.AppendLine("--- 最近守护日志 ---");
            sb.Append(LoadRecentPersistentLogs(40));

            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            AppendPersistentLog("EXPORT", "已导出诊断报告: " + outPath);
            return outPath;
        }

        public static List<CheckResult> CreateInitialChecks()
        {
            return new List<CheckResult>
            {
                new CheckResult("proxy",   "代理内核与端口",   true),
                new CheckResult("tun",     "TUN 虚拟网卡",     true),
                new CheckResult("ip",      "美区出口与一致性", true),
                new CheckResult("baseline","上次环境基线对比", true),
                new CheckResult("multiip", "多源出口交叉核验", true),
                new CheckResult("iprep",   "IP 信誉与 ASN 属性", false),
                new CheckResult("dns",     "DNS 零泄露实测",   true),
                new CheckResult("webrtc",  "WebRTC / STUN",    false),
                new CheckResult("tls",     "TLS / CF 链路特征", false),
                new CheckResult("tz",      "系统时区对齐",     true),
                new CheckResult("locale",  "系统地区格式",     false),
                new CheckResult("ipv6",      "IPv6 防泄露",             true),
                new CheckResult("rules",     "Claude 规则置顶",         false),
                new CheckResult("proxysig",  "零代理特征 (DIRECT 透传)", false),
                new CheckResult("edge",      "Claude 边缘风控头检测",   true),
                new CheckResult("clientver", "版本与指纹暴露面",        false),
                new CheckResult("auth",      "凭据与客户端卫生",        false),
                new CheckResult("reach",     "Anthropic 连通",          true)
            };
        }

        public class PreLaunchGateResult
        {
            public bool Passed;
            public string ExitSummary;
            public string FailureSummary;
            public long ElapsedMs;
            public BaselineDiffResult BaselineDiff;
            public List<CheckResult> Checks = new List<CheckResult>();
        }

        /// <summary>
        /// Real-time Fail-Closed Pre-Launch Security Gate (runs 8 live checks including 19.x region/CF header probe + baseline lock)
        /// </summary>
        public static async Task<PreLaunchGateResult> RunPreLaunchLiveGateAsync(string slot = "A")
        {
            var sw = Stopwatch.StartNew();
            var snap = new AuditSnapshot();
            var result = new PreLaunchGateResult();

            var tProxy = CheckProxyAsync(snap);
            var tTun   = CheckTunAsync(snap);
            var tTz    = CheckTimezoneAsync();
            var tIpv6  = CheckIpv6Async();
            var tIp    = CheckExitIpAsync(snap);
            var tDns   = CheckDnsLeakAsync(snap);
            var tCf    = FetchCloudflareTraceAsync(snap);
            var tEdge  = CheckEdgeRiskHeadersAsync(snap);

            await Task.WhenAll(tProxy, tTun, tTz, tIpv6, tIp, tDns, tCf, tEdge);

            var diff = CompareWithBaseline(slot, snap);
            result.BaselineDiff = diff;
            var baseCheck = BuildBaselineCheckResult(slot, diff);

            result.Checks.Add(tProxy.Result);
            result.Checks.Add(tTun.Result);
            result.Checks.Add(tIp.Result);
            result.Checks.Add(baseCheck);
            result.Checks.Add(tDns.Result);
            result.Checks.Add(tEdge.Result);
            result.Checks.Add(tTz.Result);
            result.Checks.Add(tIpv6.Result);

            var fails = result.Checks.Where(c => c.Level == CheckLevel.Fail).ToList();
            result.Passed = (fails.Count == 0);
            result.ExitSummary = !string.IsNullOrEmpty(snap.ExitIp)
                ? string.Format("{0} ({1}, {2}) · CF:{3} · DNS: {4}", snap.ExitIp, snap.ExitCity, snap.ExitCountry,
                    string.IsNullOrEmpty(snap.CfColo) ? "--" : snap.CfColo,
                    string.IsNullOrEmpty(snap.DnsGeo) ? "已验证" : snap.DnsGeo)
                : "未知出口";
            result.FailureSummary = string.Join("\n", fails.Select(f => "• " + f.Title + "：" + f.Detail));

            // If passed with zero drift and first time, auto-lock baseline!
            if (result.Passed && diff.IsFirstTime && !string.IsNullOrEmpty(snap.ExitIp))
            {
                SaveBaselineForSlot(slot, diff.Current);
            }

            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            AppendPersistentLog(result.Passed ? "PRE-GATE-OK" : "PRE-GATE-BLOCK",
                string.Format("启动前实时安检 [槽位 {0}] ({1}ms) -> {2} | {3}",
                    slot, result.ElapsedMs, result.Passed ? "放行" : "拦截",
                    result.Passed ? result.ExitSummary : result.FailureSummary.Replace("\n", " ; ")));
            return result;
        }

        public static CheckResult BuildBaselineCheckResult(string slot, BaselineDiffResult diff)
        {
            var r = new CheckResult("baseline", "上次环境基线对比", true);
            r.ElapsedMs = 1;
            if (diff.IsFirstTime)
            {
                if (string.IsNullOrEmpty(diff.Current.ExitIp))
                {
                    r.Level = CheckLevel.Fail;
                    r.Detail = "当前节点未获取到出口 IP（超时或 502），无法建立基线，请在「节点」页测速切换";
                }
                else
                {
                    r.Level = CheckLevel.Ok;
                    r.Detail = string.Format("槽位 {0} 首次基线：{1} · {2} · {3}",
                        slot, diff.Current.ExitIp, diff.Current.City, diff.Current.Asn);
                }
            }
            else if (diff.HasHardDrift)
            {
                r.Level = CheckLevel.Fail;
                r.Detail = string.IsNullOrEmpty(diff.Current.ExitIp)
                    ? string.Join("；", diff.Diffs)
                    : ("高危环境突变！" + string.Join("；", diff.Diffs));
            }
            else if (diff.HasSoftDrift)
            {
                r.Level = CheckLevel.Warn;
                r.Detail = "与上次环境不一致：" + string.Join("；", diff.Diffs);
            }
            else
            {
                r.Level = CheckLevel.Ok;
                r.Detail = string.Format("与上次完全一致（{0} · {1} · {2} · {3}）",
                    diff.Current.ExitIp, diff.Current.City, diff.Current.Asn, diff.Current.CfColo);
            }
            return r;
        }

        public static async Task RunAllChecksAsync(AuditSnapshot snap, Action<CheckResult> onResult)
        {
            // Local checks (0~50ms)
            var tProxy    = CheckProxyAsync(snap).ContinueWith(t => onResult(t.Result));
            var tTunTask  = CheckTunAsync(snap);
            var tTun      = tTunTask.ContinueWith(t => onResult(t.Result));
            var tTz       = CheckTimezoneAsync().ContinueWith(t => onResult(t.Result));
            var tLocale   = CheckLocaleAsync().ContinueWith(t => onResult(t.Result));
            var tIpv6     = CheckIpv6Async().ContinueWith(t => onResult(t.Result));
            var tRules    = CheckClashRulesAsync().ContinueWith(t => onResult(t.Result));
            var tAuth     = CheckAuthHygieneAsync().ContinueWith(t => onResult(t.Result));
            var tVerTask  = CheckClientVersionAndExposureAsync(snap);
            var tVer      = tVerTask.ContinueWith(t => onResult(t.Result));
            var tProxySig = tTunTask.ContinueWith(t => CheckProxySignatureStealth(snap)).ContinueWith(t => onResult(t.Result));

            // Network probes all launched concurrently
            var ipTask    = CheckExitIpAsync(snap);
            var cfTask    = FetchCloudflareTraceAsync(snap);
            var ipWhoTask = FetchIpWhoIsAsync();
            var ipApiTask = FetchIpApiFlagsAsync();

            var tIp    = ipTask.ContinueWith(t => onResult(t.Result));
            var tDnsTask = CheckDnsLeakAsync(snap);
            var tDns   = tDnsTask.ContinueWith(t => onResult(t.Result));
            var tEdgeTask = CheckEdgeRiskHeadersAsync(snap);
            var tEdge  = tEdgeTask.ContinueWith(t => onResult(t.Result));
            var tReach = tEdgeTask.ContinueWith(t => BuildReachCheckFromEdge(snap)).ContinueWith(t => onResult(t.Result));

            // Baseline consistency check against active Claude slot's last locked fingerprint
            var tBaseline = Task.Run(async () =>
            {
                try { await Task.WhenAll(ipTask, cfTask, tDnsTask, tVerTask); } catch { }
                string activeSlot = AccountManager.GetActiveSlot(AccountPlatform.ClaudeDesktop);
                string baseKey = "claude:" + activeSlot;
                var diff = CompareWithBaseline(baseKey, snap);
                if (diff.IsFirstTime && !string.IsNullOrEmpty(snap.ExitIp) &&
                    string.Equals(snap.ExitCountry, TargetCountry, StringComparison.OrdinalIgnoreCase))
                {
                    SaveBaselineForSlot(baseKey, diff.Current);
                }
                onResult(BuildBaselineCheckResult(activeSlot, diff));
            });

            // TLS / CF Trace check
            var tTls = cfTask.ContinueWith(t =>
            {
                var info = t.Result;
                var res = new CheckResult("tls", "TLS / CF 链路特征", false);
                res.ElapsedMs = info.ElapsedMs;
                if (!info.Ok)
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = "Cloudflare Trace 不可达: " + info.Error;
                }
                else if (!string.Equals(info.Warp, "off", StringComparison.OrdinalIgnoreCase))
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Format("检测到 WARP={0} · colo={1} · {2}", info.Warp, info.Colo, info.Tls);
                }
                else
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("{0} · {1} · PoP {2} (loc={3}) · WARP=off", info.Tls, info.Kex, info.Colo, info.Loc);
                }
                onResult(res);
            });

            // Multi-source IP cross check (ipinfo + ipwho.is + Cloudflare Trace)
            var tMulti = Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("multiip", "多源出口交叉核验", true);
                try { await Task.WhenAll(ipTask, cfTask, ipWhoTask); } catch { }
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                var cf = cfTask.Result;
                var who = ipWhoTask.Result;
                var ips = new HashSet<string>();
                var ccs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int sourcesOk = 0;

                if (!string.IsNullOrEmpty(snap.ExitIp)) { ips.Add(snap.ExitIp); ccs.Add(snap.ExitCountry); sourcesOk++; }
                if (cf.Ok && !string.IsNullOrEmpty(cf.Ip)) { ips.Add(cf.Ip); ccs.Add(cf.Loc); sourcesOk++; }
                if (who.Ok && !string.IsNullOrEmpty(who.Ip)) { ips.Add(who.Ip); ccs.Add(who.Country); sourcesOk++; }

                if (sourcesOk == 0)
                {
                    res.Level = CheckLevel.Fail;
                    res.Detail = "三个独立出口源均不可达";
                }
                else if (ccs.Any(c => !string.Equals(c, TargetCountry, StringComparison.OrdinalIgnoreCase)))
                {
                    res.Level = CheckLevel.Fail;
                    res.Detail = "存在跨区/分流裂脑！国家集合: " + string.Join(", ", ccs);
                }
                else if (ips.Count == 1)
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("{0} 源完全一致 ({1} · US · CF:{2})", sourcesOk, ips.First(), string.IsNullOrEmpty(cf.Colo) ? "--" : cf.Colo);
                }
                else
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Format("均属 US 但多源 IP 不同 ({0})", string.Join(" / ", ips));
                }
                onResult(res);
            });

            // IP Reputation & PeeringDB ASN check
            var tRep = Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("iprep", "IP 信誉与 ASN 属性", false);
                try { await Task.WhenAll(ipTask, ipApiTask); } catch { }
                var api = ipApiTask.Result;

                string asnNum = ExtractAsnNumber(snap.ExitAsn);
                if (string.IsNullOrEmpty(asnNum)) asnNum = ExtractAsnNumber(api.Asn);
                string peerType = await FetchPeeringDbTypeAsync(asnNum);

                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (!api.Ok)
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = "信誉接口暂不可达" + (string.IsNullOrEmpty(peerType) ? "" : (" · ASN类型: " + peerType));
                }
                else if (api.Proxy || api.Hosting)
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Format("标记 proxy={0}, hosting={1} · ASN={2}({3})",
                        api.Proxy, api.Hosting, asnNum, string.IsNullOrEmpty(peerType) ? "未知" : peerType);
                }
                else
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("proxy=false · hosting=false · AS{0} ({1})",
                        string.IsNullOrEmpty(asnNum) ? "?" : asnNum,
                        string.IsNullOrEmpty(peerType) ? "ISP/骨干" : peerType);
                }
                onResult(res);
            });

            // WebRTC / STUN UDP probe
            var tWebRtc = Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("webrtc", "WebRTC / STUN", false);
                string stunIp = await ProbeStunIpAsync();
                try { await ipTask; } catch { }
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (string.IsNullOrEmpty(stunIp))
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = "STUN UDP 已被阻断/无响应 (无本地 IP 暴露)";
                }
                else if (!string.IsNullOrEmpty(snap.ExitIp) && stunIp == snap.ExitIp)
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("仅暴露美区代理 IP ({0})", stunIp);
                }
                else if (IsPrivateIp(stunIp))
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Format("STUN 返回内网 IP ({0})", stunIp);
                }
                else
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Format("STUN 出口 {0} (主出口 {1})", stunIp, string.IsNullOrEmpty(snap.ExitIp) ? "未知" : snap.ExitIp);
                }
                onResult(res);
            });

            await Task.WhenAll(tProxy, tTun, tTz, tLocale, tIpv6, tRules, tProxySig, tEdge, tVer, tAuth, tIp, tBaseline, tDns, tReach, tTls, tMulti, tRep, tWebRtc);
        }

        public static bool QuickCheckProxyAndTun(out string reason)
        {
            reason = "";
            bool procUp = CoreManager.IsBuiltInCoreRunning() ||
                          Process.GetProcessesByName("verge-mihomo").Length > 0 ||
                          Process.GetProcessesByName("clash-verge").Length > 0;
            if (!procUp)
            {
                reason = "未检测到内置 VPN 或 Clash Verge 内核";
                return false;
            }
            if (!IsPortOpen(ProxyHost, ProxyPort, 400))
            {
                reason = "本地代理端口 127.0.0.1:7897 未响应";
                return false;
            }
            bool tunFound = false;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    string name = (ni.Name ?? "") + " " + (ni.Description ?? "");
                    // BUG-06: Do NOT match generic Wintun (false-positives on WireGuard); require ClaudeGuardTUN/Mihomo/Meta Tunnel or 198.18.x.x
                    if (name.IndexOf("ClaudeGuardTUN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Mihomo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Meta Tunnel", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        tunFound = true;
                        break;
                    }
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                            ua.Address.ToString().StartsWith("198.18."))
                        {
                            tunFound = true;
                            break;
                        }
                    }
                    if (tunFound) break;
                }
            }
            catch { }

            if (!tunFound)
            {
                reason = "TUN 虚拟网卡已断开";
                return false;
            }
            return true;
        }

        public class LiveHeartbeatResult
        {
            public bool Ok;
            public string Ip = "";
            public string Loc = "";
            public string Colo = "";
            public long ElapsedMs;
            public CheckResult TlsCheck;
        }

        /// <summary>
        /// Zero-external-traffic instant local checks (~10ms total) for continuous 2s real-time audit sync.
        /// (BUG-31: Excludes /rules JSON download from 2s loop; /rules is verified on full audit &amp; reload.)
        /// </summary>
        public static async Task<List<CheckResult>> RunLocalLiveChecksAsync(AuditSnapshot snap)
        {
            if (snap == null) snap = new AuditSnapshot();
            var tProxy    = CheckProxyAsync(snap);
            var tTun      = CheckTunAsync(snap);
            var tTz       = CheckTimezoneAsync();
            var tLocale   = CheckLocaleAsync();
            var tIpv6     = CheckIpv6Async();
            var tProxySig = tTun.ContinueWith(t => CheckProxySignatureStealth(snap));
            var tAuth     = CheckAuthHygieneAsync();

            await Task.WhenAll(tProxy, tTun, tTz, tLocale, tIpv6, tProxySig, tAuth).ConfigureAwait(false);
            return new List<CheckResult>
            {
                tProxy.Result, tTun.Result, tTz.Result, tLocale.Result,
                tIpv6.Result, tProxySig.Result, tAuth.Result
            };
        }

        /// <summary>
        /// Single ultra-fast Cloudflare Trace probe (~120ms, no rate limit) for live PoP / TLS / Exit-IP drift detection.
        /// </summary>
        public static async Task<LiveHeartbeatResult> RunLiveCfHeartbeatAsync(AuditSnapshot snap)
        {
            if (snap == null) snap = new AuditSnapshot();
            var sw = Stopwatch.StartNew();
            var info = await FetchCloudflareTraceAsync(snap).ConfigureAwait(false);
            sw.Stop();

            var tlsRes = new CheckResult("tls", "TLS / CF 链路特征", false) { ElapsedMs = sw.ElapsedMilliseconds };
            if (!info.Ok)
            {
                tlsRes.Level = CheckLevel.Warn;
                tlsRes.Detail = "Cloudflare Trace 不可达: " + info.Error;
            }
            else if (!string.Equals(info.Warp, "off", StringComparison.OrdinalIgnoreCase))
            {
                tlsRes.Level = CheckLevel.Warn;
                tlsRes.Detail = string.Format("检测到 WARP={0} · colo={1} · {2}", info.Warp, info.Colo, info.Tls);
            }
            else
            {
                tlsRes.Level = CheckLevel.Ok;
                tlsRes.Detail = string.Format("{0} · {1} · PoP {2} (loc={3}) · WARP=off", info.Tls, info.Kex, info.Colo, info.Loc);
            }

            return new LiveHeartbeatResult
            {
                Ok = info.Ok,
                Ip = info.Ip ?? "",
                Loc = info.Loc ?? "",
                Colo = info.Colo ?? "",
                ElapsedMs = sw.ElapsedMilliseconds,
                TlsCheck = tlsRes
            };
        }

        private static bool IsPortOpen(string host, int port, int timeoutMs)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var task = client.ConnectAsync(host, port);
                    if (task.Wait(timeoutMs) && client.Connected) return true;
                }
            }
            catch { }
            return false;
        }

    }
}
