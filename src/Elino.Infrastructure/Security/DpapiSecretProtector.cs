using System.Security.Cryptography;
using System.Text;
using Elino.Domain.Interfaces;

namespace Elino.Infrastructure.Security;

/// <summary>
/// Encrypts sensitive credentials at rest using Windows DPAPI (CurrentUser scope)
/// and provides portable passphrase-based AES-256-GCM encryption for cross-machine backups.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] AppEntropy = "Elino.Secrets.v1"u8.ToArray();
    private const string DpapiPrefix = "dpapi:v1:";
    private const string AesPrefix = "aesgcm:v1:";

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        var bytes = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectedData.Protect(bytes, AppEntropy, DataProtectionScope.CurrentUser);
        return DpapiPrefix + Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string protectedValue)
    {
        if (string.IsNullOrEmpty(protectedValue))
        {
            return string.Empty;
        }

        if (!protectedValue.StartsWith(DpapiPrefix, StringComparison.Ordinal))
        {
            return protectedValue;
        }

        var cipherBytes = Convert.FromBase64String(protectedValue[DpapiPrefix.Length..]);
        var plainBytes = ProtectedData.Unprotect(cipherBytes, AppEntropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plainBytes);
    }

    public string ProtectWithPassphrase(string plaintext, string passphrase)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new ArgumentException("Passphrase cannot be empty.", nameof(passphrase));
        }

        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, 310_000, HashAlgorithmName.SHA256, 32);

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        var packed = new byte[16 + 12 + 16 + cipherBytes.Length];
        Buffer.BlockCopy(salt, 0, packed, 0, 16);
        Buffer.BlockCopy(nonce, 0, packed, 16, 12);
        Buffer.BlockCopy(tag, 0, packed, 28, 16);
        Buffer.BlockCopy(cipherBytes, 0, packed, 44, cipherBytes.Length);
        CryptographicOperations.ZeroMemory(key);

        return AesPrefix + Convert.ToBase64String(packed);
    }

    public string UnprotectWithPassphrase(string encodedPayload, string passphrase)
    {
        if (!encodedPayload.StartsWith(AesPrefix, StringComparison.Ordinal))
        {
            throw new FormatException("Unsupported encrypted backup format.");
        }

        var packed = Convert.FromBase64String(encodedPayload[AesPrefix.Length..]);
        if (packed.Length < 44)
        {
            throw new FormatException("Encrypted payload is truncated.");
        }

        var salt = packed.AsSpan(0, 16).ToArray();
        var nonce = packed.AsSpan(16, 12).ToArray();
        var tag = packed.AsSpan(28, 16).ToArray();
        var cipherBytes = packed.AsSpan(44).ToArray();

        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, 310_000, HashAlgorithmName.SHA256, 32);
        var plainBytes = new byte[cipherBytes.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipherBytes, tag, plainBytes);
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
