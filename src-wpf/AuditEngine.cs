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
        public string ClaudeDesktopVersion = "";
        public string ClaudeElectronVersion = "";
        public string ClaudeCliVersion = "";
        public string MachineHashShort = "";
        public bool ProxyPortUp = false;
        public bool TunUp = false;
    }

    public static class AuditEngine
    {
        public const string ProxyHost = "127.0.0.1";
        public const int ProxyPort = 7897;
        public const string TargetCountry = "US";
        public const string TargetTimeZone = "Pacific Standard Time";
        public const string TargetCulture = "en-US";
        public static readonly string DataDir = Path.Combine(CoreManager.AppRoot, "data");
        public static readonly string LogDir = Path.Combine(DataDir, "logs");
        public static readonly string StudioLogPath = Path.Combine(LogDir, "studio-audit.log");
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

            if (!string.Equals(prev.Country, cur.Country, StringComparison.OrdinalIgnoreCase))
            {
                res.HasHardDrift = true;
                res.Diffs.Add(string.Format("出口国家变更：上次 {0} → 本次 {1}", prev.Country, cur.Country));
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
                        DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), tag, message, Environment.NewLine);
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
                r.Level = CheckLevel.Ok;
                r.Detail = string.Format("槽位 {0} 首次基线：{1} · {2} · {3}",
                    slot, diff.Current.ExitIp, diff.Current.City, diff.Current.Asn);
            }
            else if (diff.HasHardDrift)
            {
                r.Level = CheckLevel.Fail;
                r.Detail = "高危环境突变！" + string.Join("；", diff.Diffs);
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
            var tEdge  = CheckEdgeRiskHeadersAsync(snap).ContinueWith(t => onResult(t.Result));
            var tReach = CheckAnthropicReachAsync().ContinueWith(t => onResult(t.Result));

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
                    if (name.IndexOf("ClaudeGuardTUN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Mihomo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Meta Tunnel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Wintun", StringComparison.OrdinalIgnoreCase) >= 0)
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

        private static HttpClient CreateProxyHttp(int timeoutSec)
        {
            var handler = new HttpClientHandler
            {
                Proxy = new WebProxy("http://" + ProxyHost + ":" + ProxyPort),
                UseProxy = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var http = new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(timeoutSec);
            http.DefaultRequestHeaders.Add("User-Agent", "ClaudeGuardStudio/2.1");
            return http;
        }

        private static Task<CheckResult> CheckProxyAsync(AuditSnapshot snap)
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("proxy", "VPN 内核与端口", true);
                bool builtIn = CoreManager.IsBuiltInCoreRunning();
                bool extUp = Process.GetProcessesByName("verge-mihomo").Length > 0;
                bool portUp = IsPortOpen(ProxyHost, ProxyPort, 800);
                snap.ProxyPortUp = portUp;
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (builtIn && portUp)
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = "内置独立 Mihomo VPN 运行中 · 端口 7897 正常";
                }
                else if (extUp && portUp)
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = "外部 Clash Verge 运行中 · 端口 7897 正常";
                }
                else if (portUp)
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = "端口 7897 在线，但未识别内核进程";
                }
                else
                {
                    res.Level = CheckLevel.Fail;
                    res.Detail = "VPN 未连接（点击仪表盘「一键连接美国 VPN」）";
                }
                return res;
            });
        }

        private static Task<CheckResult> CheckTunAsync(AuditSnapshot snap)
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("tun", "TUN 虚拟网卡", true);
                string foundName = null;
                string fakeIp = null;
                try
                {
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                                ua.Address.ToString().StartsWith("198.18."))
                            {
                                foundName = ni.Name;
                                fakeIp = ua.Address.ToString();
                                break;
                            }
                        }
                        if (foundName != null) break;
                    }
                }
                catch { }
                snap.TunUp = (foundName != null);
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (foundName != null)
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("TUN 已接管 ({0} · Fake-IP {1})", foundName, fakeIp);
                }
                else
                {
                    res.Level = CheckLevel.Fail;
                    res.Detail = "未检测到 198.18.x.x TUN 虚拟网卡，存在裸连风险";
                }
                return res;
            });
        }

        private static async Task<CheckResult> CheckExitIpAsync(AuditSnapshot snap)
        {
            var sw = Stopwatch.StartNew();
            var res = new CheckResult("ip", "美区出口与一致性", true);

            try
            {
                using (var http = CreateProxyHttp(6))
                {
                    string body = null;
                    try { body = await http.GetStringAsync("https://ipinfo.io/json"); } catch { }
                    if (string.IsNullOrEmpty(body))
                        body = await http.GetStringAsync("http://ip-api.com/json/?fields=status,countryCode,city,org,as,query");

                    var jss = new JavaScriptSerializer();
                    var dict = jss.Deserialize<Dictionary<string, object>>(body);

                    string ip = GetStr(dict, "ip");
                    if (string.IsNullOrEmpty(ip)) ip = GetStr(dict, "query");
                    string cc = GetStr(dict, "country");
                    if (string.IsNullOrEmpty(cc)) cc = GetStr(dict, "countryCode");
                    string city = GetStr(dict, "city");
                    string org = GetStr(dict, "org");
                    string asn = GetStr(dict, "as");
                    if (string.IsNullOrEmpty(asn)) asn = org;

                    snap.ExitIp = ip;
                    snap.ExitCountry = cc;
                    snap.ExitCity = city;
                    snap.ExitOrg = org;
                    snap.ExitAsn = asn;

                    string lastIpPath = Path.Combine(DataDir, "lastip.txt");
                    string prevIp = "";
                    try { if (File.Exists(lastIpPath)) prevIp = File.ReadAllText(lastIpPath).Trim(); } catch { }

                    sw.Stop();
                    res.ElapsedMs = sw.ElapsedMilliseconds;

                    if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(cc))
                    {
                        res.Level = CheckLevel.Fail;
                        res.Detail = "出口 IP 探测返回格式异常";
                        return res;
                    }

                    if (!string.Equals(cc, TargetCountry, StringComparison.OrdinalIgnoreCase))
                    {
                        res.Level = CheckLevel.Fail;
                        res.Detail = string.Format("出口非美国！当前: {0} ({1}, {2})", ip, cc, city);
                        return res;
                    }

                    string changeNote = (!string.IsNullOrEmpty(prevIp) && prevIp != ip)
                        ? string.Format(" [IP变动: 原 {0}]", prevIp)
                        : (!string.IsNullOrEmpty(prevIp) ? " · 固定一致" : "");

                    try
                    {
                        Directory.CreateDirectory(DataDir);
                        File.WriteAllText(lastIpPath, ip);
                    }
                    catch { }

                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("{0} ({1}, {2}){3} · {4}", ip, cc, city, changeNote, org);
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                res.Level = CheckLevel.Fail;
                res.Detail = "无法通过 7897 代理探测出口 IP: " + ShortError(ex);
            }
            return res;
        }

        private class CfTraceInfo
        {
            public bool Ok;
            public string Ip = "";
            public string Loc = "";
            public string Colo = "";
            public string Tls = "";
            public string Kex = "";
            public string Warp = "";
            public string Error = "";
            public long ElapsedMs;
        }

        private static async Task<CfTraceInfo> FetchCloudflareTraceAsync(AuditSnapshot snap)
        {
            var info = new CfTraceInfo();
            var sw = Stopwatch.StartNew();
            try
            {
                using (var http = CreateProxyHttp(5))
                {
                    string txt = await http.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace");
                    foreach (var line in txt.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        int idx = line.IndexOf('=');
                        if (idx <= 0) continue;
                        string k = line.Substring(0, idx).Trim();
                        string v = line.Substring(idx + 1).Trim();
                        if (k == "ip") info.Ip = v;
                        else if (k == "loc") info.Loc = v;
                        else if (k == "colo") info.Colo = v;
                        else if (k == "tls") info.Tls = v;
                        else if (k == "kex") info.Kex = v;
                        else if (k == "warp") info.Warp = v;
                    }
                    info.Ok = !string.IsNullOrEmpty(info.Ip);
                    snap.CfIp = info.Ip;
                    snap.CfLoc = info.Loc;
                    snap.CfColo = info.Colo;
                    snap.CfTls = info.Tls;
                    snap.CfWarp = info.Warp;
                }
            }
            catch (Exception ex) { info.Error = ShortError(ex); }
            sw.Stop();
            info.ElapsedMs = sw.ElapsedMilliseconds;
            return info;
        }

        private class SimpleGeoInfo
        {
            public bool Ok;
            public string Ip = "";
            public string Country = "";
        }

        private static async Task<SimpleGeoInfo> FetchIpWhoIsAsync()
        {
            var r = new SimpleGeoInfo();
            try
            {
                using (var http = CreateProxyHttp(5))
                {
                    string json = await http.GetStringAsync("https://ipwho.is/");
                    var jss = new JavaScriptSerializer();
                    var d = jss.Deserialize<Dictionary<string, object>>(json);
                    r.Ip = GetStr(d, "ip");
                    r.Country = GetStr(d, "country_code");
                    r.Ok = !string.IsNullOrEmpty(r.Ip);
                }
            }
            catch { }
            return r;
        }

        private class IpApiFlags
        {
            public bool Ok;
            public bool Proxy;
            public bool Hosting;
            public bool Mobile;
            public string Asn = "";
        }

        private static async Task<IpApiFlags> FetchIpApiFlagsAsync()
        {
            var r = new IpApiFlags();
            try
            {
                using (var http = CreateProxyHttp(5))
                {
                    string json = await http.GetStringAsync("http://ip-api.com/json/?fields=status,proxy,hosting,mobile,as");
                    var jss = new JavaScriptSerializer();
                    var d = jss.Deserialize<Dictionary<string, object>>(json);
                    if (GetStr(d, "status") == "success")
                    {
                        r.Ok = true;
                        r.Proxy = GetBool(d, "proxy");
                        r.Hosting = GetBool(d, "hosting");
                        r.Mobile = GetBool(d, "mobile");
                        r.Asn = GetStr(d, "as");
                    }
                }
            }
            catch { }
            return r;
        }

        private static async Task<string> FetchPeeringDbTypeAsync(string asnNum)
        {
            if (string.IsNullOrEmpty(asnNum)) return "";
            try
            {
                using (var http = CreateProxyHttp(4))
                {
                    string json = await http.GetStringAsync("https://www.peeringdb.com/api/net?asn=" + asnNum);
                    var jss = new JavaScriptSerializer();
                    var root = jss.Deserialize<Dictionary<string, object>>(json);
                    var arr = root != null && root.ContainsKey("data") ? root["data"] as System.Collections.ArrayList : null;
                    if (arr != null && arr.Count > 0 && arr[0] is Dictionary<string, object>)
                    {
                        return GetStr((Dictionary<string, object>)arr[0], "info_type");
                    }
                }
            }
            catch { }
            return "";
        }

        private static string ExtractAsnNumber(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var m = Regex.Match(raw, @"AS(\d+)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }

        private static async Task<CheckResult> CheckDnsLeakAsync(AuditSnapshot snap)
        {
            var sw = Stopwatch.StartNew();
            var res = new CheckResult("dns", "DNS 零泄露实测", true);

            try
            {
                var handler = new HttpClientHandler
                {
                    UseProxy = false,
                    AllowAutoRedirect = true,
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
                };

                using (var http = new HttpClient(handler))
                {
                    http.Timeout = TimeSpan.FromSeconds(6);
                    http.DefaultRequestHeaders.Add("User-Agent", "ClaudeGuardStudio/2.1");
                    string body = await http.GetStringAsync("http://edns.ip-api.com/json");

                    var jss = new JavaScriptSerializer();
                    var dict = jss.Deserialize<Dictionary<string, object>>(body);
                    string dnsGeo = "";
                    string dnsIp = "";
                    if (dict != null && dict.ContainsKey("dns") && dict["dns"] is Dictionary<string, object>)
                    {
                        var dnsDict = (Dictionary<string, object>)dict["dns"];
                        dnsGeo = GetStr(dnsDict, "geo");
                        dnsIp = GetStr(dnsDict, "ip");
                    }

                    snap.DnsGeo = dnsGeo;
                    snap.DnsIp = dnsIp;
                    sw.Stop();
                    res.ElapsedMs = sw.ElapsedMilliseconds;

                    if (string.IsNullOrEmpty(dnsGeo))
                    {
                        res.Level = CheckLevel.Warn;
                        res.Detail = "DNS 探针未返回归属信息";
                        return res;
                    }

                    if (dnsGeo.IndexOf("China", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        dnsGeo.IndexOf("CN", StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        res.Level = CheckLevel.Fail;
                        res.Detail = string.Format("严重 DNS 泄露！出口为中国: {0} ({1})", dnsGeo, dnsIp);
                    }
                    else if (dnsGeo.IndexOf("United States", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        res.Level = CheckLevel.Ok;
                        res.Detail = string.Format("零泄露 · {0} ({1})", dnsGeo, dnsIp);
                    }
                    else
                    {
                        res.Level = CheckLevel.Warn;
                        res.Detail = string.Format("非国内但非美区 DNS: {0} ({1})", dnsGeo, dnsIp);
                    }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                res.Level = CheckLevel.Warn;
                res.Detail = "DNS 探针超时: " + ShortError(ex);
            }
            return res;
        }

        private static Task<CheckResult> CheckAuthHygieneAsync()
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("auth", "凭据与客户端卫生", false);
                var notes = new List<string>();
                bool hasWarn = false;

                // 1. Check conflicting ANTHROPIC_API_KEY / BASE_URL in system/user env
                string apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY", EnvironmentVariableTarget.User)
                             ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY", EnvironmentVariableTarget.Machine);
                string baseUrl = Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL", EnvironmentVariableTarget.User)
                              ?? Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL", EnvironmentVariableTarget.Machine);

                if (!string.IsNullOrEmpty(apiKey))
                {
                    hasWarn = true;
                    notes.Add("存在全局 ANTHROPIC_API_KEY (可能覆盖 OAuth)");
                }
                if (!string.IsNullOrEmpty(baseUrl))
                {
                    hasWarn = true;
                    notes.Add("存在全局 ANTHROPIC_BASE_URL");
                }

                // 2. Check Claude Desktop locale config.json
                string dataDir = AccountManager.FindClaudeDataDir();
                string cfgJson = Path.Combine(dataDir, "config.json");
                string clientLocale = "";
                if (File.Exists(cfgJson))
                {
                    try
                    {
                        var jss = new JavaScriptSerializer();
                        var d = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(cfgJson, Encoding.UTF8));
                        clientLocale = GetStr(d, "locale");
                    }
                    catch { }
                }

                if (string.IsNullOrEmpty(clientLocale))
                {
                    notes.Add("客户端 locale 未预设 (可点一键修复)");
                    hasWarn = true;
                }
                else if (!clientLocale.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add("客户端语言为 " + clientLocale + " (建议 en-US)");
                    hasWarn = true;
                }
                else
                {
                    notes.Add("客户端 locale=" + clientLocale);
                }

                // 3. Verify Windows hostname (19.x DeviceRegistry sends display_name) & Registry TimeZoneKeyName
                string hostName = Environment.MachineName ?? "";
                bool hasNonAsciiHost = hostName.Any(ch => ch > 127);
                if (hasNonAsciiHost)
                {
                    notes.Add("主机名含非英文字符 (" + hostName + "，19.x 设备注册会上报)");
                    hasWarn = true;
                }
                else
                {
                    notes.Add("主机名 " + hostName + " 纯净");
                }

                string regTzKey = "";
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (var tzKey = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\TimeZoneInformation", false))
                    {
                        if (tzKey != null && tzKey.GetValue("TimeZoneKeyName") != null)
                            regTzKey = tzKey.GetValue("TimeZoneKeyName").ToString();
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(regTzKey) && !string.Equals(regTzKey, TargetTimeZone, StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add("注册表 TimeZoneKeyName=" + regTzKey + " (未对齐)");
                    hasWarn = true;
                }

                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                if (hasWarn)
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Join(" · ", notes);
                }
                else
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = "无环境变量冲突 · " + string.Join(" · ", notes);
                }
                return res;
            });
        }

        private static async Task<string> ProbeStunIpAsync()
        {
            string[] hosts = new string[] { "stun.l.google.com:19302", "stun.cloudflare.com:3478" };
            foreach (var hp in hosts)
            {
                try
                {
                    var parts = hp.Split(':');
                    string host = parts[0];
                    int port = int.Parse(parts[1]);

                    var addrs = await Dns.GetHostAddressesAsync(host);
                    IPAddress target = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                    if (target == null) continue;

                    using (var udp = new UdpClient())
                    {
                        udp.Client.ReceiveTimeout = 1800;
                        byte[] req = new byte[20];
                        req[0] = 0x00; req[1] = 0x01;
                        req[2] = 0x00; req[3] = 0x00;
                        req[4] = 0x21; req[5] = 0x12; req[6] = 0xA4; req[7] = 0x42;
                        var rng = new Random();
                        for (int i = 8; i < 20; i++) req[i] = (byte)rng.Next(0, 256);

                        await udp.SendAsync(req, req.Length, new IPEndPoint(target, port));
                        var recvTask = udp.ReceiveAsync();
                        var _ignored = recvTask.ContinueWith(t => { var _ex = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        if (await Task.WhenAny(recvTask, Task.Delay(1800)) == recvTask)
                        {
                            string parsed = ParseStunMappedIp(recvTask.Result.Buffer);
                            if (!string.IsNullOrEmpty(parsed)) return parsed;
                        }
                    }
                }
                catch { }
            }
            return "";
        }

        private static string ParseStunMappedIp(byte[] buf)
        {
            if (buf == null || buf.Length < 20) return "";
            int offset = 20;
            while (offset + 4 <= buf.Length)
            {
                int attrType = (buf[offset] << 8) | buf[offset + 1];
                int attrLen = (buf[offset + 2] << 8) | buf[offset + 3];
                offset += 4;
                if (offset + attrLen > buf.Length) break;

                if ((attrType == 0x0020 || attrType == 0x0001) && attrLen >= 8 && buf[offset + 1] == 0x01)
                {
                    byte b0 = buf[offset + 4];
                    byte b1 = buf[offset + 5];
                    byte b2 = buf[offset + 6];
                    byte b3 = buf[offset + 7];
                    if (attrType == 0x0020)
                    {
                        b0 ^= 0x21; b1 ^= 0x12; b2 ^= 0xA4; b3 ^= 0x42;
                    }
                    return string.Format("{0}.{1}.{2}.{3}", b0, b1, b2, b3);
                }
                offset += attrLen;
                int pad = attrLen % 4;
                if (pad != 0) offset += (4 - pad);
            }
            return "";
        }

        private static Task<CheckResult> CheckTimezoneAsync()
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("tz", "系统时区对齐", true);
                TimeZoneInfo.ClearCachedData();
                string id = TimeZoneInfo.Local.Id;
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (string.Equals(id, TargetTimeZone, StringComparison.OrdinalIgnoreCase))
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("{0} ({1})", id, DateTime.Now.ToString("HH:mm zzz"));
                }
                else
                {
                    res.Level = CheckLevel.Fail;
                    res.Detail = string.Format("当前 {0} (期望 {1})", id, TargetTimeZone);
                }
                return res;
            });
        }

        private static Task<CheckResult> CheckLocaleAsync()
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("locale", "系统地区格式", false);
                CultureInfo.CurrentCulture.ClearCachedData();
                string name = CultureInfo.CurrentCulture.Name;
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (string.Equals(name, TargetCulture, StringComparison.OrdinalIgnoreCase))
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("区域格式 {0} (美式英语)", name);
                }
                else
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Format("当前 {0} (建议 {1})", name, TargetCulture);
                }
                return res;
            });
        }

        private static Task<CheckResult> CheckIpv6Async()
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("ipv6", "IPv6 防泄露", true);
                var globalV6 = SecurityHelpers.GetGlobalIpv6Addresses();
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (globalV6.Count == 0)
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = "无公网 IPv6 地址 (零泄露)";
                }
                else
                {
                    res.Level = CheckLevel.Fail;
                    res.Detail = "检测到公网 IPv6: " + globalV6[0];
                }
                return res;
            });
        }

        private static async Task<CheckResult> CheckClashRulesAsync()
        {
            var sw = Stopwatch.StartNew();
            var res = new CheckResult("rules", "Claude 规则置顶", false);

            try
            {
                string endpoint, secret;
                ClashController.GetApiConfig(out endpoint, out secret);

                var handler = new HttpClientHandler { UseProxy = false };
                using (var http = new HttpClient(handler))
                {
                    http.Timeout = TimeSpan.FromSeconds(3);
                    if (!string.IsNullOrEmpty(secret))
                        http.DefaultRequestHeaders.Add("Authorization", "Bearer " + secret);

                    string rulesJson = await http.GetStringAsync("http://" + endpoint + "/rules");
                    var jss = new JavaScriptSerializer();
                    jss.MaxJsonLength = 20 * 1024 * 1024;
                    var obj = jss.Deserialize<Dictionary<string, object>>(rulesJson);
                    var arr = obj["rules"] as System.Collections.ArrayList;

                    int count = arr != null ? arr.Count : 0;
                    int checkN = Math.Min(16, count);
                    var seenD = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var seenP = new HashSet<string>();

                    for (int i = 0; i < checkN; i++)
                    {
                        var r = arr[i] as Dictionary<string, object>;
                        if (r == null) continue;
                        string type = GetStr(r, "type").ToLowerInvariant().Replace("-", "").Replace("_", "");
                        string payload = GetStr(r, "payload");
                        if (type == "domainsuffix" && PinnedDomains.Contains(payload, StringComparer.OrdinalIgnoreCase))
                            seenD.Add(payload);
                        if (type == "dstport" && PinnedPorts.Contains(payload))
                            seenP.Add(payload);
                    }

                    sw.Stop();
                    res.ElapsedMs = sw.ElapsedMilliseconds;

                    if (seenD.Count == PinnedDomains.Length && seenP.Count == PinnedPorts.Length)
                    {
                        res.Level = CheckLevel.Ok;
                        res.Detail = string.Format("16 条核心规则已置顶生效 (总规则 {0} 条)", count);
                    }
                    else
                    {
                        res.Level = CheckLevel.Warn;
                        res.Detail = string.Format("仅命中 {0}/13 域名, {1}/3 端口", seenD.Count, seenP.Count);
                    }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                res.Level = CheckLevel.Warn;
                res.Detail = "无法连接本机 Clash API: " + ShortError(ex);
            }
            return res;
        }

        public static string GetReadOnlyMachineGuidHash()
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("MachineGuid");
                        if (v != null)
                        {
                            string raw = v.ToString().Trim().ToLowerInvariant();
                            using (var sha = SHA256.Create())
                            {
                                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("cg-fp:" + raw));
                                var sb = new StringBuilder();
                                for (int i = 0; i < 4; i++) sb.Append(hash[i].ToString("x2"));
                                return sb.ToString();
                            }
                        }
                    }
                }
            }
            catch { }
            return "unknown";
        }

        private static CheckResult CheckProxySignatureStealth(AuditSnapshot snap)
        {
            var sw = Stopwatch.StartNew();
            var res = new CheckResult("proxysig", "零代理特征 (DIRECT 透传)", false);
            bool sysProxy = SystemEnvironmentManager.IsWinInetSystemProxyEnabled();
            sw.Stop();
            res.ElapsedMs = sw.ElapsedMilliseconds;

            if (!sysProxy && snap.TunUp)
            {
                res.Level = CheckLevel.Ok;
                res.Detail = "WinINET 系统代理已关 · L3 TUN 透明接管 · Electron resolveProxy=DIRECT";
            }
            else if (sysProxy && snap.TunUp)
            {
                res.Level = CheckLevel.Warn;
                res.Detail = "Windows 系统代理已开启（Electron 会识别为 proxied，点「一键修复」可切纯 TUN 透传）";
            }
            else
            {
                res.Level = CheckLevel.Warn;
                res.Detail = "未进入纯 TUN 透明模式（请先开启内置 VPN 接管）";
            }
            return res;
        }

        private static Task<CheckResult> CheckClientVersionAndExposureAsync(AuditSnapshot snap)
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var res = new CheckResult("clientver", "版本与指纹暴露面", false);

                string desktopVer = "";
                string electronVer = "";
                string cliVer = "";
                string mHash = GetReadOnlyMachineGuidHash();
                snap.MachineHashShort = mHash;

                try
                {
                    // Detect installed Claude Desktop MSIX version without spawning heavy PowerShell
                    string winApps = @"C:\Program Files\WindowsApps";
                    if (Directory.Exists(winApps))
                    {
                        var dirs = Directory.GetDirectories(winApps, "Claude_*_x64__pzs8sxrjxfjjc");
                        if (dirs.Length > 0)
                        {
                            Version bestVer = new Version(0, 0, 0, 0);
                            string latest = dirs[0];
                            foreach (var d in dirs)
                            {
                                var m = Regex.Match(Path.GetFileName(d), @"Claude_([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)_");
                                Version v;
                                if (m.Success && Version.TryParse(m.Groups[1].Value, out v) && v > bestVer)
                                {
                                    bestVer = v;
                                    latest = d;
                                }
                            }
                            string folderName = Path.GetFileName(latest);
                            var mLatest = Regex.Match(folderName, @"Claude_([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)_");
                            if (mLatest.Success) desktopVer = mLatest.Groups[1].Value;
                            string eVerFile = Path.Combine(latest, @"app\version");
                            if (File.Exists(eVerFile)) electronVer = File.ReadAllText(eVerFile, Encoding.UTF8).Trim();
                        }
                    }
                }
                catch { }

                try
                {
                    string cliExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\claude.exe");
                    if (File.Exists(cliExe))
                    {
                        int rc; string s, err;
                        if (SecurityHelpers.RunProcessCapture(cliExe, "--version", null, 2000, out rc, out s, out err))
                        {
                            var m = Regex.Match(s, @"([0-9]+\.[0-9]+\.[0-9]+)");
                            if (m.Success) cliVer = m.Groups[1].Value;
                        }
                    }
                }
                catch { }

                snap.ClaudeDesktopVersion = desktopVer;
                snap.ClaudeElectronVersion = electronVer;
                snap.ClaudeCliVersion = cliVer;

                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (string.IsNullOrEmpty(desktopVer))
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("未检测到 MSIX 桌面端 · CLI {0} · 本机指纹 {1}",
                        string.IsNullOrEmpty(cliVer) ? "--" : cliVer, mHash);
                    return res;
                }

                int major = 0;
                int dot = desktopVer.IndexOf('.');
                if (dot > 0) int.TryParse(desktopVer.Substring(0, dot), out major);

                if (major >= 19)
                {
                    bool sysProxyOff = !SystemEnvironmentManager.IsWinInetSystemProxyEnabled();
                    bool cleanHost = !((Environment.MachineName ?? "").Any(ch => ch > 127));
                    if (sysProxyOff && cleanHost)
                    {
                        res.Level = CheckLevel.Ok;
                        res.Detail = string.Format("Desktop {0} (Electron {1}) · 已适配 19.x 零代理透传与主机名校验 · CLI {2}",
                            desktopVer, string.IsNullOrEmpty(electronVer) ? "?" : electronVer, string.IsNullOrEmpty(cliVer) ? "--" : cliVer);
                    }
                    else
                    {
                        res.Level = CheckLevel.Warn;
                        res.Detail = string.Format("Desktop {0} (Electron {1}) · 19.x 需关闭系统代理并使用英文主机名 · CLI {2}",
                            desktopVer, string.IsNullOrEmpty(electronVer) ? "?" : electronVer, string.IsNullOrEmpty(cliVer) ? "--" : cliVer);
                    }
                }
                else
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("Desktop {0} (Electron {1}) · 低指纹面(不读 MachineGuid) · CLI {2}",
                        desktopVer, string.IsNullOrEmpty(electronVer) ? "?" : electronVer, string.IsNullOrEmpty(cliVer) ? "--" : cliVer);
                }
                return res;
            });
        }

        private static async Task<CheckResult> CheckEdgeRiskHeadersAsync(AuditSnapshot snap)
        {
            var sw = Stopwatch.StartNew();
            var res = new CheckResult("edge", "Claude 边缘风控头检测", true);
            try
            {
                var handler = new HttpClientHandler
                {
                    Proxy = new WebProxy("http://" + ProxyHost + ":" + ProxyPort),
                    UseProxy = true,
                    AllowAutoRedirect = false
                };
                using (var http = new HttpClient(handler))
                {
                    http.Timeout = TimeSpan.FromSeconds(5);
                    http.DefaultRequestHeaders.Add("User-Agent", "ClaudeGuard/3.0");
                    http.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9");

                    string cfRay = "";
                    string apiCfMitigated = "";
                    string webCfMitigated = "";
                    string errCode = "";
                    int status1 = 0;
                    int status2 = 0;

                    using (var req1 = new HttpRequestMessage(HttpMethod.Get, "https://claude.ai/login"))
                    using (var resp1 = await http.SendAsync(req1, HttpCompletionOption.ResponseHeadersRead))
                    {
                        status1 = (int)resp1.StatusCode;
                        IEnumerable<string> vals;
                        if (resp1.Headers.TryGetValues("cf-ray", out vals)) cfRay = vals.FirstOrDefault() ?? "";
                        if (resp1.Headers.TryGetValues("cf-mitigated", out vals)) webCfMitigated = vals.FirstOrDefault() ?? "";
                        if (resp1.Headers.TryGetValues("x-claude-error-code", out vals)) errCode = vals.FirstOrDefault() ?? "";
                    }

                    using (var req2 = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/v1/messages"))
                    using (var resp2 = await http.SendAsync(req2, HttpCompletionOption.ResponseHeadersRead))
                    {
                        status2 = (int)resp2.StatusCode;
                        IEnumerable<string> vals;
                        if (string.IsNullOrEmpty(errCode) && resp2.Headers.TryGetValues("x-claude-error-code", out vals))
                            errCode = vals.FirstOrDefault() ?? "";
                        if (resp2.Headers.TryGetValues("cf-mitigated", out vals))
                            apiCfMitigated = vals.FirstOrDefault() ?? "";
                        if (string.IsNullOrEmpty(cfRay) && resp2.Headers.TryGetValues("cf-ray", out vals))
                            cfRay = vals.FirstOrDefault() ?? "";
                    }

                    snap.EdgeCfRay = cfRay;
                    snap.EdgeCfMitigated = !string.IsNullOrEmpty(apiCfMitigated) ? apiCfMitigated : webCfMitigated;
                    snap.EdgeErrorCode = errCode;
                    sw.Stop();
                    res.ElapsedMs = sw.ElapsedMilliseconds;

                    string rayPop = "";
                    int dash = cfRay.LastIndexOf('-');
                    if (dash >= 0 && dash + 1 < cfRay.Length) rayPop = cfRay.Substring(dash + 1);

                    if (string.Equals(errCode, "region_unavailable", StringComparison.OrdinalIgnoreCase))
                    {
                        res.Level = CheckLevel.Fail;
                        res.Detail = string.Format("触发 region_unavailable 地区封禁！PoP:{0}（请立即更换节点）", rayPop);
                    }
                    else if (!string.IsNullOrEmpty(apiCfMitigated))
                    {
                        res.Level = CheckLevel.Warn;
                        res.Detail = string.Format("API 边缘返回 cf-mitigated={0} · PoP:{1} · HTTP {2}", apiCfMitigated, rayPop, status2);
                    }
                    else if (status1 > 0 && status2 > 0)
                    {
                        res.Level = CheckLevel.Ok;
                        res.Detail = string.Format("无 region_blocked · API 零拦截 · CF-Ray PoP:{0} (API:{1})",
                            string.IsNullOrEmpty(rayPop) ? "--" : rayPop, status2);
                    }
                    else
                    {
                        res.Level = CheckLevel.Fail;
                        res.Detail = "无法获取 Claude 边缘响应头";
                    }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                res.Level = CheckLevel.Fail;
                res.Detail = "边缘风控探针失败: " + ShortError(ex);
            }
            return res;
        }

        private static async Task<CheckResult> CheckAnthropicReachAsync()
        {
            var sw = Stopwatch.StartNew();
            var res = new CheckResult("reach", "Anthropic 连通", true);
            try
            {
                var handler = new HttpClientHandler
                {
                    Proxy = new WebProxy("http://" + ProxyHost + ":" + ProxyPort),
                    UseProxy = true,
                    AllowAutoRedirect = false
                };
                using (var http = new HttpClient(handler))
                {
                    http.Timeout = TimeSpan.FromSeconds(6);
                    http.DefaultRequestHeaders.Add("User-Agent", "ClaudeGuard/3.0");

                    var t1 = GetStatusCodeAsync(http, "https://claude.ai");
                    var t2 = GetStatusCodeAsync(http, "https://api.anthropic.com/v1/messages");
                    await Task.WhenAll(t1, t2);

                    int c1 = t1.Result;
                    int c2 = t2.Result;
                    sw.Stop();
                    res.ElapsedMs = sw.ElapsedMilliseconds;

                    if (c1 > 0 && c2 > 0)
                    {
                        res.Level = CheckLevel.Ok;
                        res.Detail = string.Format("直达无阻断 (claude.ai:{0} · api:{1})", c1, c2);
                    }
                    else
                    {
                        res.Level = CheckLevel.Fail;
                        res.Detail = string.Format("连通异常 (claude.ai:{0} · api:{1})", c1, c2);
                    }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;
                res.Level = CheckLevel.Fail;
                res.Detail = "无法连接 Anthropic: " + ShortError(ex);
            }
            return res;
        }

        private static async Task<int> GetStatusCodeAsync(HttpClient http, string url)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                    return (int)resp.StatusCode;
            }
            catch { return 0; }
        }

        private static bool IsPrivateIp(string ip)
        {
            return SecurityHelpers.IsPrivateOrReservedIp(ip);
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return dict[key].ToString();
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return false;
            bool b;
            return bool.TryParse(dict[key].ToString(), out b) && b;
        }

        private static string ShortError(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            string m = ex.Message ?? "未知错误";
            if (m.Length > 60) m = m.Substring(0, 60) + "...";
            return m;
        }
    }
}
