// src/ClaudeGuard.Core/Mihomo/CustomRuleStore.cs
using ClaudeGuard.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClaudeGuard.Core.Mihomo;

public sealed class CustomRuleStore(IAppPaths paths, CustomRuleValidator validator, ILogger<CustomRuleStore> logger) : ICustomRuleStore
{
    private const long MaxFileBytes = 256 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<IReadOnlyList<CustomRule>> LoadAsync(CancellationToken ct = default)
    {
        var raw = await LoadRawAsync(ct).ConfigureAwait(false);
        var result = validator.Validate(raw);
        if (!result.IsValid)
        {
            // 文件被外部修改为无效内容：只使用有效行并记录，不让整个配置生成失败
            foreach (var issue in result.Issues.Where(i => i.IsError))
                logger.LogWarning("自定义规则第 {Line} 行已忽略：{Message}", issue.LineNumber, issue.Message);
        }
        return result.Rules;
    }

    public async Task<string> LoadRawAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = new FileInfo(paths.CustomRulesFile);
            if (!file.Exists) return "";
            if (file.Length > MaxFileBytes) throw new InvalidDataException($"自定义规则文件超过 {MaxFileBytes / 1024}KB");
            return await File.ReadAllTextAsync(file.FullName, ct).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task<CustomRuleValidation> SaveAsync(string raw, CancellationToken ct = default)
    {
        var result = validator.Validate(raw);
        if (!result.IsValid) return result;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await AtomicFile.WriteAllTextAsync(paths.CustomRulesFile, raw ?? "", ct).ConfigureAwait(false);
            return result;
        }
        finally { gate.Release(); }
    }
}
