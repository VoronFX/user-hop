using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using static UserHop.Native.LogonMethods;
using static UserHop.Native.NativeMethods;
using static UserHop.Native.ProcessMethods;

namespace UserHop;

// Runs a program as an account, never with administrator rights. Needs SYSTEM.
internal static unsafe class AccountProcess
{
    private const string MediumIntegrity = "S-1-16-8192";

    // In the session the account is signed in to. Returns the program's exit code.
    public static int RunInSession(Account account, uint sessionId, string program, string arguments, TimeSpan timeout)
    {
        nint session = 0, token = 0;
        try
        {
            session = OpenSession(sessionId, account);
            token = WithoutAdministratorRights(session);
            return RunWith(token, program, arguments, desktop: @"winsta0\default", timeout);
        }
        finally
        {
            Close(token);
            Close(session);
        }
    }

    // In a sign-in of its own that needs no password, as Windows' OpenSSH server does for key logins. Only for local
    // standard accounts. Returns the program's exit code.
    public static int RunSignedOut(Account account, string profileFolder, string program, string arguments, TimeSpan timeout)
    {
        nint signIn = 0, token = 0, profile = 0;
        try
        {
            signIn = SignIn(account);

            // An administrator's sign-in has full rights. Under UAC the limited token belongs to a sign-in of its own,
            // but one limited here would share this one with the full token.
            if (!GetTokenInformation(signIn, TokenElevation, out var elevated, sizeof(int), out _) || elevated != 0)
            {
                throw new UserHopException("The account is an administrator, which UserHop cleans only while it's signed in.");
            }

            token = WithoutAdministratorRights(signIn);
            profile = LoadProfile(token, account, profileFolder);

            // Windows makes the process a desktop of its own.
            return RunWith(token, program, arguments, desktop: string.Empty, timeout);
        }
        finally
        {
            if (profile != 0)
            {
                _ = UnloadUserProfile(token, profile);
            }

            Close(token);
            Close(signIn);
        }
    }

    private static nint OpenSession(uint sessionId, Account account)
    {
        if (!WTSQueryUserToken(sessionId, out var token))
        {
            throw new Win32Exception();
        }

        using var identity = new WindowsIdentity(token);
        if (identity.User != account.Sid)
        {
            Close(token);
            throw new UserHopException($"{account} is no longer signed in to their session.");
        }

        return token;
    }

