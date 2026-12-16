// src/ClaudeGuard.App/ViewModels/TrafficViewModel.cs
using System.Collections.ObjectModel;
using ClaudeGuard.App.Converters;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Telemetry;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class TrafficViewModel : ObservableObject
{
    private readonly IUiDispatcher ui;
    private readonly IMihomoApi mihomo;
    private readonly IToastService toasts;

    [ObservableProperty] private string summaryText = "等待实时流量同步...";
    [ObservableProperty] private bool hasLeak;
    public ObservableCollection<string> LiveRows { get; } = new();

    public TrafficViewModel(ITelemetryService telemetry, IMihomoApi mihomo, IUiDispatcher ui, IToastService toasts)
    {
        this.ui = ui;
        this.mihomo = mihomo;
        this.toasts = toasts;
        telemetry.FrameUpdated += (_, frame) => OnFrame(frame);
    }

    private void OnFrame(TelemetryFrame frame)
    {
        ui.Post(() =>
        {
            var f = frame.Findings;
            HasLeak = f.ConfirmedLeak;
            var ks = frame.KillSwitch?.State switch
            {
                KillSwitchState.Armed => "断网锁 ON",
                KillSwitchState.FirewallDisabled => "防火墙已关",
                KillSwitchState.Degraded => "断网锁降级",
                _ => "断网锁 OFF"
            };
            SummaryText = $"{frame.At.LocalDateTime:HH:mm:ss} · 活跃 {f.ActiveConnections.Count} · 泄露 {f.LeakedConnectionIds.Count} · 内核 TUN {f.OsTunSockets} · {ks}";

            LiveRows.Clear();
            if (f.ActiveConnections.Count == 0)
            {
                LiveRows.Add("暂无活跃 Claude 连接（打开 Claude 后每秒实时显示）");
                return;
            }
            foreach (var c in f.ActiveConnections)
            {
                var tag = c.IsReject ? "[拦截]" : (c.IsDirect ? "[泄露]" : "[代理]");
                LiveRows.Add($"{tag} {c.Host}:{c.Port} ({c.Network}) | {c.Process} | 出口:{c.ExitNode} | ↑{SpeedFormatter.FormatBytes(c.UploadBytes)} ↓{SpeedFormatter.FormatBytes(c.DownloadBytes)}");
            }
        });
    }

    [RelayCommand]
    private async Task CloseAllConnectionsAsync()
    {
        var r = await mihomo.CloseAllConnectionsAsync();
        toasts.Show(r.Ok ? "已重置全部活跃连接" : r.Message, r.Ok ? ToastKind.Success : ToastKind.Error);
    }
}
