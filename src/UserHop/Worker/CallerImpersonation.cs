using System.Security.Principal;
using static UserHop.Native.NativeMethods;
using static UserHop.Native.ProcessMethods;

namespace UserHop;

// Lets a SYSTEM worker act as the caller for one call. Needs SYSTEM, for the caller's tokens.
internal static class CallerImpersonation
{
    private const int TokenLinkedToken = 19;

    // Runs the action as the caller, signed in to the session, with an administrator's full token: their
    // filtered one lacks the Administrators group's rights. Returns the action's result, or null if
    // UserHop couldn't act as the caller. Throws if someone else is now signed in to the session.
    public static int? Run(uint sessionId, SecurityIdentifier caller, Func<int> action)
    {
        if (!WTSQueryUserToken(sessionId, out var token))
        {
            return null;
        }

        var fullToken = GetLinkedToken(token, TokenLinkedToken, out var linked, nint.Size, out _) ? linked : 0;
        try
        {
            using (var identity = new WindowsIdentity(token))
            {
                if (identity.User != caller)
                {
                    throw new UserHopException("Another account is now signed in to the session that asked for the switch.");
                }
            }

            if (!ImpersonateLoggedOnUser(fullToken != 0 ? fullToken : token))
            {
                return null;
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
                _ = CloseHandle(fullToken);
            }

            _ = CloseHandle(token);
        }
    }
}
