using Microsoft.Win32;

namespace UserHop;

// Machine-wide settings, written by install (admins) and readable by all users.
internal sealed record HopConfig(string InstallDirectory)
{
    public const string KeyPath = @"SOFTWARE\UserHop";
    public const string ProgramFileName = "UserHop.exe";
    public const string WindowedCopyFileName = "UserHopW.exe";

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UserHop");

    // Windows 11 24H2 started honoring a console program's request for no console window. Before it,
    // UserHop.exe started from a shortcut or task would open one, so install adds a windowed copy for those.
    public static bool WindowsNeedsWindowedCopy => Environment.OSVersion.Version.Build < 26100;

    // What terminals run.
    public string ProgramPath => Path.Combine(InstallDirectory, ProgramFileName);

    public string WindowedCopyPath => Path.Combine(InstallDirectory, WindowedCopyFileName);

    public string SignInProviderPath => Path.Combine(InstallDirectory, AutoSignIn.ProviderFileName);

    // What shortcuts, the jump list and the tasks run: the windowed copy where install added one.
    public string WorkerPath => File.Exists(WindowedCopyPath) ? WindowedCopyPath : ProgramPath;

    public static HopConfig? Load()
    {
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
        return key?.GetValue("InstallDirectory") is string installDirectory ? new HopConfig(installDirectory) : null;
    }

    // Also after an uninstall that left the program until every account is cleaned.
    public static HopConfig? LoadInstalledOrWaiting() =>
        Load() ?? (new HopConfig(DefaultInstallDirectory) is var config && File.Exists(config.ProgramPath) ? config : null);

    public static HopConfig LoadInstalled() =>
        Load() ?? throw new UserHopException("UserHop isn't installed on this computer. An admin can install it with 'userhop install'.");

    public static void Delete() => Registry.LocalMachine.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);

    public void Save()
    {
        using var key = Registry.LocalMachine.CreateSubKey(KeyPath);
        key.SetValue("InstallDirectory", InstallDirectory);
    }
}
