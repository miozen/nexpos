using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NexPOS.Domain.Shared;

namespace NexPOS.Application.System;

/// <summary>
/// 本地备份归档端到端加密器（AES-256-GCM + PBKDF2-SHA256，防止云端泄露门店敏感数据）。
/// V2（当前默认，分块流式，零大文件 OOM 风险）：
///   [4B Magic "NXBK"][1B Version=2][16B Salt][12B BaseNonce][4B ChunkSize]
///   随后重复块：[4B PlainLen][Ciphertext(PlainLen)][16B AuthTag]，每块 AAD 绑定 Magic+Version+ChunkIndex+IsFinal。
/// V1（向后兼容只读）：
///   [4B Magic "NXBK"][1B Version=1][16B Salt][12B Nonce][16B AuthTag][Ciphertext...]
/// </summary>
public static class BackupArchiveCrypto
{
    private static readonly byte[] Magic = "NXBK"u8.ToArray();
    private const byte FormatVersionV1 = 1;
    private const byte FormatVersionV2 = 2;
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32;
    private const int Pbkdf2Iterations = 100_000;
    private const int DefaultChunkSize = 4 * 1024 * 1024; // 4 MiB
    private const int MaxChunkSize = 32 * 1024 * 1024;
    private const int V1HeaderLength = 4 + 1 + SaltLength + NonceLength + TagLength;
    private const int V2HeaderLength = 4 + 1 + SaltLength + NonceLength + 4;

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

        var dir = Path.GetDirectoryName(destinationEncryptedPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var baseNonce = RandomNumberGenerator.GetBytes(NonceLength);
        var key = DeriveKey(passphrase, salt);

        var header = new byte[V2HeaderLength];
        Magic.CopyTo(header, 0);
        header[4] = FormatVersionV2;
        salt.CopyTo(header, 5);
        baseNonce.CopyTo(header, 5 + SaltLength);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(5 + SaltLength + NonceLength, 4), DefaultChunkSize);

        var plainBuf = new byte[DefaultChunkSize];
        var cipherBuf = new byte[DefaultChunkSize];
        var tagBuf = new byte[TagLength];
        var lenBuf = new byte[4];
        var chunkNonce = new byte[NonceLength];
        var aadBuf = new byte[4 + 1 + 4 + 1];

        try
        {
            using var aes = new AesGcm(key, TagLength);
            await using var src = new FileStream(sourcePlainPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using var dst = new FileStream(destinationEncryptedPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            await dst.WriteAsync(header, ct).ConfigureAwait(false);

            var remaining = src.Length;
            uint chunkIndex = 0;
            do
            {
                var toRead = (int)Math.Min(DefaultChunkSize, remaining);
                var read = 0;
                while (read < toRead)
                {
                    var n = await src.ReadAsync(plainBuf.AsMemory(read, toRead - read), ct).ConfigureAwait(false);
                    if (n == 0) break;
                    read += n;
                }

                remaining -= read;
                var isFinal = remaining <= 0;

                DeriveChunkNonce(baseNonce, chunkIndex, chunkNonce);
                BuildChunkAad(chunkIndex, isFinal, aadBuf);
                aes.Encrypt(chunkNonce, plainBuf.AsSpan(0, read), cipherBuf.AsSpan(0, read), tagBuf, aadBuf);

                BinaryPrimitives.WriteInt32LittleEndian(lenBuf, read);
                await dst.WriteAsync(lenBuf, ct).ConfigureAwait(false);
                if (read > 0)
                {
                    await dst.WriteAsync(cipherBuf.AsMemory(0, read), ct).ConfigureAwait(false);
                }

                await dst.WriteAsync(tagBuf, ct).ConfigureAwait(false);
                chunkIndex++;
            }
            while (remaining > 0);

            await dst.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plainBuf);
        }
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

        await using var src = new FileStream(sourceEncryptedPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var prefix = new byte[5];
        if (await ReadExactAsync(src, prefix, ct).ConfigureAwait(false) < 5 ||
            prefix[0] != Magic[0] || prefix[1] != Magic[1] || prefix[2] != Magic[2] || prefix[3] != Magic[3])
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "文件不是有效的 NexPOS 加密云备份归档。");
        }

        var dir = Path.GetDirectoryName(destinationPlainPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var version = prefix[4];
        if (version == FormatVersionV1)
        {
            await DecryptV1Async(src, destinationPlainPath, passphrase, ct).ConfigureAwait(false);
            return;
        }

        if (version == FormatVersionV2)
        {
            await DecryptV2Async(src, destinationPlainPath, passphrase, ct).ConfigureAwait(false);
            return;
        }

        throw new BusinessException(BizErrorCode.BackupVerificationFailed, $"不支持的云备份加密格式版本：{version}。");
    }

