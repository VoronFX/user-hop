# Installs, sets up hops, renames and deletes accounts, and uninstalls, without switching the screen.
# Needs an administrator and a PC without UserHop; CI runs it after publishing. Temporary local
# accounts are created for the targets and deleted at the end.
param([string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'))

. (Join-Path $PSScriptRoot 'TestKit.ps1')

$script:Cli = (Resolve-Path (Join-Path $Release 'userhop.com')).Path
$script:ReleaseApp = (Resolve-Path (Join-Path $Release 'UserHop.exe')).Path
$script:InstallDirectory = Join-Path $env:ProgramFiles 'UserHop'
$script:InstalledApp = Join-Path $script:InstallDirectory 'UserHop.exe'
$script:WorkDirectory = Join-Path $env:TEMP "UserHopTests-$PID"
New-Item -ItemType Directory -Force $script:WorkDirectory | Out-Null

Write-Environment
if (-not (Test-Administrator)) { throw 'Run the admin tests as administrator.' }
if (Test-Path 'HKLM:\SOFTWARE\UserHop') { throw 'UserHop is installed on this PC. Uninstall it before running the tests.' }

$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$pathBefore = (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').GetValue('Path', $null, 'DoNotExpandEnvironmentNames')
$pendingBefore = Get-PendingDeletes
$accounts = @('UhTestB', 'UhTestR', 'UhTestR2', 'UhTestD')
$testSids = New-Object System.Collections.Generic.List[string]

try {
    $b = New-TestAccount 'UhTestB'
    $testSids.Add($b.Sid)
    $r = New-TestAccount 'UhTestR'
    $testSids.Add($r.Sid)
    $d = New-TestAccount 'UhTestD'
    $testSids.Add($d.Sid)

    Invoke-Test 'install refuses without administrator rights' {
        if (-not (Test-UacElevated)) { Skip-Test 'this account has no unelevated token to run it with' }
        $result = Invoke-Unelevated @('install')
        Assert-ExitCode $result 1
        Assert-Output $result 'Run as administrator'
    }

    Invoke-Test 'install' {
        Assert-ExitCode (Invoke-Cli @('install')) 0
        foreach ($file in 'UserHop.exe', 'userhop.com') { Assert-True (Test-Path (Join-Path $script:InstallDirectory $file)) "$file in $script:InstallDirectory" }
        Assert-Equal $script:InstallDirectory (Get-ItemProperty 'HKLM:\SOFTWARE\UserHop').InstallDirectory 'InstallDirectory'
        $secrets = (Get-Acl 'HKLM:\SOFTWARE\UserHop\Secrets').Sddl
        Assert-True ($secrets -match 'D:PA?I?\(A;CI;KA;;;SY\)\(A;CI;KA;;;BA\)$') "Secrets readable only by SYSTEM and Administrators, got $secrets"
        Assert-True (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\UserHop') 'the event source'
        Assert-True (Test-Path (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'UserHop\UserHop.lnk')) 'the UserHop shortcut in every account''s Start'

        $entry = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\UserHop'
        Assert-Equal "`"$script:InstalledApp`" uninstall" $entry.UninstallString 'UninstallString'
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

    Invoke-Test 'install --add-to-path adds the folder once and keeps the other entries' {
        Assert-ExitCode (Invoke-Cli @('install', '--add-to-path')) 0
        Assert-ExitCode (Invoke-Cli @('install', '--add-to-path')) 0
        $key = Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
        Assert-Equal 'ExpandString' $key.GetValueKind('Path') 'Path value kind'
        $entries = $key.GetValue('Path', $null, 'DoNotExpandEnvironmentNames').Split(';')
        Assert-Equal 1 @($entries | Where-Object { $_ -eq $script:InstallDirectory }).Count 'entries for the install folder'
        foreach ($entry in $pathBefore.Split(';') | Where-Object { $_ }) { Assert-True ($entries -contains $entry) "Path to keep '$entry'" }
    }

    Invoke-Test 'register-task creates the caller''s task, runnable only by them' {
        Assert-ExitCode (Invoke-App @('register-task', $me, 'user')) 0
        $task = Get-HopTask $me
        Assert-True $task "the task \UserHop\$me"
        # Task Scheduler stores GRGX as 0x1200a9 and adds a read entry for the principal.
        $sddl = $task.GetSecurityDescriptor(4)
        foreach ($ace in [regex]::Matches($sddl, '\(A;;([^;]+);;;([^)]+)\)')) {
            $rights, $sid = $ace.Groups[1].Value, $ace.Groups[2].Value
            $allowed = if ($sid -in 'BA', 'SY') { 'FA' } elseif ($sid -eq $me) { 'GRGX', '0x1200a9', 'FR' } else { @() }
            Assert-True ($rights -in $allowed) "only read and run rights for $me and full rights for admins and SYSTEM, got $sddl"
        }

        Assert-True ($sddl -match '\(A;;FA;;;BA\)' -and $sddl -match '\(A;;FA;;;SY\)' -and $sddl -match [regex]::Escape($me)) "entries for admins, SYSTEM and $me, got $sddl"
        $xml = [xml]$task.Xml
        Assert-Equal $script:InstalledApp $xml.Task.Actions.Exec.Command 'task command'
        Assert-Equal 'worker $(Arg0)' $xml.Task.Actions.Exec.Arguments 'task arguments'
        Assert-Equal 'HighestAvailable' $xml.Task.Principals.Principal.RunLevel 'run level'
        Assert-Equal 'IgnoreNew' $xml.Task.Settings.MultipleInstancesPolicy 'multiple instances policy'
    }

    Invoke-Test 'add refuses to run elevated through UAC' {
        if (-not (Test-UacElevated)) { Skip-Test 'this process isn''t elevated through UAC' }
        $result = Invoke-Cli @('add', $b.Name)
        Assert-ExitCode $result 1
        Assert-Output $result 'running as administrator'
    }

    Invoke-Test 'add creates the shortcut, its hotkey and the hop record' {
        $result = Invoke-Unelevated @('add', $b.Name, '--hotkey', 'Ctrl+Alt+F11')
        Stop-UserHopProcesses
        Assert-Output $result "Created 'Switch to $($b.Name)'"
        $shortcut = Get-Shortcut (Get-ShortcutPath $b.Name)
        Assert-Equal $script:InstalledApp $shortcut.TargetPath 'shortcut target'
        Assert-Equal "hop $($b.Sid)" $shortcut.Arguments 'shortcut arguments'
        Assert-Equal 'Alt+Ctrl+F11' $shortcut.Hotkey 'shortcut hotkey'
        Assert-Equal "Switch to $($b.Name).lnk" (Get-HopRecord $b.Sid).Shortcut 'recorded shortcut name'
    }

    Invoke-Test 'add refuses a hotkey another hop uses' {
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
        $null = Invoke-Unelevated @('add', $r.Name)
        Stop-UserHopProcesses
        Rename-LocalUser -Name $r.Name -NewName 'UhTestR2'
        Assert-ExitCode (Invoke-Unelevated @('hotkey', 'UhTestR2', 'Ctrl+Alt+F12')) 0
        Assert-True (-not (Test-Path (Get-ShortcutPath $r.Name))) 'the old shortcut to be gone'
        Assert-Equal 'Alt+Ctrl+F12' (Get-Shortcut (Get-ShortcutPath 'UhTestR2')).Hotkey 'renamed shortcut hotkey'
        Assert-Equal 'Switch to UhTestR2.lnk' (Get-HopRecord $r.Sid).Shortcut 'recorded shortcut name'
    }

    Invoke-Test 'a hop to a deleted account is reported and can be removed by SID' {
        $null = Invoke-Unelevated @('add', $d.Name)
        Stop-UserHopProcesses
        Remove-TestAccount $d.Name
        Assert-Output (Invoke-Cli @('status')) ([regex]::Escape($d.Sid) + '.*deleted account')
        $null = Invoke-Unelevated @('remove', $d.Sid)
        Stop-UserHopProcesses
        Assert-True (-not (Test-Path (Get-ShortcutPath $d.Name))) 'the shortcut to be gone'
        Assert-True ($null -eq (Get-HopRecord $d.Sid)) 'the hop record to be gone'
    }

    Invoke-Test 'remove deletes the shortcut and the record' {
        $null = Invoke-Unelevated @('remove', $b.Name)
        Stop-UserHopProcesses
        Assert-True (-not (Test-Path (Get-ShortcutPath $b.Name))) 'the shortcut to be gone'
        Assert-True ($null -eq (Get-HopRecord $b.Sid)) 'the hop record to be gone'
    }

    Invoke-Test 'install over a running copy moves it aside' {
        $running = Start-InUse
        try {
            Assert-ExitCode (Invoke-Cli @('install')) 0
            Assert-True (Get-ChildItem $script:InstallDirectory -Filter 'UserHop.exe.*.old') 'a .old copy of the running UserHop.exe'
            Assert-True (Test-Path $script:InstalledApp) 'the new UserHop.exe'
        }
        finally { $running.Kill() }
    }

    Invoke-Test 'uninstall removes tasks, settings, PATH and files' {
        $result = Invoke-Cli @('uninstall')
        Assert-ExitCode $result 0
        Assert-Output $result 'Hop shortcuts stay'
        Assert-True (-not (Get-HopTask $me)) 'the task to be gone'
        foreach ($key in 'HKLM:\SOFTWARE\UserHop', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\UserHop', 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\UserHop') {
            Assert-True (-not (Test-Path $key)) "$key to be gone"
        }

        $path = (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').GetValue('Path', $null, 'DoNotExpandEnvironmentNames')
        Assert-True (-not ($path.Split(';') -contains $script:InstallDirectory)) 'the install folder gone from Path'
        Assert-True (-not (Test-Path $script:InstalledApp)) 'UserHop.exe to be gone'
    }

    Invoke-Test 'uninstall again finishes' {
        Assert-ExitCode (Invoke-Cli @('uninstall')) 0
    }

    Invoke-Test 'uninstalling a running copy schedules it under its own name, so a reinstall survives the restart' {
        Assert-ExitCode (Invoke-Cli @('install')) 0
        $running = Start-InUse
        try {
            Assert-ExitCode (Invoke-Cli @('uninstall')) 0
            Assert-ExitCode (Invoke-Cli @('install')) 0
            $new = @(Get-PendingDeletes | Where-Object { $_ -and $pendingBefore -notcontains $_ })
            Assert-True ($new | Where-Object { $_ -like '*UserHop.exe.*.old' }) 'the running copy scheduled under a .old name'
            Assert-True (-not ($new | Where-Object { $_ -like '*\UserHop.exe' })) 'UserHop.exe itself not scheduled for deletion'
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
    Stop-UserHopProcesses
    if (Test-Path 'HKLM:\SOFTWARE\UserHop') { $null = Invoke-Cli @('uninstall') }
    foreach ($name in $accounts) { Remove-TestAccount $name }
    foreach ($sid in $testSids) { Remove-Item "HKCU:\Software\UserHop\Hops\$sid" -ErrorAction SilentlyContinue }
    foreach ($name in 'UhTestB', 'UhTestR', 'UhTestR2', 'UhTestD') { Remove-Item (Get-ShortcutPath $name) -ErrorAction SilentlyContinue }
    Remove-Item "$env:LOCALAPPDATA\UserHop\Icons\S-1-*.ico" -ErrorAction SilentlyContinue
    Remove-Item $script:WorkDirectory -Recurse -Force -ErrorAction SilentlyContinue
}

exit (Write-Summary)
