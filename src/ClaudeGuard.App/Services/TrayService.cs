// src/ClaudeGuard.App/Services/TrayService.cs
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using ClaudeGuard.App.Views;
using ClaudeGuard.Core.Common;
using WinForms = System.Windows.Forms;

namespace ClaudeGuard.App.Services;

public interface ITrayService : IDisposable
{
    void Initialize();
}

/// <summary>托盘图标 + 复用式多显示器 DPI 感知自定义 WPF 菜单（零原生 ContextMenuStrip）。</summary>
public sealed class TrayService : ITrayService
{
    private WinForms.NotifyIcon? notifyIcon;
    private Icon? ownedIcon;
    private TrayMenuWindow? menuWindow;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT pt);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    public void Initialize()
    {
        if (notifyIcon is not null) return;
        Icon? icon = null;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                ownedIcon = Icon.ExtractAssociatedIcon(exe);
                icon = ownedIcon;
            }
        }
        catch { }

        notifyIcon = new WinForms.NotifyIcon
        {
            Icon = icon ?? SystemIcons.Shield,
            Text = Brand.ProductName,
            Visible = true
        };
        notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                Application.Current?.Dispatcher.BeginInvoke(() => (Application.Current.MainWindow as ShellWindow)?.RestoreFromTray());
            else if (e.Button == WinForms.MouseButtons.Right)
                Application.Current?.Dispatcher.BeginInvoke(ShowMenu);
        };
    }

    private void ShowMenu()
    {
        menuWindow ??= new TrayMenuWindow();
        GetCursorPos(out var pt);
        var source = PresentationSource.FromVisual(Application.Current.MainWindow);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double dipX = pt.X / dpiX;
        double dipY = pt.Y / dpiY;
        menuWindow.Left = Math.Max(8, dipX - menuWindow.Width + 12);
        menuWindow.Top = Math.Max(8, dipY - menuWindow.Height - 8);
        menuWindow.Show();
        menuWindow.Activate();
    }

    public void Dispose()
    {
        if (menuWindow is not null) { try { menuWindow.Close(); } catch { } menuWindow = null; }
        if (notifyIcon is not null)
        {
            notifyIcon.Visible = false;
            notifyIcon.Dispose();
            notifyIcon = null;
        }
        ownedIcon?.Dispose();
        ownedIcon = null;
    }
}
