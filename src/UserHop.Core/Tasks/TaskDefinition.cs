using System.Security;
using System.Security.Principal;

namespace UserHop;

// The per-caller scheduled task that starts the worker elevated, without a UAC prompt. It runs either
// as the caller (admin accounts, the default) or as SYSTEM (standard accounts, or admins who choose it).
internal static class TaskDefinition
{
    public const string FolderName = "UserHop";
    public const string FolderPath = @"\" + FolderName;

    public static string TaskName(SecurityIdentifier caller) => caller.Value;

    // Admins and SYSTEM manage the task; only its caller may read and run it.
    public static string Sddl(SecurityIdentifier caller) => $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{caller.Value})";

    public const string CleanupSddl = "D:P(A;;FA;;;BA)(A;;FA;;;SY)";

    public static string Xml(Account caller, string workerPath) => Build(
        DescribeHops(caller),
        workerPath,
        principal: $"""
                  <UserId>{caller.Sid.Value}</UserId>
                  <LogonType>InteractiveToken</LogonType>
            """,
        arguments: $"{WorkerRequest.Verb} $(Arg0)");

    // The caller's SID is fixed in the arguments: a SYSTEM process can't tell who started the task,
    // and only that caller is allowed to start it.
    public static string SystemXml(Account caller, string workerPath) =>
        BuildAsSystem(DescribeHops(caller), workerPath, $"{WorkerRequest.Verb} {caller.Sid.Value} $(Arg0)");

    // The task of uninstall; see AccountCleanup.
    public static string CleanupXml(string workerPath, bool wait) => BuildAsSystem(
        "Removes the accounts' hops while UserHop is uninstalled.",
        workerPath,
        wait ? AccountCleanup.SystemVerb : $"{AccountCleanup.SystemVerb} {AccountCleanup.AllowLeftoversOption}");

    // What that task becomes while accounts are left to clean: it runs when anyone signs in, a little later so their
    // taskbar is there, and on the last day, or the first time the PC is on after it.
    public static string FinishXml(string programPath, DateOnly lastDay) => BuildAsSystem(
        "Finishes uninstalling UserHop: removes each account's hops when it signs in, then UserHop's program and this task.",
        programPath,
        $"{AccountCleanup.FinishVerb} {AccountCleanup.FormatDate(lastDay)}",
        triggers: $"""
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <Delay>PT30S</Delay>
                </LogonTrigger>
                <TimeTrigger>
                  <StartBoundary>{AccountCleanup.FormatDate(lastDay)}T00:00:00</StartBoundary>
                  <Enabled>true</Enabled>
                </TimeTrigger>
            """);

    private static string DescribeHops(Account caller) =>
        $"Lets {caller.QualifiedName} switch to accounts whose passwords they stored with UserHop, without a password or UAC prompt. Started by UserHop shortcuts.";

    private static string BuildAsSystem(string description, string workerPath, string arguments, string? triggers = null) => Build(
        description,
        workerPath,
        principal: $"""
                  <UserId>{WellKnownSids.LocalSystem.Value}</UserId>
            """,
        arguments,
        triggers);

    // A task with triggers waits its turn, so nobody's sign-in is missed while it runs for another one.
    private static string Build(string description, string workerPath, string principal, string arguments, string? triggers = null) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Author>UserHop</Author>
            <Description>{SecurityElement.Escape(description)}</Description>
          </RegistrationInfo>
          <Triggers>
        {triggers}
          </Triggers>
          <Principals>
            <Principal id="Author">
        {principal}
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>{(triggers is null ? "IgnoreNew" : "Queue")}</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>{(triggers is null ? "false" : "true")}</StartWhenAvailable>
            <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
            <IdleSettings>
              <StopOnIdleEnd>false</StopOnIdleEnd>
              <RestartOnIdle>false</RestartOnIdle>
            </IdleSettings>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <RunOnlyIfIdle>false</RunOnlyIfIdle>
            <WakeToRun>false</WakeToRun>
            <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
            <Priority>4</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(workerPath)}</Command>
              <Arguments>{arguments}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;
}
