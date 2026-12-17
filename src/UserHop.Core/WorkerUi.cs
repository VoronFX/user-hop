using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using static UserHop.Native.NativeMethods;

namespace UserHop;

// How the worker talks to the caller: directly when it runs in the caller's session, or through a
// helper process when it runs as SYSTEM in session 0, which has no visible desktop.
internal interface IWorkerUi
{
    SecretBuffer? PromptPassword(string message, Account account, int previousError);

    void Information(string instruction, string content);

    void Error(string instruction, string content);
}

internal sealed class InSessionUi : IWorkerUi
{
    public static readonly InSessionUi Instance = new();

    public SecretBuffer? PromptPassword(string message, Account account, int previousError) =>
        PasswordPrompt.Show(message, account.QualifiedName, previousError);

    public void Information(string instruction, string content) => Dialogs.Information(instruction, content);

    public void Error(string instruction, string content) => Dialogs.Error(instruction, content);
}

// For a SYSTEM worker before it has found the caller's session on a screen: messages only go to the
// event log.
internal sealed class LogOnlyUi : IWorkerUi
{
    public static readonly LogOnlyUi Instance = new();

    public SecretBuffer? PromptPassword(string message, Account account, int previousError) => null;

    public void Information(string instruction, string content)
    {
    }

    public void Error(string instruction, string content) =>
        AuditLog.Error(AuditEvent.HopFailed, $"{instruction}: {content} (not shown: the caller's session isn't on a screen)");
}

// Starts "UserHop.exe ui" in the caller's session as the caller, writes one request to its standard
// input and reads the answer from its standard output. The pipes are anonymous and only this process
// and the helper hold their handles; nothing listens for connections.
internal sealed unsafe class SessionHelperUi(string helperPath, uint sessionId) : IWorkerUi
{
    public SecretBuffer? PromptPassword(string message, Account account, int previousError)
    {
        var response = Exchange(new HelperRequest(HelperRequestKind.Prompt, message, account.QualifiedName, previousError));
        try
        {
            return HelperFrames.TryDecodePassword(response, out var password)
                ? password
                : throw new UserHopException("The password prompt closed without an answer.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(response);
        }
    }

    public void Information(string instruction, string content) =>
        _ = Exchange(new HelperRequest(HelperRequestKind.Information, instruction, content));

    public void Error(string instruction, string content) =>
        _ = Exchange(new HelperRequest(HelperRequestKind.Error, instruction, content));

    private byte[] Exchange(HelperRequest request)
    {
        if (!WTSQueryUserToken(sessionId, out var token))
        {
            throw new Win32Exception();
        }

        nint environment = 0, inputRead = 0, inputWrite = 0, outputRead = 0, outputWrite = 0;
        ProcessInformation process = default;
        try
        {
            if (!CreateEnvironmentBlock(out environment, token, inherit: false))
            {
                throw new Win32Exception();
            }

            var attributes = new SecurityAttributes { Length = sizeof(SecurityAttributes), InheritHandle = 1 };
            if (!CreatePipe(out inputRead, out inputWrite, &attributes, 0) || !CreatePipe(out outputRead, out outputWrite, &attributes, 0))
            {
                throw new Win32Exception();
            }

            // Only the helper's ends may be inherited.
            if (!SetHandleInformation(inputWrite, HandleFlagInherit, 0) || !SetHandleInformation(outputRead, HandleFlagInherit, 0))
            {
                throw new Win32Exception();
            }

            process = StartHelper(token, environment, inputRead, outputWrite);
            CloseAndClear(ref inputRead);
            CloseAndClear(ref outputWrite);

            using (var input = new FileStream(new SafeFileHandle(inputWrite, ownsHandle: true), FileAccess.Write, 1))
            {
                inputWrite = 0;
                input.Write(HelperFrames.Encode(request));
            }

            var buffer = new byte[HelperFrames.MaxResponseLength];
            var length = 0;
            using (var output = new FileStream(new SafeFileHandle(outputRead, ownsHandle: true), FileAccess.Read, 1))
            {
                outputRead = 0;
                int read;
                while (length < buffer.Length && (read = output.Read(buffer, length, buffer.Length - length)) > 0)
                {
                    length += read;
                }
            }

            _ = WaitForSingleObject(process.Process, Infinite);
            var response = buffer[..length];
            CryptographicOperations.ZeroMemory(buffer);
            return response;
        }
        finally
        {
            CloseAndClear(ref inputRead);
            CloseAndClear(ref inputWrite);
            CloseAndClear(ref outputRead);
            CloseAndClear(ref outputWrite);
            CloseAndClear(ref process.Process);
            CloseAndClear(ref process.Thread);
            if (environment != 0)
            {
                _ = DestroyEnvironmentBlock(environment);
            }

            _ = CloseHandle(token);
        }
    }

    private ProcessInformation StartHelper(nint token, nint environment, nint input, nint output)
    {
        nuint size = 0;
        _ = InitializeProcThreadAttributeList(null, 1, 0, ref size);
        var attributeList = NativeMemory.Alloc(size);
        if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref size))
        {
            NativeMemory.Free(attributeList);
            throw new Win32Exception();
        }

