// src/ClaudeGuard.App/Services/UiDispatcher.cs
using System.Windows;

namespace ClaudeGuard.App.Services;

public interface IUiDispatcher
{
    void Post(Action action);
    Task InvokeAsync(Action action);
}

public sealed class UiDispatcher : IUiDispatcher
{
    public void Post(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null) return;
        if (d.CheckAccess()) action();
        else d.BeginInvoke(action);
    }

    public Task InvokeAsync(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null) return Task.CompletedTask;
        if (d.CheckAccess()) { action(); return Task.CompletedTask; }
        return d.InvokeAsync(action).Task;
    }
}
