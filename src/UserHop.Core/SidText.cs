using System.Buffers;
using System.Security.Principal;

namespace UserHop;

// Strict SID parsing for values that arrive from a less trusted side (a task argument or the
// service pipe). Accepts only the canonical form, so no two strings name the same account.
internal static class SidText
{
    private static readonly SearchValues<char> s_sidCharacters = SearchValues.Create("0123456789-");

    public static bool TryParse(string value, out SecurityIdentifier sid)
    {
        sid = null!;
        if (!value.StartsWith("S-1-", StringComparison.Ordinal) || value.AsSpan(4).ContainsAnyExcept(s_sidCharacters))
        {
            return false;
        }

        try
        {
            sid = new SecurityIdentifier(value);
            return sid.Value == value;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
