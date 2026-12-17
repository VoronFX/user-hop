using System.ComponentModel;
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
        if (config is null)
        {
            output.WriteLine("UserHop isn't installed on this computer.");
            return false;
        }

        var caller = Account.Current;
        var elevated = Account.IsCurrentProcessElevated;
        var problems = new List<string>();

        output.WriteLine($"Installed in {config.InstallDirectory} (task mode).");
        CheckInstallFolder(config, problems);
        CheckOwnTask(config, caller, problems);
        if (Registry.LocalMachine.OpenSubKey(PasswordlessKeyPath)?.GetValue("DevicePasswordLessBuildVersion") is 2)
        {
            problems.Add("Windows Hello sign-in is required for Microsoft accounts on this PC, so their passwords may not work for switching. Turn off 'Only allow Windows Hello sign-in' in Settings > Accounts > Sign-in options.");
        }

        output.WriteLine();
        output.WriteLine("Users:");
        foreach (var sid in config.Users)
        {
            output.WriteLine($"  {DescribeUser(sid, caller, elevated, problems)}");
        }

        if (!elevated)
        {
            output.WriteLine();
            output.WriteLine("Run this from a terminal opened with 'Run as administrator' to also check the stored passwords.");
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

    private static string DescribeUser(SecurityIdentifier sid, Account caller, bool elevated, List<string> problems)
    {
        Account account;
        try
        {
            account = Account.FromSid(sid);
        }
        catch (UserHopException)
        {
            problems.Add($"The account {sid} no longer exists. Run 'userhop install' again with the current accounts.");
            return $"{sid}: deleted account";
        }

        var session = Sessions.FindSessionOf(account) is { } sessionId
            ? sessionId == Sessions.ConsoleSessionId ? "signed in, on screen" : "signed in"
            : "signed out";
        if (account.Sid == caller.Sid)
        {
            return $"{account.Name} (you): {session}";
        }

        var shortcut = File.Exists(Path.Combine(Shortcuts.StartMenuFolder, Shortcuts.FileName(account)))
            ? "shortcut in Start"
            : "no shortcut (run 'userhop setup')";
        return $"{account.Name}: {session}; {shortcut}; {DescribePassword(caller, account, elevated, problems)}";
    }

    private static string DescribePassword(Account caller, Account target, bool elevated, List<string> problems)
    {
        if (!elevated)
        {
            return "password not checked";
        }

        using var password = SecretStore.Read(caller.Sid, target.Sid);
        if (password is null)
        {
            return "no stored password (asked on the first switch)";
        }

        var error = Credentials.Validate(target, password);
        if (error == 0)
        {
            return "stored password works";
        }

        problems.Add($"Windows rejects the stored password of {target.Name}. The next switch asks for the current one, or run 'userhop password {target.Name}'.");
        return $"stored password rejected: {new Win32Exception(error).Message}";
    }

    private static void CheckInstallFolder(HopConfig config, List<string> problems)
    {
        foreach (var file in new[] { HopConfig.WorkerFileName, HopConfig.CliFileName })
        {
            if (!File.Exists(Path.Combine(config.InstallDirectory, file)))
            {
                problems.Add($"{file} is missing from {config.InstallDirectory}. Run 'userhop install' again.");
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

    private static void CheckOwnTask(HopConfig config, Account caller, List<string> problems)
    {
        var xml = TaskScheduler.Connect().GetTaskXml(TaskDefinition.FolderPath, TaskDefinition.TaskName(caller.Sid));
        if (xml is null)
        {
            problems.Add($"The UserHop task for {caller.Name} is missing. Run 'userhop install' again.");
        }
        else if (!xml.Contains(System.Security.SecurityElement.Escape(config.WorkerPath), StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"The UserHop task for {caller.Name} doesn't run {config.WorkerPath}. Run 'userhop install' again.");
        }
    }
}
