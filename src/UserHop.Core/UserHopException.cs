namespace UserHop;

// An expected failure whose message is written for the end user.
internal sealed class UserHopException : Exception
{
    public UserHopException()
    {
    }

    public UserHopException(string message)
        : base(message)
    {
    }

    public UserHopException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
