using Microsoft.Win32;

namespace UserHop;

// Machine-wide settings, written by install (admins) and readable by all users. There's no list of
// users: a hop exists when its caller has stored the target's password.
internal sealed record HopConfig(string InstallDirectory)
{
    public const string KeyPath = @"SOFTWARE\UserHop";
    public const string WorkerFileName = "UserHop.exe";
    public const string CliFileName = "userhop.com";

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UserHop");

    public string WorkerPath => Path.Combine(InstallDirectory, WorkerFileName);

    public string CliPath => Path.Combine(InstallDirectory, CliFileName);

    public static HopConfig? Load()
    {
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
        return key?.GetValue("InstallDirectory") is string installDirectory ? new HopConfig(installDirectory) : null;
    }

    public static HopConfig LoadInstalled() =>
        Load() ?? throw new UserHopException("UserHop isn't installed on this computer. An admin can install it with 'userhop install'.");

    public static void Delete() => Registry.LocalMachine.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);

    public void Save()
    {
        using var key = Registry.LocalMachine.CreateSubKey(KeyPath);
        key.SetValue("InstallDirectory", InstallDirectory);
        foreach (var obsolete in new[] { "Users", "Mode" })
        {
            key.DeleteValue(obsolete, throwOnMissingValue: false);
        }
    }
}
