using System.Security.Principal;
using Microsoft.Win32;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal sealed record Profile(SecurityIdentifier Owner, string Folder);

// The folders and registry files Windows keeps for each account that has signed in.
internal static class Profiles
{
    private const string ListPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

    // False also when Windows couldn't load the account's own profile and gave it an empty temporary one.
    public static bool IsOwnLoaded => GetProfileType(out var type) && (type & ProfileTypeTemporary) == 0;

    public static IReadOnlyList<Profile> List()
    {
        using var list = Registry.LocalMachine.OpenSubKey(ListPath);
        var profiles = new List<Profile>();
        foreach (var name in list?.GetSubKeyNames() ?? [])
        {
            using var entry = list!.OpenSubKey(name);
            if (SidText.TryParse(name, out var owner) && entry?.GetValue("ProfileImagePath") is string folder && Directory.Exists(folder))
            {
                profiles.Add(new Profile(owner, folder));
            }
        }

        return profiles;
    }
}
