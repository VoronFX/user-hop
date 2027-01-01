using System.Security.Principal;
using System.Xml.Linq;

namespace UserHop.Tests;

public sealed class TaskDefinitionTests
{
    private static readonly XNamespace s_task = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private static readonly Account s_alice = new(new SecurityIdentifier("S-1-5-21-1-2-3-1001"), "PC", "alice & co");

    [Fact]
    public void RunsTheWorkerElevatedInTheUsersOwnSessionWithTheLaunchersArgument()
    {
        var xml = XDocument.Parse(TaskDefinition.Xml(s_alice, @"C:\Program Files\User & Hop\UserHop.exe"));

        var principal = xml.Descendants(s_task + "Principal").Single();
        Assert.Equal(s_alice.Sid.Value, principal.Element(s_task + "UserId")?.Value);
        Assert.Equal("InteractiveToken", principal.Element(s_task + "LogonType")?.Value);
        Assert.Equal("HighestAvailable", principal.Element(s_task + "RunLevel")?.Value);

        var exec = xml.Descendants(s_task + "Exec").Single();
        Assert.Equal(@"C:\Program Files\User & Hop\UserHop.exe", exec.Element(s_task + "Command")?.Value);
        Assert.Equal("worker $(Arg0)", exec.Element(s_task + "Arguments")?.Value);
    }

    [Fact]
    public void RunsTheSystemWorkerWithTheCallerFixedBeforeTheLaunchersArgument()
    {
        var xml = XDocument.Parse(TaskDefinition.SystemXml(s_alice, @"C:\Program Files\UserHop\UserHop.exe"));

        var principal = xml.Descendants(s_task + "Principal").Single();
        Assert.Equal("S-1-5-18", principal.Element(s_task + "UserId")?.Value);
        Assert.Null(principal.Element(s_task + "LogonType"));
        Assert.Equal("HighestAvailable", principal.Element(s_task + "RunLevel")?.Value);
        Assert.Equal("worker S-1-5-21-1-2-3-1001 $(Arg0)", xml.Descendants(s_task + "Arguments").Single().Value);
    }

    [Theory]
    [InlineData(true, "clean-accounts")]
    [InlineData(false, "clean-accounts --allow-leftovers")]
    public void RunsTheUninstallCleanupAsSystemWithFixedArgumentsForAdministratorsOnly(bool wait, string arguments)
    {
        var xml = XDocument.Parse(TaskDefinition.CleanupXml(@"C:\Program Files\UserHop\UserHop.exe", wait));

        Assert.Equal("S-1-5-18", xml.Descendants(s_task + "UserId").Single().Value);
        Assert.Equal(arguments, xml.Descendants(s_task + "Arguments").Single().Value);
        Assert.Empty(xml.Descendants(s_task + "Triggers").Single().Elements());
        Assert.Equal("D:P(A;;FA;;;BA)(A;;FA;;;SY)", TaskDefinition.CleanupSddl);
    }

    [Fact]
    public void FinishesUninstallingAtAnyonesSignInAndOnTheLastDay()
    {
        var xml = XDocument.Parse(TaskDefinition.FinishXml(@"C:\Program Files\UserHop\UserHop.exe", new DateOnly(2027, 1, 31)));

        var principal = xml.Descendants(s_task + "Principal").Single();
        Assert.Equal("S-1-5-18", principal.Element(s_task + "UserId")?.Value);
        Assert.Equal("finish-uninstall 2027-01-31", xml.Descendants(s_task + "Arguments").Single().Value);

        var signIn = xml.Descendants(s_task + "LogonTrigger").Single();
        Assert.Null(signIn.Element(s_task + "UserId"));
        Assert.Equal("2027-01-31T00:00:00", xml.Descendants(s_task + "TimeTrigger").Single().Element(s_task + "StartBoundary")?.Value);
        Assert.Equal("true", xml.Descendants(s_task + "StartWhenAvailable").Single().Value);
        Assert.Equal("Queue", xml.Descendants(s_task + "MultipleInstancesPolicy").Single().Value);
    }

    [Fact]
    public void TellsWhichIdentityATaskRunsAs()
    {
        Assert.Equal(TaskKind.User, HopTask.KindFromXml(TaskDefinition.Xml(s_alice, @"C:\Program Files\UserHop\UserHop.exe")));
        Assert.Equal(TaskKind.System, HopTask.KindFromXml(TaskDefinition.SystemXml(s_alice, @"C:\Program Files\UserHop\UserHop.exe")));
    }

    [Fact]
    public void LetsOnlyItsOwnUserReadAndRunTheTask() =>
        Assert.Equal("D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;S-1-5-21-1-2-3-1001)", TaskDefinition.Sddl(s_alice.Sid));
}
