using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace ClaudeGuardStudio
{
    /// <summary>
    /// Windows Filtering Platform (WFP) / Windows Defender Firewall kernel-level 0ms Kill-Switch.
    /// Blocks all direct public IPv4 (allowing ONLY 198.18.0.0/15 Mihomo Fake-IP TUN, 127.0.0.0/8 loopback,
    /// and RFC1918 LAN) + all global IPv6 (2000::/3) for Claude Desktop and Claude Code CLI executables.
    /// Even if Mihomo crashes at 0.001ms, the Windows kernel drops the very first SYN packet before it can
    /// ever reach the physical NIC. All rules are cleanly deleted on Restore or Exit (zero residue).
    /// </summary>
    public static class KernelFirewallGuard
    {
        private const string RuleV4Desktop = "ClaudeGuard_KernelKillSwitch_V4_Desktop";
        private const string RuleV6Desktop = "ClaudeGuard_KernelKillSwitch_V6_Desktop";
        private const string RuleV4Cli     = "ClaudeGuard_KernelKillSwitch_V4_Cli";
        private const string RuleV6Cli     = "ClaudeGuard_KernelKillSwitch_V6_Cli";
        private const string RuleV4BuiltIn = "ClaudeGuard_KernelKillSwitch_V4_BuiltInCode";
        private const string RuleV6BuiltIn = "ClaudeGuard_KernelKillSwitch_V6_BuiltInCode";
        private const string RuleV4Cowork  = "ClaudeGuard_KernelKillSwitch_V4_Cowork";
        private const string RuleV6Cowork  = "ClaudeGuard_KernelKillSwitch_V6_Cowork";
        private const string RuleV4Ssh     = "ClaudeGuard_KernelKillSwitch_V4_SshProxy";
        private const string RuleV6Ssh     = "ClaudeGuard_KernelKillSwitch_V6_SshProxy";

        // All IPv4 addresses EXCEPT 10.0.0.0/8, 127.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, and 198.18.0.0/15 (Fake-IP TUN)
        private const string BlockedPublicIpv4Ranges =
            "0.0.0.0-9.255.255.255," +
            "11.0.0.0-126.255.255.255," +
            "128.0.0.0-172.15.255.255," +
            "172.32.0.0-192.167.255.255," +
            "192.169.0.0-198.17.255.255," +
            "198.20.0.0-255.255.255.255";

        private const string BlockedGlobalIpv6Range = "2000::/3";

        private static volatile bool cachedLockActive = false;
        public static bool IsKernelLockActiveCached { get { return cachedLockActive; } }

        private static string NetshExe
        {
            get { return SecurityHelpers.Sys32("netsh.exe"); }
        }

        public static string FindRealClaudeDesktopExe()
        {
            try
            {
                string winApps = @"C:\Program Files\WindowsApps";
                if (Directory.Exists(winApps))
                {
                    var dirs = Directory.GetDirectories(winApps, "Claude_*_x64__pzs8sxrjxfjjc");
                    Version bestVer = new Version(0, 0, 0, 0);
                    string bestDir = null;
                    foreach (var d in dirs)
                    {
                        var m = Regex.Match(Path.GetFileName(d), @"Claude_([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)_");
                        Version v;
                        if (m.Success && Version.TryParse(m.Groups[1].Value, out v) && v > bestVer)
                        {
                            bestVer = v;
                            bestDir = d;
                        }
                    }
                    if (!string.IsNullOrEmpty(bestDir))
                    {
                        string exe = Path.Combine(bestDir, @"app\claude.exe");
                        if (File.Exists(exe)) return exe;
                    }
                }
            }
            catch { }

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] fallbacks = new string[]
            {
                Path.Combine(localApp, @"AnthropicClaude\claude.exe"),
                Path.Combine(localApp, @"Programs\Claude\Claude.exe")
            };
            foreach (var f in fallbacks)
                if (File.Exists(f)) return f;

            return "";
        }

        public static string FindRealClaudeCliExe()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string cli = Path.Combine(home, @".local\bin\claude.exe");
            return File.Exists(cli) ? cli : "";
        }

        public static List<string> FindBuiltInClaudeCodeExes()
        {
            var found = new List<string>();
            try
            {
                string dataDir = AccountManager.FindClaudeDataDir();
                string codeRoot = Path.Combine(dataDir, "claude-code");
                if (Directory.Exists(codeRoot))
                {
                    foreach (var f in Directory.EnumerateFiles(codeRoot, "claude.exe", SearchOption.AllDirectories))
                    {
                        found.Add(f);
                    }
                }
            }
            catch { }
            return found;
        }

        public static string FindCoworkSvcExe()
        {
            string desktop = FindRealClaudeDesktopExe();
            if (string.IsNullOrEmpty(desktop)) return "";
            string p = Path.Combine(Path.GetDirectoryName(desktop), @"resources\cowork-svc.exe");
            return File.Exists(p) ? p : "";
        }

        public static string FindClaudeSshProxyExe()
        {
            string desktop = FindRealClaudeDesktopExe();
            if (string.IsNullOrEmpty(desktop)) return "";
            string p = Path.Combine(Path.GetDirectoryName(desktop), @"resources\claude-ssh-proxy.exe");
            return File.Exists(p) ? p : "";
        }

        public static bool EnableKernelLock(out string summary)
        {
            DisableKernelLock();
            int applied = 0;
            var targets = new List<string>();

            string desktopExe = FindRealClaudeDesktopExe();
            if (!string.IsNullOrEmpty(desktopExe))
            {
                if (AddBlockRule(RuleV4Desktop, desktopExe, BlockedPublicIpv4Ranges) &&
                    AddBlockRule(RuleV6Desktop, desktopExe, BlockedGlobalIpv6Range))
                {
                    applied++;
                    targets.Add("Desktop");
                }
            }

            var builtInCodes = FindBuiltInClaudeCodeExes();
            int biIdx = 0;
            foreach (var biExe in builtInCodes)
            {
                string suf = biIdx == 0 ? "" : ("_" + biIdx);
                if (AddBlockRule(RuleV4BuiltIn + suf, biExe, BlockedPublicIpv4Ranges) &&
                    AddBlockRule(RuleV6BuiltIn + suf, biExe, BlockedGlobalIpv6Range))
                {
                    applied++;
                    if (biIdx == 0) targets.Add("内置 Claude Code");
                }
                biIdx++;
            }

            string cliExe = FindRealClaudeCliExe();
            if (!string.IsNullOrEmpty(cliExe))
            {
                if (AddBlockRule(RuleV4Cli, cliExe, BlockedPublicIpv4Ranges) &&
                    AddBlockRule(RuleV6Cli, cliExe, BlockedGlobalIpv6Range))
                {
                    applied++;
                    targets.Add("CLI");
                }
            }

            string coworkExe = FindCoworkSvcExe();
            if (!string.IsNullOrEmpty(coworkExe))
            {
                if (AddBlockRule(RuleV4Cowork, coworkExe, BlockedPublicIpv4Ranges) &&
                    AddBlockRule(RuleV6Cowork, coworkExe, BlockedGlobalIpv6Range))
                {
                    applied++;
                    targets.Add("Cowork");
                }
            }

            string sshExe = FindClaudeSshProxyExe();
            if (!string.IsNullOrEmpty(sshExe))
            {
                if (AddBlockRule(RuleV4Ssh, sshExe, BlockedPublicIpv4Ranges) &&
                    AddBlockRule(RuleV6Ssh, sshExe, BlockedGlobalIpv6Range))
                {
                    applied++;
                    targets.Add("SSH-Proxy");
                }
            }

            if (applied > 0)
            {
                cachedLockActive = true;
                summary = string.Format("WFP 内核硬锁已生效（{0} 共 {1} 个内核目标：物理直连公网 IPv4/IPv6 0ms 丢弃）",
                    string.Join(" + ", targets.ToArray()), applied);
                return true;
            }

            cachedLockActive = false;
            summary = "未检测到本机 Claude 可执行文件，WFP 硬锁未写入";
            return false;
        }

        public static void DisableKernelLock()
        {
            DeleteRuleQuietly(RuleV4Desktop);
            DeleteRuleQuietly(RuleV6Desktop);
            DeleteRuleQuietly(RuleV4Cli);
            DeleteRuleQuietly(RuleV6Cli);
            DeleteRuleQuietly(RuleV4BuiltIn);
            DeleteRuleQuietly(RuleV6BuiltIn);
            for (int i = 1; i <= 5; i++)
            {
                DeleteRuleQuietly(RuleV4BuiltIn + "_" + i);
                DeleteRuleQuietly(RuleV6BuiltIn + "_" + i);
            }
            DeleteRuleQuietly(RuleV4Cowork);
            DeleteRuleQuietly(RuleV6Cowork);
            DeleteRuleQuietly(RuleV4Ssh);
            DeleteRuleQuietly(RuleV6Ssh);
            cachedLockActive = false;
        }

        public static bool IsKernelLockActive()
        {
            int rc; string o, e;
            if (SecurityHelpers.RunProcessCapture(NetshExe,
                "advfirewall firewall show rule name=\"" + RuleV4Desktop + "\"",
                null, 2500, out rc, out o, out e) && rc == 0)
                return true;
            if (SecurityHelpers.RunProcessCapture(NetshExe,
                "advfirewall firewall show rule name=\"" + RuleV4Cli + "\"",
                null, 2500, out rc, out o, out e) && rc == 0)
                return true;
            return false;
        }

        private static bool AddBlockRule(string ruleName, string exePath, string remoteIp)
        {
            string args = string.Format(
                "advfirewall firewall add rule name=\"{0}\" dir=out action=block program=\"{1}\" remoteip={2} profile=any enable=yes",
                ruleName, exePath, remoteIp);
            int rc; string o, e;
            return SecurityHelpers.RunProcessCapture(NetshExe, args, null, 4000, out rc, out o, out e) && rc == 0;
        }

        private static void DeleteRuleQuietly(string ruleName)
        {
            try
            {
                int rc; string o, e;
                SecurityHelpers.RunProcessCapture(NetshExe,
                    "advfirewall firewall delete rule name=\"" + ruleName + "\"",
                    null, 3000, out rc, out o, out e);
            }
            catch { }
        }
    }
}
