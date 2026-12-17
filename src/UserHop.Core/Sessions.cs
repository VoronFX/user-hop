using System.ComponentModel;
using System.Runtime.InteropServices;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal static class Sessions
{
    public static uint ConsoleSessionId => WTSGetActiveConsoleSessionId();

    public static uint CurrentSessionId =>
        ProcessIdToSessionId((uint)Environment.ProcessId, out var sessionId) ? sessionId : throw new Win32Exception();

    public static int? FindSessionOf(Account account)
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
                if (session.SessionId != 0
                    && string.Equals(Query(session.SessionId, WtsUserName), account.Name, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Query(session.SessionId, WtsDomainName), account.Domain, StringComparison.OrdinalIgnoreCase))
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

    // Returns the Win32 error code, so callers can react to a rejected password.
    public static unsafe int ConnectToConsole(int sessionId, SecretBuffer password) =>
        WTSConnectSession((uint)sessionId, ConsoleSessionId, password.Pointer, wait: true) ? 0 : Marshal.GetLastPInvokeError();

    // Disconnects the session on screen, which shows the sign-in screen. Explicit, because a worker
    // running as SYSTEM is in session 0, not the caller's session.
    public static void DisconnectConsole()
    {
        if (!WTSDisconnectSession(WtsCurrentServerHandle, (int)ConsoleSessionId, wait: true))
        {
            throw new Win32Exception();
        }
    }

    private static string? Query(int sessionId, int infoClass)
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
