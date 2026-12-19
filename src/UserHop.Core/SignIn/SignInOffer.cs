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

    // The sign-in screen accepted the credentials, but no session of the target's appeared.
    NotSignedIn,

    // No sign-in screen took them in time: the provider may be excluded by policy, or Ctrl+Alt+Del required
    // first; or it refused them.
    NotTaken,

    // The target signed in some other way meanwhile, so the credentials weren't sent.
    AlreadySignedIn,

    // Something other than the console's sign-in screen connected.
    Refused,
}

// One account's credentials for UserHopSignIn.dll, over a pipe only SYSTEM can open (LogonUI runs as SYSTEM).
// Opened before the console goes to the sign-in screen, so it's there when LogonUI starts. Sent once, only to
// LogonUI in the new console session, then closed; nothing is left behind if the worker stops.
internal sealed partial class SignInOffer : IDisposable
{
    private const string PipePath = @"\\.\pipe\UserHop.SignIn";
    private const uint PipeAccessDuplex = 0x3;
    private const uint FileFlagFirstPipeInstance = 0x80000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeRejectRemoteClients = 0x8;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_readTimeout = TimeSpan.FromSeconds(5);

    // A first sign-in also creates the account's profile, which can take a while.
    private static readonly TimeSpan s_signInTimeout = TimeSpan.FromSeconds(90);

    private readonly NamedPipeServerStream _pipe;

    private SignInOffer(NamedPipeServerStream pipe) => _pipe = pipe;

    // Null if the pipe exists already: another hop is signing someone in, or something took the name.
    public static unsafe SignInOffer? TryOpen()
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:P(A;;GA;;;SY)", 1, out var descriptor, 0))
        {
            throw new Win32Exception();
        }

        try
        {
            var attributes = new SecurityAttributes { Length = sizeof(SecurityAttributes), SecurityDescriptor = descriptor };
            var handle = new SafePipeHandle(
                CreateNamedPipe(PipePath, PipeAccessDuplex | FileFlagFirstPipeInstance | FileFlagOverlapped, PipeRejectRemoteClients, 1, 4096, 4096, 0, &attributes),
                ownsHandle: true);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                return null;
            }

            return new SignInOffer(new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle));
        }
        finally
        {
            _ = LocalFree(descriptor);
        }
    }

    // Call once the console has left leftSession for the sign-in screen.
    public SignInOutcome Send(Account target, SecretBuffer password, uint leftSession)
    {
        if (!Complete(token => _pipe.WaitForConnectionAsync(token), s_connectTimeout))
        {
            return SignInOutcome.NotTaken;
        }

        if (!IsConsoleSignInScreen(leftSession))
        {
            return SignInOutcome.Refused;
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

        // A provider that refuses the request closes the pipe without answering. Disposing an unread pipe
        // discards the request.
        var answer = new byte[1];
        if (!Complete(token => _pipe.ReadAsync(answer, token).AsTask(), s_readTimeout, out var read) || read != 1 || answer[0] != SignInRequest.Accepted)
        {
            return SignInOutcome.NotTaken;
        }

        _pipe.Dispose();

        var deadline = DateTime.UtcNow + s_signInTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Sessions.FindSessionOf(target) is not null)
            {
                return SignInOutcome.SignedIn;
            }

            Thread.Sleep(500);
        }

        return SignInOutcome.NotSignedIn;
    }

    public void Dispose() => _pipe.Dispose();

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

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(nint process, uint flags, char* name, ref int size);
}
