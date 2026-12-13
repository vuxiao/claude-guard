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
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClaudeGuardStudio
{
    public static partial class AuditEngine
    {
        private static readonly HttpClient BuiltInProxyHttp = BuildSharedHttp(true, true, CoreManager.BuiltInMixedPort);
        private static readonly HttpClient BuiltInProxyNoRedirectHttp = BuildSharedHttp(true, false, CoreManager.BuiltInMixedPort);
        private static readonly HttpClient ExternalProxyHttp = BuildSharedHttp(true, true, CoreManager.ExternalMixedPort);
        private static readonly HttpClient ExternalProxyNoRedirectHttp = BuildSharedHttp(true, false, CoreManager.ExternalMixedPort);
        private static readonly HttpClient SharedDirectHttp = BuildSharedHttp(false, true, 0);

        private static HttpClient SharedProxyHttp
        {
            get { return CoreManager.GetActiveProxyPort() == CoreManager.BuiltInMixedPort ? BuiltInProxyHttp : ExternalProxyHttp; }
        }

        private static HttpClient SharedProxyNoRedirectHttp
        {
            get { return CoreManager.GetActiveProxyPort() == CoreManager.BuiltInMixedPort ? BuiltInProxyNoRedirectHttp : ExternalProxyNoRedirectHttp; }
        }

        private static HttpClient BuildSharedHttp(bool useProxy, bool allowRedirect, int port)
        {
            var handler = new HttpClientHandler
            {
                UseProxy = useProxy,
                AllowAutoRedirect = allowRedirect,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            if (useProxy)
                handler.Proxy = new WebProxy("http://" + ProxyHost + ":" + port);
            var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ClaudeGuard/3.0");
            return http;
        }

        private static async Task<string> GetStringAsync(HttpClient http, string url, int timeoutSec, string bearerSecret = null)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec)))
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (!string.IsNullOrEmpty(bearerSecret))
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearerSecret);
                using (var resp = await http.SendAsync(req, cts.Token).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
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
                    res.Detail = string.Format("内置独立 Mihomo VPN 运行中 · 专属端口 {0} 正常（不与 Clash 冲突）", ProxyPort);
                }
                else if (extUp && portUp)
                {
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("外部 Clash Verge 运行中 · 端口 {0} 正常", ProxyPort);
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
                {
                    string body = null;
                    try { body = await GetStringAsync(SharedProxyHttp, "https://ipinfo.io/json", 6); } catch { }
                    if (string.IsNullOrEmpty(body))
                        body = await GetStringAsync(SharedProxyHttp, "http://ip-api.com/json/?fields=status,countryCode,city,org,as,query", 6);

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
                {
                    string txt = await GetStringAsync(SharedProxyHttp, "https://www.cloudflare.com/cdn-cgi/trace", 5);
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
                {
                    string json = await GetStringAsync(SharedProxyHttp, "https://ipwho.is/", 5);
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
                {
                    string json = await GetStringAsync(SharedProxyHttp, "http://ip-api.com/json/?fields=status,proxy,hosting,mobile,as", 5);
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
                {
                    string json = await GetStringAsync(SharedProxyHttp, "https://www.peeringdb.com/api/net?asn=" + asnNum, 4);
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

        private static string lastVerifiedDnsGeo = "";
        private static string lastVerifiedDnsIp = "";
        private static DateTime lastVerifiedDnsUtc = DateTime.MinValue;

        private static async Task<CheckResult> CheckDnsLeakAsync(AuditSnapshot snap)
        {
            var sw = Stopwatch.StartNew();
            var res = new CheckResult("dns", "DNS 零泄露实测", true);

            try
            {
                string body = null;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    bool retryDelay = false;
                    try
                    {
                        body = await GetStringAsync(SharedDirectHttp, "http://edns.ip-api.com/json", 5);
                        if (!string.IsNullOrEmpty(body)) break;
                    }
                    catch
                    {
                        if (attempt == 0) retryDelay = true;
                    }
                    if (retryDelay) await Task.Delay(350);
                }

                string dnsGeo = "";
                string dnsIp = "";
                if (!string.IsNullOrEmpty(body))
                {
                    var jss = new JavaScriptSerializer();
                    var dict = jss.Deserialize<Dictionary<string, object>>(body);
                    if (dict != null && dict.ContainsKey("dns") && dict["dns"] is Dictionary<string, object>)
                    {
                        var dnsDict = (Dictionary<string, object>)dict["dns"];
                        dnsGeo = GetStr(dnsDict, "geo");
                        dnsIp = GetStr(dnsDict, "ip");
                    }
                }

                // If free edns.ip-api.com rate-limited within 45s of a verified US result, reuse cached US proof
                if (string.IsNullOrEmpty(dnsGeo) && !string.IsNullOrEmpty(lastVerifiedDnsGeo) &&
                    (DateTime.UtcNow - lastVerifiedDnsUtc).TotalSeconds < 45)
                {
                    dnsGeo = lastVerifiedDnsGeo;
                    dnsIp = lastVerifiedDnsIp;
                }

                snap.DnsGeo = dnsGeo;
                snap.DnsIp = dnsIp;
                sw.Stop();
                res.ElapsedMs = sw.ElapsedMilliseconds;

                if (string.IsNullOrEmpty(dnsGeo))
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = "DNS 探针限流未返回，请稍后重试";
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
                    lastVerifiedDnsGeo = dnsGeo;
                    lastVerifiedDnsIp = dnsIp;
                    lastVerifiedDnsUtc = DateTime.UtcNow;
                    res.Level = CheckLevel.Ok;
                    res.Detail = string.Format("零泄露 · {0} ({1})", dnsGeo, dnsIp);
                }
                else
                {
                    res.Level = CheckLevel.Warn;
                    res.Detail = string.Format("非国内但非美区 DNS: {0} ({1})", dnsGeo, dnsIp);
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
                    // Cloud-synced UI language (e.g. zh-Hans) does not affect network/OS en-US alignment; display only
                    notes.Add("客户端 UI=" + clientLocale + "（启动已锁 --lang=en-US）");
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

                {
                    string rulesJson = await GetStringAsync(SharedDirectHttp, "http://" + endpoint + "/rules", 3, secret);
                    var jss = new JavaScriptSerializer();
                    jss.MaxJsonLength = 20 * 1024 * 1024;
                    var obj = jss.Deserialize<Dictionary<string, object>>(rulesJson);
                    var arr = obj["rules"] as System.Collections.ArrayList;

                    int count = arr != null ? arr.Count : 0;
                    int checkN = Math.Min(32, count);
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
                string cfRay = "";
                string apiCfMitigated = "";
                string webCfMitigated = "";
                string errCode = "";
                int status1 = 0;
                int status2 = 0;

                // Fire both claude.ai and api.anthropic.com probes in parallel (2x faster!)
                var t1 = Task.Run(async () =>
                {
                    using (var cts1 = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                    using (var req1 = new HttpRequestMessage(HttpMethod.Get, "https://claude.ai/login"))
                    {
                        req1.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
                        using (var resp1 = await SharedProxyNoRedirectHttp.SendAsync(req1, HttpCompletionOption.ResponseHeadersRead, cts1.Token).ConfigureAwait(false))
                        {
                            string r1 = "", m1 = "", e1 = "";
                            IEnumerable<string> vals;
                            if (resp1.Headers.TryGetValues("cf-ray", out vals)) r1 = vals.FirstOrDefault() ?? "";
                            if (resp1.Headers.TryGetValues("cf-mitigated", out vals)) m1 = vals.FirstOrDefault() ?? "";
                            if (resp1.Headers.TryGetValues("x-claude-error-code", out vals)) e1 = vals.FirstOrDefault() ?? "";
                            return Tuple.Create((int)resp1.StatusCode, r1, m1, e1);
                        }
                    }
                });

                var t2 = Task.Run(async () =>
                {
                    using (var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                    using (var req2 = new HttpRequestMessage(HttpMethod.Get, "https://api.anthropic.com/v1/messages"))
                    {
                        req2.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
                        using (var resp2 = await SharedProxyNoRedirectHttp.SendAsync(req2, HttpCompletionOption.ResponseHeadersRead, cts2.Token).ConfigureAwait(false))
                        {
                            string r2 = "", m2 = "", e2 = "";
                            IEnumerable<string> vals;
                            if (resp2.Headers.TryGetValues("cf-ray", out vals)) r2 = vals.FirstOrDefault() ?? "";
                            if (resp2.Headers.TryGetValues("cf-mitigated", out vals)) m2 = vals.FirstOrDefault() ?? "";
                            if (resp2.Headers.TryGetValues("x-claude-error-code", out vals)) e2 = vals.FirstOrDefault() ?? "";
                            return Tuple.Create((int)resp2.StatusCode, r2, m2, e2);
                        }
                    }
                });

                await Task.WhenAll(t1, t2).ConfigureAwait(false);
                var rWeb = t1.Result;
                var rApi = t2.Result;
                status1 = rWeb.Item1;
                status2 = rApi.Item1;
                cfRay = !string.IsNullOrEmpty(rWeb.Item2) ? rWeb.Item2 : rApi.Item2;
                webCfMitigated = rWeb.Item3;
                apiCfMitigated = rApi.Item3;
                errCode = !string.IsNullOrEmpty(rWeb.Item4) ? rWeb.Item4 : rApi.Item4;

                snap.EdgeCfRay = cfRay;
                snap.EdgeCfMitigated = !string.IsNullOrEmpty(apiCfMitigated) ? apiCfMitigated : webCfMitigated;
                snap.EdgeErrorCode = errCode;
                snap.EdgeWebStatus = status1;
                snap.EdgeApiStatus = status2;
                sw.Stop();
                snap.EdgeElapsedMs = sw.ElapsedMilliseconds;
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
            catch (Exception ex)
            {
                sw.Stop();
                snap.EdgeElapsedMs = sw.ElapsedMilliseconds;
                res.ElapsedMs = sw.ElapsedMilliseconds;
                res.Level = CheckLevel.Fail;
                res.Detail = "边缘风控探针失败: " + ShortError(ex);
            }
            return res;
        }

        private static CheckResult BuildReachCheckFromEdge(AuditSnapshot snap)
        {
            var res = new CheckResult("reach", "Anthropic 连通", true);
            res.ElapsedMs = snap.EdgeElapsedMs;
            int c1 = snap.EdgeWebStatus;
            int c2 = snap.EdgeApiStatus;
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
            return res;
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
