// src/ClaudeGuard.Core/Infrastructure/SystemTools.cs
namespace ClaudeGuard.Core.Infrastructure;

/// <summary>系统工具的绝对路径。禁止任何地方以裸文件名启动系统程序（SEC-25）。</summary>
public static class SystemTools
{
    private static string Sys32(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    public static string TzUtil => Sys32("tzutil.exe");
    public static string Sc => Sys32("sc.exe");
    public static string IpConfig => Sys32("ipconfig.exe");
    public static string PowerShell => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
}
