# Helpers shared by the integration suites. They drive the published UserHop.exe and
# check the results in the registry, Task Scheduler and the file system.
# Dot-source it into a suite only, and call its functions from that suite: they read the suite's script
# variables ($script:..., $me, $targetSid), which PowerShell looks up in whichever script is running.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class UserHopTestNative
{
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(IntPtr token, int informationClass, out int information, int length, out int returnLength);

    [DllImport("kernel32.dll")]
    public static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll")]
    static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    // 2 = elevated through UAC (a split token), 1 = no split token (UAC off, or a service), 3 = limited.
    public static int ElevationType()
    {
        int type, length;
        using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            return GetTokenInformation(identity.Token, 18, out type, 4, out length) ? type : 0;
        }
    }

    public static uint CurrentSessionId()
    {
        uint session;
        ProcessIdToSessionId((uint)System.Diagnostics.Process.GetCurrentProcess().Id, out session);
        return session;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool LogonUser(string userName, string domain, IntPtr password, int logonType, int logonProvider, out IntPtr token);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

    public static bool IsProcessElevated(int processId)
    {
        var process = OpenProcess(0x1000, false, processId);
        if (process == IntPtr.Zero) return false;
        try
        {
            IntPtr token;
            if (!OpenProcessToken(process, 0x8, out token)) return false;
            try
            {
                int elevated, length;
                return GetTokenInformation(token, 20, out elevated, 4, out length) && elevated != 0;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    [DllImport("user32.dll")]
    static extern void keybd_event(byte key, byte scan, int flags, UIntPtr extraInfo);

    // Presses the keys in order, then releases them in reverse.
    public static void PressKeys(byte[] keys)
    {
        foreach (var key in keys) keybd_event(key, 0, 0, UIntPtr.Zero);
        for (var i = keys.Length - 1; i >= 0; i--) keybd_event(keys[i], 0, 2, UIntPtr.Zero);
    }

    // 0 if Windows accepts the password for an interactive sign-in, otherwise the Win32 error.
    public static int CheckPassword(string userName, IntPtr password)
    {
        IntPtr token;
        if (!LogonUser(userName, ".", password, 2, 0, out token)) return Marshal.GetLastWin32Error();
        CloseHandle(token);
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SessionInfo
    {
        public int SessionId;
        public IntPtr WinStationName;
        public int State;
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr memory);

    // Whether the session has a screen, local or remote.
    public static bool SessionIsActive(int sessionId)
    {
        IntPtr buffer;
        int bytes;
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, 8, out buffer, out bytes)) return false;
        var state = Marshal.ReadInt32(buffer);
        WTSFreeMemory(buffer);
        return state == 0;
    }

    static string QueryText(int sessionId, int infoClass)
    {
        IntPtr buffer;
        int bytes;
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, infoClass, out buffer, out bytes)) return null;
        var text = Marshal.PtrToStringUni(buffer);
        WTSFreeMemory(buffer);
        return text;
    }

    // "Console", or a Remote Desktop connection such as "RDP-Tcp#0"; empty for a disconnected session.
    public static string StationName(int sessionId) { return QueryText(sessionId, 6); }

    // Empty for a session nobody is signed in to, such as the sign-in screen's.
    public static string SessionUserName(int sessionId) { return QueryText(sessionId, 5); }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr OpenInputDesktop(int flags, bool inherit, int access);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr handle, int index, System.Text.StringBuilder info, int length, out int needed);

    [DllImport("user32.dll")]
    static extern bool CloseDesktop(IntPtr desktop);

    // The desktop that takes input in this session: "Default", or while it's locked, the Winlogon desktop,
    // which only SYSTEM may open, so others get "unavailable (5)".
    public static string InputDesktopName()
    {
        var desktop = OpenInputDesktop(0, false, 0x0001);
        if (desktop == IntPtr.Zero) return "unavailable (" + Marshal.GetLastWin32Error() + ")";
        try
        {
            var name = new System.Text.StringBuilder(256);
            int needed;
            return GetUserObjectInformation(desktop, 2, name, name.Capacity * 2, out needed) ? name.ToString() : "unknown";
        }
        finally { CloseDesktop(desktop); }
    }

    // The session of a signed-in user, or -1.
    public static int FindSession(string userName)
    {
        IntPtr sessions;
        int count;
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out sessions, out count)) return -1;
        try
        {
            var size = Marshal.SizeOf(typeof(SessionInfo));
            for (var i = 0; i < count; i++)
            {
                var session = (SessionInfo)Marshal.PtrToStructure(new IntPtr(sessions.ToInt64() + i * size), typeof(SessionInfo));
                IntPtr buffer;
                int bytes;
                if (session.SessionId != 0 && WTSQuerySessionInformation(IntPtr.Zero, session.SessionId, 5, out buffer, out bytes))
                {
                    var name = Marshal.PtrToStringUni(buffer);
                    WTSFreeMemory(buffer);
                    if (string.Equals(name, userName, StringComparison.OrdinalIgnoreCase)) return session.SessionId;
                }
            }

            return -1;
        }
        finally
        {
            WTSFreeMemory(sessions);
        }
    }
}
'@

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$script:Results = New-Object System.Collections.Generic.List[object]

# A suite's -Only pattern: tests whose names don't match it don't run, except the -Setup ones that
# later tests build on.
$script:TestFilter = $null

# Whether a password may be typed into a prompt drawn by Windows 11's credential broker; see Test-PromptOwner.
$script:BrokerPromptsAllowed = $false

function Invoke-Test([string]$Name, [scriptblock]$Body, [switch]$Setup) {
    if ($script:TestFilter -and -not $Setup -and $Name -notmatch $script:TestFilter) { return }
    try {
        & $Body
        $script:Results.Add([pscustomobject]@{ Name = $Name; Outcome = 'Passed'; Detail = '' })
        Write-Host "PASS  $Name" -ForegroundColor Green
    }
    catch [System.Management.Automation.RuntimeException] {
        if ($_.Exception.Message -like 'SKIP:*') {
            $script:Results.Add([pscustomobject]@{ Name = $Name; Outcome = 'Skipped'; Detail = $_.Exception.Message.Substring(5).Trim() })
            Write-Host "SKIP  $Name ($($_.Exception.Message.Substring(5).Trim()))" -ForegroundColor Yellow
        }
        else {
            $where = "$([IO.Path]::GetFileName($_.InvocationInfo.ScriptName)):$($_.InvocationInfo.ScriptLineNumber)"
            $script:Results.Add([pscustomobject]@{ Name = $Name; Outcome = 'Failed'; Detail = "$($_.Exception.Message) ($where)" })
            Write-Host "FAIL  $Name`n      $($_.Exception.Message) ($where)" -ForegroundColor Red
        }
    }
}