    private static async Task DecryptV1Async(FileStream src, string destinationPlainPath, string passphrase, CancellationToken ct)
    {
        src.Position = 0;
        var payload = new byte[src.Length];
        if (await ReadExactAsync(src, payload, ct).ConfigureAwait(false) < V1HeaderLength)
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份文件不完整。");
        }

        var salt = payload.AsSpan(5, SaltLength);
        var nonce = payload.AsSpan(5 + SaltLength, NonceLength);
        var tag = payload.AsSpan(5 + SaltLength + NonceLength, TagLength);
        var ciphertext = payload.AsSpan(V1HeaderLength);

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

        await File.WriteAllBytesAsync(destinationPlainPath, plaintext, ct).ConfigureAwait(false);
    }

    private static async Task DecryptV2Async(FileStream src, string destinationPlainPath, string passphrase, CancellationToken ct)
    {
        var meta = new byte[SaltLength + NonceLength + 4];
        if (await ReadExactAsync(src, meta, ct).ConfigureAwait(false) < meta.Length)
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份文件头不完整。");
        }

        var salt = meta.AsSpan(0, SaltLength).ToArray();
        var baseNonce = meta.AsSpan(SaltLength, NonceLength).ToArray();
        var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(meta.AsSpan(SaltLength + NonceLength, 4));
        if (chunkSize <= 0 || chunkSize > MaxChunkSize)
        {
            throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份分块参数异常。");
        }

        var key = DeriveKey(passphrase, salt);
        var cipherBuf = new byte[chunkSize];
        var plainBuf = new byte[chunkSize];
        var tagBuf = new byte[TagLength];
        var lenBuf = new byte[4];
        var chunkNonce = new byte[NonceLength];
        var aadBuf = new byte[4 + 1 + 4 + 1];

        try
        {
            using var aes = new AesGcm(key, TagLength);
            await using var dst = new FileStream(destinationPlainPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            uint chunkIndex = 0;
            while (src.Position < src.Length)
            {
                if (await ReadExactAsync(src, lenBuf, ct).ConfigureAwait(false) < 4)
                {
                    throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份数据块长度头损坏。");
                }

                var plainLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                if (plainLen < 0 || plainLen > chunkSize)
                {
                    throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份数据块大小非法。");
                }

                if (plainLen > 0 && await ReadExactAsync(src, cipherBuf.AsMemory(0, plainLen), ct).ConfigureAwait(false) < plainLen)
                {
                    throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份密文数据截断。");
                }

                if (await ReadExactAsync(src, tagBuf, ct).ConfigureAwait(false) < TagLength)
                {
                    throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份校验标签截断。");
                }

                var isFinal = src.Position >= src.Length;
                DeriveChunkNonce(baseNonce, chunkIndex, chunkNonce);
                BuildChunkAad(chunkIndex, isFinal, aadBuf);

                try
                {
                    aes.Decrypt(chunkNonce, cipherBuf.AsSpan(0, plainLen), tagBuf, plainBuf.AsSpan(0, plainLen), aadBuf);
                }
                catch (CryptographicException)
                {
                    throw new BusinessException(
                        BizErrorCode.BackupVerificationFailed,
                        "云备份解密失败：加密口令不正确或归档文件已损坏。");
                }

                if (plainLen > 0)
                {
                    await dst.WriteAsync(plainBuf.AsMemory(0, plainLen), ct).ConfigureAwait(false);
                }

                chunkIndex++;
            }

            if (chunkIndex == 0)
            {
                throw new BusinessException(BizErrorCode.BackupVerificationFailed, "云备份文件缺少有效数据块。");
            }

            await dst.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plainBuf);
        }
    }

    private static void DeriveChunkNonce(ReadOnlySpan<byte> baseNonce, uint chunkIndex, Span<byte> dest)
    {
        baseNonce.CopyTo(dest);
        var counter = BinaryPrimitives.ReadUInt32LittleEndian(baseNonce.Slice(8, 4)) ^ chunkIndex;
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(8, 4), counter);
    }

    private static void BuildChunkAad(uint chunkIndex, bool isFinal, Span<byte> dest)
    {
        Magic.CopyTo(dest);
        dest[4] = FormatVersionV2;
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(5, 4), chunkIndex);
        dest[9] = isFinal ? (byte)1 : (byte)0;
    }

    private static async Task<int> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer[total..], ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private static byte[] DeriveKey(string passphrase, ReadOnlySpan<byte> salt)
        => Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            KeyLength);
}
