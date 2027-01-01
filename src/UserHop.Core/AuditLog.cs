using Microsoft.Win32;
using static UserHop.Native.NativeMethods;

namespace UserHop;

internal enum AuditEvent
{
    Hopped = 1000,
    HoppedToSignInScreen = 1001,
    HopFailed = 1002,
    PasswordStored = 1003,
    PasswordRejected = 1004,
    RequestDenied = 1005,
    HookFailed = 1006,
    PasswordDeleted = 1007,
    SwitchedAsSystem = 1008,
    SignedIn = 1009,
    CleanupIncomplete = 1010,
    UninstallFailed = 1011,
}

// Writes to the Application event log. Never logs passwords, and never throws: auditing must not
// stop a hop.
internal static unsafe class AuditLog
{
    public const string Source = "UserHop";

    private const string SourceKeyPath = @"SYSTEM\CurrentControlSet\Services\EventLog\Application\" + Source;

    // Ships with Windows (.NET Framework 4.x) and formats any event ID as just its message text.
    private const string MessageFile = @"%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll";

    public static void Register()
    {
        using var key = Registry.LocalMachine.CreateSubKey(SourceKeyPath);
        key.SetValue("EventMessageFile", MessageFile, RegistryValueKind.ExpandString);
        key.SetValue("TypesSupported", 7, RegistryValueKind.DWord);
    }

    public static void Unregister() => Registry.LocalMachine.DeleteSubKeyTree(SourceKeyPath, throwOnMissingSubKey: false);

    public static void Information(AuditEvent auditEvent, string message) => Write(EventLogInformation, auditEvent, message);

    public static void Warning(AuditEvent auditEvent, string message) => Write(EventLogWarning, auditEvent, message);

    public static void Error(AuditEvent auditEvent, string message) => Write(EventLogError, auditEvent, message);

    private static void Write(ushort type, AuditEvent auditEvent, string message)
    {
        var eventLog = RegisterEventSource(null, Source);
        if (eventLog == 0)
        {
            return;
        }

        try
        {
            fixed (char* text = message)
            {
                var strings = stackalloc char*[1];
                strings[0] = text;
                _ = ReportEvent(eventLog, type, 0, (uint)auditEvent, 0, 1, 0, strings, 0);
            }
        }
        finally
        {
            _ = DeregisterEventSource(eventLog);
        }
    }
}