function Skip-Test([string]$Reason) { throw "SKIP: $Reason" }

function Write-Summary {
    $failed = @($script:Results | Where-Object Outcome -eq 'Failed')
    $passed = @($script:Results | Where-Object Outcome -eq 'Passed').Count
    $skipped = @($script:Results | Where-Object Outcome -eq 'Skipped').Count
    Write-Host ''
    Write-Host "$passed passed, $($failed.Count) failed, $skipped skipped."
    foreach ($test in $failed) { Write-Host "  FAILED: $($test.Name): $($test.Detail)" -ForegroundColor Red }
    return $failed.Count
}

function Assert-True($Condition, [string]$Message) {
    if (-not $Condition) { throw "Expected $Message" }
}

function Assert-Equal($Expected, $Actual, [string]$What) {
    if ($Expected -ne $Actual) { throw "$What`: expected '$Expected', got '$Actual'" }
}

function Assert-Output($Result, [string]$Pattern) {
    if ($Result.Output -notmatch $Pattern) { throw "Expected output matching '$Pattern', got:`n$($Result.Output)" }
}

function Assert-ExitCode($Result, [int]$Expected) {
    if ($Result.ExitCode -ne $Expected) { throw "Expected exit code $Expected, got $($Result.ExitCode). Output:`n$($Result.Output)" }
}

function Test-UacElevated { [UserHopTestNative]::ElevationType() -eq 2 }

# Whether this session can send hop requests: UserHop refuses them from a session without a screen,
# such as a CI runner's service session.
function Test-DesktopSession { [UserHopTestNative]::SessionIsActive([int][UserHopTestNative]::CurrentSessionId()) }

function Test-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Join-Arguments([string[]]$Arguments) {
    ($Arguments | ForEach-Object { if ($_ -match '[\s"]' -or $_ -eq '') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '
}

# Runs a program and returns its exit code and combined output. Kills it after the timeout, so a stuck
# dialog can't hang the run. With -Credential it runs as that local account, and only with -LoadProfile with
# that account's own registry and folders.
function Invoke-Program([string]$Path, [string[]]$Arguments = @(), [string]$InputText, [int]$TimeoutSeconds = 60, [pscredential]$Credential, [switch]$LoadProfile) {
    $info = New-Object Diagnostics.ProcessStartInfo($Path, (Join-Arguments $Arguments))
    $info.UseShellExecute = $false
    if ($Credential) {
        $info.UserName = $Credential.UserName
        $info.Password = $Credential.Password
        $info.Domain = '.'
        $info.LoadUserProfile = $LoadProfile
        $info.WorkingDirectory = Split-Path $Path
        $info.CreateNoWindow = $true
    }

    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardInput = $PSBoundParameters.ContainsKey('InputText')

    # .NET Framework encodes standard input with the console's input encoding, and writes its byte
    # order mark first if it has one.
    $consoleEncoding = [Console]::InputEncoding
    if ($info.RedirectStandardInput) { try { [Console]::InputEncoding = New-Object Text.UTF8Encoding($false) } catch [IO.IOException] { } }
    # A console program started here shares this console, so it decodes the input the same way.
    try {
        $process = [Diagnostics.Process]::Start($info)
        if ($info.RedirectStandardInput) {
            $process.StandardInput.Write($InputText)
            $process.StandardInput.Close()
        }

        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            $process.Kill()
            throw "$([IO.Path]::GetFileName($Path)) $($Arguments -join ' ') didn't finish within $TimeoutSeconds seconds."
        }
    }
    finally { if ($info.RedirectStandardInput) { try { [Console]::InputEncoding = $consoleEncoding } catch [IO.IOException] { } } }

    [pscustomobject]@{ ExitCode = $process.ExitCode; Output = ($stdout.Result + $stderr.Result).Trim() }
}

# Three folders: scripts the suite runs go where only administrators can write, so no unelevated program
# can swap them; outputs of unelevated steps go where the user can write; and what elevated steps and
# SYSTEM read and write, including a copy of this kit, goes where only administrators and SYSTEM can read.
function New-TestFolders {
    $name = "UserHopTests-$([Guid]::NewGuid().ToString('N'))"
    $security = New-Object Security.AccessControl.DirectorySecurity
    $security.SetSecurityDescriptorSddlForm("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value))")
    $script:ScriptDirectory = [IO.Directory]::CreateDirectory((Join-Path $env:ProgramData $name), $security).FullName
    $security.SetSecurityDescriptorSddlForm('O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
    $script:SystemDirectory = [IO.Directory]::CreateDirectory((Join-Path $script:ScriptDirectory 'system'), $security).FullName
    $script:KitCopy = Join-Path $script:SystemDirectory 'TestKit.ps1'
    Copy-Item (Join-Path $PSScriptRoot 'TestKit.ps1') $script:KitCopy
    $script:WorkDirectory = (New-Item -ItemType Directory (Join-Path $env:TEMP $name)).FullName
}

# The output folder by rmdir, which deletes links in it instead of following them.
function Remove-TestFolders {
    if ($script:ScriptDirectory -and (Test-Path $script:ScriptDirectory)) { Remove-Item $script:ScriptDirectory -Recurse -Force }
    if ($script:WorkDirectory -and (Test-Path $script:WorkDirectory)) { & "$env:SystemRoot\System32\cmd.exe" /d /c rmdir /s /q "$script:WorkDirectory" }
}

function Test-VirtualMachine { (Get-CimInstance Win32_ComputerSystem).Model -match 'Virtual Machine|VirtualBox|VMware' }

# Quotes text for a single-quoted string in generated PowerShell code.
function ConvertTo-Literal([string]$Text) { "'" + ($Text -replace "'", "''") + "'" }

# Starts a process as SYSTEM on another session's desktop, as PsExec -s -i does, for steps that must act
# where the session's own programs can't. Compiled by the SYSTEM step that uses it.
$script:SessionLauncherCode = @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static class SessionLauncher
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, XChars, YChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved3, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr token, int access, IntPtr attributes, int level, int type, out IntPtr duplicate);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr token, int infoClass, ref int value, int length);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr token, string application, string commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, int flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInformation information);
    [DllImport("kernel32.dll")] static extern int WaitForSingleObject(IntPtr handle, int milliseconds);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, int exitCode);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    // Runs a command line as SYSTEM on the session's desktop and waits for it.
    public static void Run(int sessionId, string commandLine, int timeoutMilliseconds)
    {
        IntPtr token, primary;
        if (!OpenProcessToken(GetCurrentProcess(), 0xF01FF, out token)) throw new Win32Exception();
        try
        {
            if (!DuplicateTokenEx(token, 0xF01FF, IntPtr.Zero, 2, 1, out primary)) throw new Win32Exception();
        }
        finally { CloseHandle(token); }

        try
        {
            if (!SetTokenInformation(primary, 12, ref sessionId, 4)) throw new Win32Exception();
            var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)), Desktop = @"winsta0\default" };
            ProcessInformation process;
            if (!CreateProcessAsUser(primary, null, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0x08000000, IntPtr.Zero, null, ref startup, out process)) throw new Win32Exception();
            if (WaitForSingleObject(process.Process, timeoutMilliseconds) != 0) TerminateProcess(process.Process, 1);
            CloseHandle(process.Process);
            CloseHandle(process.Thread);
        }
        finally { CloseHandle(primary); }
    }
}
'@

