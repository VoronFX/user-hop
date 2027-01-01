using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace UserHop;

// From Clean on, each is worse than the one before.
internal enum CleanupResult
{
    Pending,
    Clean,

    // Nobody can sign in to the account, so it keeps its hops.
    Disabled,

    // Cleaned when the account next signs in.
    Waiting,

    // Everything but UserHop's icons on the account's taskbar.
    PinsLeft,
    Failed,
}

internal sealed record CleanedAccount(Account Account, CleanupResult Result);

// Uninstall's step that removes what hops put into accounts: shortcuts, their taskbar pins, icons, jump lists and
// hop records. Those belong to each account, so the elevated uninstall doesn't touch them itself (see
// Shortcuts.RequireUnelevated). A SYSTEM task runs "UserHop.exe remove-hops" as each account that has any, without
// administrator rights; AccountCleaner is its side. Both share a list of the accounts in UserHop's registry key,
// which only administrators can change. Accounts that aren't signed in are cleaned when they next sign in: the task
// then stays with the program, runs at each sign-in, and removes both when no account has anything left.
internal static class AccountCleanup
{
    public const string SystemVerb = "clean-accounts";
    public const string AllowLeftoversOption = "--allow-leftovers";
    public const string FinishVerb = "finish-uninstall";
    public const string AccountVerb = "remove-hops";
    public const string TaskName = "Uninstall";

    private const int MaxDaysToWait = 30;
    private const string DateFormat = "yyyy-MM-dd";
    private const string ListPath = HopConfig.KeyPath + @"\Cleanup";

    // The list's default value: pending until the task has gone through all accounts.
    private const string WholeTask = "";

    private static readonly TimeSpan s_startTimeout = TimeSpan.FromSeconds(5);

    public static TimeSpan AccountTimeout { get; } = TimeSpan.FromSeconds(60);

    // Without wait, accounts that aren't signed in are cleaned too, as far as that's possible, and the rest is left.
    public static IReadOnlyList<CleanedAccount> Run(HopConfig config, TaskScheduler scheduler, bool wait)
    {
        using var list = Registry.LocalMachine.CreateSubKey(ListPath);
        list.SetValue(WholeTask, (int)CleanupResult.Pending);

        // An account's first hop creates a task named after its SID. AccountCleaner adds the accounts that have only
        // other traces; these are listed here so they're named even if it can't run.
        foreach (var name in scheduler.ListTaskNames(TaskDefinition.FolderPath).Where(name => SidText.TryParse(name, out _)))
        {
            list.SetValue(name, (int)CleanupResult.Pending);
        }

        try
        {
            RunTask(config, scheduler, list, wait);
        }
        catch (Exception e) when (e is UserHopException or COMException or IOException or UnauthorizedAccessException)
        {
            // Uninstall goes on, and names the accounts that weren't cleaned.
            AuditLog.Warning(AuditEvent.CleanupIncomplete, $"Uninstall couldn't remove every account's hops: {e.Message}");
        }

        var accounts =
            from name in list.GetValueNames()
            let account = SidText.TryParse(name, out var sid) ? Account.TryFromSid(sid) : null
            where account is not null
            let result = Read(list, name)
            orderby account.Name
            select new CleanedAccount(account, result == CleanupResult.Pending ? CleanupResult.Failed : result);
        return [.. accounts];
    }

    // Returns false if the task can't be created, so nobody would clean the accounts later.
    public static bool TryWait(HopConfig config, TaskScheduler scheduler)
    {
        var lastDay = DateOnly.FromDateTime(DateTime.Today).AddDays(MaxDaysToWait);
        try
        {
            scheduler.RegisterAsSystem(TaskDefinition.FolderName, TaskName, TaskDefinition.FinishXml(config.ProgramPath, lastDay), TaskDefinition.CleanupSddl);
            return true;
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException)
        {
            AuditLog.Warning(AuditEvent.CleanupIncomplete, $"Uninstall couldn't create the task that cleans accounts when they sign in: {e.Message}");
            return false;
        }
    }

    public static bool IsWaiting(TaskScheduler scheduler) => scheduler.ListTaskNames(TaskDefinition.FolderPath).Contains(TaskName);

    // Before installing or uninstalling again. The task would remove a new installation's program; a run of it that
    // takes too long to wait for doesn't, once the task is gone.
    public static void StopWaiting(TaskScheduler scheduler)
    {
        if (!IsWaiting(scheduler))
        {
            return;
        }

        var waited = Stopwatch.StartNew();
        while (scheduler.IsRunning(TaskDefinition.FolderPath, TaskName) && waited.Elapsed < AccountTimeout)
        {
            Thread.Sleep(50);
        }

        scheduler.DeleteTask(TaskDefinition.FolderPath, TaskName);
    }

