// src/ClaudeGuard.Core/Mihomo/ICustomRuleStore.cs
namespace ClaudeGuard.Core.Mihomo;

public interface ICustomRuleStore
{
    /// <summary>读取并校验；文件不存在返回空列表；读取失败抛出（不再当作"没有规则"）。</summary>
    Task<IReadOnlyList<CustomRule>> LoadAsync(CancellationToken ct = default);
    Task<string> LoadRawAsync(CancellationToken ct = default);
    /// <summary>校验通过才保存；返回校验结果（含警告）。</summary>
    Task<CustomRuleValidation> SaveAsync(string raw, CancellationToken ct = default);
}
