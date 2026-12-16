// src/ClaudeGuard.App/ViewModels/SubscriptionsViewModel.cs
using System.Collections.ObjectModel;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Subscriptions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class SubscriptionsViewModel : ObservableObject
{
    private readonly ISubscriptionService service;
    private readonly ICustomRuleStore customRules;
    private readonly ICoreAssetBootstrapper assets;
    private readonly ICoreService core;
    private readonly IDialogService dialogs;
    private readonly IToastService toasts;

    [ObservableProperty] private string subName = "";
    [ObservableProperty] private string subUrl = "";
    [ObservableProperty] private bool downloadViaProxy = true;
    [ObservableProperty] private string statusText = "支持 HTTPS Clash YAML、Base64 与节点分享链接，自动白名单过滤并融合 AI 防泄露规则";
    [ObservableProperty] private string ruleStatsText = "正在统计生效规则...";
    [ObservableProperty] private string customRulesText = "";
    [ObservableProperty] private bool hasNoSubscriptions = true;

    public ObservableCollection<SubscriptionItem> Items { get; } = new();

    public SubscriptionsViewModel(
        ISubscriptionService service,
        ICustomRuleStore customRules,
        ICoreAssetBootstrapper assets,
        ICoreService core,
        IDialogService dialogs,
        IToastService toasts)
    {
        this.service = service;
        this.customRules = customRules;
        this.assets = assets;
        this.core = core;
        this.dialogs = dialogs;
        this.toasts = toasts;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var r = await service.ListAsync();
        Items.Clear();
        if (r.Ok && r.Value is not null)
            foreach (var item in r.Value) Items.Add(item);
        HasNoSubscriptions = Items.Count == 0;
        CustomRulesText = await customRules.LoadRawAsync();
        var st = await service.GetRuleStatsAsync();
        RuleStatsText = $"当前生效：共 {st.Total} 条规则（Claude 置顶 {st.ClaudePinned} · 防泄露拦截 {st.AntiLeakReject} · 官方 .mrs 规则集 {st.RuleSets} 套 · 自定义 {st.Custom} 条）";
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (string.IsNullOrWhiteSpace(SubUrl))
        {
            toasts.Show("请粘贴订阅链接或节点内容", ToastKind.Warning);
            return;
        }
        using (dialogs.ShowBusy("正在导入并校验订阅", "正在解析节点、过滤危险出站并使用内置 Mihomo 校验..."))
        {
            var route = DownloadViaProxy ? DownloadRoute.ViaProxy : DownloadRoute.Direct;
            var r = await service.AddOrUpdateAsync(SubName, SubUrl, route, existingId: null);
            StatusText = r.Message;
            if (!r.Ok)
            {
                await dialogs.AlertAsync("导入失败", r.Message);
                return;
            }
            SubName = "";
            SubUrl = "";
            await RefreshAsync();
            toasts.Show("订阅导入成功", ToastKind.Success);
        }
    }

    [RelayCommand]
    private async Task ImportLocalAsync()
    {
        var dlg = new OpenFileDialog { Title = "选择 YAML 配置文件", Filter = "YAML (*.yaml;*.yml)|*.yaml;*.yml|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;
        using (dialogs.ShowBusy("正在导入本地 YAML", "正在校验节点安全性与配置语法..."))
        {
            var r = await service.ImportFileAsync(SubName, dlg.FileName);
            StatusText = r.Message;
            if (!r.Ok) { await dialogs.AlertAsync("导入失败", r.Message); return; }
            await RefreshAsync();
            toasts.Show("本地 YAML 导入成功", ToastKind.Success);
        }
    }

    [RelayCommand]
    private async Task ImportFromClashAsync()
    {
        using (dialogs.ShowBusy("正在识别本机 Clash 订阅", "正在读取 Clash Verge 当前激活配置并进行安全白名单过滤..."))
        {
            var r = await service.AutoImportFromLocalAsync();
            StatusText = r.Message;
            if (!r.Ok)
            {
                await dialogs.AlertAsync("未找到可导入的配置", r.Message);
                return;
            }
            await RefreshAsync();
            toasts.Show($"已导入并启用：{r.Value!.Item.Name}（{r.Value.Item.NodeCount} 个节点）", ToastKind.Success);
        }
    }

    [RelayCommand]
    private async Task ActivateAsync(SubscriptionItem? item)
    {
        if (item is null) return;
        using (dialogs.ShowBusy("正在启用订阅", $"正在切换至「{item.Name}」并热重载内核..."))
        {
            var r = await service.ActivateAsync(item.Id);
            if (!r.Ok) { await dialogs.AlertAsync("启用失败", r.Message); return; }
            await RefreshAsync();
            toasts.Show($"已启用订阅：{item.Name}", ToastKind.Success);
        }
    }

    [RelayCommand]
    private async Task UpdateAsync(SubscriptionItem? item)
    {
        if (item is null || string.IsNullOrEmpty(item.Url)) return;
        using (dialogs.ShowBusy("正在更新订阅", $"正在更新「{item.Name}」..."))
        {
            var route = DownloadViaProxy ? DownloadRoute.ViaProxy : DownloadRoute.Direct;
            var r = await service.AddOrUpdateAsync(item.Name, item.Url, route, item.Id);
            if (!r.Ok) { await dialogs.AlertAsync("更新失败", r.Message); return; }
            await RefreshAsync();
            toasts.Show($"订阅更新完成：{item.Name}", ToastKind.Success);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(SubscriptionItem? item)
    {
        if (item is null) return;
        if (!await dialogs.ConfirmAsync("删除订阅", $"确认删除订阅「{item.Name}」？", "确认删除", "取消", isDanger: true)) return;
        var r = await service.DeleteAsync(item.Id);
        if (!r.Ok) { await dialogs.AlertAsync("无法删除", r.Message); return; }
        await RefreshAsync();
        toasts.Show($"已删除订阅：{item.Name}", ToastKind.Info);
    }

    [RelayCommand]
    private async Task SaveCustomRulesAsync()
    {
        var r = await service.SaveCustomRulesAsync(CustomRulesText);
        if (!r.Ok) { await dialogs.AlertAsync("自定义规则校验未通过", r.Message); return; }
        await RefreshAsync();
        toasts.Show("自定义规则已保存并热重载生效", ToastKind.Success);
    }

    [RelayCommand]
    private async Task UpdateRuleAssetsAsync()
    {
        using (dialogs.ShowBusy("正在更新官方规则库与地理库", "正在从官方源拉取最新 8 套 .mrs 规则集与 Country.mmdb 并校验格式..."))
        {
            var r = await assets.UpdateDataAssetsAsync(progress: null, CancellationToken.None);
            StatusText = r.Message;
            if (!r.Ok)
            {
                await dialogs.AlertAsync("规则库更新未完全成功", r.Message);
                return;
            }
            if (core.Mode == VpnRuntimeMode.BuiltInCore)
                await core.ApplyActiveConfigAsync();
            toasts.Show(r.Message + "（已热重载）", ToastKind.Success, 5000);
        }
    }
}
