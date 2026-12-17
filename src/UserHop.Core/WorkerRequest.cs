using System.Security.Principal;

namespace UserHop;

internal enum WorkerOperation
{
    Hop,
    SetPassword,
    Forget,
}

// What the launcher asks the elevated worker to do, passed through the scheduled task as a single
// argument. The worker runs with admin rights, so parsing accepts nothing but the exact format.
internal readonly record struct WorkerRequest(WorkerOperation Operation, SecurityIdentifier Target)
{
    public const string Verb = "worker";

    private const string HopToken = "hop";
    private const string PasswordToken = "password";
    private const string ForgetToken = "forget";

    public string ToTaskArgument()
    {
        var token = Operation switch
        {
            WorkerOperation.Hop => HopToken,
            WorkerOperation.SetPassword => PasswordToken,
            _ => ForgetToken,
        };
        return $"{token}:{Target.Value}";
    }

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
            ForgetToken => WorkerOperation.Forget,
            _ => null,
        };

        if (parts.Length != 2 || operation is null || !SidText.TryParse(parts[1], out var target))
        {
            return false;
        }

        request = new WorkerRequest(operation.Value, target);
        return true;
    }
}
