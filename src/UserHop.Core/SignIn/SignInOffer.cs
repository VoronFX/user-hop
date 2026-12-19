using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal enum SignInOutcome
{
    SignedIn,

    // The provider handed the credentials to Windows, but no session of the target's appeared.
    NotSignedIn,

    // The sign-in screen didn't use them in time: the provider may be excluded by policy, Ctrl+Alt+Del
    // required first, or the provider refused them.
    NotTaken,

    // The target signed in some other way meanwhile, so the credentials weren't sent.
    AlreadySignedIn,

    // Only programs other than the console's sign-in screen connected.
    Refused,
}

// One account's credentials for UserHopSignIn.dll, over a pipe only SYSTEM can open (LogonUI runs as SYSTEM).
// Its name is random, so no program can create it first. The provider reads the name, with this process's ID
// and creation time, from a key only administrators and SYSTEM can change, and serves only that process.
// Opened before the console goes to the sign-in screen, so it's there when LogonUI starts. Sent once, only to
// LogonUI in the new console session; nothing is left behind if the worker stops.
internal sealed partial class SignInOffer : IDisposable
{
    private const string PipeValue = "Pipe";
    private const uint PipeAccessDuplex = 0x3;
    private const uint FileFlagFirstPipeInstance = 0x80000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeRejectRemoteClients = 0x8;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(20);

    // The provider answers once it has handed the credentials to Windows. It drops a request after 30 seconds.
    private static readonly TimeSpan s_answerTimeout = TimeSpan.FromSeconds(30);

    // A first sign-in also creates the account's profile, which can take a while.
    private static readonly TimeSpan s_signInTimeout = TimeSpan.FromSeconds(90);

    private readonly NamedPipeServerStream _pipe;
    private readonly string _offerValue;
    private bool _disposed;

    private SignInOffer(NamedPipeServerStream pipe, string offerValue)
    {
        _pipe = pipe;
        _offerValue = offerValue;
    }

    // Null if the pipe couldn't be created or announced.
    public static unsafe SignInOffer? TryOpen()
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:P(A;;GA;;;SY)", 1, out var descriptor, 0))
        {
            throw new Win32Exception();
        }

        var name = $"UserHop.SignIn.{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}";
        try
        {
            var attributes = new SecurityAttributes { Length = sizeof(SecurityAttributes), SecurityDescriptor = descriptor };
            var handle = new SafePipeHandle(
                CreateNamedPipe($@"\\.\pipe\{name}", PipeAccessDuplex | FileFlagFirstPipeInstance | FileFlagOverlapped, PipeRejectRemoteClients, 1, 4096, 4096, 0, &attributes),
                ownsHandle: true);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                return null;
            }

            _ = GetProcessTimes(GetCurrentProcess(), out var created, out _, out _, out _);
            var offer = new SignInOffer(
                new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle), $"{name}|{Environment.ProcessId}|{created}");
            try
            {
                using var key = AutoSignIn.OpenRequestKey();
                key.SetValue(PipeValue, offer._offerValue);
                return offer;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                offer.Dispose();
                return null;
            }
        }
        finally
        {
            _ = LocalFree(descriptor);
        }
    }

    // Call once the console has left leftSession for the sign-in screen.
    public SignInOutcome Send(Account target, SecretBuffer password, uint leftSession)
    {
        var deadline = DateTime.UtcNow + s_connectTimeout;
        var refused = false;
        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || !Complete(token => _pipe.WaitForConnectionAsync(token), remaining))
            {
                return refused ? SignInOutcome.Refused : SignInOutcome.NotTaken;
            }

            if (IsConsoleSignInScreen(leftSession))
            {
                break;
            }

            refused = true;
            _pipe.Disconnect();
        }

        if (Sessions.FindSessionOf(target) is not null)
        {
            return SignInOutcome.AlreadySignedIn;
        }

        var request = GC.AllocateArray<byte>(SignInRequest.Size(target, password.Length), pinned: true);
        try
        {
            SignInRequest.Write(request, target, password.Chars);
            _pipe.Write(request);
        }
        catch (IOException)
        {
            // The provider refused the request and closed the pipe.
            return SignInOutcome.NotTaken;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(request);
        }

        // Disposing the pipe before the answer comes stops the provider from using the request.
        var answer = new byte[1];
        if (!Complete(token => _pipe.ReadAsync(answer, token).AsTask(), s_answerTimeout, out var read) || read != 1 || answer[0] != SignInRequest.Accepted)
        {
            return SignInOutcome.NotTaken;
        }

        Dispose();
        var signInDeadline = DateTime.UtcNow + s_signInTimeout;
        while (DateTime.UtcNow < signInDeadline)
        {
            if (Sessions.FindSessionOf(target) is not null)
            {
                return SignInOutcome.SignedIn;
            }

            Thread.Sleep(500);
        }

        return SignInOutcome.NotSignedIn;
    }

    // Never throws: it runs after the console has left, where nothing can show an error. A value left behind
    // names a process that no longer runs, so the provider won't use it.
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pipe.Dispose();
        try
        {
            using var key = AutoSignIn.OpenRequestKeyIfExists();
            if (key?.GetValue(PipeValue) as string == _offerValue)
            {
                key.DeleteValue(PipeValue);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AuditLog.Warning(AuditEvent.HopFailed, $"UserHop couldn't remove the name of its sign-in pipe: {e.Message}");
        }
    }

    private static bool Complete(Func<CancellationToken, Task> operation, TimeSpan timeout) =>
        Complete(async token => { await operation(token).ConfigureAwait(false); return 0; }, timeout, out _);

    // False if it timed out or the pipe failed, for example because the other side closed it.
    private static bool Complete<T>(Func<CancellationToken, Task<T>> operation, TimeSpan timeout, out T result)
    {
        result = default!;
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            result = operation(cancellation.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            return false;
        }
    }

    // LogonUI in the session that now has the console, not the one just left.
    private unsafe bool IsConsoleSignInScreen(uint leftSession)
    {
        if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out var clientId)
            || !ProcessIdToSessionId(clientId, out var clientSession)
            || clientSession != Sessions.ConsoleSessionId
            || clientSession == leftSession)
        {
            return false;
        }

        var process = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, clientId);
        if (process == 0)
        {
            return false;
        }

        try
        {
            var image = stackalloc char[1024];
            var length = 1024;
            return QueryFullProcessImageName(process, 0, image, ref length)
                && new ReadOnlySpan<char>(image, length).Equals(Path.Combine(Environment.SystemDirectory, "LogonUI.exe"), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial nint CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances, uint outBufferSize, uint inBufferSize, uint defaultTimeout, SecurityAttributes* attributes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [LibraryImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptor(string descriptor, uint revision, out nint securityDescriptor, nint size);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint process, out long creationTime, out long exitTime, out long kernelTime, out long userTime);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(nint process, uint flags, char* name, ref int size);
}
