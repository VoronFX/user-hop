using System.ComponentModel;
using System.Diagnostics;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Runs UserHop.exe through the administrator prompt and waits for it. Always UserHop.exe: it needs no
// console, and ShellExecute has no "run as administrator" for .com files.
internal static class Elevation
{
    // The elevated run exits with this when the user cancelled there, for example by answering No.
    public const int CancelledExitCode = 3;

    // The exit code, or null if the prompt or the elevated run was cancelled.
    public static int? Run(string workerPath, string arguments)
    {
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(workerPath) { Arguments = arguments, UseShellExecute = true, Verb = "runas" })!;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return null;
        }
        catch (Win32Exception e)
        {
            throw new UserHopException($"Couldn't open the administrator prompt: {e.Message}", e);
        }

        using (process)
        {
            process.WaitForExit();
            return process.ExitCode == CancelledExitCode ? null : process.ExitCode;
        }
    }
}
