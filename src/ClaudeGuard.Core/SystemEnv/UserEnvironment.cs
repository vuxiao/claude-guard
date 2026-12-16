// src/ClaudeGuard.Core/SystemEnv/UserEnvironment.cs
using System.Runtime.InteropServices;
using ClaudeGuard.Core.Common;
using Microsoft.Win32;

namespace ClaudeGuard.Core.SystemEnv;

/// <summary>批量读写 HKCU\Environment，最后只广播一次 WM_SETTINGCHANGE（原实现每个变量各广播一次，每次最长 1 秒）。</summary>
public static partial class UserEnvironment
{
    private const int MaxValueLength = 2048;
    private static readonly IntPtr HWND_BROADCAST = new(0xffff);
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    public static IReadOnlyDictionary<string, string?> Read(IEnumerable<string> names)
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", writable: false);
        return names.ToDictionary(n => n, n => key?.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                                  StringComparer.Ordinal);
    }

    /// <param name="values">值为 null 表示删除该变量。</param>
    public static OperationResult Apply(IReadOnlyDictionary<string, string?> values)
    {
        foreach (var (name, value) in values)
        {
            if (value is { Length: > MaxValueLength } || value?.Any(char.IsControl) == true)
                return OperationResult.Fail($"环境变量 {name} 的值无效（过长或含控制字符），已拒绝");
        }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey("Environment", writable: true);
            foreach (var (name, value) in values)
            {
                if (value is null) key.DeleteValue(name, throwOnMissingValue: false);
                else key.SetValue(name, value, RegistryValueKind.String);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return OperationResult.Fail("写入用户环境变量失败：" + ex.Message, ex);
        }
        SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 2000, out _);
        return OperationResult.Success("已更新用户环境变量（新打开的终端生效）");
    }
}
