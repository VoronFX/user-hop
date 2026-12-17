using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static class Installer
{
    private static readonly string[] s_files = [HopConfig.WorkerFileName, HopConfig.CliFileName];

    public static void Install(IReadOnlyList<string> userNames, bool addToPath, TextWriter output)
    {
        RequireElevation();
        var users = userNames.Select(Account.Resolve).DistinctBy(user => user.Sid).ToList();
        if (users.Count < 2)
        {
            throw new UserHopException("Name at least two different accounts.");
        }

        var administrators = Account.GetLocalAdministrators();
        var notAdministrators = users.Where(user => !administrators.Contains(user.Sid)).ToList();
        if (notAdministrators.Count > 0)
        {
            throw new UserHopException(
                $"Task mode needs every account to be a direct member of the local Administrators group. Not members: {string.Join(", ", notAdministrators)}.");
        }

        var installDirectory = HopConfig.DefaultInstallDirectory;
        CopyFiles(installDirectory);
        output.WriteLine($"Installed to {installDirectory}.");
        if (addToPath && PathVariable.AddToMachine(installDirectory))
        {
            output.WriteLine("Added it to PATH; 'userhop' works in terminals opened from now on.");
        }

        var previous = HopConfig.Load();
        var config = new HopConfig([.. users.Select(user => user.Sid)], installDirectory);
        config.Save();
        SecretStore.EnsureCreated();
        AuditLog.Register();

        var scheduler = TaskScheduler.Connect();
        foreach (var user in users)
        {
            scheduler.Register(
                TaskDefinition.FolderName,
                TaskDefinition.TaskName(user.Sid),
                TaskDefinition.Xml(user, config.WorkerPath),
                user,
                TaskDefinition.Sddl(user.Sid));
            output.WriteLine($"Set up {user.QualifiedName}.");
        }

        foreach (var removed in previous?.Users.Except(config.Users) ?? [])
        {
            scheduler.DeleteTask(TaskDefinition.FolderPath, TaskDefinition.TaskName(removed));
            SecretStore.DeleteOwnedBy(removed);
            output.WriteLine($"Removed {removed}, which is no longer listed.");
        }

        output.WriteLine();
        Setup.Run(onDesktop: false, output);
        output.WriteLine();
        output.WriteLine("Each other user: sign in and run 'userhop setup' once to get your shortcuts.");
        output.WriteLine("The first switch to each user asks for that user's password once.");
    }

    public static void Uninstall(TextWriter output)
    {
        RequireElevation();
        var config = HopConfig.Load();
        var scheduler = TaskScheduler.Connect();
        foreach (var user in config?.Users ?? [])
        {
            scheduler.DeleteTask(TaskDefinition.FolderPath, TaskDefinition.TaskName(user));
        }

        scheduler.DeleteFolder(TaskDefinition.FolderName);
        HopConfig.Delete();
        AuditLog.Unregister();
        Shortcuts.RemoveRecorded();
        output.WriteLine("Removed the scheduled tasks, settings, stored passwords and your shortcuts.");
        output.WriteLine("Other users can delete their shortcuts from Start > UserHop.");

        var installDirectory = config?.InstallDirectory ?? HopConfig.DefaultInstallDirectory;
        if (PathVariable.RemoveFromMachine(installDirectory))
        {
            output.WriteLine($"Removed {installDirectory} from PATH.");
        }

        if (RemoveFiles(installDirectory))
        {
            output.WriteLine($"{installDirectory} will be deleted at the next restart, because this program runs from it.");
        }
        else
        {
            output.WriteLine($"Deleted {installDirectory}.");
        }
    }

    private static void RequireElevation()
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("This command changes system settings. Run it from a terminal opened with 'Run as administrator'.");
        }
    }

    private static void CopyFiles(string installDirectory)
    {
        var sourceDirectory = AppContext.BaseDirectory;
        if (SamePath(sourceDirectory, installDirectory))
        {
            return;
        }

        var sources = s_files.Select(file => Path.Combine(sourceDirectory, file)).ToList();
        var missing = sources.Where(source => !File.Exists(source)).Select(Path.GetFileName).ToList();
        if (missing.Count > 0)
        {
            throw new UserHopException($"{string.Join(" and ", missing)} must be next to this program. Run install from the extracted release folder.");
        }

        _ = Directory.CreateDirectory(installDirectory);
        foreach (var source in sources)
        {
            File.Copy(source, Path.Combine(installDirectory, Path.GetFileName(source)), overwrite: true);
        }
    }

    // Returns true if deletion had to be postponed to the next restart.
    private static bool RemoveFiles(string installDirectory)
    {
        var postponed = false;
        foreach (var path in s_files.Select(file => Path.Combine(installDirectory, file)).Where(File.Exists))
        {
            if (SamePath(path, Environment.ProcessPath!))
            {
                _ = MoveFileEx(path, null, MoveFileDelayUntilReboot);
                postponed = true;
            }
            else
            {
                File.Delete(path);
            }
        }

        if (!Directory.Exists(installDirectory))
        {
            return postponed;
        }

        if (postponed)
        {
            _ = MoveFileEx(installDirectory, null, MoveFileDelayUntilReboot);
        }
        else if (!Directory.EnumerateFileSystemEntries(installDirectory).Any())
        {
            Directory.Delete(installDirectory);
        }

        return postponed;
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            StringComparison.OrdinalIgnoreCase);
}
