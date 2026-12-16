// src/ClaudeGuard.Core/Common/Guard.cs
namespace ClaudeGuard.Core.Common;

public static class Guard
{
    public static string NotBlank(string? value, string paramName) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("值不能为空。", paramName) : value;

    public static string Slot(string? slot) =>
        slot is not null && Array.IndexOf(Brand.Slots, slot) >= 0
            ? slot
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "槽位必须是 A/B/C/D。");
}
