// src/ClaudeGuard.Core/Infrastructure/IProcessRunner.cs
namespace ClaudeGuard.Core.Infrastructure;

public sealed record ProcessRunResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Succeeded => !TimedOut && ExitCode == 0;
    public string CombinedOutput => string.Join(Environment.NewLine, new[] { StdErr, StdOut }.Where(s => s.Length > 0)).Trim();
}

public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(string exePath, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken ct = default, string? workingDirectory = null);
}