# Runs PowerShell code as a scheduled task's principal and returns its exit code and output. The code
# goes in $ScriptFolder, which the principal must be able to read, its results in $OutputFolder, which it
# must be able to write. With -Session, a SYSTEM task starts it as SYSTEM in that session instead. With
# no principal, it runs in a child process of this one.
function Invoke-Step([string]$Code, $Principal, [string]$ScriptFolder, [string]$OutputFolder, [long]$Session = -1, [int]$TimeoutSeconds = 60) {
    $id = [Guid]::NewGuid().ToString('N')
    $output = (New-Item -ItemType Directory (Join-Path $OutputFolder $id)).FullName
    $step = Join-Path $ScriptFolder "$id.ps1"
    Set-Content $step -Encoding UTF8 -Value @"
`$global:LASTEXITCODE = 0
try { `$text = & { $Code } 2>&1 | Out-String -Width 4096 }
catch { `$text = "Failed: `$(`$_.Exception.Message)"; `$global:LASTEXITCODE = 99 }
Set-Content -LiteralPath '$output\output.txt' -Value `$text -Encoding UTF8
Set-Content -LiteralPath '$output\exit.txt' -Value `$LASTEXITCODE
"@
    $powershell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $run = $step
    if ($Session -ge 0) {
        $run = Join-Path $ScriptFolder "$id-launch.ps1"
        Set-Content $run -Encoding UTF8 -Value @"
Add-Type -TypeDefinition @'
$($script:SessionLauncherCode)
'@
try { [SessionLauncher]::Run($Session, '"$powershell" -NoProfile -ExecutionPolicy Bypass -File "$step"', $($TimeoutSeconds * 1000)) }
catch { Set-Content -LiteralPath '$output\output.txt' -Value "Couldn't start the step: `$(`$_.Exception.Message)"; Set-Content -LiteralPath '$output\exit.txt' -Value 98 }
"@
        $Principal = Get-SystemPrincipal
    }

    try {
        if ($Principal) {
            $name = "UserHopTests-$id"
            $action = New-ScheduledTaskAction -Execute $powershell -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$run`""
            Register-ScheduledTask -TaskName $name -Action $action -Principal $Principal | Out-Null
            try {
                Start-ScheduledTask -TaskName $name
                $deadline = (Get-Date).AddSeconds($TimeoutSeconds + 15)
                while (-not (Test-Path "$output\exit.txt")) {
                    if ((Get-Date) -gt $deadline) {
                        # Ends the step's processes; only here, as a finished step may have started hooks.
                        Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
                        throw "A step didn't finish within $TimeoutSeconds seconds."
                    }

                    Start-Sleep -Milliseconds 200
                }
            }
            finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
        }
        else { $null = Invoke-Program $powershell @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $run) -TimeoutSeconds $TimeoutSeconds }
    }
    finally { Remove-Item $step, $run -ErrorAction SilentlyContinue }

    Start-Sleep -Milliseconds 200
    if (-not (Test-Path "$output\exit.txt")) { return [pscustomobject]@{ ExitCode = 98; Output = 'The step left no result.' } }
    [pscustomobject]@{ ExitCode = [int](Get-Content "$output\exit.txt" -Raw).Trim(); Output = (Get-Content "$output\output.txt" -Raw).Trim() }
}

# Runs PowerShell code without administrator rights and returns its output and $LASTEXITCODE. From a
# UAC-elevated process that takes a scheduled task with the limited token in this session; otherwise this
# process has no rights to shed and runs it in a child process.
function Invoke-AsUser([string]$Code, [int]$TimeoutSeconds = 60) {
    $principal = if (Test-UacElevated) {
        New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
    }
    Invoke-Step $Code $principal $script:ScriptDirectory $script:WorkDirectory -TimeoutSeconds $TimeoutSeconds
}

# Runs PowerShell code as another signed-in administrator, elevated, in that account's session.
function Invoke-AsAdmin([string]$Account, [string]$Code, [int]$TimeoutSeconds = 60) {
    $principal = New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$Account" -LogonType Interactive -RunLevel Highest
    Invoke-Step $Code $principal $script:SystemDirectory $script:SystemDirectory -TimeoutSeconds $TimeoutSeconds
}

# Runs PowerShell code as SYSTEM in another session.
function Invoke-AsSystemIn([long]$Session, [string]$Code, [int]$TimeoutSeconds = 120) {
    Invoke-Step $Code $null $script:SystemDirectory $script:SystemDirectory -Session $Session -TimeoutSeconds $TimeoutSeconds
}

# UserHop.exe without administrator rights: add, remove and hotkey refuse to run elevated through UAC.
# Windows PowerShell quotes an argument with spaces but doesn't escape quotes inside it, hence the \".
function Invoke-Unelevated([string[]]$Arguments, [int]$TimeoutSeconds = 60) {
    $quoted = ($Arguments | ForEach-Object { "'" + ($_ -replace '"', '\"' -replace "'", "''") + "'" }) -join ', '
    Invoke-AsUser "& '$($script:Cli)' @($quoted)" -TimeoutSeconds $TimeoutSeconds
}

# Starts a program without administrator rights and doesn't wait for it, through a scheduled task as in
# Invoke-AsUser. Stop-AsUser with the returned name deletes the task.
function Start-AsUser([string]$Path, [string]$Arguments) {
    if (-not (Test-UacElevated)) {
        $info = New-Object Diagnostics.ProcessStartInfo($Path, $Arguments)
        $null = [Diagnostics.Process]::Start($info)
        return $null
    }

    $name = "UserHopTests-$([Guid]::NewGuid().ToString('N'))"
    $action = if ($Arguments) { New-ScheduledTaskAction -Execute $Path -Argument $Arguments } else { New-ScheduledTaskAction -Execute $Path }
    $principal = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal | Out-Null
    Start-ScheduledTask -TaskName $name
    $name
}

function Stop-AsUser([string]$Name) {
    if (-not $Name) { return }
    Stop-ScheduledTask -TaskName $Name -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $Name -Confirm:$false -ErrorAction SilentlyContinue
}

# --- Windows --------------------------------------------------------------------------------------

# Listing the desktop's windows can fail while windows open or close, so it's retried; a window that
# closes while it's read just doesn't match.
function Find-Windows([scriptblock]$Match) {
    for ($attempt = 1; ; $attempt++) {
        try {
            $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition)
            break
        }
        catch {
            if ($attempt -eq 10) { throw }
            Start-Sleep -Milliseconds 200
        }
    }

    @($windows | Where-Object {
        try { & $Match $_ }
        catch { if ($_.Exception.GetBaseException() -is [Windows.Automation.ElementNotAvailableException]) { $false } else { throw } }
    })
}

function Find-Window([scriptblock]$Match, [int]$TimeoutSeconds = 15) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $found = @(Find-Windows $Match)
        if ($found) { return $found[0] }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    $null
}

function Find-Element($Parent, [string]$AutomationId) {
    $Parent.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $AutomationId)))
}

function Get-Texts($Window) {
    @($Window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }) -join ' | '
}

function Invoke-Element($Element) { $Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }

# A button or command link whose name starts with the text; a command link's name includes its second line.
function Find-Button($Window, [string]$Text) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
    @($Window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition) | Where-Object { $_.Current.Name -like "$Text*" })
}

function Invoke-Button($Window, [string]$Text) {
    $buttons = @(Find-Button $Window $Text)
    Assert-True $buttons "a '$Text' button; the window shows: $(Get-Texts $Window)"
    Write-Host "      $(Get-Date -Format 'HH:mm:ss.fff') click '$($buttons[0].Current.Name)'"
    Invoke-Element $buttons[0]
}

# UserHop's window pages are task dialogs in one window, so a page is found by the text it shows. The
# parameter names differ from Find-Window's: the check below reads them from this function's scope.
function Wait-Page([scriptblock]$Window, [string]$Text, [int]$TimeoutSeconds = 15) {
    $page = Find-Window { param($w) (& $Window $w) -and (Get-Texts $w) -match $Text } -TimeoutSeconds $TimeoutSeconds
    Assert-True $page "a UserHop page matching '$Text'"
    Write-Host "      $(Get-Date -Format 'HH:mm:ss.fff') page: $(Get-Texts $page)"
    $page
}

# --- Sessions -------------------------------------------------------------------------------------
# Suites that switch set $mySession to this account's session first.

function Get-SystemPrincipal { New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest }

# Temporary SYSTEM tasks of this run, reused for each step.
function Get-TemporaryTaskName([string]$Purpose) { "UserHopTests-$Purpose-$PID" }

# -1 while the console is between sessions.
function Get-ConsoleSession {
    $session = [UserHopTestNative]::WTSGetActiveConsoleSessionId()
    if ($session -eq [uint32]::MaxValue) { -1 } else { [long]$session }
}

function Wait-Console([long]$Session, [int]$TimeoutSeconds = 20) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-ConsoleSession) -ne $Session) {
        if ((Get-Date) -gt $deadline) { return $false }
        Start-Sleep -Milliseconds 250
    }

    $true
}

# Connects a session to the screen, or to a Remote Desktop connection given its station name (such as
# RDP-Tcp#0). As SYSTEM, which needs no password.
function Move-Session([long]$Session, [string]$Destination = 'console') {
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\tscon.exe" -Argument "$Session /dest:$Destination"
    Register-ScheduledTask -TaskName (Get-TemporaryTaskName Move) -Action $action -Principal (Get-SystemPrincipal) -Force | Out-Null
    Start-ScheduledTask -TaskName (Get-TemporaryTaskName Move)
}

# Brings this account back to the screen.
function Restore-Console {
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        if ((Get-ConsoleSession) -eq $mySession) { return }
        Move-Session $mySession
        if (Wait-Console $mySession) { Start-Sleep -Seconds 2; return }
    }

    throw 'Couldn''t switch back to this account.'
}

function Remove-TemporaryTasks {
    foreach ($task in (Get-TemporaryTaskName Move), (Get-TemporaryTaskName Plant)) { Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue }
}

# Asks Invoke-VmTests.ps1, which watches the folder, to connect to this PC over Remote Desktop as the
# account after closing the connection it has open; with no account, only to close it. Waits until done.
function Request-Connection([string]$Folder, [string]$Account) {
    Set-Content "$Folder\connect.request" $Account
    $deadline = (Get-Date).AddMinutes(3)
    while (-not (Test-Path "$Folder\connect.done")) {
        if ((Get-Date) -gt $deadline) { throw "The Remote Desktop connection as '$Account' wasn't made." }
        Start-Sleep -Milliseconds 500
    }

    Remove-Item "$Folder\connect.done"
}
function Assert-Events([datetime]$Since, [int[]]$Ids) {
    Start-Sleep -Milliseconds 500
    $logged = @(Get-UserHopEvents $Since | ForEach-Object Id)
    foreach ($id in $Ids) { Assert-True ($logged -contains $id) "event $id, got $($logged -join ', ')" }
}

function Test-AdministratorAccount([string]$Account) { [bool](Get-LocalGroupMember -SID 'S-1-5-32-544' | Where-Object { $_.Name -like "*\$Account" }) }

# Whether the account's session shows its desktop rather than its lock screen, which would ask for the
# password a hop saves typing; read for a few seconds, as the screen settles after a switch. Only for
# administrators; null for others.
function Test-OnDesktop([string]$Account) {
    if (-not (Test-AdministratorAccount $Account)) { return $null }
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $step = Invoke-AsAdmin $Account ". $(ConvertTo-Literal $script:KitCopy); [UserHopTestNative]::InputDesktopName()"
        if ($step.ExitCode -ne 0) { throw "Couldn't read $Account's input desktop: $($step.Output)" }
        if ($step.Output -eq 'Default') { return $true }
    } while ((Get-Date) -lt $deadline)
    $false
}

# --- Prompts and messages -------------------------------------------------------------------------
# For the installed UserHop.exe in $script:InstalledApp, asked for by $me.

# Only windows of a running installed UserHop.exe, which sits in an admin-only folder: another program
# could open a look-alike prompt to catch the password.
function Test-UserHopWindow($Window) {
    $process = Get-Process -Id $Window.Current.ProcessId -ErrorAction SilentlyContinue
    [bool]($process -and $process.Path -eq $script:InstalledApp)
}

$isPrompt = { param($w) $w.Current.ClassName -eq 'Credential Dialog Xaml Host' }

function Get-ProcessInfo([int]$Id) { Get-CimInstance Win32_Process -Filter "ProcessId = $Id" }

function Test-CommandLine($Process, [string]$Arguments) {
    $Process -and $Process.ExecutablePath -eq $script:InstalledApp -and $Process.CommandLine -match "^`"?$([regex]::Escape($script:InstalledApp))`"?\s+$Arguments"
}

# Any program running as this account can start the installed UserHop.exe ui itself and show a genuine
# UserHop prompt. So the prompt must come from the process that asks for this run: the elevated worker
# of a task running as this account, or for a SYSTEM task the helper started by the SYSTEM worker for
# this account. Unelevated programs can't start or fake either.
# Windows 11 draws the prompt in its own credential broker, which doesn't record who asked. Then the
# broker must be Windows' own and the only one in the session, started after the process that asks for
# this run, which must still be there. A program of this account could still hold back the real prompt
# and show its own, so outside a VM the suites only accept it with -AllowRealPc.
function Test-PromptOwner($Window, [string]$From) {
    $owner = Get-ProcessInfo $Window.Current.ProcessId
    if ($owner -and $owner.Name -eq 'CredentialUIBroker.exe' -and [Environment]::OSVersion.Version.Build -ge 22000) {
        if (-not $script:BrokerPromptsAllowed) { return $false }
        $brokers = @(Get-CimInstance Win32_Process -Filter "Name = 'CredentialUIBroker.exe' AND SessionId = $($owner.SessionId)")
        $requester = Get-CimInstance Win32_Process -Filter "Name = '$(Split-Path -Leaf $(if ($From -eq 'Admin') { $script:Cli } else { $script:InstalledApp }))'" | Where-Object { Test-Requester $_ $From } | Select-Object -First 1
        return $owner.ExecutablePath -eq "$env:SystemRoot\System32\CredentialUIBroker.exe" -and $brokers.Count -eq 1 -and
            $requester -and $owner.CreationDate -gt $requester.CreationDate
    }

    Test-Requester $owner $From
}

function Test-Requester($Process, [string]$From) {
    if ($From -eq 'Admin') {
        return $Process -and $Process.ExecutablePath -eq $script:Cli -and $Process.ParentProcessId -eq $PID -and [UserHopTestNative]::IsProcessElevated($Process.ProcessId)
    }

    if ($From -eq 'Worker') {
        return (Test-CommandLine $Process 'worker\s') -and [UserHopTestNative]::IsProcessElevated($Process.ProcessId)
    }

    $worker = Get-ProcessInfo $Process.ParentProcessId
    (Test-CommandLine $Process 'ui$') -and (Test-CommandLine $worker "worker\s+$([regex]::Escape($me))\s") -and
        $worker.SessionId -eq 0 -and (Invoke-CimMethod -InputObject $worker -MethodName GetOwnerSid).Sid -eq 'S-1-5-18'
}

# From: Worker for a task running as this account, Helper for a SYSTEM task, Admin for the release
# UserHop.exe this suite started elevated, without the task. The helper shows its prompt
# in about 0.3 seconds, but UI Automation calls into it have taken up to 25 seconds.
function Wait-PasswordPrompt([string]$From = 'Worker') {
    $prompt = Find-Window $isPrompt -TimeoutSeconds $(if ($From -eq 'Worker') { 15 } else { 60 })
    Assert-True $prompt 'a password prompt'
    # The first prompt after sign-in can replace its window while it starts, on Windows 10 at least.
    $deadline = (Get-Date).AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 500
        $prompts = @(Find-Windows $isPrompt)
    } while ($prompts.Count -eq 0 -and (Get-Date) -lt $deadline)
    Assert-Equal 1 $prompts.Count 'password prompts on screen'
    $owner = Get-ProcessInfo $prompts[0].Current.ProcessId
    $userHop = @(Get-CimInstance Win32_Process -Filter "Name LIKE 'UserHop%.exe'" | ForEach-Object { "$($_.ProcessId) in session $($_.SessionId): $($_.CommandLine)" }) -join '; '
    $hint = if ($owner -and $owner.Name -eq 'CredentialUIBroker.exe' -and -not $script:BrokerPromptsAllowed) { ' Windows 11 shows it in its credential broker, which can''t be tied to UserHop; run the tests in a VM, or pass -AllowRealPc.' } else { '' }
    Assert-True (Test-PromptOwner $prompts[0] $From) "the prompt to come from UserHop's $($From.ToLower()) for this run; it came from $($owner.Name) ($($owner.ExecutablePath)): $($owner.CommandLine). UserHop processes: $userHop.$hint"
    $prompts[0]
}

function Submit-PasswordPrompt([securestring]$Password = $script:TargetPassword, [string]$Expect, [string]$From = 'Worker') {
    $prompt = Wait-PasswordPrompt $From
    if ($Expect) { Assert-True ((Get-Texts $prompt) -match $Expect) "the prompt to say '$Expect', got: $(Get-Texts $prompt)" }
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Password)
    # PasswordField_<n>, numbered after the fields above it, which differ between Windows versions.
    $elements = $prompt.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
    $field = $elements | Where-Object { $_.Current.AutomationId -like 'PasswordField_*' } | Select-Object -First 1
    Assert-True $field "a password field; the prompt has: $(@($elements | ForEach-Object { "$($_.Current.AutomationId)=$($_.Current.Name)" }) -join ', ')"
    try { $field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue([Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    Invoke-Element (Find-Element $prompt 'OkButton')
}

function Close-PasswordPrompt { Invoke-Element (Find-Element (Wait-PasswordPrompt) 'CancelButton') }

# By automation ID: the button's name is translated.
$okButton = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, 'CommandButton_1')

# A UserHop message: a task dialog with an OK button, from the installed UserHop.exe.
$isMessage = { param($w) $w.Current.ClassName -eq '#32770' -and $w.FindFirst([Windows.Automation.TreeScope]::Descendants, $okButton) -and (Test-UserHopWindow $w) }

function Wait-Message([string]$Pattern, [int]$TimeoutSeconds = 15) {
    $message = Find-Window { param($w) (& $isMessage $w) -and (Get-Texts $w) -match $Pattern } -TimeoutSeconds $TimeoutSeconds
    Assert-True $message "a UserHop message matching '$Pattern'"
    $message
}

function Close-Message($Message) { Invoke-Element $Message.FindFirst([Windows.Automation.TreeScope]::Descendants, $okButton) }

function Close-AllMessages {
    for ($i = 0; $i -lt 10; $i++) {
        $message = Find-Window $isMessage -TimeoutSeconds 1
        if (-not $message) { return }
        Close-Message $message
    }
}

# --- Saved passwords and the hop task -------------------------------------------------------------
# $me hops to $targetSid unless the owner and target are given.

# Saves a wrong password for the target the way the task's identity would: as this account, or as
# SYSTEM for a SYSTEM task. Stands in for the target's password having changed since it was saved. No
# script file: SYSTEM mustn't run anything an unelevated program could have swapped.
function Set-WrongSavedPassword([switch]$AsSystem, [string]$Owner = $me, [string]$Target = $targetSid) {
    $plant = @"
Add-Type -AssemblyName System.Security
`$entropy = [Text.Encoding]::UTF8.GetBytes('UserHop/v1/$Owner/$Target')
`$blob = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::Unicode.GetBytes('Wrong-UserHop-Test-Password'), `$entropy, 'CurrentUser')
Set-ItemProperty 'HKLM:\SOFTWARE\UserHop\Secrets\$Owner' -Name '$Target' -Value `$blob -Type Binary
"@
    if (-not $AsSystem) { Invoke-Expression $plant; return }

    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($plant))
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -EncodedCommand $encoded"
    $task = Get-TemporaryTaskName Plant
    # A new task reports "not run yet" until it has run; run times can't tell, as a VM's clock may still
    # be catching up after a checkpoint is restored. The state and the result are read separately, so a
    # finished state can come with "running".
    Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask -TaskName $task -Action $action -Principal (Get-SystemPrincipal) | Out-Null
    Start-ScheduledTask -TaskName $task
    $deadline = (Get-Date).AddSeconds(30)
    do {
        if ((Get-Date) -gt $deadline) { throw 'Saving the wrong password as SYSTEM didn''t finish.' }
        Start-Sleep -Milliseconds 300
        $info = Get-ScheduledTaskInfo -TaskName $task
    } while ((Get-ScheduledTask -TaskName $task).State -ne 'Ready' -or $info.LastTaskResult -in 267009, 267011)

    Assert-Equal 0 $info.LastTaskResult 'result of saving the wrong password as SYSTEM'
}

function Get-SavedPassword([string]$Owner = $me, [string]$Target = $targetSid) {
    $value = Get-ItemProperty "HKLM:\SOFTWARE\UserHop\Secrets\$Owner" -Name $Target -ErrorAction SilentlyContinue
    if ($value) { [Convert]::ToBase64String($value.$Target) } else { $null }
}

function Test-SavedPassword([string]$Owner = $me, [string]$Target = $targetSid) { [bool](Get-SavedPassword $Owner $Target) }

# The task ignores a start while a worker still runs, and a worker can take a moment to exit after its
# prompt or message is closed.
function Wait-TaskIdle([string]$Owner = $me) {
    $deadline = (Get-Date).AddSeconds(20)
    while (($task = Get-ScheduledTask -TaskPath '\UserHop\' -TaskName $Owner -ErrorAction SilentlyContinue) -and $task.State -ne 'Ready') {
        if ((Get-Date) -gt $deadline) { throw 'The hop task is still running from an earlier step.' }
        Start-Sleep -Milliseconds 200
    }
}

# -WhileBusy for the test of a start while a worker runs.
function Invoke-Hop([string]$Sid = $targetSid, [switch]$WhileBusy) {
    if (-not $WhileBusy) { Wait-TaskIdle }
    Assert-ExitCode (Invoke-App @('hop', $Sid)) 0
}

# Requests that start the hop task: add, password and remove.
function Invoke-Request([string[]]$Arguments) {
    Wait-TaskIdle
    Invoke-Unelevated $Arguments
}

function Set-TaskKind([string]$Kind) {
    Wait-TaskIdle
    Assert-ExitCode (Invoke-App @('register-task', $me, $Kind)) 0
}

function Start-OwnTask([string]$Argument) {
    Wait-TaskIdle
    $service = New-Object -ComObject Schedule.Service
    $service.Connect()
    $null = $service.GetFolder('\UserHop').GetTask($me).Run($Argument)
}

# Cleanup goes on after a failed step, so one failure can't leave UserHop installed.
function Invoke-Cleanup([string]$What, [scriptblock]$Step) {
    try { & $Step } catch { Write-Host "Cleanup: couldn't $What`: $($_.Exception.Message)" -ForegroundColor Red }
}

# Hop records, shortcuts and icons of test targets, deleted unelevated: they're in the user's own folders.
function Remove-TestHops([string[]]$Sids, [string[]]$Names) {
    $sidList = ($Sids | ForEach-Object { ConvertTo-Literal $_ }) -join ', '
    $nameList = ($Names | ForEach-Object { ConvertTo-Literal $_ }) -join ', '
    Invoke-AsUser @"
`$folders = (Join-Path ([Environment]::GetFolderPath('Programs')) 'UserHop'), [Environment]::GetFolderPath('DesktopDirectory')
foreach (`$sid in @($sidList)) {
    Remove-Item "HKCU:\Software\UserHop\Hops\`$sid" -ErrorAction SilentlyContinue
    Remove-Item "`$env:LOCALAPPDATA\UserHop\Icons\`$sid.ico" -ErrorAction SilentlyContinue
}
foreach (`$name in @($nameList)) { foreach (`$folder in `$folders) { Remove-Item (Join-Path `$folder "Switch to `$name.lnk") -ErrorAction SilentlyContinue } }
"@
}

