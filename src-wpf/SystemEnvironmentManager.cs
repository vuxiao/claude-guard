using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClaudeGuardStudio
{
    public class WholePcStatus
    {
        public bool IsUsTimezone;
        public bool IsUsCulture;
        public bool IsSmhnrDisabled;
        public bool IsIpv6Disabled;
        public bool IsVpnActive;
        public bool IsAllTakenOver
        {
            get { return IsUsTimezone && IsUsCulture && IsSmhnrDisabled && IsIpv6Disabled && IsVpnActive; }
        }
    }

    public static class SystemEnvironmentManager
    {
        private const string DnsPolicyRegPath = @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient";
        private const string SmhnrValueName = "DisableSmartNameResolution";
        private const string WinInetRegPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        private static readonly string PreTakeoverFile = Path.Combine(CoreManager.AppRoot, "data", "pre-takeover-state.json");

        public static bool IsWinInetSystemProxyEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(WinInetRegPath, false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("ProxyEnable");
                        return (v != null && Convert.ToInt32(v) == 1);
                    }
                }
            }
            catch { }
            return false;
        }

        public static void SetWinInetSystemProxy(bool enabled)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(WinInetRegPath, true))
                {
                    if (key != null)
                    {
                        key.SetValue("ProxyEnable", enabled ? 1 : 0, RegistryValueKind.DWord);
                    }
                }
                SecurityHelpers.NotifyWinInetSettingsChanged();
            }
            catch { }
        }

        public static void DisableWinInetSystemProxy()
        {
            SetWinInetSystemProxy(false);
        }

        public static WholePcStatus InspectStatus()
        {
            var st = new WholePcStatus();
            try
            {
                TimeZoneInfo.ClearCachedData();
                st.IsUsTimezone = string.Equals(TimeZoneInfo.Local.Id, AuditEngine.TargetTimeZone, StringComparison.OrdinalIgnoreCase);
            }
            catch { }

            try
            {
                CultureInfo.CurrentCulture.ClearCachedData();
                st.IsUsCulture = string.Equals(CultureInfo.CurrentCulture.Name, "en-US", StringComparison.OrdinalIgnoreCase);
            }
            catch { }

            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(DnsPolicyRegPath, false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue(SmhnrValueName);
                        st.IsSmhnrDisabled = (v != null && Convert.ToInt32(v) == 1);
                    }
                }
            }
            catch { }

            st.IsIpv6Disabled = !SecurityHelpers.HasGlobalIpv6();
            st.IsVpnActive = (CoreManager.GetCurrentMode() != VpnRuntimeMode.Disconnected);
            return st;
        }

        public static bool IsValidCultureName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*$"))
                return false;
            try
            {
                var ci = CultureInfo.GetCultureInfo(name);
                return CultureInfo.GetCultures(CultureTypes.AllCultures)
                    .Any(c => string.Equals(c.Name, ci.Name, StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        public static bool IsValidTimeZoneId(string tzId)
        {
            if (string.IsNullOrWhiteSpace(tzId)) return false;
            if (tzId.IndexOfAny(new[] { '"', '\'', ';', '&', '|', '`', '$', '\r', '\n' }) >= 0) return false;
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(tzId) != null;
            }
            catch { return false; }
        }

        private static bool SavePreTakeoverSnapshotIfAbsent(bool stoppedClashService)
        {
            try
            {
                if (File.Exists(PreTakeoverFile)) return true;
                TimeZoneInfo.ClearCachedData();
                CultureInfo.CurrentCulture.ClearCachedData();

                int smhnrBefore = -1;
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(DnsPolicyRegPath, false))
                    {
                        if (key != null)
                        {
                            object v = key.GetValue(SmhnrValueName);
                            if (v != null) smhnrBefore = Convert.ToInt32(v);
                        }
                    }
                }
                catch { }

                // Record physical adapters that currently have IPv6 enabled
                string ipv6Adapters = "";
                try
                {
                    int rc; string o, e;
                    SecurityHelpers.RunProcessCapture(
                        SecurityHelpers.PowerShellExe,
                        "-NoProfile -ExecutionPolicy Bypass -Command \"(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | ForEach-Object { $n=$_.Name; if (Get-NetAdapterBinding -Name $n -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue | Where-Object { $_.Enabled }) { $n } }) -join '|'\"",
                        null, 6000, out rc, out o, out e);
                    if (rc == 0) ipv6Adapters = o.Trim();
                }
                catch { }

                var snap = new Dictionary<string, object>
                {
                    { "savedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") },
                    { "timeZone", TimeZoneInfo.Local.Id },
                    { "culture", CultureInfo.CurrentCulture.Name },
                    { "smhnr", smhnrBefore },
                    { "winInetProxyEnable", IsWinInetSystemProxyEnabled() },
                    { "ipv6PhysicalAdapters", ipv6Adapters },
                    { "stoppedClashVergeService", stoppedClashService },
                    { "HTTP_PROXY", Environment.GetEnvironmentVariable("HTTP_PROXY", EnvironmentVariableTarget.User) ?? "" },
                    { "HTTPS_PROXY", Environment.GetEnvironmentVariable("HTTPS_PROXY", EnvironmentVariableTarget.User) ?? "" },
                    { "NO_PROXY", Environment.GetEnvironmentVariable("NO_PROXY", EnvironmentVariableTarget.User) ?? "" },
                    { "TZ", Environment.GetEnvironmentVariable("TZ", EnvironmentVariableTarget.User) ?? "" }
                };
                var jss = new JavaScriptSerializer();
                SecurityHelpers.AtomicWriteAllText(PreTakeoverFile, jss.Serialize(snap));
                return File.Exists(PreTakeoverFile);
            }
            catch (Exception ex)
            {
                SecurityHelpers.LogError("SystemEnvironmentManager.SaveSnapshot", ex);
                return false;
            }
        }

        /// <summary>
        /// One-click full PC takeover into pure US AI environment (runs off UI thread).
        /// </summary>
        public static async Task<Tuple<bool, string>> EnableUsAiTakeoverAsync(bool takeOverExternalClash, bool syncUserEnvProxy)
        {
            var log = new StringBuilder();
            bool allOk = true;

            // 1. Ensure subscriptions initialized & start built-in US VPN (SEC-17: abort if VPN fails!)
            await Task.Run(() => SubscriptionManager.EnsureInitialized()).ConfigureAwait(false);
            var vpnRes = await CoreManager.StartBuiltInVpnAsync(takeOverExternalClash).ConfigureAwait(false);
            if (!vpnRes.Item1)
            {
                log.AppendLine("✕ VPN 启动失败，已中止整机接管（未修改系统时区/区域/代理）：" + vpnRes.Item2);
                return Tuple.Create(false, log.ToString().Trim());
            }
            log.AppendLine("✓ " + vpnRes.Item2);

            await Task.Run(() =>
            {
                // BUG-11: Snapshot original OS settings BEFORE modifying; abort if snapshot fails!
                if (!SavePreTakeoverSnapshotIfAbsent(takeOverExternalClash))
                {
                    allOk = false;
                    log.AppendLine("✕ 无法保存系统原始快照，已中止修改系统配置（防止后续无法还原）");
                    return;
                }

                // 2. Lock Windows Timezone to US Pacific Time (San Jose)
                int rc; string stdout, stderr;
                if (SecurityHelpers.RunProcessCapture(SecurityHelpers.Sys32("tzutil.exe"), "/s \"" + AuditEngine.TargetTimeZone + "\"", null, 8000, out rc, out stdout, out stderr))
                {
                    log.AppendLine("✓ 系统时区已切换为 Pacific Standard Time (美西)");
                }
                else
                {
                    allOk = false;
                    log.AppendLine("✕ 时区设置失败: " + (string.IsNullOrEmpty(stderr) ? ("退出码 " + rc) : stderr));
                }

                // 3. Disable Windows Smart Multi-Homed Name Resolution (SMHNR) in Registry to block OS DNS leaks
                try
                {
                    using (var key = Registry.LocalMachine.CreateSubKey(DnsPolicyRegPath))
                    {
                        if (key != null) key.SetValue(SmhnrValueName, 1, RegistryValueKind.DWord);
                    }
                    log.AppendLine("✓ 已写入禁用多网卡 DNS 并发泄露策略 (DisableSmartNameResolution=1)");
                }
                catch (Exception ex) { log.AppendLine("⚠ SMHNR 写入跳过: " + ex.Message); }

                // 4. Set Culture=en-US, disable IPv6 ONLY on physical NICs (preserves WSL/Hyper-V), flush DNS cache
                if (SecurityHelpers.RunProcessCapture(
                    SecurityHelpers.PowerShellExe,
                    "-NoProfile -ExecutionPolicy Bypass -Command \"Set-Culture en-US; Get-NetAdapter -Physical -ErrorAction SilentlyContinue | ForEach-Object { Get-NetAdapterBinding -Name $_.Name -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue | Where-Object { $_.Enabled } | Disable-NetAdapterBinding -Confirm:$false -ErrorAction SilentlyContinue }; Clear-DnsClientCache\"",
                    null, 12000, out rc, out stdout, out stderr))
                {
                    log.AppendLine("✓ 系统区域已设为 en-US · 物理网卡 IPv6 已关闭 · DNS 缓存已刷新");
                }
                else
                {
                    log.AppendLine("⚠ 区域/IPv6 配置部分异常: " + (string.IsNullOrEmpty(stderr) ? ("退出码 " + rc) : stderr));
                }

                // 4.5 SEC-17: Only disable WinINET System Proxy when L3 TUN is confirmed active!
                string tunReason;
                if (IsWinInetSystemProxyEnabled() && AuditEngine.QuickCheckProxyAndTun(out tunReason))
                {
                    DisableWinInetSystemProxy();
                    log.AppendLine("✓ 已关闭 Windows 系统代理开关并通知系统刷新（纯 L3 TUN 透明接管）");
                }

                // 5. Optional user-level proxy & TZ env sync
                if (syncUserEnvProxy)
                {
                    try
                    {
                        int activePort = CoreManager.GetActiveProxyPort();
                        Environment.SetEnvironmentVariable("HTTP_PROXY", "http://127.0.0.1:" + activePort, EnvironmentVariableTarget.User);
                        Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://127.0.0.1:" + activePort, EnvironmentVariableTarget.User);
                        Environment.SetEnvironmentVariable("NO_PROXY", "localhost,127.0.0.1,192.168.0.0/16,10.0.0.0/8", EnvironmentVariableTarget.User);
                        Environment.SetEnvironmentVariable("TZ", "America/Los_Angeles", EnvironmentVariableTarget.User);
                        log.AppendLine("✓ 已同步全局终端代理与美西 TZ");
                    }
                    catch { }
                }

                // 6. Align Claude Desktop locale=en-US (unified helper in AccountManager)
                AccountManager.EnsureClaudeEnUsLocale(AccountManager.FindClaudeDataDir());
                log.AppendLine("✓ 已对齐 Claude 客户端语言 (locale=en-US)");

                // 7. Enable Windows Kernel WFP Firewall 0ms Kill-Switch (blocks all direct public IPv4/IPv6 for Claude)
                string fwSummary;
                if (KernelFirewallGuard.EnableKernelLock(out fwSummary))
                    log.AppendLine("✓ " + fwSummary);
                else
                    log.AppendLine("⚠ " + fwSummary);
            }).ConfigureAwait(false);

            return Tuple.Create(allOk, log.ToString().Trim());
        }

        /// <summary>
        /// One-click symmetric restore back to pre-takeover state (or China daily defaults if no snapshot exists).
        /// </summary>
        public static Task<string> RestoreNormalCnEnvironmentAsync()
        {
            return Task.Run(() =>
            {
                var log = new StringBuilder();

                // 1. Stop Claude Desktop processes to avoid direct CN IP leak & stop built-in VPN
                int killed = AccountManager.StopClaudeProcesses();
                if (killed > 0) log.AppendLine("✓ 已先安全关闭 " + killed + " 个 Claude 桌面进程防止切回直连暴露");

                CoreManager.StopBuiltInVpn();
                CoreManager.CleanupTemporaryFiles();
                KernelFirewallGuard.DisableKernelLock();
                log.AppendLine("✓ 已断开内置美国 VPN、回收 TUN 网卡并清除 WFP 防火墙硬锁（零残留）");
                if (CoreManager.RestoreExternalClashServiceIfStopped())
                    log.AppendLine("✓ 已自动恢复外部 Clash Verge 服务（可随时正常打开）");

                // Load pre-takeover snapshot if available
                Dictionary<string, object> snap = null;
                try
                {
                    if (File.Exists(PreTakeoverFile))
                    {
                        var jss = new JavaScriptSerializer();
                        snap = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(PreTakeoverFile, Encoding.UTF8));
                    }
                }
                catch { }

                string origTz = GetSnapStr(snap, "timeZone", "China Standard Time");
                if (!IsValidTimeZoneId(origTz)) origTz = "China Standard Time";
                string origCulture = GetSnapStr(snap, "culture", "zh-CN");
                if (!IsValidCultureName(origCulture)) origCulture = "zh-CN";
                string origIpv6Adapters = GetSnapStr(snap, "ipv6PhysicalAdapters", "");
                int rc; string stdout, stderr;
                bool restoreAllOk = true;

                // SEC-18: Also restore clash_verge_service if recorded in persisted snapshot (survives crashes)
                if (snap != null && snap.ContainsKey("stoppedClashVergeService") && snap["stoppedClashVergeService"] is bool && (bool)snap["stoppedClashVergeService"])
                {
                    try
                    {
                        int scRc; string scO, scE;
                        SecurityHelpers.RunProcessCapture(SecurityHelpers.Sys32("sc.exe"), "start clash_verge_service", null, 3500, out scRc, out scO, out scE);
                    }
                    catch { }
                }

                // 2. Restore original timezone (SEC-03 validated)
                if (SecurityHelpers.RunProcessCapture(SecurityHelpers.Sys32("tzutil.exe"), "/s \"" + origTz + "\"", null, 8000, out rc, out stdout, out stderr))
                    log.AppendLine("✓ 系统时区已恢复为 " + origTz);
                else
                {
                    restoreAllOk = false;
                    log.AppendLine("⚠ 时区恢复失败: " + stderr);
                }

                // 3. Restore SMHNR registry state if snapshot exists
                if (snap != null && snap.ContainsKey("smhnr") && snap["smhnr"] != null)
                {
                    try
                    {
                        int smhnrOrig = Convert.ToInt32(snap["smhnr"]);
                        using (var key = Registry.LocalMachine.OpenSubKey(DnsPolicyRegPath, true))
                        {
                            if (key != null)
                            {
                                if (smhnrOrig < 0) key.DeleteValue(SmhnrValueName, false);
                                else key.SetValue(SmhnrValueName, smhnrOrig, RegistryValueKind.DWord);
                            }
                        }
                        log.AppendLine("✓ 已恢复系统 DNS 策略 (SMHNR)");
                    }
                    catch (Exception ex)
                    {
                        restoreAllOk = false;
                        log.AppendLine("⚠ SMHNR 恢复异常: " + ex.Message);
                    }
                }

                // 4. Restore original culture + physical NIC IPv6 bindings + flush DNS (SEC-03 hardened!)
                var psCmd = new StringBuilder();
                psCmd.Append("Set-Culture '").Append(origCulture).Append("'; ");
                if (!string.IsNullOrWhiteSpace(origIpv6Adapters))
                {
                    foreach (var nic in origIpv6Adapters.Split('|'))
                    {
                        string cleanNic = nic.Trim();
                        if (string.IsNullOrEmpty(cleanNic) || cleanNic.IndexOfAny(new[] { '"', '`', '$', ';', '&', '\r', '\n' }) >= 0) continue;
                        string safeNic = cleanNic.Replace("'", "''");
                        psCmd.Append("Enable-NetAdapterBinding -Name '").Append(safeNic).Append("' -ComponentID ms_tcpip6 -Confirm:$false -ErrorAction SilentlyContinue; ");
                    }
                }
                psCmd.Append("Clear-DnsClientCache");
                if (SecurityHelpers.RunProcessCapture(SecurityHelpers.PowerShellExe, "-NoProfile -ExecutionPolicy Bypass -Command \"" + psCmd.ToString() + "\"", null, 12000, out rc, out stdout, out stderr))
                    log.AppendLine("✓ 系统区域已恢复为 " + origCulture + " 并已恢复网卡与 DNS 缓存");
                else
                {
                    restoreAllOk = false;
                    log.AppendLine("⚠ 区域/网卡恢复部分异常: " + stderr);
                }

                // 5. Restore WinINET proxy state if it was enabled before takeover
                if (snap != null && snap.ContainsKey("winInetProxyEnable") && snap["winInetProxyEnable"] is bool && (bool)snap["winInetProxyEnable"])
                {
                    SetWinInetSystemProxy(true);
                    log.AppendLine("✓ 已恢复原 Windows 系统代理开关");
                }

                // 6. Restore original user env vars (or clear if originally empty)
                try
                {
                    RestoreEnvVar("HTTP_PROXY", GetSnapStr(snap, "HTTP_PROXY", ""));
                    RestoreEnvVar("HTTPS_PROXY", GetSnapStr(snap, "HTTPS_PROXY", ""));
                    RestoreEnvVar("NO_PROXY", GetSnapStr(snap, "NO_PROXY", ""));
                    RestoreEnvVar("TZ", GetSnapStr(snap, "TZ", ""));
                    log.AppendLine("✓ 已恢复用户级代理与 TZ 环境变量");
                }
                catch { }

                // BUG-12: Only delete snapshot if ALL restore steps succeeded!
                if (restoreAllOk)
                {
                    try { if (File.Exists(PreTakeoverFile)) File.Delete(PreTakeoverFile); } catch { }
                }
                return log.ToString().Trim();
            });
        }

        private static void RestoreEnvVar(string name, string origVal)
        {
            Environment.SetEnvironmentVariable(name, string.IsNullOrEmpty(origVal) ? null : origVal, EnvironmentVariableTarget.User);
        }

        private static string GetSnapStr(Dictionary<string, object> snap, string key, string fallback)
        {
            if (snap != null && snap.ContainsKey(key) && snap[key] != null)
            {
                string s = snap[key].ToString().Trim();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return fallback;
        }
    }
}
