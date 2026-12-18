# Real switches between this account and another signed-in account. Run it as administrator from the
# account on screen, with UserHop not installed: it installs, tests and uninstalls. Asks once for the
# other account's password and types it only into prompts of the installed UserHop.exe. The screen
# switches back and forth; after each switch, a temporary SYSTEM task brings this account back. Don't
# use the PC while it runs: the tests drive UserHop's window and press Ctrl+Alt+Shift+F11. Removing the
# test hop also deletes older "Switch to <Target>" shortcuts in Start and on the desktop.
# For SYSTEM-task tests the password goes into UserHop's unelevated helper, as it does for standard
# accounts in real use: any program running as this account could read it there. Run it in a clean session.
# -Cleanup only removes what an interrupted run left behind.
param(
    [string]$Target,
    [string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'),
    [string]$Only,
    [switch]$Cleanup)

. (Join-Path $PSScriptRoot 'TestKit.ps1')
$script:TestFilter = $Only

$script:Cli = (Resolve-Path (Join-Path $Release 'userhop.com')).Path
$script:InstallDirectory = Join-Path $env:ProgramFiles 'UserHop'
$script:InstalledApp = Join-Path $script:InstallDirectory 'UserHop.exe'

Write-Environment
if (-not (Test-Administrator)) { throw 'Run the switching tests as administrator.' }
New-TestFolders
try { Clear-TestLeftovers -Installation:$Cleanup } catch { Remove-TestFolders; throw } finally { if ($Cleanup) { Remove-TestFolders } }
if ($Cleanup) { exit 0 }

function Stop-Run([string]$Message) { Remove-TestFolders; throw $Message }

if (-not $Target) { Stop-Run 'Name the other signed-in account with -Target.' }
if (Test-Path 'HKLM:\SOFTWARE\UserHop') { Stop-Run 'UserHop is installed on this PC. Uninstall it before running the tests.' }

# -1 while the console is between sessions.
function Get-ConsoleSession {
    $session = [UserHopTestNative]::WTSGetActiveConsoleSessionId()
    if ($session -eq [uint32]::MaxValue) { -1 } else { [long]$session }
}

$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$mySession = [long][UserHopTestNative]::CurrentSessionId()
$targetSid = Get-Sid $Target
if ($mySession -ne (Get-ConsoleSession)) { Stop-Run 'Run the tests from the account on screen.' }
if ([UserHopTestNative]::FindSession($Target) -lt 0) { Stop-Run "$Target isn't signed in. Sign in as $Target, switch back, and run the tests again." }

# Each wrong password the tests plant is followed by the right one, which resets Windows' count of failed
# sign-ins, so runs don't add up toward a lockout.
& "$env:SystemRoot\System32\net.exe" accounts | Out-Host
$script:TargetPassword = Read-Host "Password of $Target (the tests type it into UserHop's prompts)" -AsSecureString

# Once, here: a mistyped password would otherwise fail a sign-in at every prompt.
$passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($script:TargetPassword)
try { $check = [UserHopTestNative]::CheckPassword($Target, $passwordPointer) }
finally { [Runtime.InteropServices.Marshal]::ZeroFreeGlobalAllocUnicode($passwordPointer) }
if ($check -ne 0) { Stop-Run "Windows didn't accept that password for $Target ($((New-Object ComponentModel.Win32Exception($check)).Message)). Nothing was changed." }

# --- Sessions -------------------------------------------------------------------------------------

$restoreTask = "UserHopTests-Restore-$PID"
$plantTask = "UserHopTests-Plant-$PID"
$systemPrincipal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest

function Get-TargetSession { [long][UserHopTestNative]::FindSession($Target) }

function Wait-Console([long]$Session, [int]$TimeoutSeconds = 20) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-ConsoleSession) -ne $Session) {
        if ((Get-Date) -gt $deadline) { return $false }
        Start-Sleep -Milliseconds 250
    }

    $true
}

# Brings this account back to the screen, as SYSTEM, without a password.
function Restore-Console {
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        if ((Get-ConsoleSession) -eq $mySession) { return }
        Start-ScheduledTask -TaskName $restoreTask
        if (Wait-Console $mySession) { Start-Sleep -Seconds 2; return }
    }

    throw 'Couldn''t switch back to this account.'
}

