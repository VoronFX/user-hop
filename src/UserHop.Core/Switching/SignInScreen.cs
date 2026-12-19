using System.Security;
using Microsoft.Win32;

namespace UserHop;

// Selects the target's tile on the sign-in screen a hop to a signed-out account shows, so they only enter
// their password or PIN. The sign-in screen opens on the last signed-in user it records here; Windows
// records the next real sign-in again.
internal static class SignInScreen
{
    private const string KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI";

    public static void Preselect(Account target)
    {
        try
        {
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
}
