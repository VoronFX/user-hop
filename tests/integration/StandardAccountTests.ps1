# A standard account's hops, which go through its SYSTEM task: approving the task, setting up a hop
# with the password prompt on the standard account's own screen, switching, and a changed password
# caught before switching. The standard account hops to this account.
# Run it as administrator from the account on screen, with the standard account signed in (switched
# away from) and UserHop not installed. The standard account's prompts are filled by a SYSTEM process
# in its session, with this account's password.
# -Cleanup only removes what an interrupted run left behind.
param(
    [string]$Standard,
    # This account's password, which the standard account's hop needs; asked for if not given.
    [securestring]$MyPassword,
    [string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'),
    [string]$Only,
    [switch]$Cleanup)

. (Join-Path $PSScriptRoot 'TestKit.ps1')
$script:TestFilter = $Only

$script:Cli = (Resolve-Path (Join-Path $Release 'userhop.com')).Path
$script:InstallDirectory = Join-Path $env:ProgramFiles 'UserHop'
$script:InstalledApp = Join-Path $script:InstallDirectory 'UserHop.exe'
$installedCli = Join-Path $script:InstallDirectory 'userhop.com'

Write-Environment
if (-not (Test-Administrator)) { throw 'Run the standard account tests as administrator.' }
New-TestFolders
try { Clear-TestLeftovers -Installation:$Cleanup } catch { Remove-TestFolders; throw } finally { if ($Cleanup) { Remove-TestFolders } }
if ($Cleanup) { exit 0 }

function Stop-Run([string]$Message) { Remove-TestFolders; throw $Message }

if (-not $Standard) { Stop-Run 'Name the signed-in standard account with -Standard.' }
if (Test-Path 'HKLM:\SOFTWARE\UserHop') { Stop-Run 'UserHop is installed on this PC. Uninstall it before running the tests.' }

$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$myName = $env:USERNAME
$mySession = [long][UserHopTestNative]::CurrentSessionId()
$standardSid = Get-Sid $Standard
$standardSession = [long][UserHopTestNative]::FindSession($Standard)
if ($mySession -ne (Get-ConsoleSession)) { Stop-Run 'Run the tests from the account on screen.' }
if ($standardSession -lt 0) { Stop-Run "$Standard isn't signed in. Sign in as $Standard, switch back, and run the tests again." }
if (Get-LocalGroupMember -SID 'S-1-5-32-544' | Where-Object { $_.SID.Value -eq $standardSid }) { Stop-Run "$Standard is an administrator." }

$password = if ($MyPassword) { $MyPassword } else { Read-Host "Password of $myName (the standard account's steps type it into UserHop's prompts)" -AsSecureString }
$passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($password)
try {
    $check = [UserHopTestNative]::CheckPassword($myName, $passwordPointer)
    $plainPassword = [Runtime.InteropServices.Marshal]::PtrToStringUni($passwordPointer)
}
finally { [Runtime.InteropServices.Marshal]::ZeroFreeGlobalAllocUnicode($passwordPointer) }
if ($check -ne 0) { Stop-Run "Windows didn't accept that password for $myName. Nothing was changed." }

# --- The standard account's steps -----------------------------------------------------------------

# Steps it can read but not change, and a folder for their results.
$standardScripts = Join-Path $env:ProgramData "UserHopTests-$([Guid]::NewGuid().ToString('N'))"
$security = New-Object Security.AccessControl.DirectorySecurity
$security.SetSecurityDescriptorSddlForm("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;$standardSid)")
$null = [IO.Directory]::CreateDirectory($standardScripts, $security)
$standardOutput = Join-Path $standardScripts 'output'
$security.SetSecurityDescriptorSddlForm("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1301bf;;;$standardSid)")
$null = [IO.Directory]::CreateDirectory($standardOutput, $security)

# Runs PowerShell code as the standard account, in its session, and returns its output and exit code.
function Invoke-AsStandard([string]$Code, [int]$TimeoutSeconds = 120) {
    $id = [Guid]::NewGuid().ToString('N')
    $output = (New-Item -ItemType Directory (Join-Path $standardOutput $id)).FullName
    $runner = Join-Path $standardScripts "$id.ps1"
    Set-Content $runner -Encoding UTF8 -Value @"
`$global:LASTEXITCODE = 0
try { `$text = & { $Code } 2>&1 | Out-String -Width 4096 }
catch { `$text = "Failed: `$(`$_.Exception.Message)"; `$global:LASTEXITCODE = 99 }
Set-Content -LiteralPath '$output\output.txt' -Value `$text -Encoding UTF8
Set-Content -LiteralPath '$output\exit.txt' -Value `$LASTEXITCODE
"@
    $name = "UserHopTests-$id"
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$runner`""
    $principal = New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$Standard" -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal | Out-Null
    try {
        Start-ScheduledTask -TaskName $name
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while (-not (Test-Path "$output\exit.txt")) {
            if ((Get-Date) -gt $deadline) { Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue; throw "A step of $Standard didn't finish within $TimeoutSeconds seconds." }
            Start-Sleep -Milliseconds 300
        }
    }
    finally {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
        Remove-Item $runner -ErrorAction SilentlyContinue
    }

    Start-Sleep -Milliseconds 200
    [pscustomobject]@{ ExitCode = [int](Get-Content "$output\exit.txt" -Raw).Trim(); Output = (Get-Content "$output\output.txt" -Raw).Trim() }
}

# --- Its prompts ----------------------------------------------------------------------------------

# Windows 11 draws the standard account's password prompt in its credential broker, at an integrity
# level above the account's other programs, so none of them can type into it, by design. A SYSTEM
# process in its session fills it instead, as PsExec -s -i would; SYSTEM can also check which helper
# asked for it.
$sessionLauncher = @'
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
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, int exitCode);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    // Runs a command line as SYSTEM on the session's desktop and returns its exit code.
    public static int Run(int sessionId, string commandLine, int timeoutMilliseconds)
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
            try
            {
                if (WaitForSingleObject(process.Process, timeoutMilliseconds) != 0) { TerminateProcess(process.Process, 1); return 124; }
                int exitCode;
                GetExitCodeProcess(process.Process, out exitCode);
                return exitCode;
            }
            finally { CloseHandle(process.Process); CloseHandle(process.Thread); }
        }
        finally { CloseHandle(primary); }
    }
}
'@

# Runs PowerShell code as SYSTEM in the standard account's session, from the admin-only folder, and
# returns its output and exit code.
function Invoke-InStandardSession([string]$Code, [int]$TimeoutSeconds = 120) {
    $id = [Guid]::NewGuid().ToString('N')
    $folder = (New-Item -ItemType Directory (Join-Path $script:ScriptDirectory $id)).FullName
    Set-Content "$folder\step.ps1" -Encoding UTF8 -Value @"
`$global:LASTEXITCODE = 0
try { `$text = & { $Code } 2>&1 | Out-String -Width 4096 }
catch { `$text = "Failed: `$(`$_.Exception.Message)"; `$global:LASTEXITCODE = 99 }
Set-Content -LiteralPath '$folder\output.txt' -Value `$text -Encoding UTF8
exit `$LASTEXITCODE
"@
    $powershell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    Set-Content "$folder\launch.ps1" -Encoding UTF8 -Value @"
Add-Type -TypeDefinition @'
$sessionLauncher
'@
try { `$code = [SessionLauncher]::Run($standardSession, '"$powershell" -NoProfile -ExecutionPolicy Bypass -File "$folder\step.ps1"', $($TimeoutSeconds * 1000)) }
catch { Set-Content -LiteralPath '$folder\output.txt' -Value "Couldn't start the step: `$(`$_.Exception.Message)"; `$code = 98 }
Set-Content -LiteralPath '$folder\exit.txt' -Value `$code
"@
    $name = "UserHopTests-$id"
    $action = New-ScheduledTaskAction -Execute $powershell -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$folder\launch.ps1`""
    Register-ScheduledTask -TaskName $name -Action $action -Principal (Get-SystemPrincipal) | Out-Null
    try {
        Start-ScheduledTask -TaskName $name
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds + 30)
        while (-not (Test-Path "$folder\exit.txt")) {
            if ((Get-Date) -gt $deadline) { Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue; throw "A step in $Standard's session didn't finish." }
            Start-Sleep -Milliseconds 300
        }
    }
    finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false }

    Start-Sleep -Milliseconds 200
    $output = if (Test-Path "$folder\output.txt") { (Get-Content "$folder\output.txt" -Raw).Trim() } else { '' }
    [pscustomobject]@{ ExitCode = [int](Get-Content "$folder\exit.txt" -Raw).Trim(); Output = $output }
}

# Fills the standard account's password prompt with this account's password, after checking it comes
# from the helper the SYSTEM worker started for the standard account.
function Get-FillCode([string]$Expect, [switch]$ThenSaved) {
    $expectArgument = if ($Expect) { "-Expect '$Expect'" } else { '' }
    $saved = if ($ThenSaved) { "Close-Message (Wait-Message 'Password saved' -TimeoutSeconds 30); 'Password saved was shown.'" } else { '' }
    @"
. '$(Join-Path $PSScriptRoot 'TestKit.ps1')'
`$me = '$standardSid'
`$script:InstalledApp = '$($script:InstalledApp)'
Submit-PasswordPrompt (ConvertTo-SecureString '$plainPassword' -AsPlainText -Force) -From Helper $expectArgument
$saved
"@
}

# Its hops need its session on screen: UserHop refuses requests from elsewhere, and its SYSTEM task
# shows no prompt off screen.
function Show-Standard {
    Move-Session $standardSession
    Assert-True (Wait-Console $standardSession) "$Standard's session on screen"
}

function Assert-SwitchedHere([int]$TimeoutSeconds = 30) {
    $switched = Wait-Console $mySession $TimeoutSeconds
    Restore-Console
    Assert-True $switched "the screen to switch from $Standard to $myName"
}

# --- Tests ----------------------------------------------------------------------------------------

function Invoke-StandardTest([string]$Name, [scriptblock]$Body, [switch]$Setup) {
    $count = $script:Results.Count
    Invoke-Test $Name $Body -Setup:$Setup
    if ($script:Results.Count -gt $count -and $script:Results[$count].Outcome -eq 'Failed') {
        Invoke-Cleanup 'switch back after the failure' { Restore-Console }
        Invoke-Cleanup 'end UserHop after the failure' { Stop-UserHopProcesses; Wait-TaskIdle $standardSid }
    }
}

try {
    Install-UserHopForTests

    Invoke-StandardTest 'an administrator approves the standard account''s SYSTEM task' -Setup {
        $process = [Diagnostics.Process]::Start($script:InstalledApp, "register-task $standardSid system")
        try {
            $dialog = Wait-Page { param($w) $w.Current.ProcessId -eq $process.Id } "Let .*$Standard switch users"
            # Yes, by automation ID: the button's name is translated.
            Invoke-Element (Find-Element $dialog 'CommandButton_6')
            Assert-True ($process.WaitForExit(15000)) 'register-task to finish'
        }
        finally { if (-not $process.HasExited) { $process.Kill() } }
        Assert-Equal 0 $process.ExitCode 'register-task exit code'
    }

    Invoke-StandardTest 'the standard account adds a hop; the password prompt appears on its own screen' -Setup {
        $since = Get-Date
        Show-Standard
        $added = Invoke-AsStandard "& '$installedCli' add '$myName'"
        $filled = Invoke-InStandardSession (Get-FillCode -ThenSaved)
        $status = Invoke-AsStandard "& '$installedCli' status"
        Restore-Console
        Assert-ExitCode $added 0
        Assert-Output $added "Created 'Switch to $myName'"
        Assert-ExitCode $filled 0
        Assert-Output $filled 'Password saved was shown'
        Assert-Output $status 'runs as SYSTEM'
        Assert-True (Test-SavedPassword $standardSid $me) "a saved password of $myName for $Standard"
        Assert-Events $since 1003
    }

    Invoke-StandardTest 'the standard account hops without a prompt, through its SYSTEM task' {
        $since = Get-Date
        Wait-TaskIdle $standardSid
        Show-Standard
        $result = Invoke-AsStandard "Start-Process '$($script:InstalledApp)' -ArgumentList 'hop', '$me'"
        Assert-SwitchedHere
        Assert-ExitCode $result 0
        Assert-Events $since 1000
        Assert-True (@(Get-UserHopEvents $since | Where-Object { $_.Id -eq 1000 -and $_.Message -match "$Standard switched to" }).Count -gt 0) "event 1000 naming $Standard as the caller"
    }

    Invoke-StandardTest 'a changed password is caught before the standard account switches, with the prompt on its screen' {
        Wait-TaskIdle $standardSid
        Set-WrongSavedPassword -AsSystem -Owner $standardSid -Target $me
        $since = Get-Date
        Show-Standard
        $hopped = Invoke-AsStandard "Start-Process '$($script:InstalledApp)' -ArgumentList 'hop', '$me'"
        $filled = Invoke-InStandardSession (Get-FillCode 'rejected')
        Assert-SwitchedHere
        Assert-ExitCode $hopped 0
        Assert-ExitCode $filled 0
        Assert-Events $since 1004, 1003, 1000
    }
}
catch {
    $script:Failure = $_
    Invoke-StandardTest 'the suite runs to the end' { throw "Stopped: $($script:Failure.Exception.Message) $($script:Failure.InvocationInfo.PositionMessage)" }
}
finally {
    Invoke-Cleanup 'switch back to this account' { Restore-Console }
    Invoke-Cleanup "remove $Standard's hop" {
        $null = Invoke-AsStandard @"
Remove-Item 'HKCU:\Software\UserHop' -Recurse -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'UserHop\Switch to $myName.lnk') -ErrorAction SilentlyContinue
Remove-Item "`$env:LOCALAPPDATA\UserHop\Icons\$me.ico" -ErrorAction SilentlyContinue
"@
    }
    Invoke-Cleanup 'stop UserHop' { Stop-UserHopProcesses }
    Invoke-Cleanup 'uninstall UserHop' { if (Test-Path 'HKLM:\SOFTWARE\UserHop') { $null = Invoke-Cli @('uninstall') }; Remove-Item $script:InstallMarker -ErrorAction SilentlyContinue }
    Invoke-Cleanup 'delete the temporary tasks' { Remove-TemporaryTasks }
    Invoke-Cleanup "delete $Standard's step folder" { & "$env:SystemRoot\System32\cmd.exe" /d /c rmdir /s /q "$standardScripts" }
    Invoke-Cleanup 'delete the test folders' { Remove-TestFolders }
}

exit (Write-Summary)
