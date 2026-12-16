// src/ClaudeGuard.Core/Mihomo/ITrafficMonitor.cs
namespace ClaudeGuard.Core.Mihomo;

public readonly record struct TrafficSample(long UpBytesPerSecond, long DownBytesPerSecond);

public interface ITrafficMonitor : IAsyncDisposable
{
    event EventHandler<TrafficSample>? Sample;
    void Start();
    Task StopAsync();
}
