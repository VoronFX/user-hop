using System.Security.Principal;
using Microsoft.Win32;

namespace UserHop;

// Machine-wide settings, written by install (admins) and readable by all users.
internal sealed record HopConfig(IReadOnlyList<SecurityIdentifier> Users, string InstallDirectory)
{
    public const string KeyPath = @"SOFTWARE\UserHop";
    public const string WorkerFileName = "UserHop.exe";
    public const string CliFileName = "userhop.com";

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UserHop");

    public string WorkerPath => Path.Combine(InstallDirectory, WorkerFileName);

    public static HopConfig? Load()
    {
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
        if (key?.GetValue("Users") is not string[] users || key.GetValue("InstallDirectory") is not string installDirectory)
        {
            return null;
        }

        return new HopConfig([.. users.Select(user => new SecurityIdentifier(user))], installDirectory);
    }

    public static void Delete() => Registry.LocalMachine.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);

    public void Save()
    {
        using var key = Registry.LocalMachine.CreateSubKey(KeyPath);
        key.SetValue("Mode", "Task");
        key.SetValue("Users", Users.Select(user => user.Value).ToArray(), RegistryValueKind.MultiString);
        key.SetValue("InstallDirectory", InstallDirectory);
    }
}
