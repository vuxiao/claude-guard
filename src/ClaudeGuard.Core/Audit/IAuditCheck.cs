// src/ClaudeGuard.Core/Audit/IAuditCheck.cs
namespace ClaudeGuard.Core.Audit;

public interface IAuditCheck
{
    string Key { get; }
    string Title { get; }
    CheckCategory Category { get; }
    bool IsCritical { get; }
    bool IncludedInGate { get; }
    Task<CheckResult> RunAsync(AuditContext context, CancellationToken ct);
}
