using System.Globalization;
using System.Reflection;
using Microsoft.Win32;

namespace UserHop;

// UserHop's entry in Settings > Apps: its version, size and Uninstall button. winget reads the
// version from here to detect updates.
internal static class UninstallEntry
{
    private const string KeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\UserHop";

    public static void Write(HopConfig config)
    {
        using var key = Registry.LocalMachine.CreateSubKey(KeyPath);
        key.SetValue("DisplayName", "UserHop");
        key.SetValue("DisplayVersion", AppVersion.Text);
        key.SetValue("Publisher", Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company);
        key.SetValue("URLInfoAbout", Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(item => item.Key == "RepositoryUrl").Value!);
        key.SetValue("DisplayIcon", $"{config.WorkerPath},0");
        key.SetValue("InstallLocation", config.InstallDirectory);

        // Settings runs the first without admin rights; UserHop then asks to confirm and elevates. winget runs the
        // second, also without them; UserHop only elevates.
        key.SetValue("UninstallString", $"\"{config.WorkerPath}\" uninstall");
        key.SetValue("QuietUninstallString", $"\"{config.ProgramPath}\" uninstall --quiet");
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        key.SetValue("EstimatedSize", (int)(Directory.EnumerateFiles(config.InstallDirectory).Sum(file => new FileInfo(file).Length) / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static Assembly Assembly => typeof(UninstallEntry).Assembly;

    public static Version? ReadInstalledVersion()
    {
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
        return key?.GetValue("DisplayVersion") is string text && Version.TryParse(text, out var version) ? version : null;
    }

    public static void Delete() => Registry.LocalMachine.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
}
