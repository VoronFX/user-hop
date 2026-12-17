using Microsoft.Win32;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Edits the machine PATH in the registry directly, keeping its REG_EXPAND_SZ type.
// Environment.SetEnvironmentVariable would rewrite it as REG_SZ and break entries such as
// %SystemRoot%\system32.
internal static class PathVariable
{
    private const string KeyPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string ValueName = "Path";

    public static bool AddToMachine(string directory) => UpdateMachine(path => WithEntry(path, directory));

    public static bool RemoveFromMachine(string directory) => UpdateMachine(path => WithoutEntry(path, directory));

    public static string WithEntry(string path, string directory) =>
        path.Split(';').Any(entry => IsSameDirectory(entry, directory))
            ? path
            : string.IsNullOrEmpty(path) ? directory : $"{path.TrimEnd(';')};{directory}";

    public static string WithoutEntry(string path, string directory) =>
        string.Join(';', path.Split(';').Where(entry => !IsSameDirectory(entry, directory)));

    private static bool IsSameDirectory(string entry, string directory) =>
        string.Equals(entry.Trim().TrimEnd('\\'), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // Returns true if PATH changed.
    private static bool UpdateMachine(Func<string, string> update)
    {
        using var key = Registry.LocalMachine.OpenSubKey(KeyPath, writable: true)
            ?? throw new UserHopException("The system environment settings are missing from the registry.");
        var kind = key.GetValueNames().Contains(ValueName, StringComparer.OrdinalIgnoreCase)
            ? key.GetValueKind(ValueName)
            : RegistryValueKind.ExpandString;
        var current = key.GetValue(ValueName, string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
        var updated = update(current);
        if (updated == current)
        {
            return false;
        }

        key.SetValue(ValueName, updated, kind == RegistryValueKind.String ? RegistryValueKind.String : RegistryValueKind.ExpandString);
        _ = SendMessageTimeout(HwndBroadcast, WmSettingChange, 0, "Environment", SmtoAbortIfHung, 5000, out _);
        return true;
    }
}
