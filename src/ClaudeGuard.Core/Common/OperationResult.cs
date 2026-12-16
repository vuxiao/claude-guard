// src/ClaudeGuard.Core/Common/OperationResult.cs
namespace ClaudeGuard.Core.Common;

/// <summary>替代旧代码的 Tuple&lt;bool,string&gt; / Tuple&lt;bool,string,T&gt;：调用方不再面对 Item1/Item2/Item3。</summary>
public readonly record struct OperationResult(bool Ok, string Message, Exception? Error = null)
{
    public static OperationResult Success(string message = "") => new(true, message);
    public static OperationResult Fail(string message, Exception? error = null) => new(false, message, error);
}

public readonly record struct OperationResult<T>(bool Ok, string Message, T? Value, Exception? Error = null)
{
    public static OperationResult<T> Success(T value, string message = "") => new(true, message, value);
    public static OperationResult<T> Fail(string message, Exception? error = null) => new(false, message, default, error);
    public OperationResult AsUntyped() => new(Ok, Message, Error);
}
