// src/ClaudeGuard.Core/Infrastructure/DpapiSecretStore.cs
using System.Security.Cryptography;
using System.Text;

namespace ClaudeGuard.Core.Infrastructure;

public sealed class DpapiSecretStore(IAppPaths paths) : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ClaudeGuard.v3.secret-store");
    private readonly object sync = new();
    private string? cachedSecret;

    public byte[] Protect(ReadOnlySpan<byte> plain) =>
        ProtectedData.Protect(plain.ToArray(), Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(ReadOnlySpan<byte> cipher) =>
        ProtectedData.Unprotect(cipher.ToArray(), Entropy, DataProtectionScope.CurrentUser);

    public string GetOrCreateControllerSecret()
    {
        lock (sync)
        {
            if (cachedSecret is not null) return cachedSecret;
            var file = paths.ControllerSecretFile;
            if (File.Exists(file))
            {
                try
                {
                    cachedSecret = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(file)));
                    if (cachedSecret.Length >= 32) return cachedSecret;
                }
                catch (CryptographicException)
                {
                    // 用户配置文件迁移到其它机器后 DPAPI 无法解密：重新生成即可（控制器每次启动都用最新配置）
                }
            }
            cachedSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            AtomicFile.WriteAllBytesAsync(file, Protect(Encoding.UTF8.GetBytes(cachedSecret)))
                      .GetAwaiter().GetResult(); // 仅首次运行发生一次，在启动阶段的后台线程调用
            return cachedSecret;
        }
    }
}
