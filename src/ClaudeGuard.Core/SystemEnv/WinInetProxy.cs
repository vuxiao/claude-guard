// src/ClaudeGuard.Core/SystemEnv/WinInetProxy.cs
using System.Runtime.InteropServices;
using ClaudeGuard.Core.Common;
using Microsoft.Win32;

namespace ClaudeGuard.Core.SystemEnv;

/// <summary>HKCU WinINET 系统代理开关（必须在登录用户的标准令牌进程中调用，修复 SEC-12 的 HKCU 错位）。</summary>
public static partial class WinInetProxy
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
    private const int INTERNET_OPTION_REFRESH = 37;

    [LibraryImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InternetSetOptionW(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
        return key?.GetValue("ProxyEnable") is int v && v == 1;
    }

    public static OperationResult SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
            key.SetValue("ProxyEnable", enabled ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return OperationResult.Fail("写入系统代理设置失败：" + ex.Message, ex);
        }
        // 通知已运行的 WinINET 客户端（Electron / Chromium 读取系统代理）立即重新读取
        bool a = InternetSetOptionW(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
        bool b = InternetSetOptionW(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
        return a && b
            ? OperationResult.Success(enabled ? "已开启系统代理" : "已关闭系统代理")
            : OperationResult.Success("设置已写入，但通知应用刷新失败（重启应用后生效）");
    }
}
