// src/ClaudeGuard.App/Services/ToastService.cs
using System.Collections.ObjectModel;
using System.Windows.Media;

namespace ClaudeGuard.App.Services;

public enum ToastKind { Info, Success, Warning, Error }

public sealed record ToastItem(Guid Id, string Message, ToastKind Kind, Brush DotBrush);

public interface IToastService
{
    ObservableCollection<ToastItem> Items { get; }
    void Show(string message, ToastKind kind = ToastKind.Info, int durationMs = 3500);
}

public sealed class ToastService(IUiDispatcher ui) : IToastService
{
    private static readonly SolidColorBrush InfoDot = Frozen(0x00, 0x7A, 0xFF);
    private static readonly SolidColorBrush OkDot = Frozen(0x34, 0xC7, 0x59);
    private static readonly SolidColorBrush WarnDot = Frozen(0xFF, 0x95, 0x00);
    private static readonly SolidColorBrush ErrDot = Frozen(0xFF, 0x3B, 0x30);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    public ObservableCollection<ToastItem> Items { get; } = new();

    public void Show(string message, ToastKind kind = ToastKind.Info, int durationMs = 3500)
    {
        var brush = kind switch
        {
            ToastKind.Success => OkDot,
            ToastKind.Warning => WarnDot,
            ToastKind.Error => ErrDot,
            _ => InfoDot
        };
        var item = new ToastItem(Guid.NewGuid(), message, kind, brush);
        ui.Post(() =>
        {
            while (Items.Count >= 3) Items.RemoveAt(0);
            Items.Add(item);
        });

        _ = Task.Delay(durationMs).ContinueWith(_ =>
        {
            ui.Post(() => Items.Remove(item));
        }, TaskScheduler.Default);
    }
}
