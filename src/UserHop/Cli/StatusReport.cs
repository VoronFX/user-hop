using System.ComponentModel;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace UserHop;

internal static class StatusReport
{
    private const string PasswordlessKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device";

    private const FileSystemRights WriteRights = FileSystemRights.WriteData | FileSystemRights.AppendData
        | FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes | FileSystemRights.Delete
        | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    private static readonly SecurityIdentifier[] s_trustedWriters =
    [
        new(WellKnownSidType.BuiltinAdministratorsSid, null),
        new(WellKnownSidType.LocalSystemSid, null),
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"),
    ];

    // Returns false if something needs fixing.
    public static bool Write(TextWriter output)
    {
        var config = HopConfig.Load();
        var caller = Account.Current;
        var elevated = Account.IsCurrentProcessElevated;
        if (config is null)
        {
            output.WriteLine("UserHop isn't installed on this computer.");
            if (elevated)
            {
                var saved = SecretStore.ListTargets(caller.Sid).Select(sid => Account.TryFromSid(sid)?.Name ?? sid.Value).ToList();
                output.WriteLine(saved.Count == 0
                    ? "You have no saved passwords."
                    : $"Your saved passwords, for switching as administrator: {string.Join(", ", saved)}.");
            }

            return false;
        }

        var problems = new List<string>();

        var installedVersion = UninstallEntry.ReadInstalledVersion() is { } version ? $" {AppVersion.Format(version)}" : "";
        output.WriteLine($"UserHop{installedVersion} is installed in {config.InstallDirectory}.");
        CheckInstallFolder(config, problems);
        var taskKind = CheckOwnTask(config, caller, problems);
        if (taskKind is { } kind)
        {
            output.WriteLine(kind == TaskKind.System ? "Your hop task runs as SYSTEM." : "Your hop task runs as you, elevated.");
        }

        if (AutoSignIn.IsOn)
        {
            output.WriteLine("Automatic sign-in is on.");
            if (!File.Exists(config.SignInProviderPath))
            {
                problems.Add($"Automatic sign-in is on, but {config.SignInProviderPath} is missing. An admin can fix it by installing UserHop again.");
            }
        }
        else
        {
            output.WriteLine("Automatic sign-in is off; an admin can turn it on with 'userhop sign-in on'.");
        }

        using var passwordless = Registry.LocalMachine.OpenSubKey(PasswordlessKeyPath);
        if (passwordless?.GetValue("DevicePasswordLessBuildVersion") is 2)
        {
            problems.Add("Windows Hello sign-in is required for Microsoft accounts on this PC, so their passwords may not work for switching. Turn off 'Only allow Windows Hello sign-in' in Settings > Accounts > Sign-in options.");
        }

        foreach (var hookKind in new[] { HookKind.PreHop, HookKind.PostHop })
        {
            if (HopRecords.GetHook(null, hookKind) is { } command)
            {
                output.WriteLine($"{hookKind} command for every hop: {command}");
            }
        }

        output.WriteLine();
        output.WriteLine("Your hops:");
        var stored = elevated ? SecretStore.ListTargets(caller.Sid) : [];
        var targets = HopRecords.List().Union(stored).ToList();
        if (targets.Count == 0)
        {
            output.WriteLine("  None yet. Set one up with 'userhop add <user>'.");
        }
        else if (taskKind is null)
        {
            problems.Add("Your hop task is missing, for example after UserHop was reinstalled, so your hops can't switch. Run 'userhop add <user>' for one of them to recreate it.");
        }

        var passwordCheck = !elevated ? PasswordCheck.None : taskKind == TaskKind.User ? PasswordCheck.Validate : PasswordCheck.StoredForSystem;
        foreach (var target in targets)
        {
            output.WriteLine($"  {DescribeHop(caller, target, elevated, passwordCheck, stored.Contains(target), problems)}");
        }

        if (!elevated && targets.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Run this from a terminal opened with 'Run as administrator' to also check the saved passwords.");
        }

        if (elevated && targets.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Run this without administrator rights to also see the hotkeys.");
        }

        output.WriteLine();
        if (problems.Count == 0)
        {
            output.WriteLine("No problems found.");
            return true;
        }

        output.WriteLine("Problems:");
        foreach (var problem in problems)
        {
            output.WriteLine($"  - {problem}");
        }

        return false;
    }

