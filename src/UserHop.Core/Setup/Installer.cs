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
            output.WriteLine($"{installDirectory} will be deleted at the next restart, because a program in it is still running.");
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
    // and is deleted now, or at the next restart if some account still runs it.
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

        _ = DeleteNowOrAtRestart(aside);
    }

    // Returns true if the file is in use and was scheduled for deletion at the next restart.
    private static bool DeleteNowOrAtRestart(string path)
    {
        try
        {
            File.Delete(path);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Under a name of its own: deletion at restart goes by path, and a reinstall before then
            // would put a new file at the old one's.
            var aside = path.EndsWith(".old", StringComparison.OrdinalIgnoreCase) ? path : $"{path}.{Guid.NewGuid():N}.old";
            try
            {
                if (aside != path)
                {
                    File.Move(path, aside);
                }
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                // Open without delete sharing, by a virus scanner for example: by path is the best left.
                aside = path;
            }

            _ = MoveFileEx(aside, null, MoveFileDelayUntilReboot);
            return true;
        }
    }

    // Returns true if deletion had to be postponed to the next restart.
    private static bool RemoveFiles(string installDirectory)
    {
        var postponed = false;
        var leftovers = Directory.Exists(installDirectory) ? Directory.EnumerateFiles(installDirectory, "*.old") : [];
        foreach (var path in s_files.Select(file => Path.Combine(installDirectory, file)).Where(File.Exists).Concat(leftovers).ToList())
        {
            postponed |= DeleteNowOrAtRestart(path);
        }

        if (!Directory.Exists(installDirectory))
        {
            return postponed;
        }

        // Windows removes the folder at restart only if it's empty then, so a reinstall before that keeps it.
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

    public static bool SamePath(string first, string second) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            StringComparison.OrdinalIgnoreCase);
}
