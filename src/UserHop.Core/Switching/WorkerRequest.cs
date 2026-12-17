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
// Tasks that run as SYSTEM put the caller's SID before that argument, fixed when the task was created;
// tasks that run as the caller don't, because the worker's own identity is the caller.
internal readonly record struct WorkerRequest(WorkerOperation Operation, SecurityIdentifier Target, SecurityIdentifier? Caller = null)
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
            WorkerOperation.Forget => ForgetToken,
            _ => throw new InvalidOperationException($"No task argument for {Operation}."),
        };
        return $"{token}:{Target.Value}";
    }

    public static bool TryParse(IReadOnlyList<string> args, out WorkerRequest request)
    {
        request = default;
        if (args.Count is not (2 or 3) || args[0] != Verb)
        {
            return false;
        }

        SecurityIdentifier? caller = null;
        if (args.Count == 3)
        {
            if (!SidText.TryParse(args[1], out var fixedCaller))
            {
                return false;
            }

            caller = fixedCaller;
        }

        var parts = args[^1].Split(':');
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

        request = new WorkerRequest(operation.Value, target, caller);
        return true;
    }
}
