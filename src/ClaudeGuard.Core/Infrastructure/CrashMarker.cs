// src/ClaudeGuard.Core/Infrastructure/CrashMarker.cs
using System.Text.Json;

namespace ClaudeGuard.Core.Infrastructure;

public interface ICrashMarker
{
    /// <summary>进程异常终止前写入（同步、尽量小）。</summary>
    void Write(Exception? error);
    /// <summary>上次运行是否异常终止；返回标记内容。</summary>
    CrashInfo? ReadPrevious();
    /// <summary>正常退出或用户处理完恢复提示后清除。</summary>
    void Clear();
}

public sealed record CrashInfo(DateTimeOffset At, string Type, string Message);

public sealed class CrashMarker(IAppPaths paths) : ICrashMarker
{
    private string MarkerFile => Path.Combine(paths.StateDir, "crash.marker.json");

    public void Write(Exception? error)
    {
        var info = new CrashInfo(DateTimeOffset.Now, error?.GetType().FullName ?? "unknown", error?.Message ?? "");
        // 同步写：进程即将终止，不能依赖异步续体
        File.WriteAllText(MarkerFile, JsonSerializer.Serialize(info));
        File.AppendAllText(paths.CrashLogFile,
            $"[{DateTimeOffset.Now:O}] {error}{System.Environment.NewLine}{System.Environment.NewLine}");
    }

    public CrashInfo? ReadPrevious()
    {
        try
        {
            return File.Exists(MarkerFile) ? JsonSerializer.Deserialize<CrashInfo>(File.ReadAllText(MarkerFile)) : null;
        }
        catch (JsonException)
        {
            // 标记文件损坏也说明上次异常终止
            return new CrashInfo(File.GetLastWriteTime(MarkerFile), "unknown", "崩溃标记文件损坏");
        }
    }

    public void Clear()
    {
        if (File.Exists(MarkerFile)) File.Delete(MarkerFile);
    }
}
