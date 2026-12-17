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

    public static string Xml(Account caller, string workerPath) => Build(
        caller,
        workerPath,
        principal: $"""
                  <UserId>{caller.Sid.Value}</UserId>
                  <LogonType>InteractiveToken</LogonType>
            """,
        arguments: $"{WorkerRequest.Verb} $(Arg0)");

    // The caller's SID is fixed in the arguments: a SYSTEM process can't tell who started the task,
    // and only that caller is allowed to start it.
    public static string SystemXml(Account caller, string workerPath) => Build(
        caller,
        workerPath,
        principal: $"""
                  <UserId>{WellKnownSids.LocalSystem.Value}</UserId>
            """,
        arguments: $"{WorkerRequest.Verb} {caller.Sid.Value} $(Arg0)");

    private static string Build(Account caller, string workerPath, string principal, string arguments) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Author>UserHop</Author>
            <Description>Lets {SecurityElement.Escape(caller.QualifiedName)} switch to accounts whose passwords they stored with UserHop, without a password or UAC prompt. Started by UserHop shortcuts.</Description>
          </RegistrationInfo>
          <Principals>
            <Principal id="Author">
        {principal}
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>false</StartWhenAvailable>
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
