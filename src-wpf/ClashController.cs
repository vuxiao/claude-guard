using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ClaudeGuardStudio
{
    public class ClashNodeInfo
    {
        public string Name;
        public string Type;
        public int DelayMs; // 0 = untested, -1 = timeout/error
        public bool IsSelected;
    }

    public class ClashGroupInfo
    {
        public string GroupName;
        public string GroupType;
        public string CurrentNode;
        public List<ClashNodeInfo> Nodes = new List<ClashNodeInfo>();
    }

    public static class ClashController
    {
        private static readonly HttpClient SharedApiClient = CreateSharedClient();
        private static readonly object cfgCacheLock = new object();
        private static DateTime cachedExternalCfgMtime = DateTime.MinValue;
        private static string cachedExternalEndpoint = "127.0.0.1:9097";
        private static string cachedExternalSecret = "";

        private static HttpClient CreateSharedClient()
        {
            var handler = new HttpClientHandler { UseProxy = false };
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        public static void GetApiConfig(out string endpoint, out string secret)
        {
            if (CoreManager.IsBuiltInCoreRunning())
            {
                endpoint = CoreManager.BuiltInEndpoint;
                secret = CoreManager.GetBuiltInSecret();
                return;
            }

            lock (cfgCacheLock)
            {
                try
                {
                    string cfgPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"io.github.clash-verge-rev.clash-verge-rev\config.yaml");

                    if (File.Exists(cfgPath))
                    {
                        DateTime mtime = File.GetLastWriteTimeUtc(cfgPath);
                        if (mtime != cachedExternalCfgMtime)
                        {
                            cachedExternalCfgMtime = mtime;
                            string ep = "127.0.0.1:9097";
                            string sec = "";
                            string txt = File.ReadAllText(cfgPath, Encoding.UTF8);
                            var mEp = Regex.Match(txt, @"(?m)^external-controller:\s*['""]?([^\r\n'""#]+)");
                            if (mEp.Success)
                            {
                                string cand = mEp.Groups[1].Value.Trim();
                                if (SecurityHelpers.IsLoopbackEndpoint(cand))
                                    ep = cand;
                            }
                            var mSec = Regex.Match(txt, @"(?m)^secret:\s*['""]?([^\r\n'""#]+)");
                            if (mSec.Success) sec = mSec.Groups[1].Value.Trim();
                            cachedExternalEndpoint = ep;
                            cachedExternalSecret = sec;
                        }
                    }
                }
                catch { }

                endpoint = cachedExternalEndpoint;
                secret = cachedExternalSecret;
            }
        }

        private static async Task<HttpResponseMessage> SendApiAsync(HttpMethod method, string pathAndQuery, string jsonBody, int timeoutSec)
        {
            string endpoint, secret;
            GetApiConfig(out endpoint, out secret);
            if (!SecurityHelpers.IsLoopbackEndpoint(endpoint))
                throw new InvalidOperationException("Refusing non-loopback controller endpoint: " + endpoint);

            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec)))
            using (var req = new HttpRequestMessage(method, "http://" + endpoint + pathAndQuery))
            {
                if (!string.IsNullOrEmpty(secret))
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + secret);
                if (jsonBody != null)
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                return await SharedApiClient.SendAsync(req, cts.Token).ConfigureAwait(false);
            }
        }

        public static async Task<List<ClashGroupInfo>> GetProxyGroupsAsync()
        {
            var groups = new List<ClashGroupInfo>();
            using (var resp = await SendApiAsync(HttpMethod.Get, "/proxies", null, 4).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return groups;
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var jss = new JavaScriptSerializer { MaxJsonLength = 20 * 1024 * 1024 };
                var root = jss.Deserialize<Dictionary<string, object>>(json);
                if (root == null || !root.ContainsKey("proxies")) return groups;
                var proxies = root["proxies"] as Dictionary<string, object>;
                if (proxies == null) return groups;

                var priorityNames = new List<string>();
                var otherNames = new List<string>();
                // BUG-22: Preserve GLOBAL.all ordering and include Selector / URLTest / Fallback groups
                var orderedKeys = new List<string>();
                if (proxies.ContainsKey("GLOBAL") && proxies["GLOBAL"] is Dictionary<string, object>)
                {
                    var gd = (Dictionary<string, object>)proxies["GLOBAL"];
                    var gall = gd.ContainsKey("all") ? gd["all"] as System.Collections.ArrayList : null;
                    if (gall != null)
                        foreach (var item in gall) if (item != null) orderedKeys.Add(item.ToString());
                }
                foreach (var k in proxies.Keys)
                    if (!orderedKeys.Contains(k)) orderedKeys.Add(k);

                foreach (var key in orderedKeys)
                {
                    if (!proxies.ContainsKey(key) || key == "GLOBAL") continue;
                    var d = proxies[key] as Dictionary<string, object>;
                    if (d == null) continue;
                    string t = GetStr(d, "type");
                    if (t == "Selector" || t == "URLTest" || t == "Fallback")
                    {
                        if (key == RuleEngine.GroupAiMain || key == RuleEngine.GroupClaude ||
                            key.IndexOf("Claude", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            key.IndexOf("AI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            key.IndexOf("美区", StringComparison.OrdinalIgnoreCase) >= 0)
                            priorityNames.Add(key);
                        else
                            otherNames.Add(key);
                    }
                }
                priorityNames.AddRange(otherNames);

                foreach (var gName in priorityNames)
                {
                    var d = proxies[gName] as Dictionary<string, object>;
                    if (d == null) continue;
                    var gi = new ClashGroupInfo
                    {
                        GroupName = gName,
                        GroupType = GetStr(d, "type"),
                        CurrentNode = GetStr(d, "now")
                    };
                    var all = d.ContainsKey("all") ? d["all"] as System.Collections.ArrayList : null;
                    if (all != null)
                    {
                        foreach (var item in all)
                        {
                            string nName = item != null ? item.ToString() : "";
                            if (string.IsNullOrEmpty(nName)) continue;
                            string nType = "";
                            int lastDelay = 0;
                            if (proxies.ContainsKey(nName) && proxies[nName] is Dictionary<string, object>)
                            {
                                var nd = (Dictionary<string, object>)proxies[nName];
                                nType = GetStr(nd, "type");
                                var hist = nd.ContainsKey("history") ? nd["history"] as System.Collections.ArrayList : null;
                                if (hist != null && hist.Count > 0)
                                {
                                    var last = hist[hist.Count - 1] as Dictionary<string, object>;
                                    if (last != null && last.ContainsKey("delay") && last["delay"] != null)
                                    {
                                        int parsed;
                                        if (int.TryParse(last["delay"].ToString(), out parsed)) lastDelay = parsed;
                                    }
                                }
                            }
                            gi.Nodes.Add(new ClashNodeInfo
                            {
                                Name = nName,
                                Type = nType,
                                DelayMs = lastDelay,
                                IsSelected = (nName == gi.CurrentNode)
                            });
                        }
                    }
                    groups.Add(gi);
                }
            }
            return groups;
        }

        public static async Task<bool> SelectNodeAsync(string groupName, string nodeName, bool closeExistingConnections = true)
        {
            try
            {
                var jss = new JavaScriptSerializer();
                string payload = jss.Serialize(new Dictionary<string, string> { { "name", nodeName } });
                string path = "/proxies/" + Uri.EscapeDataString(groupName);
                using (var resp = await SendApiAsync(HttpMethod.Put, path, payload, 4).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return false;
                }
                if (closeExistingConnections)
                {
                    await CloseAllConnectionsAsync().ConfigureAwait(false);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static async Task<bool> CloseConnectionByIdAsync(string connId)
        {
            if (string.IsNullOrEmpty(connId)) return false;
            try
            {
                using (var resp = await SendApiAsync(HttpMethod.Delete, "/connections/" + Uri.EscapeDataString(connId), null, 2).ConfigureAwait(false))
                {
                    return resp.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        public static async Task<bool> CloseAllConnectionsAsync()
        {
            try
            {
                using (var resp = await SendApiAsync(HttpMethod.Delete, "/connections", null, 3).ConfigureAwait(false))
                {
                    return resp.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        public static async Task<int> TestNodeDelayAsync(string nodeName)
        {
            try
            {
                string path = "/proxies/" + Uri.EscapeDataString(nodeName) +
                              "/delay?timeout=4500&url=http%3A%2F%2Fcp.cloudflare.com%2Fgenerate_204";
                using (var resp = await SendApiAsync(HttpMethod.Get, path, null, 6).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return -1;
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var jss = new JavaScriptSerializer();
                    var d = jss.Deserialize<Dictionary<string, object>>(json);
                    if (d != null && d.ContainsKey("delay") && d["delay"] != null)
                    {
                        int ms;
                        if (int.TryParse(d["delay"].ToString(), out ms)) return ms;
                    }
                }
            }
            catch { }
            return -1;
        }

        public static async Task<string> GetRoutingModeAsync()
        {
            try
            {
                using (var resp = await SendApiAsync(HttpMethod.Get, "/configs", null, 3).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return "rule";
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var jss = new JavaScriptSerializer();
                    var d = jss.Deserialize<Dictionary<string, object>>(json);
                    string m = GetStr(d, "mode").ToLowerInvariant();
                    if (m == "rule" || m == "global" || m == "direct") return m;
                }
            }
            catch { }
            return "rule";
        }

        public static async Task<bool> SetRoutingModeAsync(string mode)
        {
            try
            {
                var jss = new JavaScriptSerializer();
                string payload = jss.Serialize(new Dictionary<string, string> { { "mode", mode } });
                using (var resp = await SendApiAsync(new HttpMethod("PATCH"), "/configs", payload, 4).ConfigureAwait(false))
                {
                    return resp.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        public static async Task<bool> ReloadCoreConfigAsync(string configPath)
        {
            try
            {
                var jss = new JavaScriptSerializer();
                string payload = jss.Serialize(new Dictionary<string, string> { { "path", configPath } });
                using (var resp = await SendApiAsync(HttpMethod.Put, "/configs?force=true", payload, 6).ConfigureAwait(false))
                {
                    return resp.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        public class LiveConnectionItem
        {
            public string Id = "";
            public string Host = "";
            public string DestIp = "";
            public string DestPort = "";
            public string Network = "";
            public string Process = "";
            public string Rule = "";
            public string ExitNode = "";
            public string ChainPath = "";
            public long UploadBytes;
            public long DownloadBytes;
            public bool IsDirect;
            public bool IsReject;
        }

        public class ClaudeTrafficAudit
        {
            public bool ApiOk;
            public int TotalClaudeConns;
            public int ProxiedConns;
            public int RejectedConns;
            public int DirectLeakConns;
            public string ActiveNodeName = "";
            public List<string> LeakedHosts = new List<string>();
            public List<string> LeakedConnIds = new List<string>();
            public List<LiveConnectionItem> LiveConnections = new List<LiveConnectionItem>();
        }

        /// <summary>
        /// Real-time inspection of Mihomo /connections to verify Claude/Anthropic traffic is routed via proxy with 0 DIRECT leaks.
        /// Only flags watched Anthropic/Claude/anti-bot domains as leaks (avoids false kills on CN npm/image hosts).
        /// </summary>
        public static async Task<ClaudeTrafficAudit> InspectClaudeConnectionsAsync()
        {
            var audit = new ClaudeTrafficAudit();
            try
            {
                using (var resp = await SendApiAsync(HttpMethod.Get, "/connections", null, 3).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return audit;
                    string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var jss = new JavaScriptSerializer { MaxJsonLength = 20 * 1024 * 1024 };
                    var root = jss.Deserialize<Dictionary<string, object>>(json);
                    audit.ApiOk = true;
                    if (root == null || !root.ContainsKey("connections")) return audit;
                    var conns = root["connections"] as System.Collections.ArrayList;
                    if (conns == null) return audit;

                    var watched = RuleEngine.ClaudeWatchedDomains;
                    foreach (var item in conns)
                    {
                        var c = item as Dictionary<string, object>;
                        if (c == null) continue;
                        var meta = c.ContainsKey("metadata") ? c["metadata"] as Dictionary<string, object> : null;
                        if (meta == null) continue;

                        string host = GetStr(meta, "host").ToLowerInvariant();
                        string destIp = GetStr(meta, "destinationIP");
                        string proc = GetStr(meta, "process").ToLowerInvariant();
                        string procPath = GetStr(meta, "processPath").ToLowerInvariant();

                        bool isClaudeHost = false;
                        for (int i = 0; i < watched.Length; i++)
                        {
                            if (!string.IsNullOrEmpty(host) && (host == watched[i] || host.EndsWith("." + watched[i])))
                            {
                                isClaudeHost = true;
                                break;
                            }
                        }

                        bool isClaudeDesktopProc = (proc == "claude-desktop.exe" || proc == "claude.exe" || proc == "claude" ||
                                                    proc == "cowork-svc.exe" || proc == "claude-ssh-proxy.exe" ||
                                                    procPath.IndexOf("Claude_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                    procPath.IndexOf("Claude-Data", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                    procPath.IndexOf("claude-code", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                    procPath.IndexOf("AnthropicClaude", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                    procPath.IndexOf(@"\.local\bin\claude", StringComparison.OrdinalIgnoreCase) >= 0);

                        if (!isClaudeHost && !isClaudeDesktopProc) continue;

                        // Ignore local loopback / private LAN (note: Fake-IP TCP connections have empty destIp and valid host — NEVER skip those!)
                        if (host == "localhost" || (!string.IsNullOrEmpty(destIp) && SecurityHelpers.IsPrivateOrReservedIp(destIp)))
                            continue;

                        var chains = c.ContainsKey("chains") ? c["chains"] as System.Collections.ArrayList : null;
                        bool isDirect = false;
                        bool isReject = false;
                        string exitChain = "";
                        var chainParts = new List<string>();
                        if (chains != null && chains.Count > 0)
                        {
                            exitChain = chains[0] != null ? chains[0].ToString() : "";
                            for (int i = 0; i < chains.Count; i++)
                            {
                                string ch = chains[i] != null ? chains[i].ToString() : "";
                                if (!string.IsNullOrEmpty(ch)) chainParts.Add(ch);
                                if (string.Equals(ch, "DIRECT", StringComparison.OrdinalIgnoreCase)) isDirect = true;
                                if (string.Equals(ch, "REJECT", StringComparison.OrdinalIgnoreCase)) isReject = true;
                            }
                        }

                        string cid = GetStr(c, "id");
                        string ruleType = GetStr(c, "rule");
                        string rulePayload = GetStr(c, "rulePayload");
                        string ruleFull = string.IsNullOrEmpty(rulePayload) ? ruleType : (ruleType + "(" + rulePayload + ")");
                        long upB = 0, dnB = 0;
                        try { if (c.ContainsKey("upload") && c["upload"] != null) upB = Convert.ToInt64(c["upload"]); } catch { }
                        try { if (c.ContainsKey("download") && c["download"] != null) dnB = Convert.ToInt64(c["download"]); } catch { }

                        var connItem = new LiveConnectionItem
                        {
                            Id = cid,
                            Host = !string.IsNullOrEmpty(host) ? host : destIp,
                            DestIp = destIp,
                            DestPort = GetStr(meta, "destinationPort"),
                            Network = GetStr(meta, "network").ToUpperInvariant(),
                            Process = !string.IsNullOrEmpty(proc) ? proc : "unknown",
                            Rule = ruleFull,
                            ExitNode = exitChain,
                            ChainPath = string.Join(" → ", chainParts.ToArray()),
                            UploadBytes = upB,
                            DownloadBytes = dnB,
                            IsDirect = isDirect,
                            IsReject = isReject
                        };
                        audit.LiveConnections.Add(connItem);

                        if (isReject)
                        {
                            audit.RejectedConns++;
                            continue;
                        }

                        // Only count DIRECT as a critical leak when targeting watched Claude/Anthropic/anti-bot hosts
                        if (isDirect)
                        {
                            if (isClaudeHost)
                            {
                                audit.TotalClaudeConns++;
                                audit.DirectLeakConns++;
                                string tag = !string.IsNullOrEmpty(host) ? host : destIp;
                                if (!string.IsNullOrEmpty(tag) && !audit.LeakedHosts.Contains(tag))
                                    audit.LeakedHosts.Add(tag);
                                if (!string.IsNullOrEmpty(cid))
                                    audit.LeakedConnIds.Add(cid);
                            }
                        }
                        else
                        {
                            audit.TotalClaudeConns++;
                            audit.ProxiedConns++;
                            if (string.IsNullOrEmpty(audit.ActiveNodeName) && !string.IsNullOrEmpty(exitChain))
                                audit.ActiveNodeName = exitChain;
                        }
                    }
                }
            }
            catch { }
            return audit;
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return "";
            return dict[key].ToString();
        }
    }
}