        try
        {
            // The helper gets these two handles and nothing else, even if something in this
            // SYSTEM process is inheritable.
            var inherited = stackalloc nint[] { input, output };
            if (!UpdateProcThreadAttribute(attributeList, 0, ProcThreadAttributeHandleList, inherited, (nuint)(2 * sizeof(nint)), null, null))
            {
                throw new Win32Exception();
            }

            // CreateProcessAsUser may write to the command line, so it needs its own buffer.
            var commandLine = $"\"{helperPath}\" {SessionHelper.Verb}\0".ToCharArray();
            fixed (char* desktop = @"winsta0\default")
            fixed (char* command = commandLine)
            {
                var startup = new StartupInfoEx
                {
                    StartupInfo = new StartupInfo
                    {
                        Size = sizeof(StartupInfoEx),
                        Desktop = desktop,
                        Flags = StartfUseStdHandles,
                        StdInput = input,
                        StdOutput = output,
                        StdError = output,
                    },
                    AttributeList = attributeList,
                };
                return CreateProcessAsUser(
                    token,
                    helperPath,
                    command,
                    0,
                    0,
                    inheritHandles: true,
                    CreateUnicodeEnvironment | ExtendedStartupInfoPresent,
                    environment,
                    Path.GetDirectoryName(helperPath),
                    &startup.StartupInfo,
                    out var process)
                    ? process
                    : throw new Win32Exception();
            }
        }
        finally
        {
            DeleteProcThreadAttributeList(attributeList);
            NativeMemory.Free(attributeList);
        }
    }

    private static void CloseAndClear(ref nint handle)
    {
        if (handle != 0)
        {
            _ = CloseHandle(handle);
            handle = 0;
        }
    }
}

// The helper side: "UserHop.exe ui", started by a SYSTEM worker in the caller's session.
internal static class SessionHelper
{
    public const string Verb = "ui";

    public static int Run()
    {
        var frame = new byte[HelperFrames.MaxRequestLength + 1];
        var length = 0;
        using (var input = Console.OpenStandardInput())
        {
            int read;
            while (length < frame.Length && (read = input.Read(frame, length, frame.Length - length)) > 0)
            {
                length += read;
            }
        }

        if (!HelperFrames.TryDecode(frame.AsSpan(0, length), out var request))
        {
            return 2;
        }

        switch (request.Kind)
        {
            case HelperRequestKind.Prompt:
                using (var password = PasswordPrompt.Show(request.First, request.Second, request.PreviousError))
                {
                    var response = HelperFrames.EncodePassword(password);
                    try
                    {
                        using var output = Console.OpenStandardOutput();
                        output.Write(response);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(response);
                    }
                }

                break;

            case HelperRequestKind.Information:
                Dialogs.Information(request.First, request.Second);
                break;

            default:
                Dialogs.Error(request.First, request.Second);
                break;
        }

        return 0;
    }
}