function Assert-Switched([long]$To = (Get-TargetSession)) {
    Assert-True ($To -ge 0) 'the target to be signed in'
    $switched = Wait-Console $To
    Restore-Console
    Assert-True $switched 'the screen to switch to the target'
}

function Assert-NotSwitched([int]$Seconds = 4) {
    Start-Sleep -Seconds $Seconds
    $console = Get-ConsoleSession
    Restore-Console
    Assert-Equal $mySession $console 'session on screen'
}

function Assert-Events([datetime]$Since, [int[]]$Ids) {
    Start-Sleep -Milliseconds 500
    $logged = @(Get-UserHopEvents $Since | ForEach-Object Id)
    foreach ($id in $Ids) { Assert-True ($logged -contains $id) "event $id, got $($logged -join ', ')" }
}

# --- Prompts and dialogs --------------------------------------------------------------------------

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
function Test-PromptOwner($Window, [string]$From) {
    $owner = Get-ProcessInfo $Window.Current.ProcessId
    if ($From -eq 'Worker') {
        return (Test-CommandLine $owner 'worker\s') -and [UserHopTestNative]::IsProcessElevated($owner.ProcessId)
    }

    $worker = Get-ProcessInfo $owner.ParentProcessId
    (Test-CommandLine $owner 'ui$') -and (Test-CommandLine $worker "worker\s+$([regex]::Escape($me))\s") -and
        $worker.SessionId -eq 0 -and (Invoke-CimMethod -InputObject $worker -MethodName GetOwnerSid).Sid -eq 'S-1-5-18'
}

# From: Worker for a task running as this account, Helper for a SYSTEM task. The helper shows its prompt
# in about 0.3 seconds, but UI Automation calls into it have taken up to 25 seconds here.
function Wait-PasswordPrompt([string]$From = 'Worker') {
    $prompt = Find-Window $isPrompt -TimeoutSeconds $(if ($From -eq 'Helper') { 60 } else { 15 })
    Assert-True $prompt 'a password prompt'
    Start-Sleep -Milliseconds 500
    $prompts = @(Find-Windows $isPrompt)
    Assert-Equal 1 $prompts.Count 'password prompts on screen'
    $owner = Get-ProcessInfo $prompts[0].Current.ProcessId
    Assert-True (Test-PromptOwner $prompts[0] $From) "the prompt to come from UserHop's $($From.ToLower()) for this run; it came from: $($owner.CommandLine)"
    $prompts[0]
}

function Submit-PasswordPrompt([securestring]$Password = $script:TargetPassword, [string]$Expect, [string]$From = 'Worker') {
    $prompt = Wait-PasswordPrompt $From
    if ($Expect) { Assert-True ((Get-Texts $prompt) -match $Expect) "the prompt to say '$Expect', got: $(Get-Texts $prompt)" }
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Password)
    try { (Find-Element $prompt 'PasswordField_1').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue([Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    Invoke-Element (Find-Element $prompt 'OkButton')
}

function Close-PasswordPrompt { Invoke-Element (Find-Element (Wait-PasswordPrompt) 'CancelButton') }

# By automation ID: the button's name is translated.
$okButton = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, 'CommandButton_1')

# A UserHop message: a task dialog with an OK button, from the installed UserHop.exe.
$isMessage = { param($w) $w.Current.ClassName -eq '#32770' -and $w.FindFirst([Windows.Automation.TreeScope]::Descendants, $okButton) -and (Test-UserHopWindow $w) }

function Wait-Message([string]$Pattern) {
    $message = Find-Window { param($w) (& $isMessage $w) -and (Get-Texts $w) -match $Pattern }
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

# --- Saved passwords ------------------------------------------------------------------------------

# Saves a wrong password for the target the way the task's identity would: as this account, or as
# SYSTEM for a SYSTEM task. Stands in for the target's password having changed since it was saved. No
# script file: SYSTEM mustn't run anything an unelevated program could have swapped.
function Set-WrongSavedPassword([switch]$AsSystem) {
    $plant = @"
Add-Type -AssemblyName System.Security
`$entropy = [Text.Encoding]::UTF8.GetBytes('UserHop/v1/$me/$targetSid')
`$blob = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::Unicode.GetBytes('Wrong-UserHop-Test-Password'), `$entropy, 'CurrentUser')
Set-ItemProperty 'HKLM:\SOFTWARE\UserHop\Secrets\$me' -Name '$targetSid' -Value `$blob -Type Binary
"@
    if (-not $AsSystem) { Invoke-Expression $plant; return }

    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($plant))
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -EncodedCommand $encoded"
    Register-ScheduledTask -TaskName $plantTask -Action $action -Principal $systemPrincipal -Force | Out-Null
    Start-ScheduledTask -TaskName $plantTask
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-ScheduledTask -TaskName $plantTask).State -ne 'Ready' -or (Get-ScheduledTaskInfo -TaskName $plantTask).LastTaskResult -eq 267011) {
        if ((Get-Date) -gt $deadline) { throw 'Saving the wrong password as SYSTEM didn''t finish.' }
        Start-Sleep -Milliseconds 300
    }

    Assert-Equal 0 (Get-ScheduledTaskInfo -TaskName $plantTask).LastTaskResult 'result of saving the wrong password as SYSTEM'
}

