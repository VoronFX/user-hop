using System.Security;
using System.Security.Principal;

namespace UserHop;

// The per-user scheduled task that starts the worker elevated, without a UAC prompt.
internal static class TaskDefinition
{
    public const string FolderName = "UserHop";
    public const string FolderPath = @"\" + FolderName;

    public static string TaskName(SecurityIdentifier user) => user.Value;

    // Admins and SYSTEM manage the task; only its own user may read and run it.
    public static string Sddl(SecurityIdentifier user) => $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{user.Value})";

    public static string Xml(Account user, string workerPath) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Author>UserHop</Author>
            <Description>Lets {SecurityElement.Escape(user.QualifiedName)} switch to accounts whose passwords they stored with UserHop, without a password or UAC prompt. Started by UserHop shortcuts.</Description>
          </RegistrationInfo>
          <Principals>
            <Principal id="Author">
              <UserId>{user.Sid.Value}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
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
              <Arguments>{WorkerRequest.Verb} $(Arg0)</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;
}