    private enum PasswordCheck
    {
        None,
        Validate,

        // Passwords stored by a SYSTEM task are encrypted for SYSTEM; this process can't decrypt them.
        StoredForSystem,
    }

    private static string DescribeHop(Account caller, SecurityIdentifier sid, bool elevated, PasswordCheck passwordCheck, bool isStored, List<string> problems)
    {
        Account target;
        try
        {
            target = Account.FromSid(sid);
        }
        catch (UserHopException)
        {
            problems.Add($"A hop goes to an account that no longer exists ({sid}). Remove it with 'userhop remove {sid}'.");
            return $"{sid}: deleted account";
        }

        var session = Sessions.FindSessionOf(target) is { } sessionId
            ? sessionId == Sessions.ConsoleSessionId ? "signed in, on screen" : "signed in"
            : "signed out";
        var shortcut = Shortcuts.Exists(target.Sid)
            ? "shortcut in Start"
            : $"no shortcut (run 'userhop add {target.Name}')";
        var parts = new List<string> { session, shortcut };
        // Elevated, this process shouldn't parse shortcut files that any program running as the user can write.
        if (!elevated && Shortcuts.GetHotkey(target.Sid) is { } hotkey)
        {
            parts.Add($"hotkey {hotkey}");
        }

        foreach (var kind in new[] { HookKind.PreHop, HookKind.PostHop })
        {
            if (HopRecords.GetHook(target.Sid, kind) is { } command)
            {
                parts.Add($"{kind}: {command}");
            }
        }

        if (passwordCheck != PasswordCheck.None)
        {
            parts.Add(!isStored ? "no saved password (asked on the next switch)"
                : passwordCheck == PasswordCheck.Validate ? DescribePassword(caller, target, problems)
                : "password saved for SYSTEM, checked on the next switch");
        }

        return $"{target.Name}: {string.Join("; ", parts)}";
    }

    private static string DescribePassword(Account caller, Account target, List<string> problems)
    {
        using var password = SecretStore.Read(caller.Sid, target.Sid);
        if (password is null)
        {
            problems.Add($"The saved password of {target.Name} can no longer be decrypted. Run 'userhop password {target.Name}'.");
            return "saved password unreadable";
        }

        var error = Credentials.Validate(target, password);
        if (error == 0)
        {
            return "saved password works";
        }

        problems.Add($"Windows rejects the saved password of {target.Name}. The next switch asks for the current one, or run 'userhop password {target.Name}'.");
        return $"saved password rejected: {new Win32Exception(error).Message}";
    }

    private static void CheckInstallFolder(HopConfig config, List<string> problems)
    {
        foreach (var path in HopConfig.WindowsNeedsWindowedCopy ? [config.ProgramPath, config.WindowedCopyPath] : new[] { config.ProgramPath })
        {
            if (!File.Exists(path))
            {
                problems.Add($"{Path.GetFileName(path)} is missing from {config.InstallDirectory}. Run 'userhop install' again.");
            }
        }

        if (!Directory.Exists(config.InstallDirectory))
        {
            return;
        }

        var security = new DirectoryInfo(config.InstallDirectory).GetAccessControl();
        var writers = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow
                && (rule.FileSystemRights & WriteRights) != 0
                && !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                && !s_trustedWriters.Contains(rule.IdentityReference))
            .Select(rule => rule.IdentityReference.Value)
            .Distinct()
            .ToList();
        if (writers.Count > 0)
        {
            problems.Add($"Non-admin accounts can change {config.InstallDirectory} ({string.Join(", ", writers)}), so they could get admin rights through UserHop. Reinstall into Program Files.");
        }
    }

    // Returns null if the caller has no task yet, which is normal before their first 'add'.
    private static TaskKind? CheckOwnTask(HopConfig config, Account caller, List<string> problems)
    {
        var xml = TaskScheduler.Connect().GetTaskXml(TaskDefinition.FolderPath, TaskDefinition.TaskName(caller.Sid));
        if (xml is null)
        {
            return null;
        }

        if (!xml.Contains(SecurityElement.Escape(config.WorkerPath), StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"Your UserHop task doesn't run {config.WorkerPath}. An admin can fix it with 'userhop uninstall' and 'userhop install'; then add your hops again.");
        }

        return HopTask.KindFromXml(xml);
    }
}
