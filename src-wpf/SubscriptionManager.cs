using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ClaudeGuardStudio
{
    public class SubscriptionItem
    {
        public string Id;
        public string Name;
        public string Url;         // empty for local/builtin
        public string FilePath;    // Local path under data/subs/<id>.yaml (contains raw proxies: block)
        public string Format;      // Clash-YAML / Base64-URI / Local-YAML / BuiltIn
        public int NodeCount;
        public int UsNodeCount;
        public long UsedBytes;
        public long TotalBytes;
        public string ExpireDate;
        public string UpdatedAt;
        public bool IsActive;
    }

    public static class SubscriptionManager
    {
        public static readonly string SubsDir = Path.Combine(CoreManager.AppRoot, "data", "subs");
        public static readonly string IndexFile = Path.Combine(CoreManager.AppRoot, "data", "subscriptions.json");

        public static void EnsureInitialized()
        {
            Directory.CreateDirectory(SubsDir);
            // Never overwrite an existing (possibly corrupt) subscriptions.json!
            if (File.Exists(IndexFile)) return;
            var list = LoadAll();
            if (list.Count == 0 && File.Exists(CoreManager.CoreConfig))
            {
                try
                {
                    string raw = File.ReadAllText(CoreManager.CoreConfig, Encoding.UTF8);
                    string proxiesBlock;
                    List<string> names;
                    if (ExtractClashProxiesBlock(raw, out proxiesBlock, out names) && names.Count > 0)
                    {
                        string id = "builtin-default";
                        string subFile = Path.Combine(SubsDir, id + ".yaml");
                        SecurityHelpers.AtomicWriteAllText(subFile, SecurityHelpers.ProtectString(proxiesBlock));

                        var item = new SubscriptionItem
                        {
                            Id = id,
                            Name = "本地内置节点配置",
                            Url = "",
                            FilePath = subFile,
                            Format = "BuiltIn",
                            NodeCount = names.Count,
                            UsNodeCount = names.Count(RuleEngine.IsUsNodeName),
                            UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                            IsActive = true
                        };
                        list.Add(item);
                        SaveAll(list);
                        // Rebuild active config using our unified standalone RuleEngine
                        string err;
                        ApplySubscriptionToCore(item, "rule", out err);
                    }
                }
                catch { }
            }
        }

        private static bool indexLoadCorrupted = false;

        public static List<SubscriptionItem> LoadAll()
        {
            var list = new List<SubscriptionItem>();
            try
            {
                if (File.Exists(IndexFile))
                {
                    string raw = File.ReadAllText(IndexFile, Encoding.UTF8).Trim();
                    string json = SecurityHelpers.UnprotectString(raw);
                    if (!string.IsNullOrEmpty(json))
                    {
                        var jss = new JavaScriptSerializer();
                        var loaded = jss.Deserialize<List<SubscriptionItem>>(json);
                        if (loaded != null) { list = loaded; indexLoadCorrupted = false; }
                    }
                    else if (raw.Length > 0)
                    {
                        indexLoadCorrupted = true;
                        SecurityHelpers.BackupCorruptFile(IndexFile);
                    }
                }
            }
            catch (Exception ex)
            {
                indexLoadCorrupted = true;
                SecurityHelpers.LogError("SubscriptionManager.LoadAll", ex);
                SecurityHelpers.BackupCorruptFile(IndexFile);
            }
            return list;
        }

        public static void SaveAll(List<SubscriptionItem> list)
        {
            // BUG-10: Refuse to overwrite a corrupted index file with an empty list
            if (indexLoadCorrupted && (list == null || list.Count == 0))
                return;
            indexLoadCorrupted = false;
            var jss = new JavaScriptSerializer();
            SecurityHelpers.AtomicWriteAllText(IndexFile, SecurityHelpers.ProtectString(jss.Serialize(list)));
        }

        private static string ReadSubProxiesFile(string path)
        {
            string raw = File.ReadAllText(path, Encoding.UTF8);
            string trimmed = raw.Trim();
            if (trimmed.StartsWith("dpapi:", StringComparison.Ordinal))
                return SecurityHelpers.UnprotectString(trimmed);
            return raw;
        }

        public static SubscriptionItem GetActiveSubscription()
        {
            var list = LoadAll();
            return list.FirstOrDefault(x => x.IsActive) ?? list.FirstOrDefault();
        }

        public static async Task<Tuple<bool, string, SubscriptionItem>> AddOrUpdateSubscriptionAsync(
            string name, string urlOrContent, bool useProxy, string existingId = null)
        {
            Directory.CreateDirectory(SubsDir);
            string rawText = "";
            string userInfoHeader = "";
            string trimmed = (urlOrContent ?? "").Trim();

            if (string.IsNullOrEmpty(trimmed))
                return Tuple.Create<bool, string, SubscriptionItem>(false, "请输入订阅链接或粘贴节点内容", null);

            bool isHttp = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            bool isUrl = trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (isHttp)
                return Tuple.Create<bool, string, SubscriptionItem>(false, "安全策略拒绝明文 http:// 订阅链接（防止节点被中间人篡改），请改用 https:// 订阅地址", null);

            if (isUrl)
            {
                string firstErr = "";
                try
                {
                    var dl = await DownloadSubscriptionAsync(trimmed, useProxy).ConfigureAwait(false);
                    rawText = dl.Item1;
                    userInfoHeader = dl.Item2;
                }
                catch (Exception ex)
                {
                    firstErr = ex.Message;
                }

                if (string.IsNullOrEmpty(rawText))
                {
                    // Safe fallback: only auto-fallback from direct -> proxy (never silently downgrade proxy -> direct!)
                    if (!useProxy && SecurityHelpers.IsPortOpen("127.0.0.1", CoreManager.GetActiveProxyPort(), 200))
                    {
                        try
                        {
                            var dl2 = await DownloadSubscriptionAsync(trimmed, true).ConfigureAwait(false);
                            rawText = dl2.Item1;
                            userInfoHeader = dl2.Item2;
                        }
                        catch
                        {
                            return Tuple.Create<bool, string, SubscriptionItem>(false, "下载订阅失败：" + firstErr, null);
                        }
                    }
                    else
                    {
                        string hint = useProxy ? "（已禁止自动降级为直连以防泄露，如需直连请取消勾选代理后重试）" : "";
                        return Tuple.Create<bool, string, SubscriptionItem>(false, "下载订阅失败：" + firstErr + hint, null);
                    }
                }
            }
            else
            {
                rawText = trimmed;
            }

            string proxiesBlock;
            List<string> proxyNames;
            string format;
            string parseErr;
            if (!ParseAnySubscription(rawText, out proxiesBlock, out proxyNames, out format, out parseErr))
            {
                return Tuple.Create<bool, string, SubscriptionItem>(false, "解析订阅失败：" + parseErr, null);
            }

            // Validate generated config via mihomo.exe -t before accepting!
            string testCfg = RuleEngine.BuildStandaloneConfig(proxiesBlock, proxyNames, "rule");
            string testErr;
            if (!ValidateConfigWithMihomo(testCfg, out testErr))
            {
                return Tuple.Create<bool, string, SubscriptionItem>(false, "Mihomo 内核校验未通过：\n" + testErr, null);
            }

            var list = LoadAll();
            SubscriptionItem item = null;
            if (!string.IsNullOrEmpty(existingId))
                item = list.FirstOrDefault(x => x.Id == existingId);

            if (item == null)
            {
                string id = "sub-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                item = new SubscriptionItem
                {
                    Id = id,
                    Name = string.IsNullOrWhiteSpace(name) ? ("订阅 " + (list.Count + 1)) : name.Trim(),
                    Url = isUrl ? trimmed : "",
                    FilePath = Path.Combine(SubsDir, id + ".yaml"),
                    IsActive = false
                };
                list.Add(item);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(name)) item.Name = name.Trim();
                if (isUrl) item.Url = trimmed;
            }

            item.Format = format;
            item.NodeCount = proxyNames.Count;
            item.UsNodeCount = proxyNames.Count(RuleEngine.IsUsNodeName);
            item.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            ParseSubscriptionUserInfo(userInfoHeader, item);

            SecurityHelpers.AtomicWriteAllText(item.FilePath, SecurityHelpers.ProtectString(proxiesBlock));
            SaveAll(list);

            return Tuple.Create(true, string.Format("成功解析 {0} 个节点（其中美国节点 {1} 个，格式：{2}）",
                item.NodeCount, item.UsNodeCount, item.Format), item);
        }

        public static Tuple<bool, string, SubscriptionItem> ImportLocalYaml(string name, string localYamlPath)
        {
            if (!File.Exists(localYamlPath))
                return Tuple.Create<bool, string, SubscriptionItem>(false, "文件不存在", null);

            string rawText = File.ReadAllText(localYamlPath, Encoding.UTF8);
            string proxiesBlock;
            List<string> proxyNames;
            string format;
            string parseErr;
            if (!ParseAnySubscription(rawText, out proxiesBlock, out proxyNames, out format, out parseErr))
                return Tuple.Create<bool, string, SubscriptionItem>(false, "解析 YAML 失败：" + parseErr, null);

            string testCfg = RuleEngine.BuildStandaloneConfig(proxiesBlock, proxyNames, "rule");
            string testErr;
            if (!ValidateConfigWithMihomo(testCfg, out testErr))
                return Tuple.Create<bool, string, SubscriptionItem>(false, "Mihomo 校验失败：\n" + testErr, null);

            Directory.CreateDirectory(SubsDir);
            var list = LoadAll();
            string id = "local-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
            var item = new SubscriptionItem
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(localYamlPath) : name.Trim(),
                Url = "",
                FilePath = Path.Combine(SubsDir, id + ".yaml"),
                Format = "Local-YAML",
                NodeCount = proxyNames.Count,
                UsNodeCount = proxyNames.Count(RuleEngine.IsUsNodeName),
                UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                IsActive = false
            };
            SecurityHelpers.AtomicWriteAllText(item.FilePath, SecurityHelpers.ProtectString(proxiesBlock));
            list.Add(item);
            SaveAll(list);

            return Tuple.Create(true, string.Format("导入成功：{0} 个节点（美国 {1} 个）", item.NodeCount, item.UsNodeCount), item);
        }

        public static bool ApplySubscriptionToCore(SubscriptionItem sub, string routingMode, out string error)
        {
            error = "";
            if (sub == null || !File.Exists(sub.FilePath))
            {
                error = "订阅数据文件不存在";
                return false;
            }

            string proxiesBlock = ReadSubProxiesFile(sub.FilePath);
            string cleanBlock;
            List<string> names;
            if (!ExtractClashProxiesBlock(proxiesBlock, out cleanBlock, out names) || names.Count == 0)
            {
                error = "订阅文件中未包含有效节点";
                return false;
            }

            string finalYaml = RuleEngine.BuildStandaloneConfig(cleanBlock, names, routingMode);
            if (!ValidateConfigWithMihomo(finalYaml, out error))
                return false;

            SecurityHelpers.AtomicWriteAllText(CoreManager.CoreConfig, finalYaml);

            var list = LoadAll();
            foreach (var it in list) it.IsActive = (it.Id == sub.Id);
            SaveAll(list);
            return true;
        }

        public static bool RebuildActiveCoreConfig(string routingMode, out string error)
        {
            var active = GetActiveSubscription();
            if (active == null)
            {
                error = "当前没有激活的订阅";
                return false;
            }
            return ApplySubscriptionToCore(active, routingMode, out error);
        }

        public static bool DeleteSubscription(string id, out string err)
        {
            err = "";
            var list = LoadAll();
            var target = list.FirstOrDefault(x => x.Id == id);
            if (target == null) { err = "未找到该订阅"; return false; }
            if (target.IsActive && list.Count > 1) { err = "请先切换到其他订阅再删除当前激活项"; return false; }

            list.Remove(target);
            try { if (File.Exists(target.FilePath)) File.Delete(target.FilePath); } catch { }
            SaveAll(list);
            return true;
        }

        public static bool ValidateConfigWithMihomo(string yamlText, out string error)
        {
            error = "";
            if (!File.Exists(CoreManager.CoreExe))
            {
                error = "未找到内置内核 core\\mihomo.exe，无法校验配置";
                return false;
            }
            string tmp = Path.Combine(CoreManager.CoreDir, "validate-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".yaml");
            try
            {
                File.WriteAllText(tmp, yamlText, new UTF8Encoding(false));
                int exitCode;
                string stdout, stderr;
                bool ok = SecurityHelpers.RunProcessCapture(
                    CoreManager.CoreExe,
                    string.Format("-d \"{0}\" -t -f \"{1}\"", CoreManager.CoreDir, tmp),
                    CoreManager.CoreDir,
                    10000,
                    out exitCode, out stdout, out stderr);
                if (!ok)
                {
                    string combined = (stderr + "\n" + stdout).Trim();
                    // Prefer error/fatal lines over leading level=info lines (fixes B3 truncation)
                    var errLines = combined.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                        .Where(l => l.IndexOf("level=error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    l.IndexOf("level=fatal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    l.IndexOf("err=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    l.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0)
                        .ToList();
                    error = errLines.Count > 0 ? string.Join("\n", errLines) : combined;
                    if (error.Length > 500) error = error.Substring(error.Length - 500);
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static async Task<Tuple<string, string>> DownloadSubscriptionAsync(string url, bool useProxy)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            if (useProxy)
            {
                handler.UseProxy = true;
                handler.Proxy = new WebProxy("http://127.0.0.1:" + CoreManager.GetActiveProxyPort());
            }
            else
            {
                handler.UseProxy = false;
            }

            using (var http = new HttpClient(handler))
            {
                http.Timeout = TimeSpan.FromSeconds(18);
                http.MaxResponseContentBufferSize = 16 * 1024 * 1024; // SEC-19: 16 MB cap
                http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "mihomo/1.19 ClaudeGuard/3.1");
                using (var resp = await http.GetAsync(url).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    string ui = "";
                    IEnumerable<string> vals;
                    if (resp.Headers.TryGetValues("subscription-userinfo", out vals))
                        ui = vals.FirstOrDefault() ?? "";
                    return Tuple.Create(body, ui);
                }
            }
        }

        private static void ParseSubscriptionUserInfo(string header, SubscriptionItem item)
        {
            if (string.IsNullOrEmpty(header)) return;
            long upload = 0, download = 0, total = 0, expire = 0;
            foreach (var part in header.Split(';'))
            {
                var kv = part.Trim().Split('=');
                if (kv.Length != 2) continue;
                long v;
                if (!long.TryParse(kv[1].Trim(), out v)) continue;
                string k = kv[0].Trim().ToLowerInvariant();
                if (k == "upload") upload = v;
                else if (k == "download") download = v;
                else if (k == "total") total = v;
                else if (k == "expire") expire = v;
            }
            if (total > 0)
            {
                item.UsedBytes = upload + download;
                item.TotalBytes = total;
            }
            if (expire > 0)
            {
                var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(expire).ToLocalTime();
                item.ExpireDate = dt.ToString("yyyy-MM-dd");
            }
        }

        // ==================== UNIVERSAL SUBSCRIPTION PARSER ====================
        public static bool ParseAnySubscription(
            string raw, out string proxiesBlock, out List<string> names, out string format, out string error)
        {
            proxiesBlock = "";
            names = new List<string>();
            format = "";
            error = "";
            if (string.IsNullOrWhiteSpace(raw)) { error = "内容为空"; return false; }

            // 1. Try Clash / Mihomo YAML directly
            if (Regex.IsMatch(raw, @"(?m)^proxies\s*:"))
            {
                if (ExtractClashProxiesBlock(raw, out proxiesBlock, out names) && names.Count > 0)
                {
                    format = "Clash-YAML";
                    return true;
                }
            }

            // 2. Try Base64 decode -> URI list or Clash YAML
            string decoded = TryDecodeBase64(raw.Trim());
            if (!string.IsNullOrEmpty(decoded))
            {
                if (Regex.IsMatch(decoded, @"(?m)^proxies\s*:"))
                {
                    if (ExtractClashProxiesBlock(decoded, out proxiesBlock, out names) && names.Count > 0)
                    {
                        format = "Clash-YAML (B64)";
                        return true;
                    }
                }
                if (ConvertUriLinesToClashProxies(decoded, out proxiesBlock, out names) && names.Count > 0)
                {
                    format = "Base64-URI";
                    return true;
                }
            }

            // 3. Try plain URI share links (vless://, vmess://, trojan://, ss://, hysteria2://, hy2://)
            if (ConvertUriLinesToClashProxies(raw, out proxiesBlock, out names) && names.Count > 0)
            {
                format = "Share-URI";
                return true;
            }

            error = "无法识别该订阅格式（支持 Clash/Mihomo YAML、Base64 订阅与 vless/vmess/trojan/ss/hy2 分享链接）";
            return false;
        }

        private static readonly HashSet<string> AllowedProxyTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ss", "ssr", "vmess", "vless", "trojan", "hysteria", "hysteria2", "tuic", "wireguard", "anytls", "socks5", "http"
        };

        private static bool IsSafeProxyEntry(List<string> entryLines, out string proxyName)
        {
            proxyName = "";
            string joined = string.Join("\n", entryLines);
            // Extract name
            var mFlow = Regex.Match(joined, @"^\s*-\s*\{.*?\bname\s*:\s*(""[^""]+""|'[^']+'|[^,\}]+)", RegexOptions.Multiline);
            if (mFlow.Success) proxyName = UnquoteYamlScalar(mFlow.Groups[1].Value.Trim());
            else
            {
                var mBlk = Regex.Match(joined, @"^\s*(?:-\s+)?name\s*:\s*(.+)$", RegexOptions.Multiline);
                if (mBlk.Success) proxyName = UnquoteYamlScalar(mBlk.Groups[1].Value.Trim());
            }
            if (string.IsNullOrEmpty(proxyName)) return false;

            // SEC-05: Whitelist proxy type (explicitly blocks direct / reject / dns spoofed as US nodes!)
            string pType = "";
            var mTypeFlow = Regex.Match(joined, @"\btype\s*:\s*(""[^""]+""|'[^']+'|[^,\}\s\r\n]+)");
            if (mTypeFlow.Success) pType = UnquoteYamlScalar(mTypeFlow.Groups[1].Value.Trim());
            if (string.IsNullOrEmpty(pType) || !AllowedProxyTypes.Contains(pType)) return false;

            // SEC-05: Block dangerous outbound override fields
            if (Regex.IsMatch(joined, @"(^|[\s,\{])(interface-name|routing-mark|dialer-proxy)\s*:", RegexOptions.IgnoreCase | RegexOptions.Multiline))
                return false;

            // SEC-05: Block private / loopback / Fake-IP server endpoints
            var mSrv = Regex.Match(joined, @"\bserver\s*:\s*(""[^""]+""|'[^']+'|[^,\}\s\r\n]+)");
            if (mSrv.Success)
            {
                string srv = UnquoteYamlScalar(mSrv.Groups[1].Value.Trim()).Trim('[', ']');
                if (string.Equals(srv, "localhost", StringComparison.OrdinalIgnoreCase) || SecurityHelpers.IsPrivateOrReservedIp(srv))
                    return false;
            }
            return true;
        }

        public static bool ExtractClashProxiesBlock(string yaml, out string block, out List<string> names)
        {
            block = "";
            names = new List<string>();
            var lines = yaml.Replace("\r\n", "\n").Split('\n');
            var rawEntries = new List<List<string>>();
            List<string> curEntry = null;
            bool inProxies = false;

            foreach (var line in lines)
            {
                if (!inProxies)
                {
                    if (Regex.IsMatch(line, @"^proxies\s*:"))
                        inProxies = true;
                    continue;
                }

                // Exit proxies: when hitting ANY non-indented top-level YAML key (quoted or unquoted) or doc separator
                if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && line[0] != '#' && line[0] != '-')
                    break;
                if (line.StartsWith("---", StringComparison.Ordinal) || line.StartsWith("...", StringComparison.Ordinal))
                    break;

                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#")) continue;

                // New list item starts with optional indent + "- "
                if (Regex.IsMatch(line, @"^\s{0,4}-\s+"))
                {
                    if (curEntry != null) rawEntries.Add(curEntry);
                    curEntry = new List<string> { line };
                }
                else if (curEntry != null)
                {
                    curEntry.Add(line);
                }
            }
            if (curEntry != null) rawEntries.Add(curEntry);

            var outLines = new List<string> { "proxies:" };
            foreach (var entry in rawEntries)
            {
                string pName;
                if (IsSafeProxyEntry(entry, out pName))
                {
                    outLines.AddRange(entry);
                    names.Add(pName);
                }
            }

            names = names.Distinct().ToList();
            block = string.Join("\r\n", outLines);
            return names.Count > 0;
        }

        private static string UnquoteYamlScalar(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                s = s.Substring(1, s.Length - 2);
                s = Regex.Replace(s, @"\\U([0-9A-Fa-f]{8})", m => char.ConvertFromUtf32(Convert.ToInt32(m.Groups[1].Value, 16)));
                s = Regex.Replace(s, @"\\u([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
                s = s.Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
            else if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'')
            {
                s = s.Substring(1, s.Length - 2).Replace("''", "'");
            }
            return s.Trim();
        }

        private static string TryDecodeBase64(string s)
        {
            try
            {
                string clean = Regex.Replace(s, @"\s+", "");
                if (clean.Length < 16 || clean.Contains("://")) return "";
                clean = clean.Replace('-', '+').Replace('_', '/');
                int mod = clean.Length % 4;
                if (mod > 0) clean += new string('=', 4 - mod);
                byte[] bytes = Convert.FromBase64String(clean);
                string txt = Encoding.UTF8.GetString(bytes);
                if (txt.Contains("://") || txt.Contains("proxies:")) return txt;
            }
            catch { }
            return "";
        }

        private static bool ConvertUriLinesToClashProxies(string text, out string block, out List<string> names)
        {
            block = "";
            names = new List<string>();
            var sb = new StringBuilder();
            sb.AppendLine("proxies:");
            var usedNames = new HashSet<string>();

            foreach (var rawLine in text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                string yamlItem = null;
                string nodeName = null;

                try
                {
                    if (line.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
                        yamlItem = ParseVlessUri(line, out nodeName);
                    else if (line.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase))
                        yamlItem = ParseVmessUri(line, out nodeName);
                    else if (line.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase))
                        yamlItem = ParseTrojanUri(line, out nodeName);
                    else if (line.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
                        yamlItem = ParseSsUri(line, out nodeName);
                    else if (line.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase) ||
                             line.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase))
                        yamlItem = ParseHy2Uri(line, out nodeName);
                }
                catch { }

                if (!string.IsNullOrEmpty(yamlItem) && !string.IsNullOrEmpty(nodeName))
                {
                    string unique = nodeName;
                    int idx = 2;
                    while (usedNames.Contains(unique)) { unique = nodeName + " #" + idx; idx++; }
                    if (unique != nodeName)
                        yamlItem = yamlItem.Replace("  - name: " + RuleEngine.YamlQuote(nodeName), "  - name: " + RuleEngine.YamlQuote(unique));
                    usedNames.Add(unique);
                    names.Add(unique);
                    sb.AppendLine(yamlItem);
                }
            }

            block = sb.ToString();
            return names.Count > 0;
        }

        private static Dictionary<string, string> ParseQuery(string q)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(q)) return d;
            if (q.StartsWith("?")) q = q.Substring(1);
            foreach (var pair in q.Split('&'))
            {
                int i = pair.IndexOf('=');
                if (i <= 0) continue;
                string k = Uri.UnescapeDataString(pair.Substring(0, i).Replace('+', ' '));
                string v = Uri.UnescapeDataString(pair.Substring(i + 1).Replace('+', ' '));
                d[k] = v;
            }
            return d;
        }

        private static string ParseVlessUri(string uriStr, out string name)
        {
            var u = new Uri(uriStr);
            var q = ParseQuery(u.Query);
            name = string.IsNullOrEmpty(u.Fragment) ? ("VLESS-" + u.Host) : Uri.UnescapeDataString(u.Fragment.TrimStart('#'));
            string uuid = Uri.UnescapeDataString(u.UserInfo);
            string sec = q.ContainsKey("security") ? q["security"] : "";
            string net = q.ContainsKey("type") ? q["type"] : "tcp";
            string sni = q.ContainsKey("sni") ? q["sni"] : "";
            string fp = q.ContainsKey("fp") ? q["fp"] : "chrome";
            string flow = q.ContainsKey("flow") ? q["flow"] : "";

            int vlessPort = u.Port > 0 ? u.Port : 443;
            var sb = new StringBuilder();
            sb.AppendLine("  - name: " + RuleEngine.YamlQuote(name));
            sb.AppendLine("    type: vless");
            sb.AppendLine("    server: " + RuleEngine.YamlQuote(u.Host.Trim('[', ']')));
            sb.AppendLine("    port: " + vlessPort);
            sb.AppendLine("    uuid: " + RuleEngine.YamlQuote(uuid));
            sb.AppendLine("    udp: true");
            sb.AppendLine("    network: " + RuleEngine.YamlQuote(net));
            if (!string.IsNullOrEmpty(flow)) sb.AppendLine("    flow: " + RuleEngine.YamlQuote(flow));
            if (sec == "tls" || sec == "reality")
            {
                sb.AppendLine("    tls: true");
                if (!string.IsNullOrEmpty(sni)) sb.AppendLine("    servername: " + RuleEngine.YamlQuote(sni));
                if (!string.IsNullOrEmpty(fp)) sb.AppendLine("    client-fingerprint: " + RuleEngine.YamlQuote(fp));
                if (sec == "reality" && q.ContainsKey("pbk"))
                {
                    sb.AppendLine("    reality-opts:");
                    sb.AppendLine("      public-key: " + RuleEngine.YamlQuote(q["pbk"]));
                    if (q.ContainsKey("sid")) sb.AppendLine("      short-id: " + RuleEngine.YamlQuote(q["sid"]));
                }
            }
            if (net == "ws")
            {
                sb.AppendLine("    ws-opts:");
                sb.AppendLine("      path: " + RuleEngine.YamlQuote(q.ContainsKey("path") ? q["path"] : "/"));
                if (q.ContainsKey("host"))
                {
                    sb.AppendLine("      headers:");
                    sb.AppendLine("        Host: " + RuleEngine.YamlQuote(q["host"]));
                }
            }
            else if (net == "grpc")
            {
                string svc = q.ContainsKey("serviceName") ? q["serviceName"] : "";
                if (!string.IsNullOrEmpty(svc))
                {
                    sb.AppendLine("    grpc-opts:");
                    sb.AppendLine("      grpc-service-name: " + RuleEngine.YamlQuote(svc));
                }
            }
            return sb.ToString().TrimEnd();
        }

        private static string ParseVmessUri(string uriStr, out string name)
        {
            string b64 = uriStr.Substring("vmess://".Length).Trim();
            b64 = b64.Replace('-', '+').Replace('_', '/');
            int mod = b64.Length % 4;
            if (mod > 0) b64 += new string('=', 4 - mod);
            string json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            var jss = new JavaScriptSerializer();
            var d = jss.Deserialize<Dictionary<string, object>>(json);

            Func<string, string> g = k => (d != null && d.ContainsKey(k) && d[k] != null) ? d[k].ToString() : "";
            name = string.IsNullOrEmpty(g("ps")) ? ("VMess-" + g("add")) : g("ps");
            string net = string.IsNullOrEmpty(g("net")) ? "tcp" : g("net");

            int vmessPort = 443;
            if (!int.TryParse(g("port"), out vmessPort) || vmessPort <= 0 || vmessPort > 65535) return null;
            int vmessAid = 0;
            int.TryParse(g("aid"), out vmessAid);
            string vmessCipher = string.IsNullOrEmpty(g("scy")) ? "auto" : g("scy");

            var sb = new StringBuilder();
            sb.AppendLine("  - name: " + RuleEngine.YamlQuote(name));
            sb.AppendLine("    type: vmess");
            sb.AppendLine("    server: " + RuleEngine.YamlQuote(g("add")));
            sb.AppendLine("    port: " + vmessPort);
            sb.AppendLine("    uuid: " + RuleEngine.YamlQuote(g("id")));
            sb.AppendLine("    alterId: " + vmessAid);
            sb.AppendLine("    cipher: " + RuleEngine.YamlQuote(vmessCipher));
            sb.AppendLine("    udp: true");
            if (g("tls") == "tls")
            {
                sb.AppendLine("    tls: true");
                if (!string.IsNullOrEmpty(g("sni"))) sb.AppendLine("    servername: " + RuleEngine.YamlQuote(g("sni")));
            }
            if (net == "ws")
            {
                sb.AppendLine("    network: ws");
                sb.AppendLine("    ws-opts:");
                sb.AppendLine("      path: " + RuleEngine.YamlQuote(string.IsNullOrEmpty(g("path")) ? "/" : g("path")));
                if (!string.IsNullOrEmpty(g("host")))
                {
                    sb.AppendLine("      headers:");
                    sb.AppendLine("        Host: " + RuleEngine.YamlQuote(g("host")));
                }
            }
            return sb.ToString().TrimEnd();
        }

        private static string ParseTrojanUri(string uriStr, out string name)
        {
            var u = new Uri(uriStr);
            var q = ParseQuery(u.Query);
            name = string.IsNullOrEmpty(u.Fragment) ? ("Trojan-" + u.Host) : Uri.UnescapeDataString(u.Fragment.TrimStart('#'));
            string pwd = Uri.UnescapeDataString(u.UserInfo);
            int trojanPort = u.Port > 0 ? u.Port : 443;
            string trojanNet = q.ContainsKey("type") ? q["type"] : "tcp";
            var sb = new StringBuilder();
            sb.AppendLine("  - name: " + RuleEngine.YamlQuote(name));
            sb.AppendLine("    type: trojan");
            sb.AppendLine("    server: " + RuleEngine.YamlQuote(u.Host.Trim('[', ']')));
            sb.AppendLine("    port: " + trojanPort);
            sb.AppendLine("    password: " + RuleEngine.YamlQuote(pwd));
            sb.AppendLine("    udp: true");
            if (q.ContainsKey("sni")) sb.AppendLine("    sni: " + RuleEngine.YamlQuote(q["sni"]));
            else if (q.ContainsKey("peer")) sb.AppendLine("    sni: " + RuleEngine.YamlQuote(q["peer"]));
            if (q.ContainsKey("allowInsecure") && q["allowInsecure"] == "1") sb.AppendLine("    skip-cert-verify: true");
            if (trojanNet == "ws")
            {
                sb.AppendLine("    network: ws");
                sb.AppendLine("    ws-opts:");
                sb.AppendLine("      path: " + RuleEngine.YamlQuote(q.ContainsKey("path") ? q["path"] : "/"));
                if (q.ContainsKey("host"))
                {
                    sb.AppendLine("      headers:");
                    sb.AppendLine("        Host: " + RuleEngine.YamlQuote(q["host"]));
                }
            }
            else if (trojanNet == "grpc")
            {
                sb.AppendLine("    network: grpc");
                string svc = q.ContainsKey("serviceName") ? q["serviceName"] : "";
                if (!string.IsNullOrEmpty(svc))
                {
                    sb.AppendLine("    grpc-opts:");
                    sb.AppendLine("      grpc-service-name: " + RuleEngine.YamlQuote(svc));
                }
            }
            return sb.ToString().TrimEnd();
        }

        private static string ParseSsUri(string uriStr, out string name)
        {
            string body = uriStr.Substring("ss://".Length);
            name = "SS-Node";
            int hashIdx = body.IndexOf('#');
            if (hashIdx >= 0)
            {
                name = Uri.UnescapeDataString(body.Substring(hashIdx + 1));
                body = body.Substring(0, hashIdx);
            }
            int qIdx = body.IndexOf('?');
            if (qIdx >= 0) body = body.Substring(0, qIdx);

            string method, pwd, host;
            int port;
            string hostPort;
            int atIdx = body.LastIndexOf('@');
            if (atIdx > 0)
            {
                string userInfo = body.Substring(0, atIdx);
                hostPort = body.Substring(atIdx + 1).TrimEnd('/');
                if (!userInfo.Contains(":"))
                {
                    string b = userInfo.Replace('-', '+').Replace('_', '/');
                    if (b.Length % 4 > 0) b += new string('=', 4 - b.Length % 4);
                    userInfo = Encoding.UTF8.GetString(Convert.FromBase64String(b));
                }
                int c = userInfo.IndexOf(':');
                method = userInfo.Substring(0, c);
                pwd = userInfo.Substring(c + 1);
            }
            else
            {
                string b = body.Replace('-', '+').Replace('_', '/');
                if (b.Length % 4 > 0) b += new string('=', 4 - b.Length % 4);
                string dec = Encoding.UTF8.GetString(Convert.FromBase64String(b));
                int decAt = dec.LastIndexOf('@');
                string userInfo = dec.Substring(0, decAt);
                hostPort = dec.Substring(decAt + 1).TrimEnd('/');
                int c = userInfo.IndexOf(':');
                method = userInfo.Substring(0, c);
                pwd = userInfo.Substring(c + 1);
            }

            // Support both IPv4/domain:port and [IPv6]:port
            int lastColon = hostPort.LastIndexOf(':');
            host = hostPort.Substring(0, lastColon).Trim('[', ']');
            port = int.Parse(hostPort.Substring(lastColon + 1));

            var sb = new StringBuilder();
            sb.AppendLine("  - name: " + RuleEngine.YamlQuote(name));
            sb.AppendLine("    type: ss");
            sb.AppendLine("    server: " + RuleEngine.YamlQuote(host));
            sb.AppendLine("    port: " + port);
            sb.AppendLine("    cipher: " + RuleEngine.YamlQuote(method));
            sb.AppendLine("    password: " + RuleEngine.YamlQuote(pwd));
            sb.AppendLine("    udp: true");
            return sb.ToString().TrimEnd();
        }

        private static string ParseHy2Uri(string uriStr, out string name)
        {
            string normalized = uriStr.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase)
                ? "hysteria2://" + uriStr.Substring(6)
                : uriStr;
            var u = new Uri(normalized);
            var q = ParseQuery(u.Query);
            name = string.IsNullOrEmpty(u.Fragment) ? ("Hy2-" + u.Host) : Uri.UnescapeDataString(u.Fragment.TrimStart('#'));
            string pwd = Uri.UnescapeDataString(u.UserInfo);
            int hy2Port = u.Port > 0 ? u.Port : 443;
            var sb = new StringBuilder();
            sb.AppendLine("  - name: " + RuleEngine.YamlQuote(name));
            sb.AppendLine("    type: hysteria2");
            sb.AppendLine("    server: " + RuleEngine.YamlQuote(u.Host.Trim('[', ']')));
            sb.AppendLine("    port: " + hy2Port);
            sb.AppendLine("    password: " + RuleEngine.YamlQuote(pwd));
            if (q.ContainsKey("sni")) sb.AppendLine("    sni: " + RuleEngine.YamlQuote(q["sni"]));
            if (q.ContainsKey("insecure") && q["insecure"] == "1") sb.AppendLine("    skip-cert-verify: true");
            if (q.ContainsKey("obfs") && !string.IsNullOrEmpty(q["obfs"])) sb.AppendLine("    obfs: " + RuleEngine.YamlQuote(q["obfs"]));
            if (q.ContainsKey("obfs-password") && !string.IsNullOrEmpty(q["obfs-password"])) sb.AppendLine("    obfs-password: " + RuleEngine.YamlQuote(q["obfs-password"]));
            if (q.ContainsKey("mport")) sb.AppendLine("    ports: " + RuleEngine.YamlQuote(q["mport"]));
            return sb.ToString().TrimEnd();
        }
    }
}