# Where automatic sign-in registers UserHop's credential provider.
$script:SignInProviderKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{D42DEC71-630B-4532-A4AF-2C4570016ACC}'
$script:SignInClassKey = 'HKLM:\SOFTWARE\Classes\CLSID\{D42DEC71-630B-4532-A4AF-2C4570016ACC}'

# UserHop.exe in the release folder, and where install puts it. Shortcuts, the jump list and the tasks
# run $InstalledApp: UserHopW.exe where install adds it (Windows before 11 24H2, or when a test run asks
# with USERHOP_TEST_WINDOWED_COPY=1), otherwise UserHop.exe.
function Set-ReleasePaths([string]$Release) {
    $script:Cli = (Resolve-Path (Join-Path $Release 'UserHop.exe')).Path
    $script:InstallDirectory = Join-Path $env:ProgramFiles 'UserHop'
    $script:InstalledProgram = Join-Path $script:InstallDirectory 'UserHop.exe'
    $script:WindowedCopy = [Environment]::OSVersion.Version.Build -lt 26100 -or $env:USERHOP_TEST_WINDOWED_COPY -eq '1'
    $script:InstalledApp = Join-Path $script:InstallDirectory $(if ($script:WindowedCopy) { 'UserHopW.exe' } else { 'UserHop.exe' })
}

