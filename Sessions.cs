using System.ComponentModel;
using System.Runtime.InteropServices;
using static UserSwitcher.NativeMethods;

namespace UserSwitcher;

internal static class Sessions
{
    public static int? FindByUserName(string userName)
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
                if (string.Equals(GetUserName(session.SessionId), userName, StringComparison.OrdinalIgnoreCase))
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

    public static void ConnectToConsole(int sessionId, string password)
    {
        if (!WTSConnectSession((uint)sessionId, WTSGetActiveConsoleSessionId(), password, wait: true))
        {
            throw new Win32Exception();
        }
    }

    public static void DisconnectCurrent()
    {
        if (!WTSDisconnectSession(WtsCurrentServerHandle, WtsCurrentSession, wait: true))
        {
            throw new Win32Exception();
        }
    }

    private static string? GetUserName(int sessionId)
    {
        if (!WTSQuerySessionInformation(WtsCurrentServerHandle, sessionId, WtsUserName, out var buffer, out _))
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
