# Hops made over Remote Desktop: the target's session moves into the connection, onto its desktop, while
# the PC's screen stays on the sign-in screen; a signed-out target gets a message instead; and Windows
# lets in a target outside Remote Desktop Users, from both task kinds.
# Run it as administrator in a Remote Desktop session of this account, with the target and the outsider
# signed in on the PC and UserHop not installed. Types both passwords only into UserHop's prompts; on
# Windows 11 outside a VM, that needs -AllowRealPc (see Test-PromptOwner in TestKit.ps1).
# -Cleanup only removes what an interrupted run left behind.
param(
    [string]$Target,
    [securestring]$TargetPassword,
    # A signed-in account outside Remote Desktop Users.
    [string]$Outsider,
    [securestring]$OutsiderPassword,
    [string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'),
    [string]$Only,
    # Where Invoke-VmTests.ps1 takes requests to connect over Remote Desktop.
    [string]$ConnectFolder,
    [switch]$AllowRealPc,
    [switch]$Cleanup)

. (Join-Path $PSScriptRoot 'TestKit.ps1')
$script:TestFilter = $Only
$script:BrokerPromptsAllowed = (Test-VirtualMachine) -or $AllowRealPc

$script:Cli = (Resolve-Path (Join-Path $Release 'userhop.com')).Path
$script:InstallDirectory = Join-Path $env:ProgramFiles 'UserHop'
$script:InstalledApp = Join-Path $script:InstallDirectory 'UserHop.exe'

Write-Environment
if (-not (Test-Administrator)) { throw 'Run the Remote Desktop tests as administrator.' }
New-TestFolders
try { Clear-TestLeftovers -Installation:$Cleanup } catch { Remove-TestFolders; throw } finally { if ($Cleanup) { Remove-TestFolders } }
if ($Cleanup) { exit 0 }

function Stop-Run([string]$Message) { Remove-TestFolders; throw $Message }

if (-not $Target -or -not $Outsider) { Stop-Run 'Name the signed-in accounts with -Target and -Outsider.' }
if (Test-Path 'HKLM:\SOFTWARE\UserHop') { Stop-Run 'UserHop is installed on this PC. Uninstall it before running the tests.' }

$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$mySession = [long][UserHopTestNative]::CurrentSessionId()
$script:Station = [UserHopTestNative]::StationName([int]$mySession)
$targetSid = Get-Sid $Target
$outsiderSid = Get-Sid $Outsider
if ($script:Station -notlike 'RDP-Tcp*' -or -not (Test-DesktopSession)) { Stop-Run "Run the tests in a Remote Desktop session; this one is '$($script:Station)'." }
if (-not (Test-AdministratorAccount $Target)) { Stop-Run "$Target isn't an administrator; the tests read its screen as administrator." }
foreach ($name in $Target, $Outsider) { if ([UserHopTestNative]::FindSession($name) -lt 0) { Stop-Run "$name isn't signed in on the PC." } }
if (Get-LocalGroupMember -SID 'S-1-5-32-555' | Where-Object { $_.SID.Value -eq $outsiderSid }) { Stop-Run "$Outsider is in Remote Desktop Users." }
if (Get-LocalGroupMember -SID 'S-1-5-32-544' | Where-Object { $_.SID.Value -eq $outsiderSid }) { Stop-Run "$Outsider is an administrator, who may connect over Remote Desktop." }

$script:TargetPassword = if ($TargetPassword) { $TargetPassword } else { Read-Host "Password of $Target" -AsSecureString }
$outsiderPassword = if ($OutsiderPassword) { $OutsiderPassword } else { Read-Host "Password of $Outsider" -AsSecureString }

function Get-StationOf([string]$Name) {
    $session = [UserHopTestNative]::FindSession($Name)
    if ($session -lt 0) { '' } else { [UserHopTestNative]::StationName($session) }
}

# Waits until the account's session holds this run's Remote Desktop connection.
function Wait-InConnection([string]$Name, [int]$TimeoutSeconds = 20) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-StationOf $Name) -ne $script:Station) {
        if ((Get-Date) -gt $deadline) { return $false }
        Start-Sleep -Milliseconds 250
    }

    $true
}

# Brings this account back into a Remote Desktop connection. Moving it there without its password, as
# SYSTEM could, leaves it on its lock screen, so this connects again, as a person would: through
# Invoke-VmTests.ps1 when that runs the suite, otherwise by asking.
function Restore-Connection {
    if ([UserHopTestNative]::StationName([int]$mySession) -like 'RDP-Tcp*' -and [UserHopTestNative]::InputDesktopName() -eq 'Default') { return }
    if ($ConnectFolder) { Request-Connection $ConnectFolder $env:USERNAME }
    else { $null = Read-Host "Connect to this PC over Remote Desktop as $env:USERNAME again, then press Enter here" }
    $script:Station = [UserHopTestNative]::StationName([int]$mySession)
    Assert-True ($script:Station -like 'RDP-Tcp*' -and [UserHopTestNative]::InputDesktopName() -eq 'Default') "this account's desktop back in a Remote Desktop connection, got '$($script:Station)'"
    Start-Sleep -Seconds 2
}

function Add-TestHop([string]$Name, [securestring]$Password) {
    Assert-ExitCode (Invoke-Request @('add', $Name)) 0
    Submit-PasswordPrompt $Password
    Close-Message (Wait-Message 'Password saved')
}

