using System.ComponentModel;
using System.Diagnostics;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// The caller's own scheduled task, created the first time they add a hop.
internal static class HopTask
{
    public const string RegisterVerb = "register-task";

    public static bool Exists(Account user) =>
        TaskScheduler.Connect().GetTaskXml(TaskDefinition.FolderPath, TaskDefinition.TaskName(user.Sid)) is not null;

    // Only admin accounts can hop: a standard account's "highest privileges" task runs without
    // admin rights, and switching sessions needs them.
    public static void EnsureRegistered(Account caller, HopConfig config, TextWriter output)
    {
        if (Exists(caller))
        {
            return;
        }

        if (!Account.GetLocalAdministrators().Contains(caller.Sid))
        {
            throw new UserHopException("Only administrator accounts can hop. Ask an admin to set up the hop from their account instead.");
        }

        output.WriteLine("Setting up UserHop for your account; approve the administrator prompt once.");
        Process process;
        try
        {
            // ShellExecute has no "run as administrator" verb for .com files, so elevate UserHop.exe.
            process = Process.Start(new ProcessStartInfo(config.WorkerPath)
            {
                Arguments = $"{RegisterVerb} {caller.Sid.Value}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            })!;
        }
        catch (Win32Exception e)
        {
            throw new UserHopException(
                e.NativeErrorCode == ErrorCancelled
                    ? "Setup was cancelled at the administrator prompt."
                    : $"Couldn't open the administrator prompt: {e.Message}",
                e);
        }

        using (process)
        {
            process.WaitForExit();
            if (process.ExitCode != 0 || !Exists(caller))
            {
                throw new UserHopException("Couldn't create your UserHop task. Try again, or run 'userhop status' to check the installation.");
            }
        }
    }

    // Runs elevated. Registers the task only for the account that approved the prompt, so another
    // admin's credentials can't create a task for someone else.
    public static void RegisterForCurrentUser(string expectedSid)
    {
        if (!Account.IsCurrentProcessElevated)
        {
            throw new UserHopException("This command must run elevated.");
        }

        var user = Account.Current;
        if (user.Sid.Value != expectedSid)
        {
            throw new UserHopException("The administrator prompt was approved by a different account.");
        }

        var config = HopConfig.LoadInstalled();
        TaskScheduler.Connect().Register(
            TaskDefinition.FolderName,
            TaskDefinition.TaskName(user.Sid),
            TaskDefinition.Xml(user, config.WorkerPath),
            user,
            TaskDefinition.Sddl(user.Sid));
    }
}
