using System.Security.Cryptography;
using System.Text;
using NexPOS.Domain.Shared;

namespace NexPOS.Application.System;

/// <summary>
/// 本地备份归档端到端加密器（AES-256-GCM + PBKDF2-SHA256，防止云端泄露门店敏感数据）。
/// 文件格式：[4B Magic "NXBK"][1B Version=1][16B Salt][12B Nonce][16B AuthTag][Ciphertext...]
/// </summary>
public static class BackupArchiveCrypto
{
    private static readonly byte[] Magic = "NXBK"u8.ToArray();
    private const byte FormatVersion = 1;
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32;
    private const int Pbkdf2Iterations = 100_000;
    private const int HeaderLength = 4 + 1 + SaltLength + NonceLength + TagLength;

    public static async Task EncryptFileAsync(
        string sourcePlainPath,
        string destinationEncryptedPath,
        string passphrase,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "必须设置备份加密口令后才能上传至云端。");
        }

        if (!File.Exists(sourcePlainPath))
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "待加密的本地备份文件不存在。");
        }

        var plaintext = await File.ReadAllBytesAsync(sourcePlainPath, ct).ConfigureAwait(false);
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var key = DeriveKey(passphrase, salt);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagLength];

        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var dir = Path.GetDirectoryName(destinationEncryptedPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var fs = new FileStream(destinationEncryptedPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await fs.WriteAsync(Magic, ct).ConfigureAwait(false);
        fs.WriteByte(FormatVersion);
        await fs.WriteAsync(salt, ct).ConfigureAwait(false);
        await fs.WriteAsync(nonce, ct).ConfigureAwait(false);
        await fs.WriteAsync(tag, ct).ConfigureAwait(false);
        await fs.WriteAsync(ciphertext, ct).ConfigureAwait(false);
        await fs.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task DecryptFileAsync(
        string sourceEncryptedPath,
        string destinationPlainPath,
        string passphrase,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new BusinessException(BizErrorCode.ValidationFailed, "请先填写备份加密口令再执行云端解密。");
        }

        if (!File.Exists(sourceEncryptedPath))
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "待解密的云端备份文件不存在。");
        }

        var payload = await File.ReadAllBytesAsync(sourceEncryptedPath, ct).ConfigureAwait(false);
        if (payload.Length < HeaderLength ||
            payload[0] != Magic[0] || payload[1] != Magic[1] || payload[2] != Magic[2] || payload[3] != Magic[3])
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "文件不是有效的 NexPOS 加密云备份归档。");
        }

        if (payload[4] != FormatVersion)
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, $"不支持的云备份加密格式版本：{payload[4]}。");
        }

        var salt = payload.AsSpan(5, SaltLength);
        var nonce = payload.AsSpan(5 + SaltLength, NonceLength);
        var tag = payload.AsSpan(5 + SaltLength + NonceLength, TagLength);
        var ciphertext = payload.AsSpan(HeaderLength);

        var key = DeriveKey(passphrase, salt);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
        }
        catch (CryptographicException)
        {
            throw new BusinessException(
                BizErrorCode.BackupVerificationFailed,
                "云备份解密失败：加密口令不正确或归档文件已损坏。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var dir = Path.GetDirectoryName(destinationPlainPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllBytesAsync(destinationPlainPath, plaintext, ct).ConfigureAwait(false);
    }

    private static byte[] DeriveKey(string passphrase, ReadOnlySpan<byte> salt)
        => Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            KeyLength);
}
