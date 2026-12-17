using System.Security.Principal;

namespace UserHop.Tests;

public sealed class WorkerRequestTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string CallerSid = "S-1-5-21-1-2-3-1002";

    [Theory]
    [InlineData(WorkerOperation.Hop, "hop:" + Sid)]
    [InlineData(WorkerOperation.SetPassword, "password:" + Sid)]
    [InlineData(WorkerOperation.Forget, "forget:" + Sid)]
    internal void RoundTripsThroughTheTaskArgument(WorkerOperation operation, string expectedArgument)
    {
        var request = new WorkerRequest(operation, new SecurityIdentifier(Sid));

        Assert.Equal(expectedArgument, request.ToTaskArgument());
        Assert.True(WorkerRequest.TryParse(["worker", expectedArgument], out var parsed));
        Assert.Equal(request, parsed);
    }

    [Fact]
    public void ReadsTheCallerFixedInASystemTask()
    {
        Assert.True(WorkerRequest.TryParse(["worker", CallerSid, "hop:" + Sid], out var request));

        Assert.Equal(new SecurityIdentifier(CallerSid), request.Caller);
        Assert.Equal(new SecurityIdentifier(Sid), request.Target);
    }

    [Theory]
    [InlineData]
    [InlineData("worker")]
    [InlineData("hop:" + Sid)]
    [InlineData("other", "hop:" + Sid)]
    [InlineData("worker", "hop:" + Sid, "extra")]
    [InlineData("worker", "jump:" + Sid)]
    [InlineData("worker", "HOP:" + Sid)]
    [InlineData("worker", "hop:" + Sid + ":extra")]
    [InlineData("worker", "hop:alice")]
    [InlineData("worker", "hop: " + Sid)]
    [InlineData("worker", "hop:" + Sid + "\" --other \"x")]
    [InlineData("worker", "hop:S-1-5-21-1-2-3-01001")]
    [InlineData("worker", "hop:S-1-5-21-1-2-3-")]
    [InlineData("worker", "alice", "hop:" + Sid)]
    [InlineData("worker", "S-1-5-21-1-2-3-01002", "hop:" + Sid)]
    [InlineData("worker", CallerSid, "hop:" + Sid, "extra")]
    [InlineData("worker", CallerSid, "x", "hop:" + Sid)]
    public void RejectsAnythingButTheExactFormat(params string[] args) =>
        Assert.False(WorkerRequest.TryParse(args, out _));
}
