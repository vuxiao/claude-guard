// src/ClaudeGuard.App/ViewModels/NodesViewModel.cs
using System.Collections.ObjectModel;
using ClaudeGuard.App.Services;
using ClaudeGuard.Core.Audit;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Settings;
using ClaudeGuard.Core.SystemEnv;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeGuard.App.ViewModels;

public sealed partial class NodeGroupViewModel : ObservableObject
{
    public string Name { get; init; } = "";
    [ObservableProperty] private bool isSelected;
}

public sealed partial class NodeItemViewModel : ObservableObject
{
    public string GroupName { get; init; } = "";
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    [ObservableProperty] private bool isSelected;
    [ObservableProperty] private string delayText = "--";
    [ObservableProperty] private int lastDelayMs;
}

public sealed partial class NodesViewModel : ObservableObject
{
    private readonly IMihomoApi mihomo;
    private readonly ICoreService core;
    private readonly IEnvironmentService env;
    private readonly ISettingsStore settings;
    private readonly AuditViewModel auditVm;
    private readonly AuditRunner auditRunner;
    private readonly IToastService toasts;
    private readonly IUiDispatcher ui;
    private List<ProxyGroupInfo> allGroups = [];
    private bool isSwitchingNode;
    private bool isTestingDelays;

    [ObservableProperty] private string statusText = "点击节点秒切并自动对齐出口环境";
    [ObservableProperty] private string selectedGroupName = "";
    [ObservableProperty] private RoutingMode routingMode = RoutingMode.Rule;

    public bool IsRuleMode => RoutingMode == RoutingMode.Rule;
    public bool IsGlobalMode => RoutingMode == RoutingMode.Global;
    public bool IsDirectMode => RoutingMode == RoutingMode.Direct;

    public ObservableCollection<NodeGroupViewModel> Groups { get; } = new();
    public ObservableCollection<NodeItemViewModel> VisibleNodes { get; } = new();

    public NodesViewModel(
        IMihomoApi mihomo,
        ICoreService core,
        IEnvironmentService env,
        ISettingsStore settings,
        AuditViewModel auditVm,
        AuditRunner auditRunner,
        IToastService toasts,
        IUiDispatcher ui)
    {
        this.mihomo = mihomo;
        this.core = core;
        this.env = env;
        this.settings = settings;
        this.auditVm = auditVm;
        this.auditRunner = auditRunner;
        this.toasts = toasts;
        this.ui = ui;

        if (Enum.TryParse<RoutingMode>(settings.Current.RoutingMode, true, out var savedMode))
            routingMode = savedMode;
    }

    partial void OnRoutingModeChanged(RoutingMode value)
    {
        OnPropertyChanged(nameof(IsRuleMode));
        OnPropertyChanged(nameof(IsGlobalMode));
        OnPropertyChanged(nameof(IsDirectMode));
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var r = await mihomo.GetGroupsAsync();
        if (!r.Ok || r.Value is null)
        {
            StatusText = "等待内核就绪：" + r.Message;
            return;
        }
        allGroups = r.Value.ToList();
        if (string.IsNullOrEmpty(SelectedGroupName) || !allGroups.Any(g => g.Name == SelectedGroupName))
            SelectedGroupName = allGroups.FirstOrDefault()?.Name ?? "";

        Groups.Clear();
        foreach (var g in allGroups)
            Groups.Add(new NodeGroupViewModel { Name = g.Name, IsSelected = g.Name == SelectedGroupName });

        RenderSelectedGroup();
        var mainGroup = allGroups.FirstOrDefault(g => g.Name == RuleCatalog.Groups.AiMain) ?? allGroups.FirstOrDefault();
        StatusText = $"共 {allGroups.Count} 个策略组 · 当前主力：{mainGroup?.Current ?? "--"}";
    }

    [RelayCommand]
    private void SelectGroup(string? groupName)
    {
        if (string.IsNullOrEmpty(groupName)) return;
        SelectedGroupName = groupName;
        foreach (var g in Groups) g.IsSelected = g.Name == groupName;
    }

    partial void OnSelectedGroupNameChanged(string value) => RenderSelectedGroup();

    private void RenderSelectedGroup()
    {
        VisibleNodes.Clear();
        var g = allGroups.FirstOrDefault(x => x.Name == SelectedGroupName);
        if (g is null) return;
        foreach (var n in g.Nodes)
        {
            VisibleNodes.Add(new NodeItemViewModel
            {
                GroupName = g.Name,
                Name = n.Name,
                Type = n.Type,
                IsSelected = n.IsSelected,
                LastDelayMs = n.LastDelayMs ?? 0,
                DelayText = n.LastDelayMs is > 0 ? $"{n.LastDelayMs} ms" : "--"
            });
        }
    }