    private static nint SignIn(Account account)
    {
        if (!string.Equals(account.Domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            throw new UserHopException($"{account.QualifiedName} isn't a local account, so they must be signed in.");
        }

        ThrowIfFailed(LsaConnectUntrusted(out var lsa));
        try
        {
            var packageName = "MICROSOFT_AUTHENTICATION_PACKAGE_V1_0"u8;
            var originName = "UserHop"u8;
            fixed (byte* packageText = packageName)
            fixed (byte* originText = originName)
            {
                ThrowIfFailed(LsaLookupAuthenticationPackage(lsa, Ansi(packageText, packageName.Length), out var package));

                // The names must follow the structure in the same buffer.
                const string thisComputer = ".";
                var names = (account.Name + thisComputer).AsSpan();
                var size = sizeof(ServiceForUserLogon) + (names.Length * sizeof(char));
                var request = (ServiceForUserLogon*)NativeMemory.AllocZeroed((nuint)size);
                try
                {
                    var text = (char*)(request + 1);
                    names.CopyTo(new Span<char>(text, names.Length));
                    request->MessageType = ServiceForUserLogonMessage;
                    request->UserName = Unicode(text, account.Name.Length);
                    request->Domain = Unicode(text + account.Name.Length, thisComputer.Length);

                    var source = new TokenSource();
                    originName.CopyTo(new Span<byte>(source.Name, TokenSource.NameLength));
                    _ = AllocateLocallyUniqueId(&source.Identifier);
                    var quotas = stackalloc long[QuotaLimitsLength / sizeof(long)];
                    var status = LsaLogonUser(
                        lsa, Ansi(originText, originName.Length), LogonTypeNetwork, package, request, (uint)size, 0, &source, out var logonProfile, out _, out _, out var token, quotas, out var subStatus);
                    if (logonProfile != 0)
                    {
                        _ = LsaFreeReturnBuffer(logonProfile);
                    }

                    // The second status says which restriction stopped the sign-in, such as a disabled account.
                    ThrowIfFailed(status < 0 && subStatus < 0 ? subStatus : status);
                    return token;
                }
                finally
                {
                    NativeMemory.Free(request);
                }
            }
        }
        finally
        {
            _ = LsaDeregisterLogonProcess(lsa);
        }

        static LsaAnsiString Ansi(byte* text, int length) => new() { Buffer = text, Length = (ushort)length, MaximumLength = (ushort)length };

        static LsaUnicodeString Unicode(char* text, int length) =>
            new() { Buffer = text, Length = (ushort)(length * sizeof(char)), MaximumLength = (ushort)(length * sizeof(char)) };
    }

    // Most tokens have none already, but an administrator's session does where UAC is off. Also limited in integrity,
    // and with its new objects, such as its desktop, open to the account instead of to the Administrators group, which
    // it no longer counts as part of.
    private static nint WithoutAdministratorRights(nint signIn)
    {
        if (!CreateRestrictedToken(signIn, LuaToken, 0, 0, 0, 0, 0, 0, out var limited))
        {
            throw new Win32Exception();
        }

        try
        {
            if (!DuplicateTokenEx(limited, MaximumAllowed, 0, SecurityImpersonation, TokenPrimary, out var token))
            {
                throw new Win32Exception();
            }

            try
            {
                using var identity = new WindowsIdentity(token);
                var user = identity.User!;
                fixed (byte* level = ToBytes(new SecurityIdentifier(MediumIntegrity)))
                fixed (byte* owner = ToBytes(user))
                fixed (byte* access = ToBytes(new RawSecurityDescriptor($"D:(A;;GA;;;SY)(A;;GA;;;{user})").DiscretionaryAcl!))
                {
                    var integrity = new SidAndAttributes { Sid = level, Attributes = GroupIntegrity };
                    if (!SetTokenInformation(token, TokenIntegrityLevel, &integrity, sizeof(SidAndAttributes))
                        || !SetTokenInformation(token, TokenOwner, &owner, sizeof(byte*))
                        || !SetTokenInformation(token, TokenDefaultDacl, &access, sizeof(byte*)))
                    {
                        throw new Win32Exception();
                    }
                }

                return token;
            }
            catch
            {
                Close(token);
                throw;
            }
        }
        finally
        {
            Close(limited);
        }
    }

    private static nint LoadProfile(nint token, Account account, string folder)
    {
        // If some program, such as a backup, has the account's registry file open, Windows would set the whole profile
        // aside and make a temporary one. Unless it's loaded already: then Windows itself has it open.
        using (var loaded = Registry.Users.OpenSubKey(account.Sid.Value))
        {
            if (loaded is null)
            {
                File.Open(Path.Combine(folder, "NTUSER.DAT"), FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
            }
        }

        fixed (char* name = account.Name)
        {
            var info = new ProfileInfo { Size = sizeof(ProfileInfo), Flags = ProfileNoUi, UserName = name };
            return LoadUserProfile(token, &info) ? info.Profile : throw new Win32Exception();
        }
    }

    private static int RunWith(nint token, string program, string arguments, string desktop, TimeSpan timeout)
    {
        if (!CreateEnvironmentBlock(out var environment, token, inherit: false))
        {
            throw new Win32Exception();
        }

        ProcessInformation process;
        try
        {
            // CreateProcessAsUser may write to the command line, so it needs its own buffer.
            fixed (char* command = $"\"{program}\" {arguments}\0".ToCharArray())
            fixed (char* desktopName = desktop)
            {
                var startup = new StartupInfo { Size = sizeof(StartupInfo), Desktop = desktopName };
                if (!CreateProcessAsUser(
                    token, program, command, 0, 0, inheritHandles: false, CreateUnicodeEnvironment | CreateNoWindow, environment, Environment.SystemDirectory, &startup, out process))
                {
                    throw new Win32Exception();
                }
            }
        }
        finally
        {
            _ = DestroyEnvironmentBlock(environment);
        }

        try
        {
            if (WaitForSingleObject(process.Process, (uint)timeout.TotalMilliseconds) != 0)
            {
                _ = TerminateProcess(process.Process, 1);
                throw new TimeoutException($"It didn't finish within {timeout.TotalSeconds:0} seconds.");
            }

            return GetExitCodeProcess(process.Process, out var exitCode) ? exitCode : throw new Win32Exception();
        }
        finally
        {
            Close(process.Process);
            Close(process.Thread);
        }
    }

    private static byte[] ToBytes(SecurityIdentifier sid)
    {
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static byte[] ToBytes(RawAcl acl)
    {
        var bytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static void ThrowIfFailed(int status)
    {
        if (status < 0)
        {
            throw new Win32Exception(LsaNtStatusToWinError(status));
        }
    }

    private static void Close(nint handle)
    {
        if (handle != 0)
        {
            _ = CloseHandle(handle);
        }
    }
}
