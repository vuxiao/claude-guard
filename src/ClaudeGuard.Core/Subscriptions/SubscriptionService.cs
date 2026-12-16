// src/ClaudeGuard.Core/Subscriptions/SubscriptionService.cs
using ClaudeGuard.Core.Common;
using ClaudeGuard.Core.Infrastructure;
using ClaudeGuard.Core.Mihomo;
using ClaudeGuard.Core.Privileged;
using ClaudeGuard.Core.Settings;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Subscriptions;

public sealed class SubscriptionService(
    ISubscriptionRepository repository,
    SubscriptionDownloader downloader,
    SubscriptionParser parser,
    IConfigBuilder builder,
    ICustomRuleStore customRules,
    ICoreService core,
    ICoreAssetBootstrapper assets,
    IPrivilegedOperations privileged,
    ControllerEndpoint endpoint,
    UsNodeMatcher usMatcher,
    ISettingsStore settings,
    TimeProvider clock,
    ILogger<SubscriptionService> logger) : ISubscriptionService
{
    private const long MaxLocalFileBytes = 10 * 1024 * 1024;

    public Task<OperationResult<IReadOnlyList<SubscriptionItem>>> ListAsync(CancellationToken ct = default) =>
        repository.LoadAllAsync(ct);

    public async Task<SubscriptionItem?> GetActiveAsync(CancellationToken ct = default)
    {
        var all = await repository.LoadAllAsync(ct).ConfigureAwait(false);
        return all.Ok ? all.Value!.FirstOrDefault(s => s.IsActive) : null;   // 不再回退到"第一个"（原 L121）
    }

    public async Task<OperationResult<SubscriptionSaveResult>> AddOrUpdateAsync(string? name, string urlOrContent,
        DownloadRoute route, string? existingId, CancellationToken ct = default)
    {
        var input = (urlOrContent ?? "").Trim();
        if (input.Length == 0) return OperationResult<SubscriptionSaveResult>.Fail("请输入订阅链接或粘贴节点内容");

        bool isUrl = input.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                  || input.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        string body;
        SubscriptionUserInfo? userInfo = null;
        DownloadRoute routeUsed = route;
        if (isUrl)
        {
            var dl = await downloader.DownloadAsync(input, route, ct).ConfigureAwait(false);
            if (!dl.Ok) return OperationResult<SubscriptionSaveResult>.Fail("下载订阅失败：" + dl.Message);
            body = dl.Value!.Body;
            userInfo = dl.Value.UserInfo;
            routeUsed = dl.Value.RouteUsed;
        }
        else
        {
            body = input;
        }

        var report = await Task.Run(() => parser.Parse(body, isLocalFile: false), ct).ConfigureAwait(false);
        return await SaveAsync(name, isUrl ? input : null, routeUsed, existingId, report, userInfo, ct).ConfigureAwait(false);
    }

    public async Task<OperationResult<SubscriptionSaveResult>> ImportFileAsync(string? name, string path, CancellationToken ct = default)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return OperationResult<SubscriptionSaveResult>.Fail("文件不存在");
        if (file.Length > MaxLocalFileBytes) return OperationResult<SubscriptionSaveResult>.Fail("文件超过 10MB");
        var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        var report = await Task.Run(() => parser.Parse(text, isLocalFile: true), ct).ConfigureAwait(false);
        return await SaveAsync(string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name,
            null, DownloadRoute.Direct, null, report, null, ct).ConfigureAwait(false);
    }

    public async Task<OperationResult<SubscriptionSaveResult>> AutoImportFromLocalAsync(CancellationToken ct = default)
    {
        var candidates = DiscoverLocalProfileCandidates();
        if (candidates.Count == 0)
            return OperationResult<SubscriptionSaveResult>.Fail("未在本机找到可导入的 Clash Verge 配置或历史订阅文件");

        string? lastError = null;
        foreach (var (displayName, filePath) in candidates)
        {
            var res = await ImportFileAsync(displayName, filePath, ct).ConfigureAwait(false);
            if (res.Ok && res.Value is not null)
            {
                if (!res.Value.Item.IsActive)
                    await ActivateAsync(res.Value.Item.Id, ct).ConfigureAwait(false);
                logger.LogInformation("已自动导入本机配置：{Name} ({Path})", res.Value.Item.Name, filePath);
                return res;
            }
            lastError = res.Message;
        }
        return OperationResult<SubscriptionSaveResult>.Fail(lastError ?? "本机配置导入失败");
    }

    private static List<(string Name, string Path)> DiscoverLocalProfileCandidates()
    {
        var list = new List<(string Name, string Path)>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // 1. Clash Verge Rev / Clash Verge 当前激活配置
        foreach (var dirName in new[] { "io.github.clash-verge-rev.clash-verge-rev", "clash-verge" })
        {
            var baseDir = Path.Combine(appData, dirName);
            var indexFile = Path.Combine(baseDir, "profiles.yaml");
            var profilesDir = Path.Combine(baseDir, "profiles");
            if (!File.Exists(indexFile) || !Directory.Exists(profilesDir)) continue;

            try
            {
                var lines = File.ReadAllLines(indexFile);
                string? currentUid = null;
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("current:", StringComparison.OrdinalIgnoreCase))
                    {
                        currentUid = trimmed["current:".Length..].Trim().Trim('\'', '"');
                        break;
                    }
                }

                string? currentName = null;
                string? currentFile = null;
                var others = new List<(string Name, string Path)>();
                string? curItemUid = null, curItemName = null, curItemFile = null, curItemType = null;

                void FlushItem()
                {
                    if (string.IsNullOrEmpty(curItemFile)) return;
                    if (string.Equals(curItemType, "merge", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(curItemType, "script", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(curItemType, "rules", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(curItemType, "proxies", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(curItemType, "groups", StringComparison.OrdinalIgnoreCase))
                        return;

                    var full = Path.Combine(profilesDir, curItemFile);
                    if (!File.Exists(full)) return;
                    var label = !string.IsNullOrWhiteSpace(curItemName) && !curItemName.Equals("null", StringComparison.OrdinalIgnoreCase)
                        ? curItemName : "Clash Verge 当前订阅";
                    if (curItemUid is not null && string.Equals(curItemUid, currentUid, StringComparison.OrdinalIgnoreCase))
                    {
                        currentName = label;
                        currentFile = full;
                    }
                    else
                    {
                        others.Add((label, full));
                    }
                }

                foreach (var raw in lines)
                {
                    var t = raw.Trim();
                    if (t.StartsWith("- uid:", StringComparison.OrdinalIgnoreCase))
                    {
                        FlushItem();
                        curItemUid = t["- uid:".Length..].Trim().Trim('\'', '"');
                        curItemName = null; curItemFile = null; curItemType = null;
                    }
                    else if (t.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
                        curItemType = t["type:".Length..].Trim().Trim('\'', '"');
                    else if (t.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
                        curItemName = t["name:".Length..].Trim().Trim('\'', '"');
                    else if (t.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                        curItemFile = t["file:".Length..].Trim().Trim('\'', '"');
                }
                FlushItem();

                if (currentFile is not null) list.Add((currentName ?? "Clash Verge 当前订阅", currentFile));
                list.AddRange(others);
            }
            catch { /* non-fatal */ }
        }

        // 2. 其他主流 Mihomo/Clash 客户端配置目录（Mihomo Party / Clash Nyanpasu / FlClash / Clash for Windows）
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var extraProfileDirs = new (string Label, string Dir)[]
        {
            ("Mihomo Party 配置", Path.Combine(appData, "mihomo-party", "profiles")),
            ("Clash Nyanpasu 配置", Path.Combine(appData, "clash-nyanpasu", "profiles")),
            ("FlClash 配置", Path.Combine(appData, "com.follow.clash", "profiles")),
            ("FlClash 配置", Path.Combine(appData, "FlClash", "profiles")),
            ("Clash 配置", Path.Combine(userProfile, ".config", "clash", "profiles"))
        };
        foreach (var (label, dir) in extraProfileDirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*.yaml")
                .Concat(Directory.EnumerateFiles(dir, "*.yml"))
                .OrderByDescending(File.GetLastWriteTimeUtc))
            {
                var fname = Path.GetFileName(f);
                if (fname.Equals("list.yaml", StringComparison.OrdinalIgnoreCase)
                    || fname.Equals("list.yml", StringComparison.OrdinalIgnoreCase)
                    || fname.Equals("Merge.yaml", StringComparison.OrdinalIgnoreCase))
                    continue;
                list.Add(($"{label} ({Path.GetFileNameWithoutExtension(f)})", f));
            }
        }

        // 3. 旧版 ClaudeSwitcher 数据目录（支持 D:\ClaudeSwitcher\data\subs 与安装目录）
        var legacyDirs = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "data", "subs"),
            @"D:\ClaudeSwitcher\data\subs"
        };
        foreach (var dir in legacyDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*.yaml"))
            {
                list.Add(($"历史订阅 ({Path.GetFileNameWithoutExtension(f)})", f));
            }
        }
        return list;
    }

    private async Task<OperationResult<SubscriptionSaveResult>> SaveAsync(string? name, string? url, DownloadRoute route,
        string? existingId, ParseReport report, SubscriptionUserInfo? info, CancellationToken ct)
    {
        if (report.Nodes.Count == 0)
            return OperationResult<SubscriptionSaveResult>.Fail("没有解析出可用节点：" + string.Join("；", report.Skipped.Take(5).Select(s => s.Reason)));

        // 结构校验 + （Elevator 在线时）内核校验
        var validation = await ValidateAsync(report.Nodes, ct).ConfigureAwait(false);
        if (!validation.Ok) return OperationResult<SubscriptionSaveResult>.Fail(validation.Message);

        string id = existingId ?? Guid.NewGuid().ToString("N");
        int usCount = report.Nodes.Count(n => usMatcher.IsUs(n.Name));
        await repository.SaveNodesAsync(id, report.Nodes, ct).ConfigureAwait(false);

        SubscriptionItem? saved = null;
        var updated = await repository.UpdateAsync(list =>
        {
            var existing = list.FirstOrDefault(s => s.Id == id);
            var item = new SubscriptionItem(
                Id: id,
                Name: !string.IsNullOrWhiteSpace(name) ? name.Trim() : existing?.Name ?? $"订阅 {list.Count + 1}",
                Url: url ?? existing?.Url,
                Format: report.Format,
                Route: route,
                NodeCount: report.Nodes.Count,
                UsNodeCount: usCount,
                UsedBytes: info is { Total: > 0 } ? (info.Upload ?? 0) + (info.Download ?? 0) : existing?.UsedBytes,
                TotalBytes: info?.Total ?? existing?.TotalBytes,
                ExpiresAt: info?.Expire ?? existing?.ExpiresAt,
                UpdatedAt: clock.GetLocalNow(),
                IsActive: existing?.IsActive ?? list.Count == 0,          // 第一个订阅自动激活
                ValidatedByCore: validation.Value);
            saved = item;
            return existing is null ? [.. list, item] : list.Select(s => s.Id == id ? item : s).ToList();
        }, ct).ConfigureAwait(false);
        if (!updated.Ok) return OperationResult<SubscriptionSaveResult>.Fail(updated.Message);

        if (saved!.IsActive && core.Mode == VpnRuntimeMode.BuiltInCore)
        {
            var applied = await core.ApplyActiveConfigAsync(ct).ConfigureAwait(false);
            if (!applied.Ok) logger.LogWarning("订阅已保存，但热应用失败：{Message}", applied.Message);
        }

        string note = validation.Value ? "已通过内核校验" : "已通过结构校验（内核校验将在连接时进行）";
        string usNote = usCount == 0 ? "；⚠ 未识别到美国节点，AI 流量将被阻断（可在设置中确认节点为美国出口）" : "";
        return OperationResult<SubscriptionSaveResult>.Success(
            new SubscriptionSaveResult(saved, report, note),
            $"{report.Summary}，其中美国节点 {usCount} 个，{note}{usNote}");
    }

    /// <returns>Value = 是否经过内核（mihomo -t）校验。</returns>
    private async Task<OperationResult<bool>> ValidateAsync(IReadOnlyList<ProxyNode> nodes, CancellationToken ct)
    {
        var rules = await customRules.LoadAsync(ct).ConfigureAwait(false);
        var routing = Enum.TryParse<RoutingMode>(settings.Current.RoutingMode, true, out var m) ? m : RoutingMode.Rule;
        var request = new ConfigBuildRequest(nodes, routing, rules, endpoint.Secret,
            assets.GetStatus().InstalledDataAssets, settings.Current.AllowUnrecognizedAiExit);
        var yaml = builder.Build(request);
        if (!yaml.Ok) return OperationResult<bool>.Fail(yaml.Message);

        var structural = ConfigSecurityPolicy.Validate(yaml.Value!);
        if (!structural.Ok) return OperationResult<bool>.Fail("配置结构校验失败：" + structural.Message);

        if (!await ElevatorLauncher.IsReachableAsync(ct).ConfigureAwait(false))
            return OperationResult<bool>.Success(false);               // 不为添加订阅弹 UAC
        var coreCheck = await privileged.ValidateConfigAsync(yaml.Value!, ct).ConfigureAwait(false);
        return coreCheck.Ok ? OperationResult<bool>.Success(true) : OperationResult<bool>.Fail("Mihomo 内核校验未通过：\n" + coreCheck.Message);
    }

    public async Task<OperationResult> ActivateAsync(string id, CancellationToken ct = default)
    {
        bool found = false;
        var updated = await repository.UpdateAsync(list =>
        {
            found = list.Any(s => s.Id == id);
            return found ? list.Select(s => s with { IsActive = s.Id == id }).ToList() : list;   // Id 不存在时不改动（否则会把所有订阅都取消激活）
        }, ct).ConfigureAwait(false);
        if (!updated.Ok) return updated.AsUntyped();
        if (!found) return OperationResult.Fail("未找到该订阅");
        return core.Mode == VpnRuntimeMode.BuiltInCore
            ? await core.ApplyActiveConfigAsync(ct).ConfigureAwait(false)
            : OperationResult.Success("已设为当前订阅，下次连接时生效");
    }

    public async Task<OperationResult> DeleteAsync(string id, CancellationToken ct = default)
    {
        var all = await repository.LoadAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return all.AsUntyped();
        var target = all.Value!.FirstOrDefault(s => s.Id == id);
        if (target is null) return OperationResult.Fail("未找到该订阅");
        if (target.IsActive && all.Value!.Count > 1) return OperationResult.Fail("请先切换到其他订阅再删除当前激活项");

        var updated = await repository.UpdateAsync(list => list.Where(s => s.Id != id).ToList(), ct).ConfigureAwait(false);
        if (!updated.Ok) return updated.AsUntyped();
        await repository.DeleteNodesAsync(id, ct).ConfigureAwait(false);
        return OperationResult.Success(target.IsActive ? "已删除。当前没有激活的订阅，连接前请添加新订阅。" : "已删除");
    }

    public async Task<OperationResult<CustomRuleValidation>> SaveCustomRulesAsync(string raw, CancellationToken ct = default)
    {
        var result = await customRules.SaveAsync(raw, ct).ConfigureAwait(false);
        if (!result.IsValid)
            return new OperationResult<CustomRuleValidation>(false,
                string.Join("\n", result.Issues.Where(i => i.IsError).Select(i => $"第 {i.LineNumber} 行：{i.Message}")), result);
        if (core.Mode == VpnRuntimeMode.BuiltInCore)
        {
            var applied = await core.ApplyActiveConfigAsync(ct).ConfigureAwait(false);
            if (!applied.Ok) return new OperationResult<CustomRuleValidation>(false, "规则已保存，但应用到内核失败：" + applied.Message, result);
        }
        return OperationResult<CustomRuleValidation>.Success(result, $"已保存 {result.Rules.Count} 条自定义规则");
    }

    public async Task<RuleStats> GetRuleStatsAsync(CancellationToken ct = default)
    {
        var active = await GetActiveAsync(ct).ConfigureAwait(false);
        IReadOnlyList<ProxyNode> nodes = [];
        if (active is not null)
        {
            var loaded = await repository.LoadNodesAsync(active, ct).ConfigureAwait(false);
            if (loaded.Ok) nodes = loaded.Value!;
        }
        var rules = await customRules.LoadAsync(ct).ConfigureAwait(false);
        return builder.ComputeStats(new ConfigBuildRequest(nodes, RoutingMode.Rule, rules, "",
            assets.GetStatus().InstalledDataAssets));
    }
}
