using System.Security.Cryptography;
using System.Text;

namespace UserSwitcher;

internal static class PasswordStore
{
    // Changing this makes existing password files undecryptable.
    private static readonly byte[] s_entropy = [4, 1, 2, 8, 4];

    public static void Write(string path, string password)
    {
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), s_entropy, DataProtectionScope.CurrentUser);
        File.WriteAllText(path, Convert.ToBase64String(encrypted));
    }

    public static string Read(string path)
    {
        var encrypted = Convert.FromBase64String(File.ReadAllText(path));
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, s_entropy, DataProtectionScope.CurrentUser));
    }
}