function Invoke-RemoteTest([string]$Name, [scriptblock]$Body, [switch]$Setup) {
    $count = $script:Results.Count
    Invoke-Test $Name $Body -Setup:$Setup
    if ($script:Results.Count -gt $count -and $script:Results[$count].Outcome -eq 'Failed') {
        Invoke-Cleanup 'come back after the failure' { Restore-Connection }
        Invoke-Cleanup 'end UserHop after the failure' { Close-AllMessages; Stop-UserHopProcesses; Wait-TaskIdle }
    }
}

$script:SignedOut = $null
try {
    Install-UserHopForTests
    Set-TaskKind 'user'

    Invoke-RemoteTest "add saves $Target's password" -Setup { Add-TestHop $Target $script:TargetPassword }

    Invoke-RemoteTest 'a hop from either task kind brings the target''s desktop into the connection; the PC''s screen stays on the sign-in screen' {
        $problems = New-Object System.Collections.Generic.List[string]
        try {
            foreach ($kind in 'user', 'system') {
                Set-TaskKind $kind
                $since = Get-Date
                Invoke-Hop
                # Changing the task kind cleared the saved password: the SYSTEM task asks for it again.
                if ($kind -eq 'system') { Submit-PasswordPrompt -From Helper }
                $moved = Wait-InConnection $Target
                $console = Get-ConsoleSession
                $onScreen = if ($console -ge 0) { [UserHopTestNative]::SessionUserName([int]$console) } else { '' }
                $onDesktop = $moved -and (Test-OnDesktop $Target)
                Restore-Connection
                Write-Host "      $kind task: moved $moved, on $Target's desktop $onDesktop, on the PC's screen '$onScreen'"
                if (-not $moved) { $problems.Add("$kind task: $Target's session didn't move into the connection") }
                elseif (-not $onDesktop) { $problems.Add("$kind task: $Target's session shows its lock screen, not its desktop") }
                if ($onScreen) { $problems.Add("$kind task: $onScreen's desktop is on the PC's screen") }
                if (-not (@(Get-UserHopEvents $since | ForEach-Object Id) -contains 1000)) { $problems.Add("$kind task: no event 1000") }
                if (@(Get-UserHopEvents $since | ForEach-Object Id) -contains 1008) { $problems.Add("$kind task: SYSTEM made the switch (event 1008)") }
            }
        }
        finally { Set-TaskKind 'user' }

        Assert-True ($problems.Count -eq 0) ($problems -join '; ')
    }

    Invoke-RemoteTest 'a hop to a signed-out account says to connect with Remote Desktop' {
        $script:SignedOut = New-TestAccount 'UhTestOut'
        Add-TestHop $script:SignedOut.Name (ConvertTo-SecureString $script:SignedOut.Password -AsPlainText -Force)
        Invoke-Hop $script:SignedOut.Sid
        Close-Message (Wait-Message 'with Remote Desktop')
        Assert-Equal $script:Station ([UserHopTestNative]::StationName([int]$mySession)) 'this session''s connection'
    }

    # Windows checks Remote Desktop Users when someone signs in, not when a session moves; the docs say so.
    Invoke-RemoteTest 'a hop brings in a target outside Remote Desktop Users, from both task kinds' {
        try {
            foreach ($kind in 'user', 'system') {
                Set-TaskKind $kind
                if ($kind -eq 'user') { Add-TestHop $Outsider $outsiderPassword }
                Invoke-Hop $outsiderSid
                # Changing the task kind cleared the saved password: the SYSTEM task asks for it again.
                if ($kind -eq 'system') { Submit-PasswordPrompt $outsiderPassword -From Helper }
                $moved = Wait-InConnection $Outsider 15
                $message = if ($moved) { $null } else { Find-Window $isMessage -TimeoutSeconds 5 }
                $refusal = if ($message) { Get-Texts $message } else { 'nothing' }
                if ($message) { Close-Message $message }
                Restore-Connection
                Assert-True $moved "$Outsider's session in the connection from the $kind task; instead: $refusal"
            }
        }
        finally { Set-TaskKind 'user' }
    }
}
catch {
    $script:Failure = $_
    Invoke-RemoteTest 'the suite runs to the end' { throw "Stopped: $($script:Failure.Exception.Message) $($script:Failure.InvocationInfo.PositionMessage)" }
}
finally {
    Invoke-Cleanup 'come back into the connection' { Restore-Connection }
    Invoke-Cleanup 'close messages' { Close-AllMessages }
    Invoke-Cleanup 'remove the test hops' {
        foreach ($name in @($Target, $Outsider) + @($script:SignedOut | Where-Object { $_ } | ForEach-Object Name)) {
            if (Get-HopRecord (Get-Sid $name)) { $null = Invoke-Unelevated @('remove', $name) }
        }
    }
    Invoke-Cleanup 'stop UserHop' { Stop-UserHopProcesses }
    Invoke-Cleanup 'uninstall UserHop' { if (Test-Path 'HKLM:\SOFTWARE\UserHop') { $null = Invoke-Cli @('uninstall') }; Remove-Item $script:InstallMarker -ErrorAction SilentlyContinue }
    Invoke-Cleanup 'delete the test account' { if ($script:SignedOut) { Remove-TestAccount $script:SignedOut.Name } }
    Invoke-Cleanup 'delete the test shortcuts' {
        $sids = @($targetSid, $outsiderSid) + @($script:SignedOut | Where-Object { $_ } | ForEach-Object Sid)
        $null = Remove-TestHops $sids @($Target, $Outsider, 'UhTestOut')
    }
    Invoke-Cleanup 'delete the temporary tasks' { Remove-TemporaryTasks }
    Invoke-Cleanup 'delete the test folders' { Remove-TestFolders }
}

exit (Write-Summary)
