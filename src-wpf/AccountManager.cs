using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace ClaudeGuardStudio
{
    public enum AccountPlatform
    {
        WebAllAi,       // Isolated US-Chrome Profiles (Claude Web)
        ClaudeDesktop,  // MSIX / Classic Claude Desktop app snapshots
        ClaudeCode      // Claude Code CLI credential snapshots (.credentials.json + oauthAccount merge)
    }

    public class AccountSlotInfo
    {
        public AccountPlatform Platform;
        public string Slot;      // A, B, C, D
        public string Label;     // User custom label
        public bool IsActive;
        public bool HasSnapshot;
        public long SizeBytes;
        public string LastSaved;
    }

    public static class AccountManager
    {
        public static readonly string[] Slots = new string[] { "A", "B", "C", "D" };
        public static readonly string AccountsRoot = Path.Combine(CoreManager.AppRoot, "data", "accounts");
        public static readonly string StateFile = Path.Combine(CoreManager.AppRoot, "data", "native-state.json");
        private static readonly object stateLock = new object();

        public static string GetWebBaseDir()
        {
            string driveRoot = Path.GetPathRoot(CoreManager.AppRoot) ?? "";
            if (!string.IsNullOrEmpty(driveRoot))
            {
                string sibling = Path.Combine(driveRoot, "US-Browser");
                if (Directory.Exists(sibling)) return sibling;
            }
            return Path.Combine(CoreManager.AppRoot, "data", "browser-profiles");
        }

        public static string WebProfilesRoot
        {
            get { return Path.Combine(GetWebBaseDir(), "Profiles"); }
        }

        public static string PlatformKey(AccountPlatform p)
        {
            switch (p)
            {
                case AccountPlatform.WebAllAi:      return "web";
                case AccountPlatform.ClaudeDesktop: return "claude";
                case AccountPlatform.ClaudeCode:    return "claudecode";
                default: return "claude";
            }
        }

        public static int StopUsChromeProcesses()
        {
            int killed = 0;
            try
            {
                int rc; string outStr, errStr;
                SecurityHelpers.RunProcessCapture(
                    SecurityHelpers.PowerShellExe,
                    "-NoProfile -ExecutionPolicy Bypass -Command \"$p = Get-CimInstance Win32_Process -Filter \\\"Name='chrome.exe'\\\" | Where-Object { $_.CommandLine -like '*US-Browser*' -or $_.CommandLine -like '*browser-profiles*' }; $c = 0; foreach($x in $p){ try{ Stop-Process -Id $x.ProcessId -Force -ErrorAction SilentlyContinue; $c++ }catch{} }; Write-Output $c\"",
                    null, 5000, out rc, out outStr, out errStr);
                int.TryParse(outStr.Trim(), out killed);
            }
            catch { }
            return killed;
        }

        private static bool IsClaudeCliProcess(Process p)
        {
            try
            {
                if (p.MainModule != null)
                {
                    string fn = p.MainModule.FileName ?? "";
                    if (fn.IndexOf(@"\.local\bin\claude.exe", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        fn.IndexOf(@"\npm\claude", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsClaudeDesktopProcess(Process p)
        {
            try
            {
                string n = p.ProcessName.ToLowerInvariant();
                if (n == "claude-desktop") return true;
                if (n != "claude") return false;
                if (IsClaudeCliProcess(p)) return false;
                return true;
            }
            catch { return false; }
        }

        public class LiveAppStates
        {
            public bool DesktopRunning;
            public int DesktopProcessCount;
            public bool WebRunning;
            public bool CliRunning;
            public int CliProcessCount;
        }

        /// <summary>
        /// Ultra-fast (<1ms, zero PowerShell/WMI) live process status for Claude Desktop, US-Chrome, and Claude Code CLI.
        /// </summary>
        public static LiveAppStates GetLiveAppStates()
        {
            var st = new LiveAppStates();
            try
            {
                foreach (var p in Process.GetProcessesByName("claude"))
                {
                    try
                    {
                        if (IsClaudeCliProcess(p)) { st.CliRunning = true; st.CliProcessCount++; }
                        else { st.DesktopRunning = true; st.DesktopProcessCount++; }
                    }
                    catch { st.DesktopRunning = true; st.DesktopProcessCount++; }
                    finally { try { p.Dispose(); } catch { } }
                }
                foreach (var p in Process.GetProcessesByName("claude-desktop"))
                {
                    try { st.DesktopRunning = true; st.DesktopProcessCount++; }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }

            // BUG-04: Use GetWebProfileDir(slot) so Slot A (base\Profile\lockfile) is also detected!
            try
            {
                foreach (var slot in Slots)
                {
                    string lockPath = Path.Combine(GetWebProfileDir(slot), "lockfile");
                    if (!File.Exists(lockPath)) continue;
                    try
                    {
                        using (new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    }
                    catch (IOException)
                    {
                        st.WebRunning = true;
                        break;
                    }
                    catch { }
                }
            }
            catch { }
            return st;
        }

        public static int StopClaudeCodeProcesses()
        {
            int killed = 0;
            try
            {
                foreach (var p in Process.GetProcessesByName("claude"))
                {
                    try
                    {
                        if (IsClaudeCliProcess(p))
                        {
                            p.Kill();
                            p.WaitForExit(1500);
                            killed++;
                        }
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return killed;
        }

        public static int StopPlatformProcesses(AccountPlatform platform)
        {
            switch (platform)
            {
                case AccountPlatform.WebAllAi:      return StopUsChromeProcesses();
                case AccountPlatform.ClaudeDesktop: return StopClaudeProcesses();
                case AccountPlatform.ClaudeCode:    return StopClaudeCodeProcesses();
                default: return 0;
            }
        }

        public static string FindClaudeDataDir()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string modernBase = Path.Combine(localApp, "Claude-Data");
            if (Directory.Exists(modernBase))
            {
                try
                {
                    foreach (var d in Directory.GetDirectories(modernBase, "claude_*"))
                    {
                        if (Directory.Exists(d)) return d;
                    }
                }
                catch { }
            }
            string pkgDir = Path.Combine(localApp, "Packages");
            if (Directory.Exists(pkgDir))
            {
                try
                {
                    foreach (var d in Directory.GetDirectories(pkgDir, "Claude_*"))
                    {
                        string msixRoaming = Path.Combine(d, @"LocalCache\Roaming\Claude");
                        if (Directory.Exists(msixRoaming)) return msixRoaming;
                    }
                }
                catch { }
            }
            string roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");
            if (Directory.Exists(roaming)) return roaming;
            return Path.Combine(localApp, @"Claude-Data\claude_pzs8sxrjxfjjc");
        }

        public static string FindClaudeExecutable()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string alias = Path.Combine(localApp, @"Microsoft\WindowsApps\claude-desktop.exe");
            if (File.Exists(alias)) return alias;
            string[] classic = new string[]
            {
                Path.Combine(localApp, @"AnthropicClaude\claude.exe"),
                Path.Combine(localApp, @"Programs\Claude\Claude.exe")
            };
            foreach (var c in classic) if (File.Exists(c)) return c;
            return alias;
        }

        public static string GetWebProfileDir(string slot)
        {
            string baseDir = GetWebBaseDir();
            if (slot == "A") return Path.Combine(baseDir, "Profile");
            return Path.Combine(WebProfilesRoot, "Slot-" + slot);
        }

        private static bool stateLoadCorrupted = false;

        private static Dictionary<string, object> LoadState()
        {
            lock (stateLock)
            {
                var dict = new Dictionary<string, object>();
                try
                {
                    if (File.Exists(StateFile))
                    {
                        var jss = new JavaScriptSerializer();
                        var loaded = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(StateFile, Encoding.UTF8));
                        if (loaded != null) { dict = loaded; stateLoadCorrupted = false; }
                    }
                }
                catch (Exception ex)
                {
                    stateLoadCorrupted = true;
                    SecurityHelpers.LogError("AccountManager.LoadState", ex);
                    SecurityHelpers.BackupCorruptFile(StateFile);
                }
                return dict;
            }
        }

        private static void SaveState(Dictionary<string, object> dict)
        {
            lock (stateLock)
            {
                if (stateLoadCorrupted && (dict == null || dict.Count <= 1)) return;
                stateLoadCorrupted = false;
                try
                {
                    var jss = new JavaScriptSerializer();
                    SecurityHelpers.AtomicWriteAllText(StateFile, jss.Serialize(dict));
                }
                catch (Exception ex) { SecurityHelpers.LogError("AccountManager.SaveState", ex); }
            }
        }

        public static string GetActiveSlot(AccountPlatform platform = AccountPlatform.ClaudeDesktop)
        {
            var st = LoadState();
            string k = (platform == AccountPlatform.ClaudeDesktop) ? "active" : ("active_" + PlatformKey(platform));
            if (st.ContainsKey(k) && st[k] != null)
            {
                string s = st[k].ToString();
                if (Slots.Contains(s)) return s;
            }
            return "A";
        }

        public static void SetSlotLabel(AccountPlatform platform, string slot, string label)
        {
            lock (stateLock)
            {
                var st = LoadState();
                string k = (platform == AccountPlatform.ClaudeDesktop) ? ("label_" + slot) : ("label_" + PlatformKey(platform) + "_" + slot);
                st[k] = (label ?? "").Trim();
                SaveState(st);
            }
        }

        public static bool GetAutoConnectVpn()
        {
            var st = LoadState();
            if (st.ContainsKey("autoConnectVpn") && st["autoConnectVpn"] != null)
            {
                bool b;
                if (bool.TryParse(st["autoConnectVpn"].ToString(), out b)) return b;
            }
            return false; // Safe opt-in default for fresh installs
        }

        public static void SetAutoConnectVpn(bool enabled)
        {
            lock (stateLock)
            {
                var st = LoadState();
                st["autoConnectVpn"] = enabled;
                SaveState(st);
            }
        }

        public static string GetRoutingMode()
        {
            var st = LoadState();
            if (st.ContainsKey("routingMode") && st["routingMode"] != null)
            {
                string m = st["routingMode"].ToString().ToLowerInvariant();
                if (m == "rule" || m == "global" || m == "direct") return m;
            }
            return "rule";
        }

        public static void SetRoutingMode(string mode)
        {
            if (mode != "rule" && mode != "global" && mode != "direct") return;
            lock (stateLock)
            {
                var st = LoadState();
                st["routingMode"] = mode;
                SaveState(st);
            }
        }

        public static bool GetKillSwitchEnabled()
        {
            var st = LoadState();
            if (st.ContainsKey("killSwitchEnabled") && st["killSwitchEnabled"] != null)
            {
                bool b;
                if (bool.TryParse(st["killSwitchEnabled"].ToString(), out b)) return b;
            }
            return true;
        }

        public static void SetKillSwitchEnabled(bool enabled)
        {
            lock (stateLock)
            {
                var st = LoadState();
                st["killSwitchEnabled"] = enabled;
                SaveState(st);
            }
        }

        /// <summary>
        /// BUG-14: Recover orphaned .backup_* directory if a crash occurred mid-swap.
        /// </summary>
        public static void RecoverPendingSwitchBackups()
        {
            try
            {
                string liveDir = FindClaudeDataDir();
                string parent = Path.GetDirectoryName(liveDir);
                string baseName = Path.GetFileName(liveDir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && !Directory.Exists(liveDir))
                {
                    var backups = Directory.GetDirectories(parent, baseName + ".backup_*");
                    if (backups.Length > 0)
                        Directory.Move(backups[0], liveDir);
                }
            }
            catch (Exception ex) { SecurityHelpers.LogError("AccountManager.RecoverPendingSwitchBackups", ex); }
        }

        private static string GetSnapshotDir(AccountPlatform platform, string slot)
        {
            if (platform == AccountPlatform.ClaudeDesktop)
                return Path.Combine(AccountsRoot, slot);
            if (platform == AccountPlatform.WebAllAi)
                return GetWebProfileDir(slot);
            return Path.Combine(AccountsRoot, PlatformKey(platform), slot);
        }

        public static List<AccountSlotInfo> GetSlotsInfo(AccountPlatform platform = AccountPlatform.ClaudeDesktop)
        {
            Directory.CreateDirectory(AccountsRoot);
            var st = LoadState();
            string active = GetActiveSlot(platform);
            var list = new List<AccountSlotInfo>();

            foreach (var slot in Slots)
            {
                string dir = GetSnapshotDir(platform, slot);
                string lk = (platform == AccountPlatform.ClaudeDesktop) ? ("label_" + slot) : ("label_" + PlatformKey(platform) + "_" + slot);
                string defaultLabel = slot == "A" ? "主力账号" : ("备用账号 " + slot);
                if (platform == AccountPlatform.WebAllAi)
                    defaultLabel = slot == "A" ? "主力环境 A" : ("独立隔离环境 " + slot);

                string label = st.ContainsKey(lk) && st[lk] != null ? st[lk].ToString() : defaultLabel;
                if (string.IsNullOrWhiteSpace(label)) label = defaultLabel;

                bool hasSnap = Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any();
                long size = 0;
                string lastSaved = "未建立";

                if (hasSnap)
                {
                    try
                    {
                        DateTime latest = DateTime.MinValue;
                        int count = 0;
                        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        {
                            var fi = new FileInfo(f);
                            size += fi.Length;
                            if (fi.LastWriteTime > latest) latest = fi.LastWriteTime;
                            count++;
                            if (count > 3000) break;
                        }
                        if (latest > DateTime.MinValue) lastSaved = latest.ToString("MM-dd HH:mm");
                    }
                    catch { }
                }

                list.Add(new AccountSlotInfo
                {
                    Platform = platform,
                    Slot = slot,
                    Label = label,
                    IsActive = (slot == active),
                    HasSnapshot = hasSnap,
                    SizeBytes = size,
                    LastSaved = lastSaved
                });
            }
            return list;
        }

        public static int StopClaudeProcesses()
        {
            int killed = 0;
            try
            {
                var procs = new List<Process>();
                foreach (var p in Process.GetProcesses())
                {
                    if (IsClaudeDesktopProcess(p)) procs.Add(p);
                    else { try { p.Dispose(); } catch { } }
                }

                foreach (var p in procs) { try { p.CloseMainWindow(); } catch { } }
                if (procs.Count > 0) Thread.Sleep(600);
                foreach (var p in procs)
                {
                    try
                    {
                        if (!p.HasExited) { p.Kill(); p.WaitForExit(2000); }
                        killed++;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch { }
            return killed;
        }

        public static bool IsClaudeRunning()
        {
            try
            {
                bool found = false;
                foreach (var p in Process.GetProcesses())
                {
                    if (!found && IsClaudeDesktopProcess(p)) found = true;
                    try { p.Dispose(); } catch { }
                }
                return found;
            }
            catch { return false; }
        }

        // ==================== SAVE / SWITCH PER PLATFORM (ATOMIC) ====================
        public static void SaveCurrentToSlot(AccountPlatform platform, string slot)
        {
            if (platform == AccountPlatform.WebAllAi)
            {
                EnsureWebProfileSeeded(GetWebProfileDir(slot), slot);
                return;
            }
            string snapDir = GetSnapshotDir(platform, slot);
            Directory.CreateDirectory(snapDir);

            if (platform == AccountPlatform.ClaudeDesktop)
            {
                if (IsClaudeRunning())
                {
                    StopClaudeProcesses();
                    Thread.Sleep(400);
                    if (IsClaudeRunning())
                        throw new InvalidOperationException("无法停止正在运行的 Claude 桌面进程，为防止数据损坏已取消归档。");
                }
                string liveDir = FindClaudeDataDir();
                if (Directory.Exists(liveDir)) CopyDirectoryAtomic(liveDir, snapDir);
            }
            else if (platform == AccountPlatform.ClaudeCode)
            {
                SaveClaudeCodeAuthSnapshot(snapDir);
            }
        }

        public static void SwitchToSlot(AccountPlatform platform, string targetSlot)
        {
            if (platform == AccountPlatform.WebAllAi)
            {
                EnsureWebProfileSeeded(GetWebProfileDir(targetSlot), targetSlot);
                SetActiveSlot(platform, targetSlot);
                return;
            }

            string currentSlot = GetActiveSlot(platform);
            if (platform == AccountPlatform.ClaudeDesktop)
            {
                StopClaudeProcesses();
                Thread.Sleep(400);
                if (IsClaudeRunning())
                    throw new InvalidOperationException("Claude 桌面进程未能完全退出，已中止切号以保护账号数据。");

                string liveDir = FindClaudeDataDir();
                Directory.CreateDirectory(liveDir);
                if (Directory.GetFiles(liveDir, "*", SearchOption.AllDirectories).Length > 0)
                    CopyDirectoryAtomic(liveDir, GetSnapshotDir(platform, currentSlot));

                if (targetSlot != currentSlot)
                {
                    string targetSnap = GetSnapshotDir(platform, targetSlot);
                    if (Directory.Exists(targetSnap) && Directory.GetFiles(targetSnap, "*", SearchOption.AllDirectories).Length > 0)
                        CopyDirectoryAtomic(targetSnap, liveDir);
                    else
                        ClearLiveExceptConfig(liveDir);
                }
            }
            else if (platform == AccountPlatform.ClaudeCode)
            {
                SaveClaudeCodeAuthSnapshot(GetSnapshotDir(platform, currentSlot));
                if (targetSlot != currentSlot)
                    RestoreClaudeCodeAuthSnapshot(GetSnapshotDir(platform, targetSlot));
            }

            SetActiveSlot(platform, targetSlot);
        }

        private static void SetActiveSlot(AccountPlatform platform, string slot)
        {
            lock (stateLock)
            {
                var st = LoadState();
                string k = (platform == AccountPlatform.ClaudeDesktop) ? "active" : ("active_" + PlatformKey(platform));
                st[k] = slot;
                SaveState(st);
            }
        }

        // ==================== CLAUDE CODE CLI AUTH (SAFE MERGE — NEVER WIPES ~/.claude.json) ====================
        private static void SaveClaudeCodeAuthSnapshot(string snapDir)
        {
            Directory.CreateDirectory(snapDir);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string credPath = Path.Combine(home, @".claude\.credentials.json");
            string dotClaudePath = Path.Combine(home, ".claude.json");

            if (File.Exists(credPath))
            {
                string raw = File.ReadAllText(credPath, Encoding.UTF8);
                SecurityHelpers.AtomicWriteAllText(Path.Combine(snapDir, "credentials.dpapi"), SecurityHelpers.ProtectString(raw));
            }
            if (File.Exists(dotClaudePath))
            {
                try
                {
                    var jss = new JavaScriptSerializer { MaxJsonLength = 10 * 1024 * 1024 };
                    var root = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(dotClaudePath, Encoding.UTF8));
                    if (root != null && root.ContainsKey("oauthAccount") && root["oauthAccount"] != null)
                    {
                        string oauthJson = jss.Serialize(root["oauthAccount"]);
                        SecurityHelpers.AtomicWriteAllText(Path.Combine(snapDir, "oauthAccount.dpapi"), SecurityHelpers.ProtectString(oauthJson));
                    }
                }
                catch { }
            }
        }

        private static void RestoreClaudeCodeAuthSnapshot(string snapDir)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string credPath = Path.Combine(home, @".claude\.credentials.json");
            string dotClaudePath = Path.Combine(home, ".claude.json");

            // 1. Restore or clear .credentials.json
            string dpapiCred = Path.Combine(snapDir, "credentials.dpapi");
            string legacyCred = Path.Combine(snapDir, "credentials.json");
            if (File.Exists(dpapiCred))
            {
                string plain = SecurityHelpers.UnprotectString(File.ReadAllText(dpapiCred, Encoding.UTF8).Trim());
                if (!string.IsNullOrEmpty(plain))
                    SecurityHelpers.AtomicWriteAllText(credPath, plain);
            }
            else if (File.Exists(legacyCred))
            {
                SecurityHelpers.AtomicWriteAllText(credPath, File.ReadAllText(legacyCred, Encoding.UTF8));
            }
            else
            {
                try { if (File.Exists(credPath)) File.Delete(credPath); } catch { }
            }

            // 2. JSON-merge ONLY oauthAccount inside ~/.claude.json (preserves MCP servers, hooks, project settings!)
            if (File.Exists(dotClaudePath))
            {
                try
                {
                    var jss = new JavaScriptSerializer { MaxJsonLength = 10 * 1024 * 1024 };
                    var root = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(dotClaudePath, Encoding.UTF8));
                    if (root != null)
                    {
                        string dpapiOauth = Path.Combine(snapDir, "oauthAccount.dpapi");
                        if (File.Exists(dpapiOauth))
                        {
                            string oauthJson = SecurityHelpers.UnprotectString(File.ReadAllText(dpapiOauth, Encoding.UTF8).Trim());
                            if (!string.IsNullOrEmpty(oauthJson))
                                root["oauthAccount"] = jss.DeserializeObject(oauthJson);
                        }
                        else
                        {
                            root.Remove("oauthAccount");
                        }
                        SecurityHelpers.AtomicWriteAllText(dotClaudePath, jss.Serialize(root));
                    }
                }
                catch { }
            }
        }

        private static void EnsureWebProfileSeeded(string profileDir, string slot)
        {
            string defDir = Path.Combine(profileDir, "Default");
            Directory.CreateDirectory(defDir);
            string prefs = Path.Combine(defDir, "Preferences");
            if (!File.Exists(prefs))
            {
                string json = "{\"countryid_at_install\":21843,\"intl\":{\"accept_languages\":\"en-US,en\",\"selected_languages\":\"en-US,en\"},\"spellcheck\":{\"dictionaries\":[\"en-US\"]},\"translate\":{\"enabled\":false},\"webrtc\":{\"ip_handling_policy\":\"disable_non_proxied_udp\",\"multiple_routes_enabled\":false,\"nonproxied_udp_enabled\":false},\"profile\":{\"name\":\"US-AI-" + slot + "\",\"default_content_setting_values\":{\"geolocation\":2}},\"browser\":{\"check_default_browser\":false}}";
                SecurityHelpers.AtomicWriteAllText(prefs, json);
            }
            string ls = Path.Combine(profileDir, "Local State");
            if (!File.Exists(ls))
            {
                SecurityHelpers.AtomicWriteAllText(ls, "{\"dns_over_https\":{\"mode\":\"off\"},\"intl\":{\"app_locale\":\"en-US\"},\"variations_country\":\"us\",\"variations_permanent_overridden_country\":\"us\"}");
            }
        }

        public static void EnsureClaudeEnUsLocale(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var jss = new JavaScriptSerializer { MaxJsonLength = 10 * 1024 * 1024 };

                string cfgJson = Path.Combine(dir, "config.json");
                var dict = new Dictionary<string, object>();
                bool cfgOk = true;
                if (File.Exists(cfgJson))
                {
                    try
                    {
                        var loaded = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(cfgJson, Encoding.UTF8));
                        if (loaded != null) dict = loaded;
                        else cfgOk = false;
                    }
                    catch { cfgOk = false; } // Never overwrite an unparseable config.json!
                }
                if (cfgOk)
                {
                    dict["locale"] = "en-US";
                    SecurityHelpers.AtomicWriteAllText(cfgJson, jss.Serialize(dict));
                }

                string prefPath = Path.Combine(dir, "Preferences");
                var pref = new Dictionary<string, object>();
                bool prefOk = true;
                if (File.Exists(prefPath))
                {
                    try
                    {
                        var loaded = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(prefPath, Encoding.UTF8));
                        if (loaded != null) pref = loaded;
                        else prefOk = false;
                    }
                    catch { prefOk = false; } // Never overwrite an unparseable Preferences!
                }
                if (prefOk)
                {
                    var intl = (pref.ContainsKey("intl") ? pref["intl"] as Dictionary<string, object> : null)
                               ?? new Dictionary<string, object>();
                    intl["accept_languages"] = "en-US,en";
                    intl["selected_languages"] = "en-US,en";
                    pref["intl"] = intl;
                    SecurityHelpers.AtomicWriteAllText(prefPath, jss.Serialize(pref));
                }
            }
            catch { }
        }

        private static void ClearLiveExceptConfig(string dir)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir))
            {
                string fn = Path.GetFileName(f);
                if (string.Equals(fn, "claude_desktop_config.json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fn, "config.json", StringComparison.OrdinalIgnoreCase))
                    continue;
                try { File.Delete(f); } catch { }
            }
            foreach (var d in Directory.GetDirectories(dir))
            {
                string dn = Path.GetFileName(d);
                // BUG-05: NEVER delete built-in claude-code binary directory when clearing session state!
                if (string.Equals(dn, "claude-code", StringComparison.OrdinalIgnoreCase))
                    continue;
                try { Directory.Delete(d, true); } catch { }
            }
            EnsureClaudeEnUsLocale(dir);
        }

        private static void CopyDirectoryAtomic(string src, string dst)
        {
            // BUG-05: Exclude built-in claude-code binaries & ephemeral browser caches from account snapshots
            string[] skipDirs = new string[] { "claude-code", "Cache", "Code Cache", "GPUCache", "DawnCache", "GrShaderCache", "ShaderCache", "Crashpad", "Service Worker", "logs" };
            string parent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
            string staging = dst + ".staging_" + tag;
            string backup = dst + ".backup_" + tag;

            try
            {
                Directory.CreateDirectory(staging);
                CopyRecursiveStrict(src, staging, skipDirs);

                bool hadOld = Directory.Exists(dst);
                if (hadOld)
                {
                    Directory.Move(dst, backup);
                }
                try
                {
                    Directory.Move(staging, dst);
                }
                catch
                {
                    if (hadOld && Directory.Exists(backup) && !Directory.Exists(dst))
                        try { Directory.Move(backup, dst); } catch { }
                    throw;
                }
                if (Directory.Exists(backup))
                {
                    try { Directory.Delete(backup, true); } catch { }
                }
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    try { Directory.Delete(staging, true); } catch { }
                }
            }
        }

        private static void CopyRecursiveStrict(string src, string dst, string[] skipDirs)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
            {
                string name = Path.GetFileName(f);
                if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("LOCK", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                    continue;
                File.Copy(f, Path.Combine(dst, name), true);
            }
            foreach (var d in Directory.GetDirectories(src))
            {
                try
                {
                    if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue; // Skip junctions/symlinks
                }
                catch { continue; }
                string name = Path.GetFileName(d);
                if (skipDirs.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase))) continue;
                CopyRecursiveStrict(d, Path.Combine(dst, name), skipDirs);
            }
        }

        // ==================== UNELEVATED LAUNCHERS (DROP ADMIN TOKEN) ====================
        public static void LaunchClaudeDesktopSafe()
        {
            string exe = FindClaudeExecutable();
            if (!File.Exists(exe)) throw new FileNotFoundException("未找到 Claude 桌面端: " + exe);

            EnsureClaudeEnUsLocale(FindClaudeDataDir());

            string[] stripVars = new string[]
            {
                "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY",
                "http_proxy", "https_proxy", "all_proxy", "no_proxy",
                "NODE_OPTIONS", "ELECTRON_RUN_AS_NODE",
                "SSL_CERT_FILE", "NODE_TLS_REJECT_UNAUTHORIZED",
                "ANTHROPIC_API_KEY", "ANTHROPIC_BASE_URL"
            };
            var envSet = new Dictionary<string, string>
            {
                { "TZ", "America/Los_Angeles" },
                { "LANG", "en_US.UTF-8" },
                { "LC_ALL", "en_US.UTF-8" }
            };
            if (!SecurityHelpers.LaunchUnelevated(exe, "--lang=en-US", Path.GetDirectoryName(exe), envSet, stripVars))
                throw new InvalidOperationException("无法以降权标准令牌启动 Claude 桌面端（Explorer 未运行或令牌获取失败），为安全起见已拒绝以管理员权限启动。");
        }

        public static void LaunchUsChrome(string slot = "A", string startUrl = null)
        {
            string chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            if (!File.Exists(chrome))
                chrome = @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe";
            if (!File.Exists(chrome)) throw new FileNotFoundException("未找到 Chrome: " + chrome);

            string profileDir = GetWebProfileDir(slot);
            EnsureWebProfileSeeded(profileDir, slot);

            string urlArg = string.IsNullOrWhiteSpace(startUrl) ? "" : (" \"" + startUrl + "\"");
            int port = CoreManager.GetActiveProxyPort();
            string args = string.Format("--user-data-dir=\"{0}\" --lang=en-US --accept-lang=en-US,en --proxy-server=\"socks5://127.0.0.1:{1}\" --host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\" --force-webrtc-ip-handling-policy=disable_non_proxied_udp --disable-quic --no-first-run --no-default-browser-check{2}",
                profileDir, port, urlArg);
            var envSet = new Dictionary<string, string> { { "TZ", "America/Los_Angeles" } };
            SecurityHelpers.LaunchUnelevated(chrome, args, GetWebBaseDir(), envSet, null);
        }

        public static void LaunchUsClaudeCliTerminal()
        {
            string workDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            int port = CoreManager.GetActiveProxyPort();
            string args = string.Format("-NoExit -Command \"$env:HTTP_PROXY='http://127.0.0.1:{0}'; $env:HTTPS_PROXY='http://127.0.0.1:{0}'; $env:ALL_PROXY='socks5://127.0.0.1:{0}'; $env:NO_PROXY='localhost,127.0.0.1'; $env:TZ='America/Los_Angeles'; $env:LANG='en_US.UTF-8'; Write-Host '[Claude Code 美西隔离终端已就绪 | {0} 代理锁定]' -ForegroundColor Green; Write-Host '输入 claude 即可启动' -ForegroundColor Cyan\"",
                port);
            SecurityHelpers.LaunchUnelevated(SecurityHelpers.PowerShellExe, args, workDir, null, null);
        }
    }
}
