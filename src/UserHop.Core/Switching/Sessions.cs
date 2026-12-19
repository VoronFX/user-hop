using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static class Sessions
{
    public static uint ConsoleSessionId => WTSGetActiveConsoleSessionId();

    public static uint CurrentSessionId =>
        ProcessIdToSessionId((uint)Environment.ProcessId, out var sessionId) ? sessionId : throw new Win32Exception();

    // A session keeps the account name it was signed in with, so a renamed account's session goes by its
    // old name until it signs out. Sessions are matched by name first, then by SID through Windows'
    // sign-in records, which only administrators and SYSTEM can read for other accounts.
    public static uint? FindSessionOf(Account account)
    {
        var users = ListSessionUsers();
        foreach (var user in users)
        {
            if (user.HasName(account))
            {
                return user.SessionId;
            }
        }

        foreach (var signIn in ReadSignIns())
        {
            if (signIn.Sid == account.Sid && users.Any(user => user.SignedInAs(signIn)))
            {
                return signIn.SessionId;
            }
        }

        return null;
    }

    public static bool IsSignedInTo(uint sessionId, Account account) =>
        GetSessionUser(sessionId) is { } user
        && (user.HasName(account) || ReadSignIns().Any(signIn => signIn.Sid == account.Sid && user.SignedInAs(signIn)));

    // Moves the target's session to the destination: the session on screen, or a Remote Desktop
    // connection. Returns the Win32 error code, so callers can react to a rejected password.
    public static unsafe int Connect(uint sessionId, uint destinationSessionId, SecretBuffer password) =>
        WTSConnectSession(sessionId, destinationSessionId, password.Pointer, wait: true) ? 0 : Marshal.GetLastPInvokeError();

    // A session with a screen attached, local or remote; session 0 and disconnected ones have none.
    public static unsafe bool IsActive(uint sessionId)
    {
        if (!WTSQuerySessionInformation(WtsCurrentServerHandle, sessionId, WtsConnectState, out var buffer, out _))
        {
            return false;
        }

        try
        {
            return *(int*)buffer == WtsActive;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    // Why a hop goes to the sign-in screen instead of switching, completing "<target> ...", or null.
    // Windows checks a password given for a session against the name the session signed in with, so
    // after a rename it rejects the right one until the account signs out. Only SYSTEM's switch, which
    // checks no password, still gets there; Windows' own sign-in screen also reconnects the session.
    public static string? SignInScreenReason(uint? targetSession, Account target, bool checksPassword) =>
        targetSession is not { } sessionId ? "isn't signed in"
        : checksPassword && GetSessionUser(sessionId) is { } user && !user.HasName(target)
            ? "was renamed since signing in, and until they sign out, Windows accepts their password only at the sign-in screen"
            : null;

    // The reason completes "<target> ...". On screen, disconnecting the caller's session shows the sign-in
    // screen; over Remote Desktop it would only end the connection, so the caller is told what to do.
    public static void ShowSignInScreen(uint callerSessionId, Account target, string reason)
    {
        if (callerSessionId != ConsoleSessionId)
        {
            throw new UserHopException($"{target} {reason}. Connect as {target} with Remote Desktop instead.");
        }

        SignInScreen.Preselect(target);
        DisconnectConsole();
    }

    // Explicit, because a worker running as SYSTEM is in session 0, not the caller's session.
    private static void DisconnectConsole()
    {
        if (!WTSDisconnectSession(WtsCurrentServerHandle, ConsoleSessionId, wait: true))
        {
            throw new Win32Exception();
        }
    }

    private static List<SessionUser> ListSessionUsers()
    {
        if (!WTSEnumerateSessions(WtsCurrentServerHandle, 0, 1, out var sessions, out var count))
        {
            throw new Win32Exception();
        }

        try
        {
            var size = Marshal.SizeOf<WtsSessionInfo>();
            var users = new List<SessionUser>();
            for (var i = 0; i < count; i++)
            {
                var session = Marshal.PtrToStructure<WtsSessionInfo>(sessions + (i * size));
                if (session.SessionId != 0 && GetSessionUser(session.SessionId) is { } user)
                {
                    users.Add(user);
                }
            }

            return users;
        }
        finally
        {
            WTSFreeMemory(sessions);
        }
    }

    private static SessionUser? GetSessionUser(uint sessionId) =>
        Query(sessionId, WtsUserName) is { Length: > 0 } name ? new SessionUser(sessionId, name, Query(sessionId, WtsDomainName) ?? string.Empty) : null;

    // The sign-ins to sessions other than session 0 that the caller may read: all of them for
    // administrators and SYSTEM, otherwise only the caller's own.
    private static unsafe List<SignIn> ReadSignIns()
    {
        var signIns = new List<SignIn>();
        if (LsaEnumerateLogonSessions(out var count, out var logonIds) != 0)
        {
            return signIns;
        }

        try
        {
            for (var i = 0; i < count; i++)
            {
                if (LsaGetLogonSessionData(logonIds + (i * sizeof(long)), out var data) != 0)
                {
                    continue;
                }

                try
                {
                    if (data->Session != 0 && data->Sid != 0)
                    {
                        signIns.Add(new SignIn(data->Session, new SecurityIdentifier(data->Sid), data->UserName.ToString(), data->LogonDomain.ToString()));
                    }
                }
                finally
                {
                    _ = LsaFreeReturnBuffer((nint)data);
                }
            }
        }
        finally
        {
            _ = LsaFreeReturnBuffer(logonIds);
        }

        return signIns;
    }

    private static string? Query(uint sessionId, int infoClass)
    {
        if (!WTSQuerySessionInformation(WtsCurrentServerHandle, sessionId, infoClass, out var buffer, out _))
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private sealed record SessionUser(uint SessionId, string Name, string Domain)
    {
        public bool HasName(Account account) =>
            string.Equals(Name, account.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Domain, account.Domain, StringComparison.OrdinalIgnoreCase);

        // Windows keeps a sign-in's record for a while after it ends, and a later sign-in can reuse the
        // session number: the names, recorded at sign-in like the session's own, tell them apart.
        public bool SignedInAs(SignIn signIn) =>
            signIn.SessionId == SessionId
            && string.Equals(signIn.Name, Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(signIn.Domain, Domain, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record SignIn(uint SessionId, SecurityIdentifier Sid, string Name, string Domain);
}
