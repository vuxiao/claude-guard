// src/ClaudeGuard.Core/SystemEnv/RegionalSettings.cs
using System.Globalization;
using System.Text.RegularExpressions;
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Win32;

namespace ClaudeGuard.Core.SystemEnv;

/// <summary>时区与用户区域。所有值在使用前校验，绝不把快照中的字符串拼进脚本（修复 SEC-03）。</summary>
public sealed partial class RegionalSettings(IProcessRunner runner)
{
    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8}){0,3}$")]
    private static partial Regex CultureNamePattern();

    public static string CurrentTimeZoneId()
    {
        TimeZoneInfo.ClearCachedData();
        return TimeZoneInfo.Local.Id;
    }

    /// <summary>读取登录用户当前的区域（HKCU），而不是本进程启动时缓存的 CultureInfo.CurrentCulture（修复 L80 显示滞后）。</summary>
    public static string CurrentUserLocaleName()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\International", writable: false);
        return key?.GetValue("LocaleName") as string ?? CultureInfo.CurrentCulture.Name;
    }

    public static bool IsValidTimeZone(string id)
    {
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(id); return true; }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return false; }
    }

    public static bool IsValidCulture(string name)
    {
        if (!CultureNamePattern().IsMatch(name)) return false;
        return CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                          .Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<OperationResult> SetTimeZoneAsync(string id, CancellationToken ct)
    {
        if (!IsValidTimeZone(id)) return OperationResult.Fail($"时区标识无效：{id}");
        var r = await runner.RunAsync(SystemTools.TzUtil, ["/s", id], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        TimeZoneInfo.ClearCachedData();
        if (r.Succeeded && CurrentTimeZoneId().Equals(id, StringComparison.OrdinalIgnoreCase))
            return OperationResult.Success($"系统时区已设为 {id}");
        return OperationResult.Fail(r.TimedOut ? "tzutil 超时" :
            $"设置时区失败（退出码 {r.ExitCode}）{r.CombinedOutput}。若组策略禁止普通用户修改时区，请联系管理员。");
    }

    public async Task<OperationResult> SetUserCultureAsync(string name, CancellationToken ct)
    {
        if (!IsValidCulture(name)) return OperationResult.Fail($"区域名称无效：{name}");
        // name 已通过正则与系统区域表双重校验，只含字母、数字与连字符，放入单引号内不存在注入面。
        // 本进程是标准令牌：即便校验被绕过，脚本也只以当前用户身份运行，不跨越权限边界。
        var r = await runner.RunAsync(SystemTools.PowerShell,
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", $"Set-Culture -CultureInfo '{name}'"],
            TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        if (r.Succeeded && CurrentUserLocaleName().Equals(name, StringComparison.OrdinalIgnoreCase))
            return OperationResult.Success($"用户区域已设为 {name}（部分应用需重新启动）");
        return OperationResult.Fail(r.TimedOut ? "Set-Culture 超时" : $"设置区域失败：{r.CombinedOutput}");
    }
}
