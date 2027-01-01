# Installs, sets up hops, renames and deletes accounts, and uninstalls, without switching the screen.
# Needs an administrator and a PC without UserHop; CI runs it after publishing. Temporary local
# accounts are created for the targets and deleted at the end. From the account on screen it also opens
# UserHop's windows and answers them; elsewhere those tests are skipped. -Cleanup only removes what an
# interrupted run left behind.
param([string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'), [string]$Only, [switch]$Cleanup)

. (Join-Path $PSScriptRoot 'TestKit.ps1')
$script:TestFilter = $Only

Set-ReleasePaths $Release
Write-Environment
if (-not (Test-Administrator)) { throw 'Run the admin tests as administrator.' }
New-TestFolders
try { Clear-TestLeftovers -Installation:$Cleanup } catch { Remove-TestFolders; throw } finally { if ($Cleanup) { Remove-TestFolders } }
if ($Cleanup) { exit 0 }
if (Test-UserHopInstalled) { Remove-TestFolders; throw 'UserHop is installed on this PC. Uninstall it before running the tests.' }
New-Item -Force $script:InstallMarker | Out-Null

$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$environmentBefore = Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
$pathBefore = $environmentBefore.GetValue('Path', $null, 'DoNotExpandEnvironmentNames')
$pathKindBefore = $environmentBefore.GetValueKind('Path')
$accounts = @('UhTestB', 'UhTestR', 'UhTestR2', 'UhTestD', 'UhTestC')
$testSids = New-Object System.Collections.Generic.List[string]

# add and remove end with a request to the hop task, which UserHop refuses from a session without a
# screen, such as a CI runner's; everything before it has happened by then.
function Assert-HopRequest($Result) {
    if (Test-DesktopSession) { Assert-ExitCode $Result 0; return }
    Assert-ExitCode $Result 1
    Assert-Output $Result 'switches from a desktop'
}

# Without the task, add would set it up through a UAC prompt nobody answers.
function Assert-TaskRegistered { if (-not (Get-HopTask $me)) { Skip-Test 'register-task didn''t create the task' } }

function Assert-DesktopSession { if (-not (Test-DesktopSession)) { Skip-Test 'windows need a desktop session' } }

# The page the release copy's window opens on, which depends on the installed version.
function Assert-ReleasePage([string]$Pattern, [string[]]$Buttons, [string[]]$Absent = @()) {
    $process = [Diagnostics.Process]::Start($script:Cli)
    try {
        $page = Wait-Page { param($w) $w.Current.ProcessId -eq $process.Id } $Pattern
        foreach ($button in $Buttons) { Assert-True (Find-Button $page $button) "a '$button' button; the window shows: $(Get-Texts $page)" }
        foreach ($text in $Absent) { Assert-True ((Get-Texts $page) -notmatch $text) "no '$text'; the window shows: $(Get-Texts $page)" }
    }
    finally { if (-not $process.HasExited) { $process.Kill() } }
}

# Windows keeps each app's jump list in a file, with each link's arguments and title in UTF-16. Returns
# each list's text.
function Get-JumpLists {
    $folder = Join-Path $env:APPDATA 'Microsoft\Windows\Recent\CustomDestinations'
    foreach ($file in Get-ChildItem $folder -Filter '*.customDestinations-ms' -ErrorAction SilentlyContinue) {
        Get-FileText $file.FullName
    }
}

# UTF-16 text in a binary file, at even and odd offsets.
function Get-FileText([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    (0, 1 | ForEach-Object { [Text.Encoding]::Unicode.GetString($bytes, $_, $bytes.Length - $_) }) -join "`n"
}

function Test-JumpListHas([string]$Sid) { [bool](Get-JumpLists | Where-Object { $_.Contains("hop $Sid") }) }

# The lists of this run's pinned hop shortcuts, which end with "Open UserHop"; lists left by an earlier
# install on this account don't name this run's test accounts.
function Get-HopJumpLists { Get-JumpLists | Where-Object { $_.Contains('Open UserHop') -and ($_.Contains("hop $($b.Sid)") -or $_.Contains("hop $($r.Sid)")) } }

# What hops leave in an account's profile: its hop records, shortcuts, icons and jump lists. Reads the
# registry of an account that isn't signed in from its file.
function Get-HopTraces([string]$Sid) {
    $folder = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$Sid").ProfileImagePath
    $programs = Join-Path $folder 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs\UserHop'
    foreach ($path in $programs, (Join-Path $folder 'AppData\Local\UserHop')) { if (Test-Path $path) { $path } }
    Get-ChildItem (Join-Path $folder 'Desktop') -Filter 'Switch to UhTest*.lnk' | ForEach-Object FullName
    $lists = Get-ChildItem (Join-Path $folder 'AppData\Roaming\Microsoft\Windows\Recent\CustomDestinations') -Filter '*.customDestinations-ms' -ErrorAction SilentlyContinue
    if ($lists | Where-Object { (Get-FileText $_.FullName).Contains("hop $($b.Sid)") -or (Get-FileText $_.FullName).Contains("hop $($r.Sid)") }) { 'jump lists' }
    $reg = "$env:SystemRoot\System32\reg.exe"
    $hive = "HKU\$Sid"
    $loaded = Test-Path "Registry::HKEY_USERS\$Sid"
    if (-not $loaded) {
        $hive = 'HKU\UserHopTestsProfile'
        # Right after its last program ended, Windows may still be unloading it.
        $deadline = (Get-Date).AddSeconds(30)
        while (($load = Invoke-Program $reg @('load', $hive, (Join-Path $folder 'NTUSER.DAT'))).ExitCode -ne 0) {
            if ((Get-Date) -gt $deadline) { throw "Couldn't read the registry of ${Sid}: $($load.Output)" }
            Start-Sleep -Milliseconds 500
        }
    }
    if ((Invoke-Program $reg @('query', "$hive\Software\UserHop")).ExitCode -eq 0) { 'hop records' }
    if (-not $loaded) { $null = Invoke-Program $reg @('unload', $hive) }
}

# Until it has run; at the end of the uninstall, it deletes the program and then itself.
function Wait-UninstallTask {
    $deadline = (Get-Date).AddSeconds(60)
    while ($(if ($task = Get-ScheduledTask -TaskPath '\UserHop\' -TaskName Uninstall -ErrorAction SilentlyContinue) { $task.State -in 'Running', 'Queued' } else { Test-Path $script:InstallDirectory })) {
        if ((Get-Date) -gt $deadline) { throw 'The uninstall task didn''t end.' }
        Start-Sleep -Milliseconds 200
    }
}

function Assert-NothingInstalled {
    Assert-True (-not (Test-Path $script:InstallDirectory)) 'the install folder to be gone'
    Assert-True (-not (Test-Path "$env:SystemRoot\System32\Tasks\UserHop")) 'the task folder to be gone'
    Assert-True (-not (Test-Path 'HKLM:\SOFTWARE\UserHop')) 'the settings to be gone'
}

# Programs in use that install or uninstall moved away; Windows deletes them at the next restart.
function Get-MovedCopies { Get-ChildItem "$env:SystemRoot\Temp" -Filter 'UserHop*.old' | ForEach-Object FullName }

try {
    $b = New-TestAccount 'UhTestB' -Disabled
    $testSids.Add($b.Sid)
    $r = New-TestAccount 'UhTestR' -Disabled
    $testSids.Add($r.Sid)
    $d = New-TestAccount 'UhTestD' -Disabled
    $testSids.Add($d.Sid)
    # Enabled: a test runs a program as this standard account.
    $c = New-TestAccount 'UhTestC'

    Invoke-Test 'the release copy offers to install' {
        Assert-DesktopSession
        Assert-ReleasePage '^(?=.*Install UserHop [\d.]+\?)(?=.*adds it to PATH)' @('Install')
    }

    Invoke-Test 'install refuses without administrator rights' {
        if (-not (Test-UacElevated)) { Skip-Test 'this account has no unelevated token to run it with' }
        $result = Invoke-Unelevated @('install')
        Assert-ExitCode $result 1
        Assert-Output $result 'Run as administrator'
    }

    Invoke-Test 'install' -Setup {
        Assert-ExitCode (Invoke-Cli @('install')) 0
        foreach ($file in @($script:InstalledProgram, $script:InstalledApp) | Select-Object -Unique) { Assert-True (Test-Path $file) "$file" }
        if (-not $script:WindowedCopy) { Assert-True (-not (Test-Path (Join-Path $script:InstallDirectory 'UserHopW.exe'))) 'no windowed copy on this Windows' }
        Assert-True (Test-Path (Join-Path $script:InstallDirectory 'UserHopSignIn.dll')) 'UserHopSignIn.dll'
        Assert-True (-not (Test-Path $script:SignInProviderKey)) 'automatic sign-in off after install'
        Assert-Equal $script:InstallDirectory (Get-ItemProperty 'HKLM:\SOFTWARE\UserHop').InstallDirectory 'InstallDirectory'
        $secrets = (Get-Acl 'HKLM:\SOFTWARE\UserHop\Secrets').Sddl
        Assert-True ($secrets -match 'D:PA?I?\(A;CI;KA;;;SY\)\(A;CI;KA;;;BA\)$') "Secrets readable only by SYSTEM and Administrators, got $secrets"
        Assert-True (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\UserHop') 'the event source'
        Assert-True (Test-Path (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'UserHop\UserHop.lnk')) 'the UserHop shortcut in every account''s Start'

        $entry = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\UserHop'
        Assert-Equal "`"$script:InstalledApp`" uninstall" $entry.UninstallString 'UninstallString'
        Assert-Equal "`"$script:InstalledProgram`" uninstall --quiet" $entry.QuietUninstallString 'QuietUninstallString'
        Assert-True ($entry.DisplayVersion -match '^\d+\.\d+\.\d+$') "a three-part DisplayVersion, got '$($entry.DisplayVersion)'"
        Assert-True ($entry.Publisher -and $entry.URLInfoAbout -like 'https://github.com/*') 'Publisher and URLInfoAbout'

        $writers = (Get-Acl $script:InstallDirectory).Access | Where-Object {
            $_.AccessControlType -eq 'Allow' -and ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]'Write, Delete, ChangePermissions, TakeOwnership') -and
            $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -notin @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464', 'S-1-3-0') }
        Assert-True (-not $writers) "no write access for non-admins, found: $(@($writers | ForEach-Object IdentityReference) -join ', ')"
    }

    # Other problems can come from the account's own earlier hops.
    Invoke-Test 'status after install finds no problems with the installation' {
        $result = Invoke-Cli @('status')
        Assert-Output $result 'is installed in'
        Assert-True ($result.Output -notmatch 'is missing from|Non-admin accounts can change') "no installation problems, got:`n$($result.Output)"
    }

    # Left on, so the uninstall test checks it's unregistered.
    Invoke-Test 'sign-in on registers UserHop''s credential provider, and off unregisters it' {
        if (Test-UacElevated) {
            $refused = Invoke-Unelevated @('sign-in', 'on')
            Assert-ExitCode $refused 1
            Assert-Output $refused 'Run as administrator'
        }

        Assert-ExitCode (Invoke-Cli @('sign-in', 'on')) 0
        $server = Get-Item "$script:SignInClassKey\InprocServer32"
        Assert-Equal (Join-Path $script:InstallDirectory 'UserHopSignIn.dll') $server.GetValue('') 'the registered DLL'
        Assert-Equal 'Apartment' $server.GetValue('ThreadingModel') 'ThreadingModel'
        Assert-True (Test-Path $script:SignInProviderKey) 'the credential provider entry'
        Assert-Output (Invoke-Cli @('status')) 'Automatic sign-in is on'

        Assert-ExitCode (Invoke-Cli @('sign-in', 'off')) 0
        Assert-True (-not (Test-Path $script:SignInProviderKey) -and -not (Test-Path $script:SignInClassKey)) 'the registration to be gone'
        Assert-ExitCode (Invoke-Cli @('sign-in', 'on')) 0
    }

    # One UserHop.exe serves terminals and shortcuts; Windows before 11 24H2 gets UserHopW.exe for the latter.
    Invoke-Test 'UserHop opens its window without a console window, and prints in a terminal' {
        Assert-DesktopSession
        $process = Start-Process $script:InstalledApp -PassThru
        try {
            # A console Windows opens for it would close again at once, so watch from the start.
            $consoles = @()
            $deadline = (Get-Date).AddSeconds(2)
            while ((Get-Date) -lt $deadline) {
                $consoles += @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($process.Id) AND (Name = 'conhost.exe' OR Name = 'OpenConsole.exe')")
            }

            $null = Wait-Page { param($w) $w.Current.ProcessId -eq $process.Id } 'first hop|Add a hop'
            Assert-Equal 0 $consoles.Count 'console windows opened for it'
        }
        finally { if (-not $process.HasExited) { $process.Kill() } }

        $help = Invoke-Cli @('help')
        Assert-ExitCode $help 0
        Assert-Output $help 'Usage:'
    }

    # Needs the internet. Shared networks such as CI runners' can hit GitHub's limit for anonymous requests.
    Invoke-Test 'update asks GitHub for the latest version, from a terminal and from the window' {
        $result = Invoke-Cli @('update')
        if ($result.Output -match 'limiting requests') { Skip-Test 'GitHub is limiting requests from this network' }
        Assert-ExitCode $result 0
        Assert-Output $result 'is the latest version|is out; you have'
        Assert-DesktopSession
        $process = Start-Process $script:InstalledApp -PassThru
        try {
            $isThis = { param($w) $w.Current.ProcessId -eq $process.Id }
            Invoke-Button (Wait-Page $isThis 'Add a hop') 'Manage'
            Invoke-Button (Wait-Page $isThis 'Uninstall UserHop') 'Check for updates'
            $null = Wait-Page $isThis 'is up to date|is out'
        }
        finally { if (-not $process.HasExited) { $process.Kill() } }
    }

    Invoke-Test 'the release copy offers reinstall or update by the installed version, and only the installed one when that''s newer' {
        Assert-DesktopSession
        $entry = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\UserHop'
        $installed = (Get-ItemProperty $entry).DisplayVersion
        try {
            Assert-ReleasePage 'Reinstall UserHop' @('Reinstall', 'Open the installed UserHop')
            Set-ItemProperty $entry DisplayVersion '0.0.1'
            Assert-ReleasePage 'Update UserHop to' @('Update', 'Open the installed UserHop')
            Set-ItemProperty $entry DisplayVersion '99.0.0'
            Assert-ReleasePage 'UserHop 99\.0\.0 is already installed' @('Open the installed UserHop') @('Reinstall', 'Update', 'PATH')
        }
        finally { Set-ItemProperty $entry DisplayVersion $installed }
    }

    Invoke-Test 'install --add-to-path adds the folder once and keeps the other entries' {
        Assert-ExitCode (Invoke-Cli @('install', '--add-to-path')) 0
        Assert-ExitCode (Invoke-Cli @('install', '--add-to-path')) 0
        $key = Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
        Assert-Equal $pathKindBefore $key.GetValueKind('Path') 'Path value kind'
        $entries = $key.GetValue('Path', $null, 'DoNotExpandEnvironmentNames').Split(';')
        Assert-Equal 1 @($entries | Where-Object { $_ -eq $script:InstallDirectory }).Count 'entries for the install folder'
        foreach ($entry in $pathBefore.Split(';') | Where-Object { $_ }) { Assert-True ($entries -contains $entry) "Path to keep '$entry'" }
    }

    Invoke-Test 'register-task creates the caller''s task, runnable only by them' -Setup {
        Assert-ExitCode (Invoke-App @('register-task', $me, 'user')) 0
        $task = Get-HopTask $me
        Assert-True $task "the task \UserHop\$me"
        # Task Scheduler stores GRGX as 0x1200a9 and adds a read entry for the principal.
        $sddl = $task.GetSecurityDescriptor(4)
        # SDDL writes some accounts as an alias, such as LA for the built-in Administrator.
        $meInSddl = (New-Object Security.AccessControl.RawSecurityDescriptor "O:$me").GetSddlForm('Owner').Substring(2)
        foreach ($ace in [regex]::Matches($sddl, '\(A;[^;]*;([^;]+);;;([^)]+)\)')) {
            $rights, $sid = $ace.Groups[1].Value, $ace.Groups[2].Value
            $allowed = if ($sid -in 'BA', 'SY') { 'FA' } elseif ($sid -eq $meInSddl) { 'GRGX', '0x1200a9', 'FR' } else { @() }
            Assert-True ($rights -in $allowed) "only read and run rights for $me and full rights for admins and SYSTEM, got $sddl"
        }

        Assert-True ($sddl -match '\(A;;FA;;;BA\)' -and $sddl -match '\(A;;FA;;;SY\)' -and $sddl -match ";;;$([regex]::Escape($meInSddl))\)") "entries for admins, SYSTEM and $me, got $sddl"
        $xml = [xml]$task.Xml
        Assert-Equal $script:InstalledApp $xml.Task.Actions.Exec.Command 'task command'
        Assert-Equal 'worker $(Arg0)' $xml.Task.Actions.Exec.Arguments 'task arguments'
        Assert-Equal 'HighestAvailable' $xml.Task.Principals.Principal.RunLevel 'run level'
        Assert-Equal 'IgnoreNew' $xml.Task.Settings.MultipleInstancesPolicy 'multiple instances policy'
    }

    # As when an admin approves the UAC prompt of a standard account's first hop.
    Invoke-Test 'a SYSTEM task for another account is created only after the approving admin confirms' {
        Assert-DesktopSession
        # By automation ID, as the names are translated: 6 is Yes, 7 is No.
        foreach ($answer in @{ Button = 'CommandButton_7'; ExitCode = 3 }, @{ Button = 'CommandButton_6'; ExitCode = 0 }) {
            $process = [Diagnostics.Process]::Start($script:InstalledApp, "register-task $($c.Sid) system")
            try {
                $dialog = Wait-Page { param($w) $w.Current.ProcessId -eq $process.Id } "Let .*$($c.Name) switch users"
                Invoke-Element (Find-Element $dialog $answer.Button)
                Assert-True ($process.WaitForExit(15000)) 'register-task to finish'
            }
            finally { if (-not $process.HasExited) { $process.Kill() } }
            Assert-Equal $answer.ExitCode $process.ExitCode 'register-task exit code'
            $task = Get-HopTask $c.Sid
            if ($answer.ExitCode -ne 0) { Assert-True (-not $task) 'no task after No' }
        }

        Assert-True $task "the task \UserHop\$($c.Sid)"
        Assert-True (([xml]$task.Xml).Task.Principals.Principal.UserId -in 'S-1-5-18', 'SYSTEM') 'the task to run as SYSTEM'
    }

    Invoke-Test 'a standard account can''t make its hop task run as itself' {
        $credential = New-Object pscredential($c.Name, (ConvertTo-SecureString $c.Password -AsPlainText -Force))
        $result = Invoke-Program $script:InstalledProgram @('add', $env:USERNAME, '--run-as', 'me') -Credential $credential
        Assert-ExitCode $result 1
        Assert-Output $result 'Standard accounts can''t use --run-as me'
    }

    Invoke-Test 'add refuses to run elevated through UAC' {
        if (-not (Test-UacElevated)) { Skip-Test 'this process isn''t elevated through UAC' }
        $result = Invoke-Cli @('add', $b.Name)
        Assert-ExitCode $result 1
        Assert-Output $result 'running as administrator'
    }

    Invoke-Test 'add creates the shortcut, its hotkey and the hop record' {
        Assert-TaskRegistered
        $result = Invoke-Unelevated @('add', $b.Name, '--hotkey', 'Ctrl+Alt+F11')
        Stop-UserHopProcesses
        Assert-HopRequest $result
        Assert-Output $result "Created 'Switch to $($b.Name)'"
        $shortcut = Get-Shortcut (Get-ShortcutPath $b.Name)
        Assert-Equal $script:InstalledApp $shortcut.TargetPath 'shortcut target'
        Assert-Equal "hop $($b.Sid)" $shortcut.Arguments 'shortcut arguments'
        Assert-Equal 'Alt+Ctrl+F11' $shortcut.Hotkey 'shortcut hotkey'
        Assert-Equal "Switch to $($b.Name).lnk" (Get-HopRecord $b.Sid).Shortcut 'recorded shortcut name'
        Assert-True (Test-JumpListHas $b.Sid) "a jump list task for $($b.Name)"
    }

    Invoke-Test 'add refuses a hotkey another hop uses' {
        Assert-TaskRegistered
        $result = Invoke-Unelevated @('add', $r.Name, '--hotkey', 'Ctrl+Alt+F11')
        Stop-UserHopProcesses
        Assert-ExitCode $result 1
        Assert-Output $result 'already switches'
    }

    Invoke-Test 'hotkey none removes the hotkey' {
        Assert-ExitCode (Invoke-Unelevated @('hotkey', $b.Name, 'none')) 0
        Assert-Equal '' (Get-Shortcut (Get-ShortcutPath $b.Name)).Hotkey 'shortcut hotkey'
    }

    Invoke-Test 'a renamed account''s shortcut is renamed, not duplicated' {
        Assert-TaskRegistered
        $added = Invoke-Unelevated @('add', $r.Name)
        Stop-UserHopProcesses
        Assert-HopRequest $added
        Rename-LocalUser -Name $r.Name -NewName 'UhTestR2'
        Assert-ExitCode (Invoke-Unelevated @('hotkey', 'UhTestR2', 'Ctrl+Alt+F12')) 0
        Assert-True (-not (Test-Path (Get-ShortcutPath $r.Name))) 'the old shortcut to be gone'
        Assert-Equal 'Alt+Ctrl+F12' (Get-Shortcut (Get-ShortcutPath 'UhTestR2')).Hotkey 'renamed shortcut hotkey'
        Assert-Equal 'Switch to UhTestR2.lnk' (Get-HopRecord $r.Sid).Shortcut 'recorded shortcut name'
    }

    Invoke-Test 'each pinned hop''s jump list switches to the other hops and opens UserHop' {
        $lists = @(Get-HopJumpLists)
        Assert-Equal 2 $lists.Count 'jump lists of hop shortcuts'
        foreach ($pair in @($b, $r), @($r, $b)) {
            $own, $other = $pair
            Assert-True ($lists | Where-Object { -not $_.Contains("hop $($own.Sid)") -and $_.Contains("hop $($other.Sid)") }) "$($own.Name)'s list to switch to $($other.Name) only"
        }
    }

    Invoke-Test 'a hop to a deleted account is reported and can be removed by SID' {
        Assert-TaskRegistered
        $added = Invoke-Unelevated @('add', $d.Name)
        Stop-UserHopProcesses
        Assert-HopRequest $added
        Remove-TestAccount $d.Name
        Assert-Output (Invoke-Cli @('status')) ([regex]::Escape($d.Sid) + '.*deleted account')
        $removed = Invoke-Unelevated @('remove', $d.Sid)
        Stop-UserHopProcesses
        Assert-HopRequest $removed
        Assert-True (-not (Test-Path (Get-ShortcutPath $d.Name))) 'the shortcut to be gone'
        Assert-True ($null -eq (Get-HopRecord $d.Sid)) 'the hop record to be gone'
    }

    Invoke-Test 'remove deletes the shortcut and the record' {
        $removed = Invoke-Unelevated @('remove', $b.Name)
        Stop-UserHopProcesses
        Assert-HopRequest $removed
        Assert-True (-not (Test-Path (Get-ShortcutPath $b.Name))) 'the shortcut to be gone'
        Assert-True ($null -eq (Get-HopRecord $b.Sid)) 'the hop record to be gone'
        Assert-True (-not (Test-JumpListHas $b.Sid)) "the jump list task for $($b.Name) to be gone"
        # Only the removed hop's own list switched to the one left.
        Assert-Equal 0 @(Get-HopJumpLists).Count "$($b.Name)'s jump list to be gone"
    }

    Invoke-Test 'install over a running copy moves it aside' {
        $running = Start-InUse
        try {
            $movedBefore = @(Get-MovedCopies)
            Assert-ExitCode (Invoke-Cli @('install')) 0
            Assert-Equal 1 @(Get-MovedCopies | Where-Object { $movedBefore -notcontains $_ }).Count "copies of the running $(Split-Path -Leaf $script:InstalledApp) moved to Windows' Temp"
            Assert-Equal 0 @(Get-ChildItem $script:InstallDirectory -Filter '*.old').Count 'old files in the install folder'
            Assert-True (Test-Path $script:InstalledApp) "the new $(Split-Path -Leaf $script:InstalledApp)"
        }
        finally { $running.Kill() }
    }

    Invoke-Test 'an account that isn''t signed in sets up a hop' -Setup {
        if (-not (Get-HopTask $c.Sid)) {
            # As register-task makes it, which would ask the approving administrator first.
            $action = New-ScheduledTaskAction -Execute $script:InstalledApp -Argument "worker $($c.Sid) `$(Arg0)"
            Register-ScheduledTask -TaskPath '\UserHop' -TaskName $c.Sid -Action $action -Principal (Get-SystemPrincipal) | Out-Null
            (Get-HopTask $c.Sid).SetSecurityDescriptor("D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;$($c.Sid))", 0)
        }

        $credential = New-Object pscredential($c.Name, (ConvertTo-SecureString $c.Password -AsPlainText -Force))
        Assert-Output (Invoke-Program $script:InstalledProgram @('add', $b.Name, '--desktop') -Credential $credential -LoadProfile) "Created 'Switch to $($b.Name)'"
        Stop-UserHopProcesses
        Assert-Equal 4 @(Get-HopTraces $c.Sid).Count "traces in $($c.Name)'s profile: Start folder, desktop shortcut, jump lists, hop records"
        # As after an earlier uninstall by 0.2, which left other accounts' hops.
        Unregister-ScheduledTask -TaskPath '\UserHop\' -TaskName $c.Sid -Confirm:$false
    }

    Invoke-Test 'uninstall removes tasks, settings, PATH and this account''s hops, and waits for the one that isn''t signed in' {
        Assert-True @(Get-HopTraces $me) 'a hop of this account to remove'
        $result = Invoke-Cli @('uninstall')
        Assert-ExitCode $result 0
        Assert-Output $result "cleaned when they next sign in: $($c.Name)\."
        Assert-True ($result.Output -notmatch 'Couldn''t|Still pinned') "no failure, got:`n$($result.Output)"
        Assert-Equal '' ((Get-HopTraces $me) -join ', ') 'what''s left in this account'
        Assert-Equal 4 @(Get-HopTraces $c.Sid).Count "traces still in $($c.Name)'s profile"
        Assert-Equal 'Uninstall' ((Get-ScheduledTask -TaskPath '\UserHop\').TaskName -join ', ') 'the tasks left'
        Assert-Equal 'UserHop.exe' ((Get-ChildItem $script:InstallDirectory).Name -join ', ') 'the files left'
        foreach ($key in 'HKLM:\SOFTWARE\UserHop', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\UserHop', 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\UserHop', $script:SignInProviderKey, $script:SignInClassKey) {
            Assert-True (-not (Test-Path $key)) "$key to be gone"
        }

        $path = (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').GetValue('Path', $null, 'DoNotExpandEnvironmentNames')
        Assert-True (-not ($path.Split(';') -contains $script:InstallDirectory)) 'the install folder gone from Path'
    }

    Invoke-Test 'an uninstall that waits stays while nobody else signs in, and ends when UserHop is installed again' {
        Start-ScheduledTask -TaskPath '\UserHop\' -TaskName Uninstall
        Wait-UninstallTask
        Assert-Equal 4 @(Get-HopTraces $c.Sid).Count "traces still in $($c.Name)'s profile"
        Assert-True (Test-Path $script:InstalledProgram) 'the program to wait'
        # From the program that waits, which has to bring back the files that are gone.
        Assert-ExitCode (Invoke-App @('install') -Path $script:InstalledProgram) 0
        Assert-True (-not (Get-ScheduledTask -TaskPath '\UserHop\' -ErrorAction SilentlyContinue)) 'no task left that would remove the new installation'
        foreach ($file in $script:InstalledApp, (Join-Path $script:InstallDirectory 'UserHopSignIn.dll')) { Assert-True (Test-Path $file) "$file" }
    }

    Invoke-Test 'uninstall doesn''t wait for a disabled account' {
        Disable-LocalUser $c.Name
        try { $result = Invoke-Cli @('uninstall') } finally { Enable-LocalUser $c.Name }
        Assert-ExitCode $result 0
        Assert-Output $result "disabled and keep their hops and shortcuts: $($c.Name)\."
        Assert-NothingInstalled
        Assert-Equal 4 @(Get-HopTraces $c.Sid).Count "traces left in $($c.Name)'s profile"
        Assert-ExitCode (Invoke-Cli @('install')) 0
    }

    # As a run that hangs while UserHop is installed again, which deletes the task.
    Invoke-Test 'a run of the waiting uninstall leaves the program alone once its task is gone' {
        Assert-Output (Invoke-Cli @('uninstall')) 'next sign in'
        $name = Get-TemporaryTaskName 'Orphan'
        Register-ScheduledTask -TaskName $name -Action (New-ScheduledTaskAction -Execute $script:InstalledProgram -Argument 'finish-uninstall 2020-01-01') -Principal (Get-SystemPrincipal) | Out-Null
        try {
            Unregister-ScheduledTask -TaskPath '\UserHop\' -TaskName Uninstall -Confirm:$false
            Start-ScheduledTask -TaskName $name
            $deadline = (Get-Date).AddSeconds(30)
            while ((Get-ScheduledTask -TaskName $name).State -ne 'Ready' -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
            Assert-Equal 0 (Get-ScheduledTaskInfo -TaskName $name).LastTaskResult 'the run''s exit code'
        }
        finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
        Assert-True (Test-Path $script:InstalledProgram) 'the program to stay'
    }

    Invoke-Test 'an uninstall that waits removes the program on its last day' {
        Assert-Output (Invoke-Cli @('uninstall')) 'next sign in'
        $task = Get-ScheduledTask -TaskPath '\UserHop\' -TaskName Uninstall
        Assert-True ($task.Actions[0].Arguments -match "^finish-uninstall $((Get-Date).AddDays(30).ToString('yyyy-MM-dd'))$") "the last day in 30 days, got $($task.Actions[0].Arguments)"
        $task.Actions[0].Arguments = 'finish-uninstall 2020-01-01'
        $null = Set-ScheduledTask -InputObject $task
        Start-ScheduledTask -TaskPath '\UserHop\' -TaskName Uninstall
        Wait-UninstallTask
        Assert-NothingInstalled
        Assert-Equal 4 @(Get-HopTraces $c.Sid).Count "traces left in $($c.Name)'s profile"
    }

    Invoke-Test 'uninstall --allow-leftovers also cleans the account that isn''t signed in' {
        Assert-ExitCode (Invoke-Cli @('install')) 0
        # As uninstall suggests while it waits: with the program that stayed.
        $waiting = Invoke-Cli @('uninstall')
        Assert-Output $waiting ([regex]::Escape("`"$script:InstalledProgram`" uninstall --allow-leftovers"))
        $result = Invoke-App @('uninstall', '--allow-leftovers') -Path $script:InstalledProgram
        Assert-ExitCode $result 0
        Assert-Output $result "Removed the hops and shortcuts from these accounts: .*$($c.Name)"
        Assert-Equal '' ((Get-HopTraces $c.Sid) -join ', ') "what's left in $($c.Name)'s profile"
        Assert-NothingInstalled
    }

    Invoke-Test 'uninstall again finishes, and with --quiet prints nothing' {
        Assert-ExitCode (Invoke-Cli @('uninstall')) 0
        $quiet = Invoke-Cli @('uninstall', '--quiet')
        Assert-ExitCode $quiet 0
        Assert-Equal '' $quiet.Output 'output'
    }

    Invoke-Test 'uninstalling a running copy moves it away under its own name, so a reinstall survives the restart' {
        Assert-ExitCode (Invoke-Cli @('install')) 0
        $running = Start-InUse
        try {
            $pendingBefore = Get-PendingDeletes
            Assert-ExitCode (Invoke-Cli @('uninstall')) 0
            Assert-True (-not (Test-Path $script:InstallDirectory)) 'the install folder gone while its program runs'
            Assert-ExitCode (Invoke-Cli @('install')) 0
            $new = @(Get-PendingDeletes | Where-Object { $_ -and $pendingBefore -notcontains $_ })
            $file = Split-Path -Leaf $script:InstalledApp
            Assert-True ($new | Where-Object { $_ -like "*$file.*.old" }) 'the running copy scheduled under a .old name'
            Assert-True (-not ($new | Where-Object { $_ -like "*$script:InstallDirectory*" })) "nothing in the install folder scheduled for deletion, got: $($new -join ', ')"
        }
        finally {
            $running.Kill()
            $null = Invoke-Cli @('uninstall')
        }
    }
}
catch {
    $script:Failure = $_
    Invoke-Test 'the suite runs to the end' { throw "Stopped: $($script:Failure.Exception.Message) $($script:Failure.InvocationInfo.PositionMessage)" }
}
finally {
    Invoke-Cleanup 'stop UserHop' { Stop-UserHopProcesses }
    Invoke-Cleanup 'uninstall UserHop' { if (Test-UserHopPresent) { $null = Invoke-Cli @('uninstall', '--allow-leftovers') }; Remove-Item $script:InstallMarker -ErrorAction SilentlyContinue }
    Invoke-Cleanup 'delete the test accounts' { foreach ($name in $accounts) { Remove-TestAccount $name } }
    Invoke-Cleanup 'delete the test hops' { $null = Remove-TestHops $testSids @('UhTestB', 'UhTestR', 'UhTestR2', 'UhTestD') }
    Invoke-Cleanup 'delete the moved copies' { Get-MovedCopies | Remove-Item -ErrorAction SilentlyContinue }
    Invoke-Cleanup 'delete the test folders' { Remove-TestFolders }
}

exit (Write-Summary)
