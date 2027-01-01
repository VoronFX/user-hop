using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static class Installer
{
    // Set by the integration tests to install the windowed copy on Windows that doesn't need it.
    private const string TestWindowedCopyVariable = "USERHOP_TEST_WINDOWED_COPY";

    private static readonly string[] s_files = [HopConfig.ProgramFileName, HopConfig.WindowedCopyFileName, AutoSignIn.ProviderFileName];

    public static InstallKind Classify() =>
        AppVersion.Classify(AppVersion.Current, HopConfig.Load() is null ? null : UninstallEntry.ReadInstalledVersion());

    public static void Install(bool addToPath, InstallSource source, TextWriter output)
    {
        RequireElevation();
        if (Classify() == InstallKind.Downgrade)
        {
            throw new UserHopException(
                $"UserHop {AppVersion.Format(UninstallEntry.ReadInstalledVersion()!)} is installed, newer than this copy ({AppVersion.Text}). To go back, uninstall it first.");
        }

        var installDirectory = HopConfig.DefaultInstallDirectory;
        CopyFiles(installDirectory, source);
        output.WriteLine($"Installed UserHop {AppVersion.Text} to {installDirectory}.");
        if (addToPath && PathVariable.AddToMachine(installDirectory))
        {
            output.WriteLine("Added it to PATH; 'userhop' works in terminals opened from now on.");
        }

        var config = new HopConfig(installDirectory);
        config.Save();
        SecretStore.EnsureCreated();
        AuditLog.Register();
        Shortcuts.CreateAppShortcut(config);
        UninstallEntry.Write(config);

        output.WriteLine();
        output.WriteLine("Next, each person who wants to switch accounts opens UserHop from Start in their own account, or runs:");
        output.WriteLine("  userhop add <user>");
        output.WriteLine("Either way, it creates a shortcut and asks for that user's password once.");
    }

    public static void Uninstall(TextWriter output)
    {
        RequireElevation();

        // Windows doesn't delete a folder some program is in.
        Environment.CurrentDirectory = Environment.SystemDirectory;
        var config = HopConfig.Load();
        var scheduler = TaskScheduler.Connect();
        foreach (var task in scheduler.ListTaskNames(TaskDefinition.FolderPath))
        {
            scheduler.DeleteTask(TaskDefinition.FolderPath, task);
        }

        scheduler.DeleteFolder(TaskDefinition.FolderName);
        AutoSignIn.Unregister();
        HopConfig.Delete();
        UninstallEntry.Delete();
        AuditLog.Unregister();
        Shortcuts.RemoveAppShortcut();
        output.WriteLine("Removed the scheduled tasks, settings and saved passwords.");

        var installDirectory = config?.InstallDirectory ?? HopConfig.DefaultInstallDirectory;
        if (PathVariable.RemoveFromMachine(installDirectory))
        {
            output.WriteLine($"Removed {installDirectory} from PATH.");
        }

        if (RemoveFiles(installDirectory))
        {
            output.WriteLine($"{installDirectory} will be deleted at the next restart, because a program is still using it.");
        }
        else
        {
            output.WriteLine($"Deleted {installDirectory}.");
        }

        // The UserHop window removes the current account's hops afterwards, unelevated; see Hops.RemoveAll.
        output.WriteLine("Hop shortcuts stay in each account's Start > UserHop; delete them there. Uninstalling from the UserHop window removes your own.");
    }

    private static void RequireElevation()
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("This command changes system settings. Run it from a terminal opened with 'Run as administrator'.");
        }
    }

    // An installation that has the windowed copy keeps it, even after Windows is updated: shortcuts and
    // tasks run it.
    private static void CopyFiles(string installDirectory, InstallSource source)
    {
        if (SamePath(Path.GetDirectoryName(source.ProgramPath)!, installDirectory))
        {
            return;
        }

        var config = new HopConfig(installDirectory);
        var withWindowedCopy = HopConfig.WindowsNeedsWindowedCopy
            || File.Exists(config.WindowedCopyPath)
            || Environment.GetEnvironmentVariable(TestWindowedCopyVariable) == "1";
        if (withWindowedCopy && source.OpenWindowedCopy is null)
        {
            throw new UserHopException($"This copy of UserHop lacks {HopConfig.WindowedCopyFileName}, which this installation runs. Download UserHop from its Releases page.");
        }

        // The windowed copy first, since shortcuts and tasks run it: if writing UserHop.exe then fails,
        // they already run the new version.
        _ = Directory.CreateDirectory(installDirectory);
        if (withWindowedCopy)
        {
            Replace(config.WindowedCopyPath, destination =>
            {
                using var input = source.OpenWindowedCopy!();
                using var output = File.Create(destination);
                input.CopyTo(output);
            });
        }

        // LogonUI may have the DLL loaded; Replace moves it aside like a running exe.
        if (source.OpenSignInProvider is not null)
        {
            Replace(config.SignInProviderPath, destination =>
            {
                using var input = source.OpenSignInProvider();
                using var output = File.Create(destination);
                input.CopyTo(output);
            });
        }

        Replace(config.ProgramPath, destination => File.Copy(source.ProgramPath, destination));
    }

    // A running exe can't be overwritten or deleted, but it can be renamed: the old file moves aside
    // while the new one is written.
    private static void Replace(string destination, Action<string> write)
    {
        if (!File.Exists(destination))
        {
            write(destination);
            return;
        }

        var aside = $"{destination}.{Guid.NewGuid():N}.old";
        File.Move(destination, aside);
        try
        {
            write(destination);
        }
        catch
        {
            // Over whatever part of the new file was copied.
            File.Move(aside, destination, overwrite: true);
            throw;
        }

        _ = DeleteOrMoveAway(aside);
    }

    // A program in use can't be deleted, but it can be moved, so it leaves the folder now and is deleted at the next
    // restart. It waits in Windows' own Temp folder: in a user's, an unelevated program could swap it for a link
    // before then. Returns false if it stays in the folder until the restart.
    private static bool DeleteOrMoveAway(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Under a name of its own: deletion at restart goes by path, and a reinstall before then
            // would put a new file at the old one's.
            var name = $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.old";
            var inTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", name);
            var inFolder = Path.Combine(Path.GetDirectoryName(path)!, name);

            // Temp may be missing or on another drive. Open without delete sharing, by a virus scanner for example, the
            // file can't even be renamed: by path is the best left.
            var moved = MoveFileEx(path, inTemp, 0);
            _ = MoveFileEx(moved ? inTemp : MoveFileEx(path, inFolder, 0) ? inFolder : path, null, MoveFileDelayUntilReboot);
            return moved;
        }
    }

    // Returns true if deletion had to be postponed to the next restart.
    private static bool RemoveFiles(string installDirectory)
    {
        var postponed = false;
        var leftovers = Directory.Exists(installDirectory) ? Directory.EnumerateFiles(installDirectory, "*.old") : [];
        foreach (var path in s_files.Select(file => Path.Combine(installDirectory, file)).Where(File.Exists).Concat(leftovers).ToList())
        {
            postponed |= !DeleteOrMoveAway(path);
        }

        if (!postponed && Directory.Exists(installDirectory) && !Directory.EnumerateFileSystemEntries(installDirectory).Any())
        {
            try
            {
                Directory.Delete(installDirectory);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The working folder of some account's UserHop.
                postponed = true;
            }
        }

        // Windows removes the folder at restart only if it's empty then, so a reinstall before that keeps it.
        if (postponed)
        {
            _ = MoveFileEx(installDirectory, null, MoveFileDelayUntilReboot);
        }

        return postponed;
    }

    public static bool SamePath(string first, string second) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            StringComparison.OrdinalIgnoreCase);
}
