using System.Security.Principal;

namespace UserHop;

internal static class WellKnownSids
{
    public static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
}