# Saved passwords alone also create HKLM\SOFTWARE\UserHop; an installation records its folder there.
function Test-UserHopInstalled { $null -ne (Get-ItemProperty 'HKLM:\SOFTWARE\UserHop' -Name InstallDirectory -ErrorAction SilentlyContinue) }

# Also an uninstall that still waits for accounts to sign in.
function Test-UserHopPresent { (Test-UserHopInstalled) -or (Test-Path $script:InstalledProgram) }

$script:InstallMarker = 'HKLM:\SOFTWARE\UserHopTests'
$script:RemoteDesktopUserMarker = 'HKLM:\SOFTWARE\UserHopTestsRemoteDesktopUser'
$script:RenameMarker = 'HKLM:\SOFTWARE\UserHopTestsRename'
$script:SignInScreenMarker = 'HKLM:\SOFTWARE\UserHopTestsSignInScreen'
$script:SignInScreenKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI'
$script:SignInScreenValues = 'LastLoggedOnUser', 'LastLoggedOnSAMUser', 'LastLoggedOnUserSID', 'SelectedUserSID', 'LastLoggedOnDisplayName'
$script:RemoteDesktopUsers = 'S-1-5-32-555'

# Recorded first, so a run killed before taking the account out again leaves Clear-TestLeftovers a note.
# An account already in the group stays there.
function Add-TestRemoteDesktopUser([string]$Sid) {
    if (@(Get-LocalGroupMember -SID $script:RemoteDesktopUsers | Where-Object { $_.SID.Value -eq $Sid })) { return }
    New-Item -Force $script:RemoteDesktopUserMarker | Out-Null
    Set-ItemProperty $script:RemoteDesktopUserMarker -Name Sid -Value $Sid
    Add-LocalGroupMember -SID $script:RemoteDesktopUsers -Member $Sid
}

