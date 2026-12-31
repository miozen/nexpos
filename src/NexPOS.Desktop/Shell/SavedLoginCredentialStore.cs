using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NexPOS.Desktop.Shell;

/// <summary>
/// 登录凭据本机安全存储（基于 Windows DPAPI CurrentUser 作用域加密，绝不明文落盘）。
/// </summary>
public static class SavedLoginCredentialStore
{
    private sealed record Payload(string Username, string Password);

    private static string GetFilePath(string dataDirectory, string slot)
        => Path.Combine(dataDirectory, string.Equals(slot, "admin", StringComparison.OrdinalIgnoreCase)
            ? "saved-admin-login.dat"
            : "saved-login.dat");

    public static (string Username, string Password)? Load(string? dataDirectory, string slot = "cashier")
    {
        if (string.IsNullOrWhiteSpace(dataDirectory)) return null;
        try
        {
            var path = GetFilePath(dataDirectory, slot);
            if (!File.Exists(path)) return null;
            var encrypted = File.ReadAllBytes(path);
            var raw = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var payload = JsonSerializer.Deserialize<Payload>(Encoding.UTF8.GetString(raw));
            if (payload is null || string.IsNullOrWhiteSpace(payload.Username)) return null;
            return (payload.Username, payload.Password ?? string.Empty);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string? dataDirectory, string username, string password, string slot = "cashier")
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || string.IsNullOrWhiteSpace(username)) return;
        try
        {
            Directory.CreateDirectory(dataDirectory);
            var json = JsonSerializer.Serialize(new Payload(username.Trim(), password ?? string.Empty));
            var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser);
            var target = GetFilePath(dataDirectory, slot);
            var tmp = $"{target}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tmp, encrypted);
                File.Move(tmp, target, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        catch
        {
            // ignore non-fatal local credential persistence failure
        }
    }

    public static void Clear(string? dataDirectory, string slot = "cashier")
    {
        if (string.IsNullOrWhiteSpace(dataDirectory)) return;
        try
        {
            var path = GetFilePath(dataDirectory, slot);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignore cleanup failure
        }
    }
}
