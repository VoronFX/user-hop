using System.ComponentModel;
using System.Runtime.InteropServices;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static class Sessions
{
    public static uint ConsoleSessionId => WTSGetActiveConsoleSessionId();

    public static uint CurrentSessionId =>
        ProcessIdToSessionId((uint)Environment.ProcessId, out var sessionId) ? sessionId : throw new Win32Exception();

    public static uint? FindSessionOf(Account account)
    {
        if (!WTSEnumerateSessions(WtsCurrentServerHandle, 0, 1, out var sessions, out var count))
        {
            throw new Win32Exception();
        }

        try
        {
            var size = Marshal.SizeOf<WtsSessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var session = Marshal.PtrToStructure<WtsSessionInfo>(sessions + (i * size));
                if (session.SessionId != 0 && IsSignedInTo(session.SessionId, account))
                {
                    return session.SessionId;
                }
            }

            return null;
        }
        finally
        {
            WTSFreeMemory(sessions);
        }
    }

    public static bool IsSignedInTo(uint sessionId, Account account) =>
        string.Equals(Query(sessionId, WtsUserName), account.Name, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Query(sessionId, WtsDomainName), account.Domain, StringComparison.OrdinalIgnoreCase);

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

    // For a target that isn't signed in. On screen, disconnecting the caller's session shows the sign-in
    // screen; over Remote Desktop it would only end the connection, so the caller is told what to do.
    public static void ShowSignInScreen(uint callerSessionId, Account target)
    {
        if (callerSessionId != ConsoleSessionId)
        {
            throw new UserHopException($"{target} isn't signed in. Connect as {target} with Remote Desktop instead.");
        }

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
}