    [RelayCommand]
    private async Task SelectNodeAsync(NodeItemViewModel? node)
    {
        if (node is null || isSwitchingNode) return;
        isSwitchingNode = true;
        try
        {
            var r = await mihomo.SelectNodeAsync(node.GroupName, node.Name);
            if (r.Ok) await mihomo.CloseConnectionsThroughAsync(node.GroupName);
            if (!r.Ok) { toasts.Show("切换失败：" + r.Message, ToastKind.Error); return; }

            await RefreshAsync();
            await auditVm.RunCommand.ExecuteAsync(null);

            // 智能联动：根据新节点出口 IP 自动检查并对齐系统时区、浏览器与 Claude 客户端环境
            var snap = auditRunner.LastSnapshot;
            var primary = snap?.Exits.FirstOrDefault();
            if (primary is not null)
            {
                var profile = RegionProfileResolver.Resolve(primary.Country, primary.TimeZone, primary.City);
                if (!profile.IsClaudeSupported)
                {
                    toasts.Show($"⚠ 已切换至 {node.Name}，但其出口为受限地区 ({primary.Country})，建议换其他节点", ToastKind.Error, 6000);
                    return;
                }
                if (core.Mode == VpnRuntimeMode.BuiltInCore
                    && !string.Equals(RegionalSettings.CurrentTimeZoneId(), profile.WindowsTimeZoneId, StringComparison.OrdinalIgnoreCase))
                {
                    await env.RepairEnvironmentAsync(profile, settings.Current.KillSwitchEnabled, settings.Current.KillSwitchIncludesClaudeCode);
                    await auditVm.RunCommand.ExecuteAsync(null);
                    toasts.Show($"已切换至 {node.Name}，并自动对齐为 {profile.DisplayName} 环境", ToastKind.Success, 5000);
                    return;
                }
            }
            toasts.Show($"已切换至 {node.Name}", ToastKind.Success);
        }
        finally
        {
            isSwitchingNode = false;
        }
    }

    [RelayCommand]
    private async Task TestDelaysAsync()
    {
        if (VisibleNodes.Count == 0 || isTestingDelays) return;
        isTestingDelays = true;
        StatusText = "正在并发测速...";
        try
        {
            using var sem = new SemaphoreSlim(12, 12);
            var tasks = VisibleNodes.ToList().Select(async n =>
            {
                await sem.WaitAsync();
                try
                {
                    var r = await mihomo.TestDelayAsync(n.Name);
                    int ms = r.Ok && r.Milliseconds is > 0 ? r.Milliseconds.Value : 0;
                    ui.Post(() =>
                    {
                        n.LastDelayMs = ms;
                        n.DelayText = ms > 0 ? $"{ms} ms" : "超时";
                    });
                }
                finally { sem.Release(); }
            });
            await Task.WhenAll(tasks);
            StatusText = "并发测速完成";
            toasts.Show("当前策略组并发测速完成", ToastKind.Success);
        }
        finally
        {
            isTestingDelays = false;
        }
    }

    [RelayCommand]
    private async Task AutoSelectBestAsync()
    {
        if (VisibleNodes.Count == 0) return;
        await TestDelaysAsync();
        var best = VisibleNodes
            .Where(n => n.LastDelayMs > 0
                && !n.Type.Equals("Selector", StringComparison.OrdinalIgnoreCase)
                && !n.Type.Equals("Fallback", StringComparison.OrdinalIgnoreCase)
                && !n.Type.Equals("URLTest", StringComparison.OrdinalIgnoreCase)
                && !n.Name.Equals("DIRECT", StringComparison.OrdinalIgnoreCase)
                && !n.Name.Equals("REJECT", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.LastDelayMs)
            .FirstOrDefault();

        if (best is null)
        {
            toasts.Show("当前策略组没有可用的低延迟节点", ToastKind.Warning);
            return;
        }
        await SelectNodeAsync(best);
    }

    [RelayCommand]
    private async Task SetModeAsync(string modeStr)
    {
        if (!Enum.TryParse<RoutingMode>(modeStr, true, out var mode)) return;
        var r = await core.SetRoutingModeAsync(mode);
        if (r.Ok)
        {
            RoutingMode = mode;
            toasts.Show($"路由模式已切换为 {mode}", ToastKind.Info);
        }
        else toasts.Show(r.Message, ToastKind.Error);
    }
}
