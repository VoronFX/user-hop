using System.Runtime.InteropServices;
using static UserHop.Native.ProcessMethods;

namespace UserHop;

// Lets a SYSTEM worker act as the caller for one call. Needs SYSTEM, for the caller's tokens.
internal static class CallerImpersonation
{
    private const int TokenLinkedToken = 19;

    // Runs the action as the session's user, with an administrator's full token: their filtered one
    // lacks the Administrators group's rights. Returns the action's result, or the Win32 error if acting
    // as the user failed.
    public static int Run(uint sessionId, Func<int> action)
    {
        if (!WTSQueryUserToken(sessionId, out var token))
        {
            return Marshal.GetLastPInvokeError();
        }

        var fullToken = GetLinkedToken(token, TokenLinkedToken, out var linked, nint.Size, out _) ? linked : 0;
        try
        {
            if (!ImpersonateLoggedOnUser(fullToken != 0 ? fullToken : token))
            {
                return Marshal.GetLastPInvokeError();
            }

            try
            {
                return action();
            }
            finally
            {
                if (!RevertToSelf())
                {
                    Environment.FailFast("UserHop couldn't stop acting as the caller.");
                }
            }
        }
        finally
        {
            if (fullToken != 0)
            {
                _ = Native.NativeMethods.CloseHandle(fullToken);
            }

            _ = Native.NativeMethods.CloseHandle(token);
        }
    }
}
