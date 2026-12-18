# Runs the integration suites inside a Hyper-V test VM, so nothing switches on this PC's screen. Restores
# the checkpoint, copies in the published release and the tests, runs each suite in the administrator's
# session, and prints their logs. For the Remote Desktop suite it connects to the VM from this PC; that
# window shows for a minute or two.
# The checkpoint needs three local accounts signed in: the administrator on screen, a second administrator,
# and a standard account outside Remote Desktop Users; Remote Desktop must be enabled in the VM. Run it
# from an account in Hyper-V Administrators, after build\publish.ps1.
param(
    [Parameter(Mandatory)][string]$VmName,
    [Parameter(Mandatory)][string]$Checkpoint,
    [Parameter(Mandatory)][pscredential]$Admin,
    [Parameter(Mandatory)][pscredential]$SecondAdmin,
    [Parameter(Mandatory)][pscredential]$Standard,
    [ValidateSet('Admin', 'Switching', 'StandardAccount', 'RemoteDesktop')]
    [string[]]$Suites = @('Admin', 'Switching', 'StandardAccount', 'RemoteDesktop'),
    [string]$Only,
    [string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'),
    # The VM's name for Remote Desktop; by default its computer name on Hyper-V's Default Switch.
    [string]$RemoteName,
    [switch]$KeepRunning)

$ErrorActionPreference = 'Stop'
$guestRoot = 'C:\Program Files\UserHopTests'
$runFolder = "$guestRoot\run"
$runnerTask = 'VmSuiteRunner'

function Get-ShortName([pscredential]$Credential) { $Credential.UserName.Split('\')[-1] }
function Get-PlainPassword([pscredential]$Credential) { $Credential.GetNetworkCredential().Password }

function Invoke-Guest([scriptblock]$Script, [object[]]$Arguments = @()) {
    Invoke-Command -VMName $VmName -Credential $Admin -ScriptBlock $Script -ArgumentList $Arguments
}

# --- The VM ---------------------------------------------------------------------------------------

Write-Host "Restoring '$Checkpoint' of $VmName."
Restore-VMSnapshot -VMName $VmName -Name $Checkpoint -Confirm:$false
if ((Get-VM $VmName).State -ne 'Running') { Start-VM $VmName }
$adminName = Get-ShortName $Admin
$deadline = (Get-Date).AddMinutes(5)
do {
    Start-Sleep -Seconds 3
    $ready = try { Invoke-Guest { param($name) [bool](query user 2>$null | Select-String "^\s*>?$name\s+console\s+\d+\s+Active") } $adminName } catch { $false }
    if ((Get-Date) -gt $deadline) { throw "$adminName isn't on the VM's screen after restoring '$Checkpoint'." }
} until ($ready)

$computerName = Invoke-Guest { $env:COMPUTERNAME }
if (-not $RemoteName) { $RemoteName = "$computerName.mshome.net" }

Write-Host 'Copying the release and the tests.'
$session = New-PSSession -VMName $VmName -Credential $Admin
try {
    Invoke-Command -Session $session -ArgumentList $guestRoot, $runFolder -ScriptBlock {
        param($root, $run)
        foreach ($folder in "$root\artifacts\win-x64\UserHop", "$root\tests\integration", "$root\tests\vm") { New-Item -ItemType Directory -Force $folder | Out-Null }
        $security = New-Object Security.AccessControl.DirectorySecurity
        $security.SetSecurityDescriptorSddlForm('O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
        $null = [IO.Directory]::CreateDirectory($run, $security)
    }
    Copy-Item -ToSession $session -Path (Join-Path $Release '*') -Destination "$guestRoot\artifacts\win-x64\UserHop" -Force
    Copy-Item -ToSession $session -Path (Join-Path $PSScriptRoot '..\integration\*.ps1') -Destination "$guestRoot\tests\integration" -Force
    Copy-Item -ToSession $session -Path (Join-Path $PSScriptRoot 'Start-VmSuite.ps1') -Destination "$guestRoot\tests\vm" -Force
}
finally { Remove-PSSession $session }

# --- Remote Desktop from this PC ------------------------------------------------------------------

# Opens a Remote Desktop connection to the VM as the administrator, whose console session is
# disconnected first, so nobody is asked to give up a session. Trusts the VM's certificate for this name
# only, and keeps the password in Credential Manager only while connecting.
function Connect-Admin {
    Invoke-Guest { param($name) $session = (Get-Process explorer -IncludeUserName | Where-Object UserName -like "*\$name" | Select-Object -First 1).SessionId; tsdiscon $session } $adminName
    # What "Don't ask me again" stores: the SHA-256 hash of the certificate.
    $certificateHash = Invoke-Guest { [Security.Cryptography.SHA256]::Create().ComputeHash((Get-ChildItem 'Cert:\LocalMachine\Remote Desktop' | Select-Object -First 1).RawData) }
    $key = "HKCU:\Software\Microsoft\Terminal Server Client\Servers\$RemoteName"
    if (-not (Test-Path $key)) { New-Item $key | Out-Null }
    Set-ItemProperty $key -Name CertHash -Value ([byte[]]$certificateHash) -Type Binary
    & cmdkey.exe "/generic:TERMSRV/$RemoteName" "/user:$computerName\$adminName" "/pass:$(Get-PlainPassword $Admin)" | Out-Null
    try {
        $script:RemoteClient = Start-Process mstsc.exe -ArgumentList "/v:$RemoteName", '/w:1280', '/h:800' -PassThru
        $deadline = (Get-Date).AddMinutes(2)
        do {
            Start-Sleep -Seconds 2
            $connected = Invoke-Guest { param($name) [bool](query user 2>$null | Select-String "^\s*>?$name\s+rdp-tcp#\d+\s+\d+\s+Active") } $adminName
            if ((Get-Date) -gt $deadline) { throw "The Remote Desktop connection as $adminName didn't start." }
        } until ($connected)
        Start-Sleep -Seconds 3
    }
    finally { & cmdkey.exe "/delete:TERMSRV/$RemoteName" | Out-Null }
}

# Closes the connection and puts the administrator back on the VM's screen, as SYSTEM.
function Disconnect-Admin {
    if ($script:RemoteClient -and -not $script:RemoteClient.HasExited) { $script:RemoteClient.Kill() }
    Start-Sleep -Seconds 2
    Invoke-Guest {
        param($name)
        $session = (Get-Process explorer -IncludeUserName | Where-Object UserName -like "*\$name" | Select-Object -First 1).SessionId
        $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\tscon.exe" -Argument "$session /dest:console"
        Register-ScheduledTask -TaskName 'VmConsoleRestore' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
        Start-ScheduledTask -TaskName 'VmConsoleRestore'
        Start-Sleep -Seconds 3
        Unregister-ScheduledTask -TaskName 'VmConsoleRestore' -Confirm:$false
    } $adminName
}

# --- Suites ---------------------------------------------------------------------------------------

function Get-SuiteSettings([string]$Suite) {
    $settings = switch ($Suite) {
        'Admin' { @{} }
        'Switching' { @{ Target = Get-ShortName $SecondAdmin; TargetPassword = Get-PlainPassword $SecondAdmin } }
        'StandardAccount' { @{ Standard = Get-ShortName $Standard; MyPassword = Get-PlainPassword $Admin } }
        'RemoteDesktop' {
            @{
                Target = Get-ShortName $SecondAdmin; TargetPassword = Get-PlainPassword $SecondAdmin
                Outsider = Get-ShortName $Standard; OutsiderPassword = Get-PlainPassword $Standard
                ReconnectFolder = $runFolder
            }
        }
    }
    if ($Only) { $settings.Only = $Only }
    $settings
}

function Invoke-Suite([string]$Suite) {
    Write-Host "`n=== $Suite ===" -ForegroundColor Cyan
    $json = Get-SuiteSettings $Suite | ConvertTo-Json -Compress
    Invoke-Guest -Arguments $Suite, $runFolder, $json, "$guestRoot\tests\vm\Start-VmSuite.ps1", $adminName, $runnerTask -Script {
        param($suite, $run, $json, $runner, $name, $task)
        Set-Content -Path "$run\$suite.json" -Value $json -Encoding UTF8
        Remove-Item "$run\$suite.exit", "$run\$suite.log" -ErrorAction SilentlyContinue
        $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$runner`" -Suite $suite -RunFolder `"$run`""
        $principal = New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$name" -LogonType Interactive -RunLevel Highest
        Register-ScheduledTask -TaskName $task -Action $action -Principal $principal -Force | Out-Null
        Start-ScheduledTask -TaskName $task
    }

    # The Remote Desktop suite asks to be connected again after a hop took its connection.
    $deadline = (Get-Date).AddMinutes(30)
    do {
        Start-Sleep -Seconds 3
        $state = Invoke-Guest { param($run, $suite) [pscustomobject]@{ Done = Test-Path "$run\$suite.exit"; Reconnect = Test-Path "$run\reconnect.request" } } $runFolder, $Suite
        if ($state.Reconnect) {
            Write-Host 'Connecting again over Remote Desktop.'
            if ($script:RemoteClient -and -not $script:RemoteClient.HasExited) { $script:RemoteClient.Kill() }
            Start-Sleep -Seconds 2
            Connect-Admin
            Invoke-Guest { param($run) Remove-Item "$run\reconnect.request"; Set-Content "$run\reconnect.done" '' } $runFolder
        }
        if ((Get-Date) -gt $deadline) { throw "$Suite didn't finish within 30 minutes." }
    } until ($state.Done)

    $result = Invoke-Guest {
        param($run, $suite, $task)
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        [pscustomobject]@{ Log = Get-Content "$run\$suite.log" -Raw; Exit = [int](Get-Content "$run\$suite.exit" -Raw).Trim() }
    } $runFolder, $Suite, $runnerTask
    $result.Log -split "`r?`n" | Where-Object { $_ -notmatch '^\*{10,}$|^(Start|End) time:|^Username:|^RunAs User:|^Configuration Name:|^Machine:|^Host Application:|^Process ID:|^PS(Version|Edition|CompatibleVersions)|^(Build|CLR|WSManStack|PSRemotingProtocol|Serialization)Version|^Windows PowerShell transcript' } | Write-Host
    $result.Exit
}

$failures = 0
try {
    foreach ($suite in $Suites) {
        if ($suite -eq 'RemoteDesktop') {
            Connect-Admin
            try { $failures += Invoke-Suite $suite } finally { Disconnect-Admin }
        }
        else { $failures += Invoke-Suite $suite }
    }
}
finally {
    if (-not $KeepRunning) { Stop-VM $VmName -TurnOff -Force }
}

Write-Host "`n$failures failed across the suites."
exit $failures
