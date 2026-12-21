using System.Security.Cryptography;
using System.Text;
using NexPOS.Domain.Shared;

namespace NexPOS.Domain.System;

/// <summary>
/// 密码哈希与校验。新版使用 PBKDF2-SHA256；旧版 BCrypt 哈希只做识别与保留，
/// 在迁移场景下必须强制重置，避免在未引入第三方 BCrypt 实现时误判密码正确。
/// 明文密码不进入返回值、异常消息或日志。
/// </summary>
public static class PasswordHash
{
    private const string Prefix = "$wx-pbkdf2$v1$";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int DefaultIterations = 100_000;

    public static string Hash(string password)
    {
        ValidatePasswordPolicy(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password.Trim()),
            salt,
            DefaultIterations,
            HashAlgorithmName.SHA256,
            HashBytes);
        return $"{Prefix}{DefaultIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}";
    }

    public static bool Verify(string storedHash, string password)
    {
        if (string.IsNullOrWhiteSpace(storedHash) || string.IsNullOrWhiteSpace(password) || IsLegacy(storedHash))
        {
            return false;
        }

        var parts = storedHash.Split('$', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5 || parts[0] != "wx-pbkdf2" || parts[1] != "v1" ||
            !int.TryParse(parts[2], out var iterations) || iterations <= 0)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[3]);
            var expected = Convert.FromBase64String(parts[4]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password.Trim()),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static bool IsLegacy(string storedHash)
        => !string.IsNullOrWhiteSpace(storedHash) &&
           (storedHash.StartsWith("$2a$", StringComparison.Ordinal) ||
            storedHash.StartsWith("$2b$", StringComparison.Ordinal) ||
            storedHash.StartsWith("$2y$", StringComparison.Ordinal));

    public static void ValidatePasswordPolicy(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Trim().Length > 128)
        {
            throw new BusinessException(
                BizErrorCode.PasswordPolicyViolation,
                "密码不能为空，且长度不得超过 128 个字符。");
        }
    }
}