function Remove-TestRemoteDesktopUser {
    if (-not (Test-Path $script:RemoteDesktopUserMarker)) { return }
    $sid = (Get-ItemProperty $script:RemoteDesktopUserMarker).Sid
    if ($sid) { Remove-LocalGroupMember -SID $script:RemoteDesktopUsers -Member $sid -ErrorAction SilentlyContinue }
    Remove-Item $script:RemoteDesktopUserMarker
}

# Renames an account and records its name, so a later run or -Cleanup renames it back.
function Rename-TestAccount([string]$Name, [string]$NewName) {
    New-Item -Force $script:RenameMarker | Out-Null
    Set-ItemProperty $script:RenameMarker -Name Sid -Value (Get-LocalUser $Name).SID.Value
    Set-ItemProperty $script:RenameMarker -Name Name -Value $Name
    Rename-LocalUser -Name $Name -NewName $NewName
}

function Restore-TestAccountName {
    if (-not (Test-Path $script:RenameMarker)) { return }
    $marker = Get-ItemProperty $script:RenameMarker
    $account = Get-LocalUser -SID $marker.Sid -ErrorAction SilentlyContinue
    if ($account -and $account.Name -ne $marker.Name) { Rename-LocalUser -SID $marker.Sid -NewName $marker.Name }
    Remove-Item $script:RenameMarker
}

