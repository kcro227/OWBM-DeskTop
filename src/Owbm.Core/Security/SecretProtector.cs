using System.Security.Cryptography;
using System.Text;

namespace Owbm.Core.Security;

public static class SecretProtector
{
    private static readonly byte[] Entropy = "owbm-desktop-dpapi-v1"u8.ToArray();

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(plaintext);
        if (OperatingSystem.IsWindows())
        {
            var encrypted = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(encrypted);
        }

        return "plain:" + Convert.ToBase64String(bytes);
    }

    public static string Unprotect(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
            return string.Empty;

        if (protectedValue.StartsWith("dpapi:", StringComparison.Ordinal) && OperatingSystem.IsWindows())
        {
            var raw = Convert.FromBase64String(protectedValue["dpapi:".Length..]);
            var decrypted = ProtectedData.Unprotect(raw, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }

        if (protectedValue.StartsWith("plain:", StringComparison.Ordinal))
        {
            var raw = Convert.FromBase64String(protectedValue["plain:".Length..]);
            return Encoding.UTF8.GetString(raw);
        }

        return protectedValue;
    }
}
