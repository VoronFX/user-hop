using System.Security;
using System.Security.Principal;
using Microsoft.Win32;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Selects the target's tile on the sign-in screen a hop to a signed-out account shows, so they only enter
// their password or PIN. The sign-in screen opens on the last signed-in user it records here; the
// selection stays until someone signs in, as after any sign-in.
internal static class SignInScreen
{
    private const string KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI";
    private const string PolicyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string HiddenAccountsPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList";

    public static void Preselect(Account target)
    {
        try
        {
            if (!MayShow(target))
            {
                return;
            }

            using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true);
            if (key is null)
            {
                return;
            }

            var name = string.Equals(target.Domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                ? $@".\{target.Name}"
                : $@"{target.Domain}\{target.Name}";
            key.SetValue("LastLoggedOnUser", name);
            key.SetValue("LastLoggedOnSAMUser", name);
            key.SetValue("LastLoggedOnUserSID", target.Sid.Value);
            key.SetValue("SelectedUserSID", target.Sid.Value);
            key.DeleteValue("LastLoggedOnDisplayName", throwOnMissingValue: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            // A convenience: the sign-in screen still shows, with the last user selected.
        }
    }

    // Not when the administrator asked Windows not to show the last signed-in user, nor for an account the
    // sign-in screen hides or that isn't a person's (any SID can be asked for, such as SYSTEM's).
    private static bool MayShow(Account target)
    {
        using (var policy = Registry.LocalMachine.OpenSubKey(PolicyPath))
        {
            if (policy?.GetValue("DontDisplayLastUserName") is 1)
            {
                return false;
            }
        }

        using (var hidden = Registry.LocalMachine.OpenSubKey(HiddenAccountsPath))
        {
            if (hidden?.GetValue(target.Name) is 0)
            {
                return false;
            }
        }

        return IsUserAccount(target.Sid);
    }

    private static unsafe bool IsUserAccount(SecurityIdentifier sid)
    {
        var binary = new byte[sid.BinaryLength];
        sid.GetBinaryForm(binary, 0);
        const int capacity = 256;
        var name = stackalloc char[capacity];
        var domain = stackalloc char[capacity];
        uint nameLength = capacity, domainLength = capacity;
        fixed (byte* pointer = binary)
        {
            return LookupAccountSid(null, pointer, name, ref nameLength, domain, ref domainLength, out var use) && use == SidTypeUser;
        }
    }
}
