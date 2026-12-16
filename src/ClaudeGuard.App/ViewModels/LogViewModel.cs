// src/ClaudeGuard.App/ViewModels/LogViewModel.cs
using System.Collections.ObjectModel;
using System.Windows;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class LogViewModel : ObservableObject
{
    private readonly IUiDispatcher ui;
    private readonly IToastService toasts;

    public ObservableCollection<string> Entries { get; } = new();

    public LogViewModel(FileLogProvider logProvider, IUiDispatcher ui, IToastService toasts)
    {
        this.ui = ui;
        this.toasts = toasts;
        logProvider.Written += entry =>
        {
            var line = $"[{entry.Time:HH:mm:ss}] [{entry.Level,-4}] {entry.Message}";
            this.ui.Post(() =>
            {
                Entries.Add(line);
                while (Entries.Count > 500) Entries.RemoveAt(0);
            });
        };
    }

    [RelayCommand]
    private void CopyAll()
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, Entries));
            toasts.Show("已复制运行日志", ToastKind.Success);
        }
        catch { }
    }

    [RelayCommand]
    private void Clear() => Entries.Clear();
}
