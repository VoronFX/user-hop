using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// Starts a program from an elevated process as the same user without administrator rights: with the
// token of the desktop's Explorer, which runs as that user, unelevated.
internal static unsafe partial class UnelevatedProcess
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenAssignPrimary = 0x1;
    private const uint TokenDuplicate = 0x2;
    private const uint TokenQuery = 0x8;
    private const uint TokenAdjustDefault = 0x80;
    private const uint TokenAdjustSessionId = 0x100;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const int TokenElevation = 20;
    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateUnicodeEnvironment = 0x400;

    // False if there's no Explorer to borrow the rights of: none runs, or another account's does, or it
    // runs elevated. The process is null if it already finished.
    public static bool TryStart(string application, string arguments, out Process? process)
    {
        process = null;
        var shell = GetShellWindow();
        if (shell == 0 || GetWindowThreadProcessId(shell, out var shellProcessId) == 0)
        {
            return false;
        }

        var shellProcess = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, shellProcessId);
        if (shellProcess == 0)
        {
            return false;
        }

        try
        {
            if (!OpenProcessToken(shellProcess, TokenDuplicate | TokenQuery, out var shellToken))
            {
                return false;
            }

            try
            {
                using (var shellIdentity = new WindowsIdentity(shellToken))
                using (var current = WindowsIdentity.GetCurrent())
                {
                    if (shellIdentity.User != current.User
                        || !GetTokenInformation(shellToken, TokenElevation, out var elevated, sizeof(int), out _)
                        || elevated != 0)
                    {
                        return false;
                    }
                }

                process = Start(shellToken, application, arguments);
                return true;
            }
            finally
            {
                _ = CloseHandle(shellToken);
            }
        }
        finally
        {
            _ = CloseHandle(shellProcess);
        }
    }

    private static Process? Start(nint shellToken, string application, string arguments)
    {
        if (!DuplicateTokenEx(shellToken, TokenAssignPrimary | TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAdjustSessionId, 0, SecurityImpersonation, TokenPrimary, out var token))
        {
            throw new Win32Exception();
        }

        nint environment = 0;
        try
        {
            if (!CreateEnvironmentBlock(out environment, token, inherit: false))
            {
                throw new Win32Exception();
            }

            var startup = new StartupInfo { Size = sizeof(StartupInfo) };
            var commandLine = $"\"{application}\" {arguments}\0".ToCharArray();
            ProcessInformation started;
            fixed (char* line = commandLine)
            {
                if (!CreateProcessWithToken(token, 0, application, line, CreateNoWindow | CreateUnicodeEnvironment, environment, null, &startup, &started))
                {
                    throw new Win32Exception();
                }
            }

            try
            {
                var process = Process.GetProcessById(started.ProcessId);
                _ = process.Handle;
                return process;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                return null;
            }
            finally
            {
                _ = CloseHandle(started.Thread);
                _ = CloseHandle(started.Process);
            }
        }
        finally
        {
            if (environment != 0)
            {
                _ = DestroyEnvironmentBlock(environment);
            }

            _ = CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public char* Reserved;
        public char* Desktop;
        public char* Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateTokenEx(nint token, uint access, nint attributes, int impersonationLevel, int tokenType, out nint newToken);

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateEnvironmentBlock(out nint environment, nint token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyEnvironmentBlock(nint environment);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessWithTokenW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessWithToken(nint token, uint logonFlags, string application, char* commandLine, uint creationFlags, nint environment, string? currentDirectory, StartupInfo* startupInfo, ProcessInformation* processInformation);
}
