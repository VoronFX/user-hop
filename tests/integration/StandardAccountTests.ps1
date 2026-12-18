# A standard account's hops, which go through its SYSTEM task: approving the task, setting up a hop
# with the password prompt on the standard account's own screen, switching, a changed password caught
# before switching, and a hop over Remote Desktop. The standard account hops to this account.
# Run it as administrator from the account on screen, with the standard account signed in (switched
# away from) and UserHop not installed. The standard account's prompts are filled by a SYSTEM process
# in its session with this account's password, which the standard account could read there; so the
# suite runs only in a VM unless given -AllowRealPc. Removing the test hop also deletes the standard
# account's older "Switch to <this account>" shortcut. -ConnectFolder is where Invoke-VmTests.ps1 takes
# requests to connect over Remote Desktop; without it the Remote Desktop test is skipped. For that test
# the standard account joins Remote Desktop Users, which an interrupted run can leave behind.
# -Cleanup only removes what an interrupted run left behind.
param(
    [string]$Standard,
    # This account's password, which the standard account's hop needs; asked for if not given.
    [securestring]$MyPassword,
    [string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'),
    [string]$Only,
    [string]$ConnectFolder,
    [switch]$AllowRealPc,
    [switch]$Cleanup)

. (Join-Path $PSScriptRoot 'TestKit.ps1')
$script:TestFilter = $Only

$script:Cli = (Resolve-Path (Join-Path $Release 'userhop.com')).Path
$script:InstallDirectory = Join-Path $env:ProgramFiles 'UserHop'
$script:InstalledApp = Join-Path $script:InstallDirectory 'UserHop.exe'
$installedCli = Join-Path $script:InstallDirectory 'userhop.com'

Write-Environment
if (-not (Test-Administrator)) { throw 'Run the standard account tests as administrator.' }
if (-not (Test-VirtualMachine) -and -not $AllowRealPc) { throw 'The standard account tests give the standard account this account''s password; run them in a VM, or pass -AllowRealPc.' }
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
if (Test-AdministratorAccount $Standard) { Stop-Run "$Standard is an administrator." }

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

# Runs PowerShell code as the standard account, in its session.
function Invoke-AsStandard([string]$Code, [int]$TimeoutSeconds = 120) {
    $principal = New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$Standard" -LogonType Interactive -RunLevel Limited
    Invoke-Step $Code $principal $standardScripts $standardOutput -TimeoutSeconds $TimeoutSeconds
}

function Get-HopCode { "Start-Process $(ConvertTo-Literal $script:InstalledApp) -ArgumentList 'hop', '$me'" }

# Windows 11 draws the standard account's password prompt in its credential broker, at an integrity
# level above the account's other programs, so none of them can type into it, by design. A SYSTEM
# process in its session fills it instead, after checking it comes from the helper the SYSTEM worker
# started for the standard account.
function Get-FillCode([string]$Expect, [switch]$ThenSaved) {
    $expectArgument = if ($Expect) { "-Expect $(ConvertTo-Literal $Expect)" } else { '' }
    $saved = if ($ThenSaved) { "Close-Message (Wait-Message 'Password saved' -TimeoutSeconds 30); 'Password saved was shown.'" } else { '' }
    @"
. $(ConvertTo-Literal $script:KitCopy)
`$me = '$standardSid'
`$script:InstalledApp = $(ConvertTo-Literal $script:InstalledApp)
`$script:BrokerPromptsAllowed = `$true
Submit-PasswordPrompt (ConvertTo-SecureString $(ConvertTo-Literal $plainPassword) -AsPlainText -Force) -From Helper $expectArgument
$saved
"@
}

# Its hops need its session on screen: UserHop refuses requests from elsewhere, and its SYSTEM task
# shows no prompt off screen.
function Show-Standard {
    Move-Session $standardSession
    Assert-True (Wait-Console $standardSession) "$Standard's session on screen"
}

# Returns whether the screen switched from the standard account to this one, and brings this one back.
function Wait-SwitchedHere([int]$TimeoutSeconds = 30) {
    $switched = Wait-Console $mySession $TimeoutSeconds
    Restore-Console
    $switched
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

$script:InRemoteDesktopUsers = $false
try {
    Install-UserHopForTests

    Invoke-StandardTest 'an administrator approves the standard account''s SYSTEM task' -Setup {
        $process = [Diagnostics.Process]::Start($script:InstalledApp, "register-task $standardSid system")
        try {
            $dialog = Wait-Page { param($w) $w.Current.ProcessId -eq $process.Id } "Let .*$([regex]::Escape($Standard)) switch users"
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
        $added = Invoke-AsStandard "& $(ConvertTo-Literal $installedCli) add $(ConvertTo-Literal $myName)"
        $filled = Invoke-AsSystemIn $standardSession (Get-FillCode -ThenSaved)
        $status = Invoke-AsStandard "& $(ConvertTo-Literal $installedCli) status"
        Restore-Console
        Assert-ExitCode $added 0
        Assert-Output $added "Created 'Switch to $([regex]::Escape($myName))'"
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
        $hopped = Invoke-AsStandard (Get-HopCode)
        $switched = Wait-SwitchedHere
        Assert-ExitCode $hopped 0
        Assert-True $switched "the screen to switch from $Standard to $myName"
        Assert-Events $since 1000
        Assert-True (@(Get-UserHopEvents $since | Where-Object { $_.Id -eq 1000 -and $_.Message -match "$([regex]::Escape($Standard)) switched to" }).Count -gt 0) "event 1000 naming $Standard as the caller"
    }

    Invoke-StandardTest 'a changed password is caught before the standard account switches, with the prompt on its screen' {
        Wait-TaskIdle $standardSid
        Set-WrongSavedPassword -AsSystem -Owner $standardSid -Target $me
        $since = Get-Date
        Show-Standard
        $hopped = Invoke-AsStandard (Get-HopCode)
        $filled = Invoke-AsSystemIn $standardSession (Get-FillCode 'rejected')
        $switched = Wait-SwitchedHere
        Assert-ExitCode $hopped 0
        Assert-ExitCode $filled 0
        Assert-True $switched "the screen to switch from $Standard to $myName"
        Assert-Events $since 1004, 1003, 1000
    }

    # Over Remote Desktop, its SYSTEM worker switches as the standard account, with that account's rights.
    Invoke-StandardTest 'over Remote Desktop, the standard account''s hop brings this account''s desktop into its connection' {
        if (-not $ConnectFolder) { Skip-Test 'needs a Remote Desktop connection as the standard account, which Invoke-VmTests.ps1 makes' }
        Wait-TaskIdle $standardSid
        $since = Get-Date
        Add-LocalGroupMember -SID 'S-1-5-32-555' -Member $Standard
        $script:InRemoteDesktopUsers = $true
        try {
            # Nobody may be active when the connection comes, or Windows asks to take over that session.
            & "$env:SystemRoot\System32\tsdiscon.exe"
            Request-Connection $ConnectFolder $Standard
            $connected = [UserHopTestNative]::StationName([int]$standardSession) -like 'RDP-Tcp*'
            $hopped = Invoke-AsStandard (Get-HopCode)
            $deadline = (Get-Date).AddSeconds(20)
            while ([UserHopTestNative]::StationName([int]$mySession) -notlike 'RDP-Tcp*' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
            $moved = [UserHopTestNative]::StationName([int]$mySession) -like 'RDP-Tcp*'
            # Anything but Default is the lock screen, which asks for the password the hop saves typing.
            $deadline = (Get-Date).AddSeconds(5)
            do { $desktop = [UserHopTestNative]::InputDesktopName() } while ($moved -and $desktop -ne 'Default' -and (Get-Date) -lt $deadline)
        }
        finally {
            Remove-LocalGroupMember -SID 'S-1-5-32-555' -Member $Standard
            $script:InRemoteDesktopUsers = $false
            Request-Connection $ConnectFolder ''
            Restore-Console
        }
        Assert-True $connected "$Standard connected over Remote Desktop"
        Assert-ExitCode $hopped 0
        Assert-True $moved "$myName's session moved into $Standard's connection"
        Assert-Equal 'Default' $desktop "$myName's input desktop in the connection"
        Assert-Events $since 1000
        Assert-True (-not @(Get-UserHopEvents $since | Where-Object Id -eq 1008)) 'the switch made as the standard account, not SYSTEM (event 1008)'
    }
}
catch {
    $script:Failure = $_
    Invoke-StandardTest 'the suite runs to the end' { throw "Stopped: $($script:Failure.Exception.Message) $($script:Failure.InvocationInfo.PositionMessage)" }
}
finally {
    Invoke-Cleanup 'switch back to this account' { Restore-Console }
    Invoke-Cleanup "take $Standard out of Remote Desktop Users" { if ($script:InRemoteDesktopUsers) { Remove-LocalGroupMember -SID 'S-1-5-32-555' -Member $Standard } }
    Invoke-Cleanup "remove $Standard's test hop" {
        $null = Invoke-AsStandard @"
Remove-Item 'HKCU:\Software\UserHop\Hops\$me' -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) $(ConvertTo-Literal "UserHop\Switch to $myName.lnk")) -ErrorAction SilentlyContinue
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
