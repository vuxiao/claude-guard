using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClaudeGuardStudio
{
    public static class SecurityHelpers
    {
        private static readonly object fileIoLock = new object();
        private static readonly object errLogLock = new object();

        public static void LogError(string context, Exception ex)
        {
            if (ex == null) return;
            lock (errLogLock)
            {
                try
                {
                    string logDir = Path.Combine(CoreManager.AppRoot, "data", "logs");
                    Directory.CreateDirectory(logDir);
                    string errFile = Path.Combine(logDir, "errors.log");
                    if (File.Exists(errFile) && new FileInfo(errFile).Length > 512 * 1024)
                    {
                        string bak = errFile + ".old";
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(errFile, bak);
                    }
                    string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}: {3}\r\n",
                        DateTime.Now, context ?? "ERR", ex.GetType().Name, ex.Message);
                    File.AppendAllText(errFile, line, Encoding.UTF8);
                }
                catch { }
            }
        }

        public static string Sys32(string exeName)
        {
            return Path.Combine(Environment.SystemDirectory, exeName);
        }

        public static string PowerShellExe
        {
            get { return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"); }
        }

        public static string ExplorerExe
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"); }
        }

        // ==================== ATOMIC FILE I/O ====================
        public static void AtomicWriteAllText(string path, string content)
        {
            if (string.IsNullOrEmpty(path)) return;
            lock (fileIoLock)
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                try
                {
                    File.WriteAllText(tmp, content ?? "", new UTF8Encoding(false));
                    if (File.Exists(path))
                    {
                        try
                        {
                            File.Replace(tmp, path, path + ".bak", true);
                        }
                        catch
                        {
                            File.Copy(tmp, path, true);
                            try { File.Delete(tmp); } catch { }
                        }
                    }
                    else
                    {
                        File.Move(tmp, path);
                    }
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }

        public static void BackupCorruptFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    string corrupt = path + ".corrupt." + DateTime.Now.ToString("yyyyMMddHHmmss");
                    File.Copy(path, corrupt, true);
                }
            }
            catch { }
        }

        // ==================== DPAPI SECRET PROTECTION ====================
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("ClaudeGuardStudio.MihomoSecret.v1");

        public static string GenerateRandomSecretHex(int bytesLen = 24)
        {
            byte[] buf = new byte[bytesLen];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            var sb = new StringBuilder(bytesLen * 2);
            for (int i = 0; i < buf.Length; i++) sb.Append(buf[i].ToString("x2"));
            return sb.ToString();
        }

        public static string ProtectString(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] data = Encoding.UTF8.GetBytes(plain);
            byte[] enc = ProtectedData.Protect(data, DpapiEntropy, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(enc);
        }

        public static string UnprotectString(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            if (!stored.StartsWith("dpapi:", StringComparison.Ordinal)) return stored;
            try
            {
                byte[] enc = Convert.FromBase64String(stored.Substring(6));
                byte[] dec = ProtectedData.Unprotect(enc, DpapiEntropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(dec);
            }
            catch
            {
                return "";
            }
        }

        public static string ComputeFileSha256(string filePath)
        {
            if (!File.Exists(filePath)) return "";
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        // ==================== NETWORK / IP VALIDATION ====================
        public static bool IsLoopbackEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return false;
            string s = endpoint.Trim();
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
            if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
            string host = s;
            if (s.StartsWith("["))
            {
                int close = s.IndexOf(']');
                if (close > 1) host = s.Substring(1, close - 1);
            }
            else
            {
                int colon = s.LastIndexOf(':');
                if (colon > 0) host = s.Substring(0, colon);
            }
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip))
                return IPAddress.IsLoopback(ip);
            return false;
        }

        public static bool IsPrivateOrReservedIp(string ipStr)
        {
            if (string.IsNullOrWhiteSpace(ipStr)) return true;
            IPAddress ip;
            if (!IPAddress.TryParse(ipStr.Trim(), out ip)) return false;
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 10) return true;                                  // 10.0.0.0/8
                if (b[0] == 127) return true;                                 // 127.0.0.0/8
                if (b[0] == 192 && b[1] == 168) return true;                  // 192.168.0.0/16
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;     // 172.16.0.0/12
                if (b[0] == 169 && b[1] == 254) return true;                  // 169.254.0.0/16
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;    // 100.64.0.0/10 CGNAT
                if (b[0] == 198 && b[1] == 18) return true;                   // 198.18.0.0/15 Fake-IP
                if (b[0] == 0) return true;
                return false;
            }
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
                byte[] b = ip.GetAddressBytes();
                if ((b[0] & 0xFE) == 0xFC) return true; // fc00::/7 ULA
            }
            return false;
        }

        public static List<string> GetGlobalIpv6Addresses()
        {
            var result = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetworkV6) continue;
                        if (ua.Address.IsIPv6LinkLocal || ua.Address.IsIPv6SiteLocal || IPAddress.IsLoopback(ua.Address)) continue;
                        byte[] b = ua.Address.GetAddressBytes();
                        // Exclude ULA fc00::/7 (fd00::/8, fc00::/8) and fe80::/10
                        if ((b[0] & 0xFE) == 0xFC) continue;
                        if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) continue;
                        result.Add(ua.Address.ToString());
                    }
                }
            }
            catch { }
            return result;
        }

        public static bool HasGlobalIpv6()
        {
            return GetGlobalIpv6Addresses().Count > 0;
        }

        public static bool IsPortOpen(string host, int port, int timeoutMs)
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

        public static async Task<bool> IsPortOpenAsync(string host, int port, int timeoutMs)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var connectTask = client.ConnectAsync(host, port);
                    var unusedObs = connectTask.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    var delayTask = Task.Delay(timeoutMs);
                    var completed = await Task.WhenAny(connectTask, delayTask).ConfigureAwait(false);
                    if (completed == connectTask && !connectTask.IsFaulted && client.Connected) return true;
                }
            }
            catch { }
            return false;
        }

        // ==================== SAFE SUBPROCESS EXECUTION (NO DEADLOCK) ====================
        public static bool RunProcessCapture(string filePath, string args, string workDir, int timeoutMs, out int exitCode, out string stdout, out string stderr)
        {
            exitCode = -1;
            stdout = "";
            stderr = "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = filePath,
                    Arguments = args ?? "",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                    psi.WorkingDirectory = workDir;

                var sbOut = new StringBuilder();
                var sbErr = new StringBuilder();
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sbOut) sbOut.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sbErr) sbErr.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try
                        {
                            using (var tk = Process.Start(new ProcessStartInfo
                            {
                                FileName = Sys32("taskkill.exe"),
                                Arguments = "/T /F /PID " + p.Id,
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                WindowStyle = ProcessWindowStyle.Hidden
                            }))
                            {
                                if (tk != null) tk.WaitForExit(1500);
                            }
                        }
                        catch { }
                        try { if (!p.HasExited) p.Kill(); } catch { }
                        stdout = sbOut.ToString().Trim();
                        stderr = "Process timed out after " + timeoutMs + "ms";
                        return false;
                    }
                    p.WaitForExit(200); // brief bounded flush; never block indefinitely on inherited grandchild handles
                    exitCode = p.ExitCode;
                    stdout = sbOut.ToString().Trim();
                    stderr = sbErr.ToString().Trim();
                    return exitCode == 0;
                }
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                return false;
            }
        }

        // ==================== WININET REFRESH ====================
        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        public static void NotifyWinInetSettingsChanged()
        {
            try
            {
                InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); // INTERNET_OPTION_SETTINGS_CHANGED
                InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); // INTERNET_OPTION_REFRESH
            }
            catch { }
        }

        // ==================== UNELEVATED CHILD PROCESS LAUNCH (DROP ADMIN TOKEN) ====================
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, uint processId);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
            int ImpersonationLevel, int TokenType, out IntPtr phNewToken);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessWithTokenW(IntPtr hToken, uint dwLogonFlags, string lpApplicationName,
            string lpCommandLine, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        /// <summary>
        /// Launches a user application (Claude Desktop, Chrome, Terminal) using the desktop Shell's
        /// non-elevated user token so child apps do NOT inherit Administrator privileges.
        /// Falls back cleanly to standard Process.Start if Shell token is unavailable.
        /// </summary>
        public static bool LaunchUnelevated(string exePath, string arguments, string workDir,
            IDictionary<string, string> envSet, string[] envRemove)
        {
            IntPtr hShellProc = IntPtr.Zero;
            IntPtr hShellToken = IntPtr.Zero;
            IntPtr hPrimaryToken = IntPtr.Zero;
            IntPtr envBlockPtr = IntPtr.Zero;

            try
            {
                IntPtr shellWnd = GetShellWindow();
                if (shellWnd != IntPtr.Zero)
                {
                    uint shellPid;
                    GetWindowThreadProcessId(shellWnd, out shellPid);
                    if (shellPid != 0)
                    {
                        const uint PROCESS_QUERY_INFORMATION = 0x0400;
                        const uint TOKEN_DUPLICATE = 0x0002;
                        const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
                        const uint TOKEN_QUERY = 0x0008;
                        const uint TOKEN_ADJUST_DEFAULT = 0x0080;
                        const uint TOKEN_ADJUST_SESSIONID = 0x0100;
                        const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

                        hShellProc = OpenProcess(PROCESS_QUERY_INFORMATION, false, shellPid);
                        if (hShellProc != IntPtr.Zero && OpenProcessToken(hShellProc, TOKEN_DUPLICATE, out hShellToken))
                        {
                            uint access = TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID;
                            if (DuplicateTokenEx(hShellToken, access, IntPtr.Zero, 2 /* SecurityImpersonation */, 1 /* TokenPrimary */, out hPrimaryToken))
                            {
                                // Build custom Unicode environment block
                                var envMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                foreach (System.Collections.DictionaryEntry de in Environment.GetEnvironmentVariables())
                                {
                                    if (de.Key != null && de.Value != null)
                                        envMap[de.Key.ToString()] = de.Value.ToString();
                                }
                                if (envRemove != null)
                                {
                                    foreach (var k in envRemove) envMap.Remove(k);
                                }
                                if (envSet != null)
                                {
                                    foreach (var kv in envSet) envMap[kv.Key] = kv.Value;
                                }

                                var sbEnv = new StringBuilder();
                                foreach (var kv in envMap)
                                {
                                    sbEnv.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
                                }
                                sbEnv.Append('\0');
                                byte[] envBytes = Encoding.Unicode.GetBytes(sbEnv.ToString());
                                envBlockPtr = Marshal.AllocHGlobal(envBytes.Length);
                                Marshal.Copy(envBytes, 0, envBlockPtr, envBytes.Length);

                                string cmdLine = "\"" + exePath + "\"" + (string.IsNullOrEmpty(arguments) ? "" : (" " + arguments));
                                var si = new STARTUPINFO();
                                si.cb = Marshal.SizeOf(si);
                                si.lpDesktop = @"winsta0\default";
                                PROCESS_INFORMATION pi;

                                bool ok = CreateProcessWithTokenW(
                                    hPrimaryToken,
                                    0,
                                    null,
                                    cmdLine,
                                    CREATE_UNICODE_ENVIRONMENT,
                                    envBlockPtr,
                                    string.IsNullOrEmpty(workDir) ? Path.GetDirectoryName(exePath) : workDir,
                                    ref si,
                                    out pi);

                                if (ok)
                                {
                                    if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                                    if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (envBlockPtr != IntPtr.Zero) Marshal.FreeHGlobal(envBlockPtr);
                if (hPrimaryToken != IntPtr.Zero) CloseHandle(hPrimaryToken);
                if (hShellToken != IntPtr.Zero) CloseHandle(hShellToken);
                if (hShellProc != IntPtr.Zero) CloseHandle(hShellProc);
            }

            // SEC-10: NEVER silently fall back to elevated Process.Start!
            LogError("SecurityHelpers.LaunchUnelevated", new InvalidOperationException("无法获取桌面 Shell 标准令牌，已拒绝以管理员身份启动: " + exePath));
            return false;
        }

        // ==================== WINDOWS JOB OBJECT (KILL CHILD ON PARENT EXIT/CRASH) ====================
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        private static readonly object jobLock = new object();
        private static IntPtr killOnCloseJob = IntPtr.Zero;

        public static void AttachChildToKillOnCloseJob(Process proc)
        {
            if (proc == null) return;
            lock (jobLock)
            {
                try
                {
                    if (killOnCloseJob == IntPtr.Zero)
                    {
                        IntPtr hJob = CreateJobObject(IntPtr.Zero, null);
                        if (hJob != IntPtr.Zero)
                        {
                            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                            info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                            int len = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                            IntPtr ptr = Marshal.AllocHGlobal(len);
                            try
                            {
                                Marshal.StructureToPtr(info, ptr, false);
                                if (SetInformationJobObject(hJob, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)len))
                                    killOnCloseJob = hJob;
                                else
                                    CloseHandle(hJob);
                            }
                            finally { Marshal.FreeHGlobal(ptr); }
                        }
                    }
                    if (killOnCloseJob != IntPtr.Zero)
                        AssignProcessToJobObject(killOnCloseJob, proc.Handle);
                }
                catch { }
            }
        }
    }
}
