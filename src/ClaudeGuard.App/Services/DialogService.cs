// src/ClaudeGuard.App/Services/DialogService.cs
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.Services;

public interface IDialogService
{
    Task AlertAsync(string title, string message, string okText = "好的");
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "确认", string cancelText = "取消", bool isDanger = false);
    Task<string?> PromptAsync(string title, string message, string initialValue = "", string confirmText = "保存");
    IDisposable ShowBusy(string title, string message = "");
}

public sealed partial class ActiveDialogState : ObservableObject
{
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public string ConfirmText { get; init; } = "好的";
    public string CancelText { get; init; } = "取消";
    public bool ShowCancel { get; init; }
    public bool ShowInput { get; init; }
    public bool IsDanger { get; init; }
    [ObservableProperty] private string inputText = "";
    public Action<bool>? Complete { get; init; }

    [RelayCommand] private void Confirm() => Complete?.Invoke(true);
    [RelayCommand] private void Cancel() => Complete?.Invoke(false);
}

/// <summary>队列化自定义模态服务（第 16 章）：Channel 单消费者保证不丢结果，Busy 遮罩独立分层不打断对话框。</summary>
public sealed partial class DialogService : ObservableObject, IDialogService
{
    private sealed record QueueEntry(ActiveDialogState State, TaskCompletionSource<bool> Tcs);

    private readonly IUiDispatcher ui;
    private readonly Channel<QueueEntry> queue = Channel.CreateUnbounded<QueueEntry>(new UnboundedChannelOptions { SingleReader = true });
    private int busyCount;

    [ObservableProperty] private ActiveDialogState? currentDialog;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private string busyTitle = "";
    [ObservableProperty] private string busyMessage = "";

    public DialogService(IUiDispatcher ui)
    {
        this.ui = ui;
        _ = Task.Run(ProcessQueueAsync);
    }

    public async Task AlertAsync(string title, string message, string okText = "好的")
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = new ActiveDialogState
        {
            Title = title, Message = message, ConfirmText = okText, ShowCancel = false,
            Complete = ok => tcs.TrySetResult(ok)
        };
        await queue.Writer.WriteAsync(new QueueEntry(state, tcs)).ConfigureAwait(false);
        await tcs.Task.ConfigureAwait(false);
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "确认", string cancelText = "取消", bool isDanger = false)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = new ActiveDialogState
        {
            Title = title, Message = message, ConfirmText = confirmText, CancelText = cancelText,
            ShowCancel = true, IsDanger = isDanger,
            Complete = ok => tcs.TrySetResult(ok)
        };
        await queue.Writer.WriteAsync(new QueueEntry(state, tcs)).ConfigureAwait(false);
        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<string?> PromptAsync(string title, string message, string initialValue = "", string confirmText = "保存")
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = new ActiveDialogState
        {
            Title = title, Message = message, ConfirmText = confirmText, CancelText = "取消",
            ShowCancel = true, ShowInput = true, InputText = initialValue,
            Complete = ok => tcs.TrySetResult(ok)
        };
        await queue.Writer.WriteAsync(new QueueEntry(state, tcs)).ConfigureAwait(false);
        var ok = await tcs.Task.ConfigureAwait(false);
        return ok ? state.InputText : null;
    }

    public IDisposable ShowBusy(string title, string message = "")
    {
        int n = Interlocked.Increment(ref busyCount);
        ui.Post(() =>
        {
            BusyTitle = title;
            BusyMessage = message;
            IsBusy = n > 0;
        });
        return new BusyScope(this);
    }

    private void ReleaseBusy()
    {
        int n = Interlocked.Decrement(ref busyCount);
        if (n <= 0)
        {
            Interlocked.Exchange(ref busyCount, 0);
            ui.Post(() => IsBusy = false);
        }
    }

    private async Task ProcessQueueAsync()
    {
        await foreach (var entry in queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await ui.InvokeAsync(() => CurrentDialog = entry.State).ConfigureAwait(false);
            try { await entry.Tcs.Task.ConfigureAwait(false); }
            finally { await ui.InvokeAsync(() => CurrentDialog = null).ConfigureAwait(false); }
        }
    }

    private sealed class BusyScope(DialogService owner) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) owner.ReleaseBusy();
        }
    }
}
