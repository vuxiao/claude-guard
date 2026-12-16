// src/ClaudeGuard.App/Views/TrayMenuWindow.xaml.cs
using System.Windows;
using ClaudeGuard.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace ClaudeGuard.App.Views;

public partial class TrayMenuWindow : Window
{
    public TrayMenuWindow() => InitializeComponent();

    private void OnDeactivated(object? sender, EventArgs e) => Hide();

    private void OnShowClick(object sender, RoutedEventArgs e)
    {
        Hide();
        (Application.Current.MainWindow as ShellWindow)?.RestoreFromTray();
    }

    private void OnAuditClick(object sender, RoutedEventArgs e)
    {
        Hide();
        var vm = App.Current.Services.GetRequiredService<AuditViewModel>();
        _ = vm.RunCommand.ExecuteAsync(null);
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Hide();
        var shell = App.Current.Services.GetRequiredService<ShellViewModel>();
        _ = shell.RequestExitAsync();
    }
}
