using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ClaudeGuardStudio
{
    public enum VpnRuntimeMode
    {
        Disconnected,
        BuiltInCore,
        ExternalClashVerge
    }

    public static class CoreManager
    {
        public static readonly string AppRoot = (Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\', '/');
        public static readonly string CoreDir = Path.Combine(AppRoot, "core");
        public static readonly string CoreExe = Path.Combine(CoreDir, "mihomo.exe");
        public static readonly string CoreConfig = Path.Combine(CoreDir, "us-guard-config.yaml");
        public static readonly string SecretFile = Path.Combine(AppRoot, "data", "core-secret.dat");
        public static readonly string CoreHashFile = Path.Combine(AppRoot, "data", "mihomo.sha256");
        public static readonly string MihomoLogFile = Path.Combine(AppRoot, "data", "logs", "mihomo.log");
        public const string BuiltInEndpoint = "127.0.0.1:19097";
        public const int BuiltInMixedPort = 17897;
        public const int BuiltInApiPort = 19097;
        public const int ExternalMixedPort = 7897;
        public const int MixedPort = BuiltInMixedPort; // Default built-in proxy port
        public const int ApiPort = BuiltInApiPort;

        private static bool stoppedClashVergeService = false;

        public static int GetActiveProxyPort()
        {
            if (IsBuiltInCoreRunning()) return BuiltInMixedPort;
            if (IsExternalClashRunning()) return ExternalMixedPort;
            return BuiltInMixedPort;
        }

        private static readonly object stateLock = new object();
        private static readonly SemaphoreSlim startLock = new SemaphoreSlim(1, 1);
        private static readonly HttpClient trafficHttp = CreateLongRunningHttp();
        private static readonly object logLock = new object();

        private static Process builtInProcess = null;
        private static bool builtInRunningCached = false;
        private static volatile bool intentionalStop = false;
        private static volatile bool coreStartupComplete = false;
        private static DateTime lastProcProbe = DateTime.MinValue;
        private static CancellationTokenSource trafficCts = null;
        private static string cachedSecret = null;

        public static event Action<int> OnCoreUnexpectedExit;

        private static readonly string[] MirrorPrefixes = new string[]
        {
            "",
            "https://gh-proxy.com/",
            "https://ghfast.top/"
        };

        private static HttpClient CreateLongRunningHttp()
        {
            var handler = new HttpClientHandler { UseProxy = false };
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        // ==================== DPAPI-PROTECTED RANDOM CONTROLLER SECRET ====================
        public static string GetBuiltInSecret()
        {
            lock (stateLock)
            {
                if (!string.IsNullOrEmpty(cachedSecret)) return cachedSecret;
                try
                {
                    if (File.Exists(SecretFile))
                    {
                        string raw = File.ReadAllText(SecretFile, Encoding.UTF8).Trim();
                        string plain = SecurityHelpers.UnprotectString(raw);
                        if (!string.IsNullOrEmpty(plain) && plain.Length >= 16)
                        {
                            cachedSecret = plain;
                            return cachedSecret;
                        }
                    }
                }
                catch { }

                cachedSecret = SecurityHelpers.GenerateRandomSecretHex(24);
                try
                {
                    SecurityHelpers.AtomicWriteAllText(SecretFile, SecurityHelpers.ProtectString(cachedSecret));
                }
                catch { }
                return cachedSecret;
            }
        }

        // ==================== CORE AVAILABILITY & INTEGRITY ====================
        public static bool IsCoreBinaryPresent()
        {
            return File.Exists(CoreExe) && new FileInfo(CoreExe).Length > 1024 * 1024;
        }

        public static bool AreCoreAssetsComplete()
        {
            if (!IsCoreBinaryPresent()) return false;
            if (!File.Exists(Path.Combine(CoreDir, "Country.mmdb"))) return false;
            string rsDir = RuleEngine.RulesetDir;
            string[] requiredMrs = new string[] { "anthropic.mrs", "cn-domains.mrs", "cn-ip.mrs" };
            foreach (var f in requiredMrs)
            {
                if (!File.Exists(Path.Combine(rsDir, f))) return false;
            }
            return true;
        }

        public static bool IsBuiltInCoreAvailable()
        {
            return IsCoreBinaryPresent() && File.Exists(CoreConfig);
        }

        private static bool VerifyOrPinCoreHash(out string error)
        {
            error = "";
            try
            {
                string actual = SecurityHelpers.ComputeFileSha256(CoreExe);
                if (string.IsNullOrEmpty(actual))
                {
                    error = "无法读取内置内核哈希";
                    return false;
                }
                if (File.Exists(CoreHashFile))
                {
                    string expected = File.ReadAllText(CoreHashFile, Encoding.UTF8).Trim();
                    if (!string.IsNullOrEmpty(expected) && !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    {
                        error = "检测到 core\\mihomo.exe 哈希与记录不符（可能被篡改或手动替换）。如系您主动更新内核，请删除 data\\mihomo.sha256 后重试。";
                        return false;
                    }
                }
                else
                {
                    SecurityHelpers.AtomicWriteAllText(CoreHashFile, actual);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "内核完整性校验异常：" + ex.Message;
                return false;
            }
        }

        // ==================== ZERO-CONFIG AUTO-BOOTSTRAPPER ====================
        public static async Task<Tuple<bool, string>> EnsureCoreReadyAsync(Action<string, int> onProgress)
        {
            if (AreCoreAssetsComplete())
            {
                return Tuple.Create(true, "内置内核与规则库已就绪");
            }

            return await Task.Run(async () =>
            {
                try
                {
                    Directory.CreateDirectory(CoreDir);
                    Directory.CreateDirectory(RuleEngine.RulesetDir);

                    Action<string, int> report = (msg, pct) =>
                    {
                        if (onProgress != null) { try { onProgress(msg, pct); } catch { } }
                    };

                    // 1. Download mihomo.exe if missing (SEC-01: OFFICIAL github.com ONLY, NEVER third-party mirrors for executables!)
                    if (!IsCoreBinaryPresent())
                    {
                        report("正在从 MetaCubeX 官方源获取 Mihomo 内核...", 8);
                        string zipUrl = await ResolveMihomoZipUrlAsync().ConfigureAwait(false);
                        if (!zipUrl.StartsWith("https://github.com/MetaCubeX/mihomo/releases/", StringComparison.OrdinalIgnoreCase))
                            return Tuple.Create(false, "安全策略拒绝非 MetaCubeX 官方地址的内核下载：" + zipUrl);

                        string tmpZip = Path.Combine(CoreDir, "mihomo-download.zip.tmp");
                        try
                        {
                            report("正在从 GitHub 官方源安全下载 Mihomo 内核...", 15);
                            bool dlOk = await DownloadWithMirrorsAsync(zipUrl, tmpZip, p =>
                            {
                                report("正在下载 Mihomo 内核... " + p + "%", 15 + (int)(p * 0.45));
                            }, false).ConfigureAwait(false);

                            if (!dlOk)
                                return Tuple.Create(false, "从 GitHub 官方源下载 Mihomo 内核失败，请检查网络连接或先开启本地代理后重试。");

                            report("正在解压并校验 Mihomo 内核...", 62);
                            bool extracted = false;
                            using (var archive = ZipFile.OpenRead(tmpZip))
                            {
                                foreach (var entry in archive.Entries)
                                {
                                    if (entry.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                    {
                                        string tmpExe = CoreExe + ".tmp";
                                        entry.ExtractToFile(tmpExe, true);
                                        if (File.Exists(CoreExe))
                                            File.Replace(tmpExe, CoreExe, null);
                                        else
                                            File.Move(tmpExe, CoreExe);
                                        extracted = true;
                                        break;
                                    }
                                }
                            }
                            if (!extracted || !IsCoreBinaryPresent())
                                return Tuple.Create(false, "内核压缩包中未找到有效的 mihomo.exe");

                            string hash = SecurityHelpers.ComputeFileSha256(CoreExe);
                            if (!string.IsNullOrEmpty(hash))
                                SecurityHelpers.AtomicWriteAllText(CoreHashFile, hash);
                        }
                        finally
                        {
                            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                        }
                    }

                    // 2. Download Country.mmdb & MRS Rulesets (BUG-26: removed unused ~20MB geoip.dat/geosite.dat; mirrors allowed for data assets only)
                    var assetList = new List<Tuple<string, string, string>>
                    {
                        Tuple.Create("Country.mmdb", Path.Combine(CoreDir, "Country.mmdb"), "https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/country.mmdb"),
                        Tuple.Create("anthropic.mrs", Path.Combine(RuleEngine.RulesetDir, "anthropic.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/anthropic.mrs"),
                        Tuple.Create("openai.mrs", Path.Combine(RuleEngine.RulesetDir, "openai.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/openai.mrs"),
                        Tuple.Create("gemini.mrs", Path.Combine(RuleEngine.RulesetDir, "gemini.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/google-gemini.mrs"),
                        Tuple.Create("xai.mrs", Path.Combine(RuleEngine.RulesetDir, "xai.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/xai.mrs"),
                        Tuple.Create("perplexity.mrs", Path.Combine(RuleEngine.RulesetDir, "perplexity.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/perplexity.mrs"),
                        Tuple.Create("ai-all.mrs", Path.Combine(RuleEngine.RulesetDir, "ai-all.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/category-ai-!cn.mrs"),
                        Tuple.Create("cn-domains.mrs", Path.Combine(RuleEngine.RulesetDir, "cn-domains.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/cn.mrs"),
                        Tuple.Create("cn-ip.mrs", Path.Combine(RuleEngine.RulesetDir, "cn-ip.mrs"), "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geoip/cn.mrs")
                    };

                    var missing = assetList.Where(a => !File.Exists(a.Item2) || new FileInfo(a.Item2).Length < 100).ToList();
                    var failedAssets = new List<string>();
                    int done = 0;
                    foreach (var item in missing)
                    {
                        int pct = 65 + (int)((done * 33.0) / Math.Max(1, missing.Count));
                        report("正在下载规则与地理库：" + item.Item1 + " (" + (done + 1) + "/" + missing.Count + ")", pct);
                        string tmpFile = item.Item2 + ".tmp";
                        bool ok = await DownloadWithMirrorsAsync(item.Item3, tmpFile, null, true).ConfigureAwait(false);
                        if (ok && File.Exists(tmpFile) && new FileInfo(tmpFile).Length > 100)
                        {
                            try
                            {
                                if (File.Exists(item.Item2)) File.Replace(tmpFile, item.Item2, null);
                                else File.Move(tmpFile, item.Item2);
                            }
                            catch (Exception ex)
                            {
                                SecurityHelpers.LogError("CoreManager.MoveAsset", ex);
                                failedAssets.Add(item.Item1);
                            }
                        }
                        else
                        {
                            try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
                            failedAssets.Add(item.Item1);
                        }
                        done++;
                    }

                    report("内核与规则库初始化检查完成", 100);
                    if (!IsCoreBinaryPresent())
                        return Tuple.Create(false, "内核文件未就绪");
                    if (failedAssets.Count > 0)
                        return Tuple.Create(false, "部分规则/地理库下载失败（" + string.Join(", ", failedAssets.ToArray()) + "），请重试");
                    return Tuple.Create(true, "已安全下载并配置 Mihomo 内核与全部 AI/CN 规则库");
                }
                catch (Exception ex)
                {
                    return Tuple.Create(false, "自动初始化内核失败：" + ex.Message);
                }
            }).ConfigureAwait(false);
        }

        private static async Task<string> ResolveMihomoZipUrlAsync()
        {
            const string fallbackUrl = "https://github.com/MetaCubeX/mihomo/releases/download/v1.19.10/mihomo-windows-amd64-compatible-v1.19.10.zip";
            try
            {
                using (var handler = BuildBootstrapHttpHandler())
                using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) })
                {
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ClaudeGuard/3.0");
                    http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                    string json = await http.GetStringAsync("https://api.github.com/repos/MetaCubeX/mihomo/releases/latest").ConfigureAwait(false);
                    var jss = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                    var root = jss.Deserialize<Dictionary<string, object>>(json);
                    var assets = root != null && root.ContainsKey("assets") ? root["assets"] as System.Collections.ArrayList : null;
                    if (assets != null)
                    {
                        string compatibleUrl = null;
                        string regularUrl = null;
                        foreach (var item in assets)
                        {
                            var d = item as Dictionary<string, object>;
                            if (d == null) continue;
                            string name = d.ContainsKey("name") && d["name"] != null ? d["name"].ToString() : "";
                            string dl = d.ContainsKey("browser_download_url") && d["browser_download_url"] != null ? d["browser_download_url"].ToString() : "";
                            if (name.StartsWith("mihomo-windows-amd64-compatible-v", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                                compatibleUrl = dl;
                            else if (name.StartsWith("mihomo-windows-amd64-v", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                                regularUrl = dl;
                        }
                        if (!string.IsNullOrEmpty(compatibleUrl)) return compatibleUrl;
                        if (!string.IsNullOrEmpty(regularUrl)) return regularUrl;
                    }
                }
            }
            catch { }
            return fallbackUrl;
        }

        private static HttpClientHandler BuildBootstrapHttpHandler()
        {
            int activePort = GetActiveProxyPort();
            if (SecurityHelpers.IsPortOpen("127.0.0.1", activePort, 150))
            {
                return new HttpClientHandler
                {
                    Proxy = new WebProxy("http://127.0.0.1:" + activePort),
                    UseProxy = true
                };
            }
            if (activePort != ExternalMixedPort && SecurityHelpers.IsPortOpen("127.0.0.1", ExternalMixedPort, 150))
            {
                return new HttpClientHandler
                {
                    Proxy = new WebProxy("http://127.0.0.1:" + ExternalMixedPort),
                    UseProxy = true
                };
            }
            return new HttpClientHandler { UseProxy = true };
        }

        private static async Task<bool> DownloadWithMirrorsAsync(string githubUrl, string destPath, Action<int> onPercent, bool allowMirrors)
        {
            string[] prefixes = allowMirrors ? MirrorPrefixes : new string[] { "" };
            foreach (var prefix in prefixes)
            {
                string url = string.IsNullOrEmpty(prefix) ? githubUrl : (prefix + githubUrl);
                try
                {
                    using (var handler = BuildBootstrapHttpHandler())
                    using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) })
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                    {
                        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ClaudeGuard/3.1");
                        using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) continue;
                            long? total = resp.Content.Headers.ContentLength;
                            long readTotal = 0;
                            using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                            {
                                byte[] buf = new byte[65536];
                                int lastPct = -1;
                                int n;
                                while ((n = await src.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false)) > 0)
                                {
                                    await fs.WriteAsync(buf, 0, n, cts.Token).ConfigureAwait(false);
                                    readTotal += n;
                                    if (onPercent != null && total.HasValue && total.Value > 0)
                                    {
                                        int pct = (int)Math.Min(100, (readTotal * 100) / total.Value);
                                        if (pct != lastPct) { lastPct = pct; onPercent(pct); }
                                    }
                                }
                            }
                            if (total.HasValue && total.Value > 0 && readTotal != total.Value)
                            {
                                try { File.Delete(destPath); } catch { }
                                continue;
                            }
                            if (File.Exists(destPath) && new FileInfo(destPath).Length > 0)
                                return true;
                        }
                    }
                }
                catch { }
            }
            return false;
        }

        // ==================== PROCESS LIFECYCLE ====================
        public static bool IsBuiltInCoreRunning()
        {
            lock (stateLock)
            {
                if (builtInProcess != null)
                {
                    try
                    {
                        if (!builtInProcess.HasExited) return true;
                    }
                    catch { }
                    DisposeProcessQuietly(builtInProcess);
                    builtInProcess = null;
                    builtInRunningCached = false;
                }

                // Throttle fallback OS process enumeration to at most once every 3 seconds
                if ((DateTime.UtcNow - lastProcProbe).TotalSeconds < 3.0)
                    return builtInRunningCached;
                lastProcProbe = DateTime.UtcNow;

                try
                {
                    var procs = Process.GetProcessesByName("mihomo");
                    foreach (var p in procs)
                    {
                        bool matched = false;
                        try
                        {
                            if (p.MainModule != null &&
                                string.Equals(p.MainModule.FileName, CoreExe, StringComparison.OrdinalIgnoreCase))
                            {
                                AttachManagedProcess(p);
                                matched = true;
                            }
                        }
                        catch { }
                        if (!matched) DisposeProcessQuietly(p);
                    }
                    return builtInRunningCached;
                }
                catch
                {
                    builtInRunningCached = false;
                    return false;
                }
            }
        }

        private static void AttachManagedProcess(Process p)
        {
            DisposeProcessQuietly(builtInProcess);
            builtInProcess = p;
            builtInRunningCached = true;
            try
            {
                p.EnableRaisingEvents = true;
                p.Exited += (s, e) =>
                {
                    bool unexpected = false;
                    lock (stateLock)
                    {
                        if (ReferenceEquals(builtInProcess, p))
                        {
                            builtInRunningCached = false;
                            unexpected = coreStartupComplete && !intentionalStop;
                        }
                    }
                    if (unexpected)
                    {
                        Task.Run(() =>
                        {
                            int killed = AccountManager.StopClaudeProcesses();
                            var handler = OnCoreUnexpectedExit;
                            if (handler != null) { try { handler(killed); } catch { } }
                        });
                    }
                };
            }
            catch { }
        }


        private static void DisposeProcessQuietly(Process p)
        {
            if (p == null) return;
            try { p.Dispose(); } catch { }
        }

        public static bool IsExternalClashRunning()
        {
            try
            {
                var procs = Process.GetProcessesByName("verge-mihomo");
                bool any = procs.Length > 0;
                foreach (var p in procs) DisposeProcessQuietly(p);
                if (!any) return false;
                return SecurityHelpers.IsPortOpen("127.0.0.1", ExternalMixedPort, 200);
            }
            catch { return false; }
        }

        public static VpnRuntimeMode GetCurrentMode()
        {
            if (IsBuiltInCoreRunning()) return VpnRuntimeMode.BuiltInCore;
            if (IsExternalClashRunning()) return VpnRuntimeMode.ExternalClashVerge;
            return VpnRuntimeMode.Disconnected;
        }

        private static void AppendMihomoLog(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (logLock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(MihomoLogFile));
                    if (File.Exists(MihomoLogFile) && new FileInfo(MihomoLogFile).Length > 512 * 1024)
                    {
                        string bak = MihomoLogFile + ".old";
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(MihomoLogFile, bak);
                    }
                    File.AppendAllText(MihomoLogFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line + "\r\n", Encoding.UTF8);
                }
                catch { }
            }
        }

        public static async Task<Tuple<bool, string>> StartBuiltInVpnAsync(bool takeOverExternal)
        {
            await startLock.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(async () =>
                {
                    SubscriptionManager.EnsureInitialized();
                    // Always upgrade/rebuild stale us-guard-config.yaml if ports or DPAPI secret changed!
                    EnsureCoreConfigSyncedWithCurrentSpec();
                    if (!IsBuiltInCoreAvailable())
                        return Tuple.Create(false, "未找到内置内核或配置文件，请先点击自动初始化内核并导入订阅");

                    string hashErr;
                    if (!VerifyOrPinCoreHash(out hashErr))
                        return Tuple.Create(false, hashErr);

                    if (IsBuiltInCoreRunning() && await SecurityHelpers.IsPortOpenAsync("127.0.0.1", MixedPort, 300).ConfigureAwait(false))
                    {
                        return Tuple.Create(true, "内置美国 VPN 已处于连接状态");
                    }

                    if (IsExternalClashRunning())
                    {
                        if (!takeOverExternal)
                            return Tuple.Create(true, "检测到外部 Clash Verge 正在运行，已无缝复用");
                        await StopExternalClashVergeAsync().ConfigureAwait(false);
                    }

                    StopBuiltInVpn();
                    await Task.Delay(300).ConfigureAwait(false);

                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = CoreExe,
                            Arguments = string.Format("-d \"{0}\" -f \"{1}\"", CoreDir, CoreConfig),
                            WorkingDirectory = CoreDir,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WindowStyle = ProcessWindowStyle.Hidden,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            StandardOutputEncoding = Encoding.UTF8,
                            StandardErrorEncoding = Encoding.UTF8
                        };

                        var p = new Process { StartInfo = psi };
                        string lastErrLine = "";
                        p.OutputDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendMihomoLog(e.Data); };
                        p.ErrorDataReceived += (s, e) =>
                        {
                            if (!string.IsNullOrEmpty(e.Data))
                            {
                                lastErrLine = e.Data;
                                AppendMihomoLog("[ERR] " + e.Data);
                            }
                        };

                        intentionalStop = false;
                        coreStartupComplete = false;
                        p.Start();
                        SecurityHelpers.AttachChildToKillOnCloseJob(p);
                        lock (stateLock) { AttachManagedProcess(p); }
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();

                        bool ready = false;
                        for (int i = 0; i < 30; i++)
                        {
                            if (p.HasExited)
                            {
                                RestoreExternalClashServiceIfStopped();
                                string detail = string.IsNullOrEmpty(lastErrLine) ? "" : ("：" + lastErrLine);
                                return Tuple.Create(false, "内置内核启动后异常退出（退出码 " + p.ExitCode + "）" + detail);
                            }
                            bool p1 = await SecurityHelpers.IsPortOpenAsync("127.0.0.1", MixedPort, 200).ConfigureAwait(false);
                            bool p2 = p1 && await SecurityHelpers.IsPortOpenAsync("127.0.0.1", ApiPort, 200).ConfigureAwait(false);
                            if (p1 && p2)
                            {
                                ready = true;
                                break;
                            }
                            await Task.Delay(200).ConfigureAwait(false);
                        }

                        if (!ready)
                        {
                            StopBuiltInVpn();
                            RestoreExternalClashServiceIfStopped();
                            return Tuple.Create(false, string.Format("内置 VPN 启动超时（端口 {0}/{1} 未就绪），详见 data\\logs\\mihomo.log", MixedPort, ApiPort));
                        }

                        coreStartupComplete = true;
                        await Task.Delay(400).ConfigureAwait(false);
                        return Tuple.Create(true, "已连上内置美国 VPN（ClaudeGuardTUN 零泄露接管）");
                    }
                    catch (Exception ex)
                    {
                        StopBuiltInVpn();
                        RestoreExternalClashServiceIfStopped();
                        return Tuple.Create(false, "启动内置内核失败：" + ex.Message);
                    }
                }).ConfigureAwait(false);
            }
            finally
            {
                startLock.Release();
            }
        }

        private static void EnsureCoreConfigSyncedWithCurrentSpec()
        {
            try
            {
                if (!File.Exists(CoreConfig)) return;
                string txt = File.ReadAllText(CoreConfig, Encoding.UTF8);
                string curSecret = GetBuiltInSecret();
                bool hasPort = txt.IndexOf("mixed-port: " + BuiltInMixedPort, StringComparison.Ordinal) >= 0;
                bool hasCtrl = txt.IndexOf("external-controller: " + BuiltInEndpoint, StringComparison.Ordinal) >= 0;
                bool hasSec  = txt.IndexOf(curSecret, StringComparison.Ordinal) >= 0;
                if (hasPort && hasCtrl && hasSec) return;

                string savedMode = AccountManager.GetRoutingMode();
                string err;
                if (SubscriptionManager.RebuildActiveCoreConfig(savedMode, out err))
                    return;

                // Fallback: extract proxies directly from existing CoreConfig and rebuild in-place
                string proxiesBlock;
                List<string> names;
                if (SubscriptionManager.ExtractClashProxiesBlock(txt, out proxiesBlock, out names) && names.Count > 0)
                {
                    string rebuilt = RuleEngine.BuildStandaloneConfig(proxiesBlock, names, savedMode);
                    if (SubscriptionManager.ValidateConfigWithMihomo(rebuilt, out err))
                        SecurityHelpers.AtomicWriteAllText(CoreConfig, rebuilt);
                }
            }
            catch (Exception ex)
            {
                SecurityHelpers.LogError("CoreManager.EnsureCoreConfigSynced", ex);
            }
        }

        public static void StopBuiltInVpn()
        {
            intentionalStop = true;
            StopTrafficMonitor();
            Process procToKill = null;
            lock (stateLock)
            {
                procToKill = builtInProcess;
                builtInProcess = null;
                builtInRunningCached = false;
            }
            if (procToKill != null)
            {
                try
                {
                    if (!procToKill.HasExited)
                    {
                        procToKill.Kill();
                        procToKill.WaitForExit(2000);
                    }
                }
                catch { }
                DisposeProcessQuietly(procToKill);
            }

            try
            {
                foreach (var p in Process.GetProcessesByName("mihomo"))
                {
                    try
                    {
                        if (p.MainModule != null &&
                            string.Equals(p.MainModule.FileName, CoreExe, StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(1500);
                        }
                    }
                    catch { }
                    finally { DisposeProcessQuietly(p); }
                }
            }
            catch { }
        }


        private static async Task StopExternalClashVergeAsync()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("clash-verge"))
                {
                    try { p.Kill(); } catch { }
                    finally { DisposeProcessQuietly(p); }
                }
                try
                {
                    int rc; string o, e;
                    if (SecurityHelpers.RunProcessCapture(SecurityHelpers.Sys32("sc.exe"), "query clash_verge_service", null, 2500, out rc, out o, out e) &&
                        o.IndexOf("RUNNING", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        SecurityHelpers.RunProcessCapture(SecurityHelpers.Sys32("sc.exe"), "stop clash_verge_service", null, 3000, out rc, out o, out e);
                        stoppedClashVergeService = true;
                    }
                }
                catch { }
                await Task.Delay(700).ConfigureAwait(false);
                foreach (var p in Process.GetProcessesByName("verge-mihomo"))
                {
                    try { p.Kill(); } catch { }
                    finally { DisposeProcessQuietly(p); }
                }
                await Task.Delay(500).ConfigureAwait(false);
            }
            catch { }
        }



        public static bool RestoreExternalClashServiceIfStopped()
        {
            if (!stoppedClashVergeService) return false;
            try
            {
                int rc; string o, e;
                SecurityHelpers.RunProcessCapture(SecurityHelpers.Sys32("sc.exe"), "start clash_verge_service", null, 3500, out rc, out o, out e);
                stoppedClashVergeService = false;
                return rc == 0;
            }
            catch { return false; }
        }

        public static void CleanupTemporaryFiles()
        {
            try
            {
                if (Directory.Exists(CoreDir))
                {
                    foreach (var f in Directory.GetFiles(CoreDir, "validate-*.yaml"))
                        try { File.Delete(f); } catch { }
                    foreach (var f in Directory.GetFiles(CoreDir, "*.tmp"))
                        try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }
        public static void StartTrafficMonitor(Action<long, long> onSpeed)
        {
            CancellationTokenSource localCts;
            lock (stateLock)
            {
                StopTrafficMonitorLocked();
                localCts = new CancellationTokenSource();
                trafficCts = localCts;
            }
            var token = localCts.Token;

            Task.Run(async () =>
            {
                var jss = new JavaScriptSerializer();
                while (!token.IsCancellationRequested)
                {
                    if (GetCurrentMode() == VpnRuntimeMode.Disconnected)
                    {
                        onSpeed(0, 0);
                        try { await Task.Delay(2500, token).ConfigureAwait(false); } catch { break; }
                        continue;
                    }

                    try
                    {
                        string endpoint, secret;
                        ClashController.GetApiConfig(out endpoint, out secret);
                        using (var req = new HttpRequestMessage(HttpMethod.Get, "http://" + endpoint + "/traffic"))
                        {
                            if (!string.IsNullOrEmpty(secret))
                                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + secret);

                            using (var resp = await trafficHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode)
                                {
                                    onSpeed(0, 0);
                                    try { await Task.Delay(3000, token).ConfigureAwait(false); } catch { break; }
                                    continue;
                                }
                                using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (var reg = token.Register(() => { try { stream.Dispose(); } catch { } }))
                                using (var reader = new StreamReader(stream, Encoding.UTF8))
                                {
                                    while (!token.IsCancellationRequested && !reader.EndOfStream)
                                    {
                                        string line = await reader.ReadLineAsync().ConfigureAwait(false);
                                        if (string.IsNullOrWhiteSpace(line)) continue;
                                        try
                                        {
                                            var d = jss.Deserialize<Dictionary<string, object>>(line);
                                            long up = d != null && d.ContainsKey("up") ? Convert.ToInt64(d["up"]) : 0;
                                            long down = d != null && d.ContainsKey("down") ? Convert.ToInt64(d["down"]) : 0;
                                            onSpeed(up, down);
                                        }
                                        catch { }
                                    }
                                }
                            }
                        }
                    }
                    catch
                    {
                        onSpeed(0, 0);
                    }
                    try { await Task.Delay(2000, token).ConfigureAwait(false); } catch { break; }
                }
            }, token);
        }

        public static void StopTrafficMonitor()
        {
            lock (stateLock) { StopTrafficMonitorLocked(); }
        }

        private static void StopTrafficMonitorLocked()
        {
            try
            {
                if (trafficCts != null)
                {
                    trafficCts.Cancel();
                    trafficCts.Dispose();
                    trafficCts = null;
                }
            }
            catch { }
        }


        public static string FormatSpeed(long bytesPerSec)
        {
            if (bytesPerSec < 1024) return bytesPerSec + " B/s";
            if (bytesPerSec < 1024 * 1024) return string.Format("{0:F1} KB/s", bytesPerSec / 1024.0);
            return string.Format("{0:F2} MB/s", bytesPerSec / (1024.0 * 1024.0));
        }
    }
}
