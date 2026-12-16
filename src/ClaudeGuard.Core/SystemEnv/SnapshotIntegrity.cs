// src/ClaudeGuard.Core/SystemEnv/SnapshotIntegrity.cs
using System.Security.Cryptography;
using ClaudeGuard.Core.Infrastructure;

namespace ClaudeGuard.Core.SystemEnv;

/// <summary>
/// HMAC-SHA256 封装。密钥 32 字节，DPAPI(CurrentUser) 保护后存于 state\snapshot.key。
/// 注意：同一用户下的进程同样能解出密钥，因此这不是安全边界——它发现意外损坏与随手编辑；
/// 防提权靠"快照值逐项校验 + Elevator 只接受类型化参数"（第 11.2 节第 2 点）。
/// </summary>
public sealed class SnapshotIntegrity(IAppPaths paths, ISecretStore secrets)
{
    private readonly object sync = new();
    private byte[]? key;

    public byte[] Sign(ReadOnlySpan<byte> payload) => HMACSHA256.HashData(GetKey(), payload);

    public bool Verify(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> mac) =>
        mac.Length == 32 && CryptographicOperations.FixedTimeEquals(Sign(payload), mac);

    private byte[] GetKey()
    {
        lock (sync)
        {
            if (key is not null) return key;
            var file = paths.SnapshotKeyFile;
            if (File.Exists(file))
            {
                try
                {
                    var k = secrets.Unprotect(File.ReadAllBytes(file));
                    if (k.Length == 32) return key = k;
                }
                catch (CryptographicException)
                {
                    // 换机 / 重装后无法解密：生成新密钥。旧快照随之校验失败，由调用方按"篡改 / 损坏"处理。
                }
            }
            key = RandomNumberGenerator.GetBytes(32);
            AtomicFile.WriteAllBytesAsync(file, secrets.Protect(key)).GetAwaiter().GetResult();   // 一次性、文件极小
            return key;
        }
    }
}
