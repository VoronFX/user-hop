using System.Buffers;
using System.Security.Principal;

namespace UserHop;

internal enum WorkerOperation
{
    Hop,
    SetPassword,
}

// What the launcher asks the elevated worker to do, passed through the scheduled task as a single
// argument. The worker runs with admin rights, so parsing accepts nothing but the exact format.
internal readonly record struct WorkerRequest(WorkerOperation Operation, SecurityIdentifier Target)
{
    public const string Verb = "worker";

    private const string HopToken = "hop";
    private const string PasswordToken = "password";

    private static readonly SearchValues<char> s_sidCharacters = SearchValues.Create("0123456789-");

    public string ToTaskArgument() =>
        $"{(Operation == WorkerOperation.Hop ? HopToken : PasswordToken)}:{Target.Value}";

    public static bool TryParse(IReadOnlyList<string> args, out WorkerRequest request)
    {
        request = default;
        if (args.Count != 2 || args[0] != Verb)
        {
            return false;
        }

        var parts = args[1].Split(':');
        WorkerOperation? operation = parts[0] switch
        {
            HopToken => WorkerOperation.Hop,
            PasswordToken => WorkerOperation.SetPassword,
            _ => null,
        };

        if (parts.Length != 2 || operation is null || !TryParseSid(parts[1], out var target))
        {
            return false;
        }

        request = new WorkerRequest(operation.Value, target);
        return true;
    }

    private static bool TryParseSid(string value, out SecurityIdentifier sid)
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