# Hops to signed-out accounts select them on the sign-in screen; this keeps the PC's own selection.
function Save-SignInScreen {
    if (Test-Path $script:SignInScreenMarker) { return }
    New-Item -Force $script:SignInScreenMarker | Out-Null
    $current = Get-ItemProperty $script:SignInScreenKey
    foreach ($name in $script:SignInScreenValues) {
        if ($current.PSObject.Properties[$name]) { Set-ItemProperty $script:SignInScreenMarker -Name $name -Value $current.$name }
    }
}

function Restore-SignInScreen {
    if (-not (Test-Path $script:SignInScreenMarker)) { return }
    $saved = Get-ItemProperty $script:SignInScreenMarker
    foreach ($name in $script:SignInScreenValues) {
        if ($saved.PSObject.Properties[$name]) { Set-ItemProperty $script:SignInScreenKey -Name $name -Value $saved.$name }
        else { Remove-ItemProperty $script:SignInScreenKey -Name $name -ErrorAction SilentlyContinue }
    }
    Remove-Item $script:SignInScreenMarker
}

# Records that the suite installed UserHop, so a later run or -Cleanup knows it may uninstall it.
function Install-UserHopForTests {
    New-Item -Force $script:InstallMarker | Out-Null
    Assert-ExitCode (Invoke-Cli @('install')) 0
}

# What an interrupted run can leave: temporary tasks, test accounts and folders, and with -Installation
# also hooks pointing into a test folder and an installation the suite made. That one is only removed
# on request: someone may have used it since. Per-user files are removed unelevated.
function Clear-TestLeftovers([switch]$Installation) {
    Get-ScheduledTask -TaskName 'UserHopTests-*' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
    Get-LocalUser -Name 'UhTest*' -ErrorAction SilentlyContinue | ForEach-Object { Remove-TestAccount $_.Name }
    # Only folders this suite made: anyone can create one with this name in ProgramData, with links inside.
    $folders = Get-ChildItem $env:ProgramData -Filter 'UserHopTests-*' -Directory | Where-Object { $_.FullName -ne $script:ScriptDirectory -and -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }
    foreach ($folder in $folders) {
        $acl = Get-Acl $folder.FullName
        if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544' -and $acl.AreAccessRulesProtected) {
            & "$env:SystemRoot\System32\cmd.exe" /d /c rmdir /s /q "$($folder.FullName)"
        }
    }
    foreach ($folder in Get-ChildItem $env:TEMP -Filter 'UserHopTests-*' -Directory | Where-Object FullName -ne $script:WorkDirectory) { & "$env:SystemRoot\System32\cmd.exe" /d /c rmdir /s /q "$($folder.FullName)" }
    Remove-TestRemoteDesktopUser
    Restore-TestAccountName
    Restore-SignInScreen
    if (Test-Path $script:InstallMarker) {
        if (-not $Installation) { throw 'An earlier test run didn''t finish and left UserHop installed. Run the suite with -Cleanup to uninstall it, then run it again.' }
        Write-Host 'Uninstalling what an earlier test run installed.'
        $null = Invoke-AsUser @'
foreach ($key in @(Get-Item 'HKCU:\Software\UserHop' -ErrorAction SilentlyContinue) + @(Get-ChildItem 'HKCU:\Software\UserHop\Hops' -ErrorAction SilentlyContinue)) {
    foreach ($hook in 'PreHop', 'PostHop') {
        if ("$($key.GetValue($hook))" -like '*UserHopTests-*') { Remove-ItemProperty $key.PSPath -Name $hook }
    }
}
'@
        if ((Test-UserHopPresent) -or (Test-Path 'HKLM:\SOFTWARE\UserHop')) { $null = Invoke-Cli @('uninstall', '--allow-leftovers') }
        Remove-Item $script:InstallMarker
    }
}