    public static string FormatDate(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static bool TryParseDate(string text, out DateOnly date) =>
        DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static IReadOnlyList<SecurityIdentifier> ListPending()
    {
        using var list = Registry.LocalMachine.OpenSubKey(ListPath);
        return [.. (list?.GetValueNames() ?? [])
            .Where(name => Read(list!, name) == CleanupResult.Pending)
            .Select(name => SidText.TryParse(name, out var sid) ? sid : null)
            .OfType<SecurityIdentifier>()];
    }

    public static void Report(SecurityIdentifier account, CleanupResult result)
    {
        using var list = Registry.LocalMachine.OpenSubKey(ListPath, writable: true);
        list?.SetValue(account.Value, (int)result);
    }

    public static void ReportEnd()
    {
        using var list = Registry.LocalMachine.OpenSubKey(ListPath, writable: true);
        list?.SetValue(WholeTask, (int)CleanupResult.Clean);
    }

    public static IEnumerable<string> Describe(IReadOnlyList<CleanedAccount> accounts)
    {
        if (NamesOf(CleanupResult.Clean, CleanupResult.PinsLeft) is { } cleaned)
        {
            yield return $"Removed the hops and shortcuts from these accounts: {cleaned}.";
        }

        if (NamesOf(CleanupResult.Waiting) is { } waiting)
        {
            yield return $"These accounts are cleaned when they next sign in: {waiting}. Until all have, or for {MaxDaysToWait} days, UserHop.exe and one scheduled task stay on this PC. To remove those now, even if some shortcuts stay, run as administrator:";
            yield return $"  \"{new HopConfig(HopConfig.DefaultInstallDirectory).ProgramPath}\" uninstall {AllowLeftoversOption}";
        }

        if (NamesOf(CleanupResult.Disabled) is { } disabled)
        {
            yield return $"These accounts are disabled and keep their hops and shortcuts: {disabled}.";
        }

        if (NamesOf(CleanupResult.PinsLeft) is { } pinned)
        {
            yield return $"Still pinned to the taskbar of {pinned}, because Windows unpins only for accounts that are signed in. Unpin it there.";
        }

        if (NamesOf(CleanupResult.Failed) is { } failed)
        {
            yield return $"Couldn't remove the hops from these accounts: {failed}. The Application event log says why. Delete the shortcuts there, in Start > UserHop and on the desktop.";
        }

        string? NamesOf(params CleanupResult[] results)
        {
            var names = accounts.Where(account => results.Contains(account.Result)).Select(account => account.Account.Name).ToList();
            return names.Count switch
            {
                0 => null,
                1 => names[0],
                _ => $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}",
            };
        }
    }

    private static void RunTask(HopConfig config, TaskScheduler scheduler, RegistryKey list, bool wait)
    {
        // The task runs the installed program.
        var program = FileVersionInfo.GetVersionInfo(config.WorkerPath);
        if (AppVersion.Classify(AppVersion.Current, new Version(program.FileMajorPart, program.FileMinorPart, program.FileBuildPart)) != InstallKind.Reinstall)
        {
            throw new UserHopException("The installed UserHop is another version, which may not know this step.");
        }

        scheduler.RegisterAsSystem(TaskDefinition.FolderName, TaskName, TaskDefinition.CleanupXml(config.WorkerPath, wait), TaskDefinition.CleanupSddl);
        scheduler.Run(TaskDefinition.FolderPath, TaskName, string.Empty);
        WaitForTask(scheduler, list);
    }

    // Until the task has ended, so its program is no longer in use and can be deleted.
    private static void WaitForTask(TaskScheduler scheduler, RegistryKey list)
    {
        var sinceProgress = Stopwatch.StartNew();
        var finished = 0;
        while (true)
        {
            var nowFinished = list.GetValueNames().Count(name => Read(list, name) != CleanupResult.Pending);
            if (nowFinished > finished)
            {
                finished = nowFinished;
                sinceProgress.Restart();
            }

            var running = scheduler.IsRunning(TaskDefinition.FolderPath, TaskName);
            if (!running && Read(list, WholeTask) != CleanupResult.Pending)
            {
                return;
            }

            // A task that was just started may not count as running yet.
            if ((!running && sinceProgress.Elapsed > s_startTimeout) || sinceProgress.Elapsed > AccountTimeout + s_startTimeout)
            {
                throw new UserHopException("The cleanup task didn't finish.");
            }

            Thread.Sleep(50);
        }
    }

    private static CleanupResult Read(RegistryKey list, string name) => list.GetValue(name) is int result ? (CleanupResult)result : CleanupResult.Failed;
}
