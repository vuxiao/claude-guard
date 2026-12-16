// src/ClaudeGuard.Core/Infrastructure/ISecretStore.cs
namespace ClaudeGuard.Core.Infrastructure;

public interface ISecretStore
{
    byte[] Protect(ReadOnlySpan<byte> plain);
    byte[] Unprotect(ReadOnlySpan<byte> cipher);
    string GetOrCreateControllerSecret();
}