function Get-SavedPassword {
    $value = Get-ItemProperty "HKLM:\SOFTWARE\UserHop\Secrets\$me" -Name $targetSid -ErrorAction SilentlyContinue
    if ($value) { [Convert]::ToBase64String($value.$targetSid) } else { $null }
}

function Test-SavedPassword { [bool](Get-SavedPassword) }

# The task ignores a start while a worker still runs, and a worker can take a moment to exit after its
# prompt or message is closed.
function Wait-TaskIdle {
    $deadline = (Get-Date).AddSeconds(20)
    while (($task = Get-ScheduledTask -TaskPath '\UserHop\' -TaskName $me -ErrorAction SilentlyContinue) -and $task.State -ne 'Ready') {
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

# --- Tests ----------------------------------------------------------------------------------------

# After a failure, a worker may still wait on a prompt and hold the task; ending it keeps one failure
# from failing the tests after it.
function Invoke-SwitchTest([string]$Name, [scriptblock]$Body, [switch]$Setup) {
    $count = $script:Results.Count
    Invoke-Test $Name $Body -Setup:$Setup
    if ($script:Results.Count -gt $count -and $script:Results[$count].Outcome -eq 'Failed') {
        Invoke-Cleanup 'switch back after the failure' { Restore-Console }
        Invoke-Cleanup 'end UserHop after the failure' { Stop-UserHopProcesses; Wait-TaskIdle }
    }
}

function Get-HopSids { @(Get-ChildItem 'HKCU:\Software\UserHop\Hops' -ErrorAction SilentlyContinue | ForEach-Object PSChildName) }

$hopsBefore = Get-HopSids
$hookFiles = @("$script:WorkDirectory\prehop.txt", "$script:WorkDirectory\posthop.txt")
$script:SignedOut = $null
try {
    $restoreAction = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\tscon.exe" -Argument "$mySession /dest:console"
    Register-ScheduledTask -TaskName $restoreTask -Action $restoreAction -Principal $systemPrincipal | Out-Null
    Install-UserHopForTests
    Set-TaskKind 'user'

    Invoke-SwitchTest 'add saves the password after Windows accepts it' -Setup {
        $since = Get-Date
        $result = Invoke-Request @('add', $Target)
        Assert-ExitCode $result 0
        Assert-Output $result "Created 'Switch to $Target'"
        Submit-PasswordPrompt
        Close-Message (Wait-Message 'Password saved')
        Assert-Events $since 1003
        Assert-True (Test-SavedPassword) 'a saved password'
    }

    Invoke-SwitchTest 'status as administrator finds the saved password works' {
        Assert-Output (Invoke-Cli @('status')) "$([regex]::Escape($Target)):.*saved password works"
    }

    Invoke-SwitchTest 'a hop switches to the target' {
        $since = Get-Date
        Invoke-Hop
        Assert-Switched
        Assert-Events $since 1000
    }

    Invoke-SwitchTest 'the hop''s hotkey switches' {
        Assert-ExitCode (Invoke-Unelevated @('hotkey', $Target, 'Ctrl+Alt+Shift+F11')) 0
        try {
            Wait-TaskIdle
            $session = Get-TargetSession
            $switched = $false
            # Explorer picks up a shortcut's new hotkey after a moment.
            for ($press = 0; $press -lt 4 -and -not $switched; $press++) {
                Start-Sleep -Seconds 3
                [UserHopTestNative]::PressKeys([byte[]](0x11, 0x12, 0x10, 0x7A))
                $switched = Wait-Console $session 8
            }

            Restore-Console
            Assert-True $switched 'Ctrl+Alt+Shift+F11 to switch to the target'
        }
        finally { $null = Invoke-Unelevated @('hotkey', $Target, 'none') }
    }

    Invoke-SwitchTest 'an open message doesn''t hold up the next hop' {
        Assert-ExitCode (Invoke-Request @('password', $Target)) 0
        Submit-PasswordPrompt
        $null = Wait-Message 'Password saved'
        Invoke-Hop
        Assert-Switched
        Close-Message (Wait-Message 'Password saved')
        Assert-Equal 'Ready' (Get-ScheduledTask -TaskPath '\UserHop\' -TaskName $me).State 'task state'
    }

    Invoke-SwitchTest 'a start while the password prompt is open is ignored' {
        Assert-ExitCode (Invoke-Request @('password', $Target)) 0
        $null = Wait-PasswordPrompt
        Invoke-Hop -WhileBusy
        Assert-NotSwitched
        Close-PasswordPrompt
    }

    Invoke-SwitchTest 'a rejected saved password is asked for again, then the hop switches' {
        Set-WrongSavedPassword
        $since = Get-Date
        Invoke-Hop
        Submit-PasswordPrompt -Expect 'rejected'
        Assert-Switched
        Assert-Events $since 1004, 1003, 1000
    }

    Invoke-SwitchTest 'userhop to with a piped password switches once and leaves the saved password' {
        $saved = Get-SavedPassword
        Assert-True $saved 'a saved password before the switch'
        $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($script:TargetPassword)
        try { $result = Invoke-Cli @('to', $Target, '--password', '-') -InputText ([Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) + "`n") }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
        Assert-ExitCode $result 0
        Assert-Switched
        Assert-Equal $saved (Get-SavedPassword) 'saved password'
    }

    Invoke-SwitchTest 'UserHop.exe to switches through the hop' {
        Assert-ExitCode (Invoke-App @('to', $Target)) 0
        Assert-Switched
    }

    Invoke-SwitchTest 'switching to yourself is refused' {
        $result = Invoke-Cli @('to', $env:USERNAME)
        Assert-ExitCode $result 1
        Assert-Output $result 'already signed in'
    }

    Invoke-SwitchTest 'a malformed task argument is refused and logged' {
        $since = Get-Date
        Start-OwnTask 'hop:not-a-sid'
        Close-Message (Wait-Message 'unexpected arguments')
        Assert-Events $since 1005
    }

    Invoke-SwitchTest 'hooks run around an unelevated hop, without administrator rights' {
        Assert-ExitCode (Invoke-Unelevated @('hook', 'prehop', "whoami /groups > `"$($hookFiles[0])`"")) 0
        Assert-ExitCode (Invoke-Unelevated @('hook', 'posthop', "echo post> `"$($hookFiles[1])`"", '--to', $Target)) 0
        Assert-ExitCode (Invoke-AsUser "& '$script:InstalledApp' hop $targetSid") 0
        Assert-Switched
        Assert-True (Test-Path $hookFiles[1]) 'the PostHop command for this target to run'
        Assert-True ((Get-Content $hookFiles[0] -Raw) -match 'S-1-16-8192') 'the PreHop command to run without administrator rights (Medium integrity)'
        Assert-ExitCode (Invoke-Unelevated @('hook', 'prehop', 'none')) 0
    }

    Invoke-SwitchTest 'the setup window switches in one click' {
        $window = Start-Process $script:InstalledApp -PassThru
        try {
            $page = Find-Window { param($w) $w.Current.ProcessId -eq $window.Id }
            Assert-True $page 'the setup window'
            $switch = @($page.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like "Switch to $Target*" })[0]
            Assert-True $switch "a 'Switch to $Target' link"
            Invoke-Element $switch
            Assert-Switched
        }
        finally { Stop-Process -Id $window.Id -Force -ErrorAction SilentlyContinue }
    }

    Invoke-SwitchTest 'a SYSTEM task asks for the password once, then switches' {
        Set-TaskKind 'system'
        Assert-True (-not (Test-SavedPassword)) 'switching the task kind to clear the saved password'
        $since = Get-Date
        Invoke-Hop
        Submit-PasswordPrompt -From Helper
        Assert-Switched
        Assert-Events $since 1003, 1000
        Invoke-Hop
        Assert-Switched
    }

    Invoke-SwitchTest 'a SYSTEM task catches a changed password before switching' {
        Set-WrongSavedPassword -AsSystem
        $since = Get-Date
        Invoke-Hop
        Submit-PasswordPrompt -Expect 'rejected' -From Helper
        Assert-Switched
        Assert-Events $since 1004, 1003, 1000
    }

    # A dialog in session 0 would hold the task until its 10-minute limit.
    Invoke-SwitchTest 'a SYSTEM task refuses a malformed argument without a dialog' {
        $since = Get-Date
        Start-OwnTask 'hop:not-a-sid'
        Start-Sleep -Seconds 3
        Assert-Events $since 1005
        Assert-Equal 'Ready' (Get-ScheduledTask -TaskPath '\UserHop\' -TaskName $me).State 'task state'
    }

    Invoke-SwitchTest 'a SYSTEM task shows nothing while the caller''s session is off screen' {
        Invoke-Hop
        $session = Get-TargetSession
        Assert-True (Wait-Console $session) 'the screen to switch to the target'
        $since = Get-Date
        Start-OwnTask "hop:$targetSid"
        Start-Sleep -Seconds 3
        $stillTarget = (Get-ConsoleSession) -eq $session
        $shownThere = @(Get-Process UserHop -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session)
        Restore-Console
        Assert-True $stillTarget "$Target to stay on screen"
        Assert-True ($shownThere.Count -eq 0) "no UserHop process in $Target's session"
        Assert-Events $since 1005, 1002
        Assert-True (@(Get-UserHopEvents $since | Where-Object { $_.Id -eq 1002 -and $_.Message -match 'not shown' }).Count -gt 0) 'the error logged as not shown'
    }

    Invoke-SwitchTest 'a hop to a signed-out account shows the sign-in screen, from either task kind' {
        Set-TaskKind 'user'
        $script:SignedOut = New-TestAccount 'UhTestOut'
        $signedOut = $script:SignedOut
        Assert-ExitCode (Invoke-Request @('add', $signedOut.Name)) 0
        Submit-PasswordPrompt (ConvertTo-SecureString $signedOut.Password -AsPlainText -Force)
        Close-Message (Wait-Message 'Password saved')
        Remove-Item $hookFiles[1] -ErrorAction SilentlyContinue
        foreach ($kind in 'user', 'system') {
            Set-TaskKind $kind
            $since = Get-Date
            Invoke-Hop $signedOut.Sid
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-ConsoleSession) -eq $mySession -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
            $away = (Get-ConsoleSession) -ne $mySession
            Restore-Console
            Assert-True $away "this account to leave the screen for the sign-in screen ($kind task)"
            Assert-Events $since 1001
        }

        Assert-True (-not (Test-Path $hookFiles[1])) "the PostHop command for $Target not to run on another hop"
        Set-TaskKind 'user'
        Assert-ExitCode (Invoke-Request @('remove', $signedOut.Name)) 0
    }

    Invoke-SwitchTest 'remove deletes the shortcut and the saved password' {
        Assert-ExitCode (Invoke-Unelevated @('hook', 'posthop', 'none', '--to', $Target)) 0
        Assert-ExitCode (Invoke-Request @('password', $Target)) 0
        Submit-PasswordPrompt
        Close-Message (Wait-Message 'Password saved')
        $since = Get-Date
        Assert-ExitCode (Invoke-Request @('remove', $Target)) 0
        Start-Sleep -Seconds 2
        Assert-Events $since 1007
        Assert-True (-not (Test-SavedPassword)) 'the saved password to be gone'
        Assert-True ($null -eq (Get-HopRecord $targetSid)) 'the hop record to be gone'
    }

    # Unelevated, as from Start: the window refuses to change hops when it runs as administrator.
    Invoke-SwitchTest 'the setup window adds a hop with a desktop shortcut, and removes it' {
        $shortcuts = (Get-ShortcutPath $Target), (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) "Switch to $Target.lnk")
        $isUserHop = { param($w) Test-UserHopWindow $w }
        if (Get-HopRecord $targetSid) { Assert-ExitCode (Invoke-Request @('remove', $Target)) 0 }
        $window = Start-AsUser $script:InstalledApp
        try {
            Invoke-Button (Wait-Page $isUserHop 'Add a hop') 'Add a hop'
            $page = Wait-Page $isUserHop 'Which account'
            Assert-True (-not (Find-Button $page $env:USERNAME)) 'this account not to be offered'
            Invoke-Button $page $Target
            $page = Wait-Page $isUserHop "Add a hop to $([regex]::Escape($Target))"
            $checkbox = $page.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::CheckBox)))
            $checkbox.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
            Invoke-Button $page 'Set up'
            Invoke-Button (Wait-Page $isUserHop 'Last step') 'Enter the password'
            Submit-PasswordPrompt
            Close-Message (Wait-Message 'Password saved')
        }
        finally { Stop-AsUser $window }

        foreach ($shortcut in $shortcuts) { Assert-True (Test-Path $shortcut) $shortcut }
        Invoke-Hop
        Assert-Switched

        $window = Start-AsUser $script:InstalledApp
        try {
            Invoke-Button (Wait-Page $isUserHop 'Change or remove') 'Change or remove'
            Invoke-Button (Wait-Page $isUserHop 'Which hop') $Target
            Invoke-Button (Wait-Page $isUserHop "Your hop to $([regex]::Escape($Target))") 'Remove this hop'
            Invoke-Button (Wait-Page $isUserHop 'Remove the hop to') 'Remove'
            $null = Wait-Page $isUserHop 'Set up your first hop'
        }
        finally { Stop-AsUser $window }

        foreach ($shortcut in $shortcuts) { Assert-True (-not (Test-Path $shortcut)) "$shortcut to be gone" }
        Assert-True ($null -eq (Get-HopRecord $targetSid)) 'the hop record to be gone'
        $deadline = (Get-Date).AddSeconds(10)
        while ((Test-SavedPassword) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
        Assert-True (-not (Test-SavedPassword)) 'the saved password to be gone'
    }

    # A click in UserHop's window that lands on the wrong page can set up a hop to another account.
    Invoke-SwitchTest 'the run sets up no hops but its own' -Setup {
        $own = @($targetSid) + @($script:SignedOut | Where-Object { $_ } | ForEach-Object Sid)
        $added = @(Get-HopSids | Where-Object { $hopsBefore -notcontains $_ -and $own -notcontains $_ })
        Assert-True (-not $added) "no other new hops, found: $($added -join ', ')"
    }
}
catch {
    $script:Failure = $_
    Invoke-SwitchTest 'the suite runs to the end' { throw "Stopped: $($script:Failure.Exception.Message) $($script:Failure.InvocationInfo.PositionMessage)" }
}
finally {
    Invoke-Cleanup 'switch back to this account' { Restore-Console }
    Invoke-Cleanup 'close messages' { Close-AllMessages }
    Invoke-Cleanup 'remove the test hooks' {
        foreach ($hook in @('hook', 'prehop', 'none'), @('hook', 'posthop', 'none', '--to', $Target)) { $null = Invoke-Unelevated $hook }
    }
    Invoke-Cleanup 'remove the hops the run added' {
        foreach ($sid in @(Get-HopSids | Where-Object { $hopsBefore -notcontains $_ })) { $null = Invoke-Unelevated @('remove', $sid) }
    }
    Invoke-Cleanup 'stop UserHop' { Stop-UserHopProcesses }
    Invoke-Cleanup 'uninstall UserHop' { if (Test-Path 'HKLM:\SOFTWARE\UserHop') { $null = Invoke-Cli @('uninstall') }; Remove-Item $script:InstallMarker -ErrorAction SilentlyContinue }
    Invoke-Cleanup 'delete the test account' { if ($script:SignedOut) { Remove-TestAccount $script:SignedOut.Name } }
    Invoke-Cleanup 'delete the test shortcuts' {
        $sids = @($targetSid) + @($script:SignedOut | Where-Object { $_ } | ForEach-Object Sid)
        $null = Remove-TestHops $sids @($Target, 'UhTestOut')
    }
    Invoke-Cleanup 'delete the temporary tasks' { foreach ($task in $restoreTask, $plantTask) { Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue } }
    Invoke-Cleanup 'delete the test folders' { Remove-TestFolders }
}

exit (Write-Summary)
