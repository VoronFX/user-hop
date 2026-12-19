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

    // A session keeps the account name it was signed in with, so after a rename, or when another account
    // takes an old name, its name can point at the wrong account. As administrator or SYSTEM, UserHop goes
    // by Windows' sign-in records, which give each session's SID; without those rights it can read only its
    // own records, so it goes by name.
    public static uint? FindSessionOf(Account account)
    {
        var signIns = ReadSignIns();
        return ListSessionUsers().FirstOrDefault(user => user.IsOwnedBy(account, signIns))?.SessionId;
    }

    public static bool IsSignedInTo(uint sessionId, Account account) =>
        GetSessionUser(sessionId) is { } user && user.IsOwnedBy(account, ReadSignIns());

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
        Query(sessionId, WtsUserName) is { Length: > 0 } name
            ? new SessionUser(sessionId, name, Query(sessionId, WtsDomainName) ?? string.Empty, QueryLogonTime(sessionId))
            : null;

    // People's sign-ins to sessions other than session 0, or null without administrator rights, which
    // would show only the caller's own.
    private static unsafe List<SignIn>? ReadSignIns()
    {
        if (!Account.IsCurrentProcessElevated || LsaEnumerateLogonSessions(out var count, out var logonIds) != 0)
        {
            return null;
        }

        var signIns = new List<SignIn>();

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
                    if (data->Session != 0 && data->Sid != 0 && data->LogonType is LogonTypeInteractive or LogonTypeRemoteInteractive or LogonTypeCachedInteractive or LogonTypeCachedRemoteInteractive
                        && new SecurityIdentifier(data->Sid) is var sid && !IsSessionServiceAccount(sid))
                    {
                        signIns.Add(new SignIn(data->Session, sid, data->LogonTime));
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

    // Window Manager (DWM-n) and Font Driver Host (UMFD-n) sign in to each session too.
    private static bool IsSessionServiceAccount(SecurityIdentifier sid) =>
        sid.Value.StartsWith("S-1-5-90-", StringComparison.Ordinal) || sid.Value.StartsWith("S-1-5-96-", StringComparison.Ordinal);

    private static unsafe long QueryLogonTime(uint sessionId)
    {
        if (!WTSQuerySessionInformation(WtsCurrentServerHandle, sessionId, WtsSessionInfoClass, out var buffer, out _))
        {
            return 0;
        }

        try
        {
            return *(long*)(buffer + WtsInfoLogonTimeOffset);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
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

    private sealed record SessionUser(uint SessionId, string Name, string Domain, long LogonTime)
    {
        // Windows records a sign-in a few seconds before the session's own sign-in time, keeps records of
        // ended sign-ins for a while, and reuses session numbers. The session's owner signed in last before
        // the session did; later records in it are other people's, such as an administrator's UAC approval.
        private static readonly long s_clockSkew = TimeSpan.FromSeconds(2).Ticks;

        public bool HasName(Account account) =>
            string.Equals(Name, account.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Domain, account.Domain, StringComparison.OrdinalIgnoreCase);

        // By name when there's no record to go by, such as without administrator rights.
        public bool IsOwnedBy(Account account, List<SignIn>? signIns) =>
            signIns is not null && OwnerSid(signIns) is { } owner ? owner == account.Sid : HasName(account);

        private SecurityIdentifier? OwnerSid(List<SignIn> signIns) =>
            signIns.Where(signIn => signIn.SessionId == SessionId && signIn.LogonTime <= LogonTime + s_clockSkew)
                .MaxBy(signIn => signIn.LogonTime)?.Sid;
    }

    private sealed record SignIn(uint SessionId, SecurityIdentifier Sid, long LogonTime);
}
