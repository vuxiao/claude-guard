// src/ClaudeGuard.App/ViewModels/AccountsViewModel.cs
using System.Collections.ObjectModel;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Accounts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class AccountsViewModel : ObservableObject
{
    private readonly IAccountService accounts;
    private readonly LaunchCoordinator launcher;
    private readonly IDialogService dialogs;
    private readonly IToastService toasts;

    public TrafficViewModel Traffic { get; }
    public LogViewModel Logs { get; }

    [ObservableProperty] private AccountPlatformKind currentPlatform = AccountPlatformKind.ClaudeDesktop;
    [ObservableProperty] private string platformSubtitle = "Claude 桌面端 A–D 独立登录态快照切换（自动保留内置 claude-code 与 MCP 配置）";

    public bool IsDesktopPlatform => CurrentPlatform == AccountPlatformKind.ClaudeDesktop;
    public bool IsWebPlatform => CurrentPlatform == AccountPlatformKind.Web;
    public bool IsCodePlatform => CurrentPlatform == AccountPlatformKind.ClaudeCode;

    partial void OnCurrentPlatformChanged(AccountPlatformKind value)
    {
        OnPropertyChanged(nameof(IsDesktopPlatform));
        OnPropertyChanged(nameof(IsWebPlatform));
        OnPropertyChanged(nameof(IsCodePlatform));
    }

    public ObservableCollection<AccountSlotInfo> Slots { get; } = new();

    public AccountsViewModel(
        IAccountService accounts,
        LaunchCoordinator launcher,
        TrafficViewModel traffic,
        LogViewModel logs,
        IDialogService dialogs,
        IToastService toasts)
    {
        this.accounts = accounts;
        this.launcher = launcher;
        Traffic = traffic;
        Logs = logs;
        this.dialogs = dialogs;
        this.toasts = toasts;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var plat = accounts.Get(CurrentPlatform);
        var list = await plat.GetSlotsAsync();
        Slots.Clear();
        foreach (var s in list) Slots.Add(s);
    }

    [RelayCommand]
    private async Task SelectPlatformAsync(string kindStr)
    {
        if (!Enum.TryParse<AccountPlatformKind>(kindStr, true, out var kind)) return;
        CurrentPlatform = kind;
        PlatformSubtitle = kind switch
        {
            AccountPlatformKind.Web => "独立隔离浏览器 A–D 槽位（按出口 IP 自动同步指纹，Cookie 互不串号）",
            AccountPlatformKind.ClaudeCode => "Claude Code CLI 凭据与账号快照切换（DPAPI 加密）",
            _ => "Claude 桌面端 A–D 独立登录态快照切换（自动保留内置 claude-code 与 MCP 配置）"
        };
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task SwitchSlotAsync(AccountSlotInfo? slot)
    {
        if (slot is null || slot.IsActive) return;
        using (dialogs.ShowBusy("正在切换账号槽位", $"正在归档当前槽位并切换至槽位 {slot.Slot}..."))
        {
            var r = await accounts.Get(CurrentPlatform).SwitchAsync(slot.Slot);
            if (!r.Ok) { await dialogs.AlertAsync("切换失败", r.Message); return; }
            await RefreshAsync();
            toasts.Show($"已切换至槽位 {slot.Slot}", ToastKind.Success);
        }
    }

    [RelayCommand]
    private async Task LaunchSlotAsync(AccountSlotInfo? slot)
    {
        if (slot is null) return;
        await launcher.LaunchAsync(CurrentPlatform, slot.Slot);
    }

    [RelayCommand]
    private async Task RenameSlotAsync(AccountSlotInfo? slot)
    {
        if (slot is null) return;
        var next = await dialogs.PromptAsync($"重命名槽位 {slot.Slot}", "请输入新的账号备注名称：", slot.Label);
        if (next is null) return;
        await accounts.SetLabelAsync(CurrentPlatform, slot.Slot, next);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ArchiveActiveAsync()
    {
        var plat = accounts.Get(CurrentPlatform);
        var r = await plat.ArchiveActiveAsync();
        if (!r.Ok) { await dialogs.AlertAsync("归档提示", r.Message); return; }
        await RefreshAsync();
        toasts.Show("当前槽位已安全归档", ToastKind.Success);
    }

    [RelayCommand]
    private async Task StopPlatformAsync()
    {
        if (!await dialogs.ConfirmAsync("关闭当前平台进程", "确认安全关闭当前平台的所有运行中进程？", "确认关闭", "取消", isDanger: true))
            return;
        int n = await accounts.Get(CurrentPlatform).StopProcessesAsync();
        toasts.Show(n > 0 ? $"已关闭 {n} 个进程" : "当前无运行中进程", ToastKind.Info);
    }
}
