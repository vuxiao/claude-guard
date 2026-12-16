// src/ClaudeGuard.Core/Mihomo/CustomRule.cs
namespace ClaudeGuard.Core.Mihomo;

/// <param name="LineNumber">在原始文本中的行号（从 1 开始），用于错误定位。</param>
public sealed record CustomRule(int LineNumber, string Text, string Type, string Payload, string Target);

public sealed record CustomRuleIssue(int LineNumber, string Text, string Message, bool IsError);

public sealed record CustomRuleValidation(IReadOnlyList<CustomRule> Rules, IReadOnlyList<CustomRuleIssue> Issues)
{
    public bool IsValid => Issues.All(i => !i.IsError);
}