function Invoke-Cli([string[]]$Arguments, [string]$InputText, [int]$TimeoutSeconds = 60) {
    if ($PSBoundParameters.ContainsKey('InputText')) { return Invoke-Program $script:Cli $Arguments -InputText $InputText -TimeoutSeconds $TimeoutSeconds }
    Invoke-Program $script:Cli $Arguments -TimeoutSeconds $TimeoutSeconds
}

# The release UserHop.exe with its output read, without waiting for it: for commands that show a
# password prompt. Complete-Program waits for it and returns what Invoke-Cli does.
function Start-Cli([string[]]$Arguments) {
    $info = New-Object Diagnostics.ProcessStartInfo($script:Cli, (Join-Arguments $Arguments))
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    [pscustomobject]@{ Process = $process; Arguments = $Arguments; Output = $process.StandardOutput.ReadToEndAsync(); Error = $process.StandardError.ReadToEndAsync() }
}

function Complete-Program($Started, [int]$TimeoutSeconds = 60) {
    if (-not $Started.Process.WaitForExit($TimeoutSeconds * 1000)) {
        $Started.Process.Kill()
        throw "UserHop.exe $($Started.Arguments -join ' ') didn't finish within $TimeoutSeconds seconds."
    }

    [pscustomobject]@{ ExitCode = $Started.Process.ExitCode; Output = ($Started.Output.Result + $Started.Error.Result).Trim() }
}

function Invoke-App([string[]]$Arguments, [string]$Path = $script:InstalledApp, [int]$TimeoutSeconds = 60) {
    Invoke-Program $Path $Arguments -TimeoutSeconds $TimeoutSeconds
}

# Keeps the installed UserHop.exe in use: its session helper waits for a request on its input.
function Start-InUse {
    $info = New-Object Diagnostics.ProcessStartInfo($script:InstalledApp, 'ui')
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $process = [Diagnostics.Process]::Start($info)
    Start-Sleep -Milliseconds 500
    Assert-True (-not $process.HasExited) 'UserHop.exe ui to keep running'
    $process
}

# Workers and dialogs left by a step, for example a password prompt nobody answers. Waits first, so a
# worker the step just started has appeared.
function Stop-UserHopProcesses {
    Start-Sleep -Seconds 2
    Get-Process UserHop, UserHopW -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

function Get-Sid([string]$Name) { (New-Object Security.Principal.NTAccount($Name)).Translate([Security.Principal.SecurityIdentifier]).Value }

function New-TestPassword {
    $chars = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'
    $random = New-Object byte[] 20
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($random)
    'Uh!7' + (-join ($random | ForEach-Object { $chars[$_ % $chars.Length] }))
}

$script:TestAccountDescription = 'Temporary UserHop test account'

# Replaces an account left by an earlier run; refuses to touch any other account with the name.
# -Disabled for accounts the tests never sign in to, so nobody can use them meanwhile.
function New-TestAccount([string]$Name, [switch]$Disabled) {
    Remove-TestAccount $Name
    if (Get-LocalUser -Name $Name -ErrorAction SilentlyContinue) { throw "An account named $Name already exists." }
    $password = New-TestPassword
    $null = New-LocalUser -Name $Name -Password (ConvertTo-SecureString $password -AsPlainText -Force) -Description $script:TestAccountDescription -AccountNeverExpires -PasswordNeverExpires -Disabled:$Disabled
    [pscustomobject]@{ Name = $Name; Password = $password; Sid = (Get-Sid $Name) }
}

# A test account that was signed in is signed out first, and its profile deleted after it.
function Remove-TestAccount([string]$Name) {
    $account = Get-LocalUser -Name $Name -ErrorAction SilentlyContinue
    if (-not $account -or $account.Description -ne $script:TestAccountDescription) { return }
    Stop-AccountSessions $Name
    Remove-LocalUser -Name $Name
    $deadline = (Get-Date).AddSeconds(30)
    while ($userProfile = Get-CimInstance Win32_UserProfile -Filter "SID = '$($account.SID.Value)'") {
        try { $userProfile | Remove-CimInstance -ErrorAction Stop }
        catch { if ((Get-Date) -gt $deadline) { throw "The profile of $Name wasn't deleted: $($_.Exception.Message)" }; Start-Sleep -Seconds 2 }
    }
}

function Stop-AccountSessions([string]$Name) {
    $deadline = (Get-Date).AddSeconds(60)
    while (($session = [long][UserHopTestNative]::FindSession($Name)) -ge 0) {
        if ((Get-Date) -gt $deadline) { throw "$Name didn't sign out." }
        & "$env:SystemRoot\System32\logoff.exe" $session
        Start-Sleep -Seconds 2
    }
}

function Get-StartMenuFolder { Join-Path ([Environment]::GetFolderPath('Programs')) 'UserHop' }

function Get-ShortcutPath([string]$TargetName) { Join-Path (Get-StartMenuFolder) "Switch to $TargetName.lnk" }

function Get-Shortcut([string]$Path) { (New-Object -ComObject WScript.Shell).CreateShortcut($Path) }

function Get-HopRecord([string]$Sid) {
    $key = "HKCU:\Software\UserHop\Hops\$Sid"
    if (Test-Path $key) { Get-ItemProperty $key } else { $null }
}

function Get-HopTask([string]$Sid) {
    $service = New-Object -ComObject Schedule.Service
    $service.Connect()
    try { $service.GetFolder('\UserHop').GetTask($Sid) } catch { $null }
}

# The UserHop event source exists once install has registered it; before that Get-WinEvent can't filter by it.
function Get-UserHopEvents([datetime]$Since) {
    if (-not (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\UserHop')) { return @() }
    @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'UserHop'; StartTime = $Since } -ErrorAction SilentlyContinue)
}

function Get-PendingDeletes {
    $value = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue)
    if ($null -eq $value) { return @() }
    @($value.PendingFileRenameOperations | Where-Object { $_ -match 'UserHop' })
}

function Write-Environment {
    $console = [UserHopTestNative]::WTSGetActiveConsoleSessionId()
    $session = [UserHopTestNative]::CurrentSessionId()
    $type = @{ 1 = 'no split token'; 2 = 'elevated through UAC'; 3 = 'limited' }[[UserHopTestNative]::ElevationType()]
    $state = if (Test-DesktopSession) { 'active' } else { 'not active: no hop requests' }
    Write-Host "Running as $([Security.Principal.WindowsIdentity]::GetCurrent().Name) in session $session ($state; console session $console), $type."
}
