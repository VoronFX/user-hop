using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// The saved passwords. The key is readable only by SYSTEM and Administrators, so unelevated programs
// can't read it. Each value is also DPAPI-encrypted by the caller's task or, saved without it, by the
// caller elevated: as the caller, so another admin who reads the key can't simply decrypt it, or as
// SYSTEM, which any admin can run as.
internal static unsafe class SecretStore
{
    private const string KeyPath = HopConfig.KeyPath + @"\Secrets";
    private const string Sddl = "D:P(A;CI;KA;;;SY)(A;CI;KA;;;BA)";

    public static void EnsureCreated()
    {
        // The parent first, with the access it inherits: created on the way to Secrets, it would get
        // Secrets' access, and users couldn't read UserHop's settings in it.
        Registry.LocalMachine.CreateSubKey(HopConfig.KeyPath).Dispose();
        var security = new RegistrySecurity();
        security.SetSecurityDescriptorSddlForm(Sddl);
        using var key = Registry.LocalMachine.CreateSubKey(KeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree, security);
        key.SetAccessControl(security);
    }

    public static void DeleteOwnedBy(SecurityIdentifier owner) =>
        Registry.LocalMachine.DeleteSubKeyTree($@"{KeyPath}\{owner}", throwOnMissingSubKey: false);

    // Returns null if nothing is stored or the value can no longer be decrypted, for example
    // after an admin reset the owner's password, which discards the owner's DPAPI keys.
    public static SecretBuffer? Read(SecurityIdentifier owner, SecurityIdentifier target)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{KeyPath}\{owner}");
        return key?.GetValue(target.Value) is byte[] blob ? Unprotect(blob, owner, target) : null;
    }

    public static void Write(SecurityIdentifier owner, SecurityIdentifier target, SecretBuffer password)
    {
        using var key = Registry.LocalMachine.CreateSubKey($@"{KeyPath}\{owner}");
        key.SetValue(target.Value, Protect(password, owner, target), RegistryValueKind.Binary);
    }

    // Returns true if a password was stored.
    public static bool Delete(SecurityIdentifier owner, SecurityIdentifier target)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{KeyPath}\{owner}", writable: true);
        if (key?.GetValue(target.Value) is null)
        {
            return false;
        }

        key.DeleteValue(target.Value);
        return true;
    }

    public static IReadOnlyList<SecurityIdentifier> ListTargets(SecurityIdentifier owner)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{KeyPath}\{owner}");
        return [.. (key?.GetValueNames() ?? []).Select(name => SidText.TryParse(name, out var sid) ? sid : null).OfType<SecurityIdentifier>()];
    }

    public static bool IsEmpty()
    {
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
        return key is null || key.GetSubKeyNames().All(name =>
        {
            using var owner = key.OpenSubKey(name);
            return owner is null || owner.ValueCount == 0;
        });
    }

    // Binding the blob to its owner and target stops a stored value from being moved to another of either.
    private static byte[] Entropy(SecurityIdentifier owner, SecurityIdentifier target) => Encoding.UTF8.GetBytes($"UserHop/v1/{owner}/{target}");

    private static byte[] Protect(SecretBuffer password, SecurityIdentifier owner, SecurityIdentifier target)
    {
        var entropyBytes = Entropy(owner, target);
        fixed (byte* entropy = entropyBytes)
        {
            var input = new DataBlob { Size = password.Length * sizeof(char), Data = (byte*)password.Pointer };
            var entropyBlob = new DataBlob { Size = entropyBytes.Length, Data = entropy };
            DataBlob output;
            if (!CryptProtectData(&input, null, &entropyBlob, 0, 0, CryptProtectUiForbidden, &output))
            {
                throw new Win32Exception();
            }

            try
            {
                return new ReadOnlySpan<byte>(output.Data, output.Size).ToArray();
            }
            finally
            {
                _ = LocalFree((nint)output.Data);
            }
        }
    }

    private static SecretBuffer? Unprotect(byte[] blob, SecurityIdentifier owner, SecurityIdentifier target)
    {
        var entropyBytes = Entropy(owner, target);
        fixed (byte* data = blob)
        fixed (byte* entropy = entropyBytes)
        {
            var input = new DataBlob { Size = blob.Length, Data = data };
            var entropyBlob = new DataBlob { Size = entropyBytes.Length, Data = entropy };
            DataBlob output;
            if (!CryptUnprotectData(&input, 0, &entropyBlob, 0, 0, CryptProtectUiForbidden, &output))
            {
                return null;
            }

            try
            {
                var plain = new Span<byte>(output.Data, output.Size);
                var password = new SecretBuffer(plain.Length / sizeof(char));
                plain.CopyTo(MemoryMarshal.AsBytes(password.Chars));
                plain.Clear();
                return password;
            }
            finally
            {
                _ = LocalFree((nint)output.Data);
            }
        }
    }
}
