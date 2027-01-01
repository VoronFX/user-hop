# Real switches between this account and another signed-in account. Run it as administrator from the
# account on screen, with UserHop not installed: it installs, tests and uninstalls. Asks once for the
# other account's password and types it only into prompts of the installed UserHop.exe. The screen
# switches back and forth; after each switch, a temporary SYSTEM task brings this account back. Don't
# use the PC while it runs: the tests drive UserHop's window and press Ctrl+Alt+Shift+F11. Removing the
# test hop also deletes older "Switch to <Target>" shortcuts in Start and on the desktop.
# For SYSTEM-task tests the password goes into UserHop's unelevated helper, as it does for standard
# accounts in real use: any program running as this account could read it there. Run it in a clean session.
# On Windows 11 outside a VM, typing into prompts needs -AllowRealPc (see Test-PromptOwner in TestKit.ps1).
# -Cleanup only removes what an interrupted run left behind.
param(
    [string]$Target,
    # For unattended runs, such as in a test VM; otherwise the suite asks.
    [securestring]$TargetPassword,
    [string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'),
    [string]$Only,
    [switch]$AllowRealPc,
    [switch]$Cleanup)

. (Join-Path $PSScriptRoot 'TestKit.ps1')
$script:TestFilter = $Only
$script:BrokerPromptsAllowed = (Test-VirtualMachine) -or $AllowRealPc

Set-ReleasePaths $Release

Write-Environment
if (-not (Test-Administrator)) { throw 'Run the switching tests as administrator.' }
New-TestFolders
try { Clear-TestLeftovers -Installation:$Cleanup } catch { Remove-TestFolders; throw } finally { if ($Cleanup) { Remove-TestFolders } }
if ($Cleanup) { exit 0 }

function Stop-Run([string]$Message) { Remove-TestFolders; throw $Message }

if (-not $Target) { Stop-Run 'Name the other signed-in account with -Target.' }
if (Test-UserHopInstalled) { Stop-Run 'UserHop is installed on this PC. Uninstall it before running the tests.' }

$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$mySession = [long][UserHopTestNative]::CurrentSessionId()
$targetSid = Get-Sid $Target
if ($mySession -ne (Get-ConsoleSession)) { Stop-Run 'Run the tests from the account on screen.' }
if ([UserHopTestNative]::FindSession($Target) -lt 0) { Stop-Run "$Target isn't signed in. Sign in as $Target, switch back, and run the tests again." }
if (-not (Test-AdministratorAccount $Target)) { Write-Host "$Target isn't an administrator, so the tests can't check that hops show its desktop rather than its lock screen." -ForegroundColor Yellow }

# Each wrong password the tests plant is followed by the right one, which resets Windows' count of failed
# sign-ins, so runs don't add up toward a lockout.
& "$env:SystemRoot\System32\net.exe" accounts | Out-Host
$script:TargetPassword = if ($TargetPassword) { $TargetPassword } else { Read-Host "Password of $Target (the tests type it into UserHop's prompts)" -AsSecureString }

# Once, here: a mistyped password would otherwise fail a sign-in at every prompt.
$passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToGlobalAllocUnicode($script:TargetPassword)
try { $check = [UserHopTestNative]::CheckPassword($Target, $passwordPointer) }
finally { [Runtime.InteropServices.Marshal]::ZeroFreeGlobalAllocUnicode($passwordPointer) }
if ($check -ne 0) { Stop-Run "Windows didn't accept that password for $Target ($((New-Object ComponentModel.Win32Exception($check)).Message)). Nothing was changed." }

# --- Sessions -------------------------------------------------------------------------------------

function Get-TargetSession { [long][UserHopTestNative]::FindSession($Target) }

# -OntoDesktop also checks the target's desktop shows, not its lock screen; only for an administrator.
function Assert-Switched([long]$To = (Get-TargetSession), [switch]$OntoDesktop) {
    Assert-True ($To -ge 0) 'the target to be signed in'
    $switched = Wait-Console $To
    $onDesktop = if ($switched -and $OntoDesktop) { Test-OnDesktop $Target } else { $null }
    Restore-Console
    Assert-True $switched 'the screen to switch to the target'
    Assert-True ($onDesktop -ne $false) "$Target's desktop on screen, not its lock screen"
}

function Assert-NotSwitched([int]$Seconds = 4) {
    Start-Sleep -Seconds $Seconds
    $console = Get-ConsoleSession
    Restore-Console
    Assert-Equal $mySession $console 'session on screen'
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
    # Before installing: an administrator's saved passwords, for switching as administrator.
    Invoke-SwitchTest 'without installing, add saves the password' -Setup {
        $started = Start-Cli @('add', $Target)
        Submit-PasswordPrompt -From Admin -Expect 'saves it encrypted'
        $result = Complete-Program $started
        Assert-ExitCode $result 0
        Assert-Output $result "Saved the password of $([regex]::Escape($Target))"
        Assert-True (Test-SavedPassword) 'a saved password'
        Assert-True (-not (Test-UserHopInstalled)) 'UserHop still not installed'
    }

    Invoke-SwitchTest 'without installing, to switches as administrator with the saved password' {
        Assert-ExitCode (Invoke-Cli @('to', $Target) -TimeoutSeconds 20) 0
        Assert-Switched -OntoDesktop
    }

    Invoke-SwitchTest 'without installing, forget deletes the password and leaves nothing of UserHop' {
        $result = Invoke-Cli @('forget', $Target)
        Assert-ExitCode $result 0
        Assert-Output $result "Deleted the saved password of $([regex]::Escape($Target))"
        Assert-True (-not (Test-SavedPassword)) 'the saved password gone'
        # Other accounts' saved passwords keep the key.
        if (-not (Get-ChildItem 'HKLM:\SOFTWARE\UserHop\Secrets' -ErrorAction SilentlyContinue | Where-Object PSChildName -ne $me)) {
            Assert-True (-not (Test-Path 'HKLM:\SOFTWARE\UserHop')) 'no UserHop registry key left'
        }
    }

    # Leaves the password saved, for installing over it.
    Invoke-SwitchTest 'without installing, to --save switches and saves the password' -Setup {
        # With -Only, the earlier forget test may not have run.
        $null = Invoke-Cli @('forget', $Target)
        $started = Start-Cli @('hop', $Target, '--save')
        Submit-PasswordPrompt -From Admin -Expect 'switches and saves'
        Assert-Switched
        Assert-ExitCode (Complete-Program $started) 0
        Assert-True (Test-SavedPassword) 'a saved password'
    }

    Install-UserHopForTests
    Set-TaskKind 'user'

    Invoke-SwitchTest 'installing keeps a password saved without installing, and its settings stay readable without administrator rights' {
        Assert-True (Test-SavedPassword) 'the password saved before installing'
        Assert-Output (Invoke-Unelevated @('status')) 'is installed in'
    }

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
        Assert-Switched -OntoDesktop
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

    # Any program running as the user can change the hooks, so they never run as administrator, even for
    # a hop from an administrator terminal.
    Invoke-SwitchTest 'hooks run without administrator rights, from a shortcut and from an administrator terminal' {
        Assert-ExitCode (Invoke-Unelevated @('hook', 'prehop', "whoami /groups > `"$($hookFiles[0])`"")) 0
        Assert-ExitCode (Invoke-Unelevated @('hook', 'posthop', "echo post> `"$($hookFiles[1])`"", '--to', $Target)) 0
        try {
            Assert-ExitCode (Invoke-AsUser "& '$script:InstalledApp' hop $targetSid") 0
            Assert-Switched
            Assert-True (Test-Path $hookFiles[1]) 'the PostHop command for this target to run'
            Assert-True ((Get-Content $hookFiles[0] -Raw) -match 'S-1-16-8192') 'the PreHop command to run without administrator rights (Medium integrity)'

            if (Test-UacElevated) {
                Remove-Item $hookFiles -ErrorAction SilentlyContinue
                # Long enough to see whether the hook shows a console window.
                Assert-ExitCode (Invoke-Unelevated @('hook', 'prehop', "ping -n 4 127.0.0.1 > nul & whoami /groups > `"$($hookFiles[0])`"")) 0
                Wait-TaskIdle
                $isConsole = { param($w) $w.Current.ClassName -in 'ConsoleWindowClass', 'CASCADIA_HOSTING_WINDOW_CLASS' }
                $before = @(Find-Windows $isConsole | ForEach-Object { $_.Current.NativeWindowHandle })
                $started = Start-Cli @('to', $Target)
                $shown = @()
                $deadline = (Get-Date).AddSeconds(3)
                while ((Get-Date) -lt $deadline) {
                    $shown += @(Find-Windows $isConsole | Where-Object { $before -notcontains $_.Current.NativeWindowHandle -and -not $_.Current.IsOffscreen } | ForEach-Object { $_.Current.ClassName })
                }
                Assert-ExitCode (Complete-Program $started) 0
                Assert-Switched
                Assert-True ($shown.Count -eq 0) "no console window for the hook, saw: $($shown -join ', ')"
                $deadline = (Get-Date).AddSeconds(10)
                while (-not (Test-Path $hookFiles[1]) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
                Assert-True (Test-Path $hookFiles[1]) 'the PostHop command to run for a hop from the administrator terminal'
                Assert-True ((Get-Content $hookFiles[0] -Raw) -match 'S-1-16-8192') 'the PreHop command from the administrator terminal to run without administrator rights (Medium integrity)'
            }
        }
        finally {
            $null = Invoke-Unelevated @('hook', 'prehop', 'none')
            $null = Invoke-Unelevated @('hook', 'posthop', 'none', '--to', $Target)
        }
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
        Assert-Switched -OntoDesktop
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
        $shownThere = @(Get-Process UserHop, UserHopW -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session)
        Restore-Console
        Assert-True $stillTarget "$Target to stay on screen"
        Assert-True ($shownThere.Count -eq 0) "no UserHop process in $Target's session"
        Assert-Events $since 1005, 1002
        Assert-True (@(Get-UserHopEvents $since | Where-Object { $_.Id -eq 1002 -and $_.Message -match 'not shown' }).Count -gt 0) 'the error logged as not shown'
    }

    # The target's session keeps the name it signed in with, and Windows checks a password given for it
    # against that name; SYSTEM's switch checks none.
    Invoke-SwitchTest 'after the target is renamed while signed in, a SYSTEM task switches and a user task shows the sign-in screen' {
        Set-TaskKind 'system'
        $session = Get-TargetSession
        if (-not (Test-SavedPassword)) {
            Invoke-Hop
            Submit-PasswordPrompt -From Helper
            Assert-Switched $session
        }

        Save-SignInScreen
        Rename-TestAccount $Target 'UhRenamedTarget'
        try {
            Invoke-Hop
            Assert-Switched $session
            Set-TaskKind 'user'
            $since = Get-Date
            Invoke-Hop
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-ConsoleSession) -eq $mySession -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
            $console = Get-ConsoleSession
            Restore-Console
            Assert-True ($console -ne $mySession -and $console -ne $session) "the sign-in screen on screen, got session $console"
            Assert-True (@(Get-UserHopEvents $since | Where-Object { $_.Id -eq 1001 -and $_.Message -match 'renamed' }).Count -gt 0) 'event 1001 naming the rename'
        }
        finally {
            Restore-TestAccountName
            Restore-SignInScreen
        }
    }

    Invoke-SwitchTest 'a hop to a signed-out account shows the sign-in screen, from either task kind' {
        Save-SignInScreen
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
            $selected = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI').LastLoggedOnUserSID
            Assert-Equal $signedOut.Sid $selected "the sign-in screen's selected account ($kind task)"
        }

        Assert-True (-not (Test-Path $hookFiles[1])) "the PostHop command for $Target not to run on another hop"
        Set-TaskKind 'user'
        Assert-ExitCode (Invoke-Request @('remove', $signedOut.Name)) 0
        Restore-SignInScreen
    }

    # Changing the task kind clears the saved password, so the SYSTEM task asks for it first. Then userhop to as
    # administrator, with a piped password. The first sign-in creates the account's profile.
    Invoke-SwitchTest 'with automatic sign-in on, a hop to a signed-out account signs it in, from either task kind' {
        Save-SignInScreen
        Assert-ExitCode (Invoke-Cli @('sign-in', 'on')) 0
        if (-not $script:SignedOut) { $script:SignedOut = New-TestAccount 'UhTestOut' }
        $signedOut = $script:SignedOut
        $password = ConvertTo-SecureString $signedOut.Password -AsPlainText -Force
        Set-TaskKind 'user'
        Assert-ExitCode (Invoke-Request @('add', $signedOut.Name)) 0
        Submit-PasswordPrompt $password
        Close-Message (Wait-Message 'Password saved')
        try {
            function Assert-SignedIn([datetime]$Since, [string]$How) {
                $deadline = (Get-Date).AddSeconds(120)
                while (($session = [long][UserHopTestNative]::FindSession($signedOut.Name)) -lt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
                $onScreen = $session -ge 0 -and (Wait-Console $session 30)
                Restore-Console
                Assert-True $onScreen "$($signedOut.Name) signed in on screen ($How)"
                Wait-TaskIdle
                Assert-Events $Since 1009
                Assert-True ($null -eq (Get-ItemProperty 'HKLM:\SOFTWARE\UserHop\SignIn' -Name Pipe -ErrorAction SilentlyContinue)) "the pipe's name removed ($How)"
                $sddl = (Get-Acl 'HKLM:\SOFTWARE\UserHop\SignIn').Sddl
                Assert-True ($sddl -match 'D:PA?I?\(A;CI;KA;;;SY\)\(A;CI;KA;;;BA\)$') "the pipe's key readable only by SYSTEM and Administrators, got $sddl"
                Stop-AccountSessions $signedOut.Name
            }

            foreach ($kind in 'user', 'system') {
                Set-TaskKind $kind
                $since = Get-Date
                Invoke-Hop $signedOut.Sid
                if ($kind -eq 'system') { Submit-PasswordPrompt $password -From Helper }
                Assert-SignedIn $since "$kind task"
            }

            $since = Get-Date
            # The installed copy: the provider takes credentials from no other.
            $result = Invoke-Program $script:InstalledProgram @('to', $signedOut.Name, '--password', '-') -InputText $signedOut.Password -TimeoutSeconds 150
            Assert-ExitCode $result 0
            Assert-Output $result "Signed $($signedOut.Name) in"
            Assert-SignedIn $since 'userhop to as administrator'
        }
        finally {
            Restore-Console
            Assert-ExitCode (Invoke-Cli @('sign-in', 'off')) 0
            Set-TaskKind 'user'
            Assert-ExitCode (Invoke-Request @('remove', $signedOut.Name)) 0
            Restore-SignInScreen
        }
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
            $offeredMe = Find-Button $page $env:USERNAME | Where-Object { ($_.Current.Name -split "`n")[0].Trim() -eq $env:USERNAME }
            Assert-True (-not $offeredMe) 'this account not to be offered'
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
            Invoke-Button (Wait-Page $isUserHop 'Manage') 'Manage'
            Invoke-Button (Wait-Page $isUserHop 'Uninstall UserHop') 'Change or remove'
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
    Invoke-Cleanup 'delete the saved password from the tests without installing' { if (-not (Test-UserHopInstalled) -and (Test-SavedPassword)) { $null = Invoke-Cli @('forget', $Target) } }
    Invoke-Cleanup 'uninstall UserHop' { if (Test-UserHopPresent) { $null = Invoke-Cli @('uninstall', '--allow-leftovers') }; Remove-Item $script:InstallMarker -ErrorAction SilentlyContinue }
    Invoke-Cleanup 'delete the test account' { if ($script:SignedOut) { Remove-TestAccount $script:SignedOut.Name } }
    Invoke-Cleanup 'give the target back its name' { Restore-TestAccountName }
    Invoke-Cleanup 'restore the sign-in screen''s selection' { Restore-SignInScreen }
    Invoke-Cleanup 'delete the test shortcuts' {
        $sids = @($targetSid) + @($script:SignedOut | Where-Object { $_ } | ForEach-Object Sid)
        $null = Remove-TestHops $sids @($Target, 'UhTestOut')
    }
    Invoke-Cleanup 'delete the temporary tasks' { Remove-TemporaryTasks }
    Invoke-Cleanup 'delete the test folders' { Remove-TestFolders }
}

exit (Write-Summary)
