# Helpers shared by the integration suites. They drive the published userhop.com and UserHop.exe and
# check the results in the registry, Task Scheduler and the file system.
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
}
'@

$script:Results = New-Object System.Collections.Generic.List[object]

function Invoke-Test([string]$Name, [scriptblock]$Body) {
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
            $script:Results.Add([pscustomobject]@{ Name = $Name; Outcome = 'Failed'; Detail = $_.Exception.Message })
            Write-Host "FAIL  $Name`n      $($_.Exception.Message)" -ForegroundColor Red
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

function Test-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Join-Arguments([string[]]$Arguments) {
    ($Arguments | ForEach-Object { if ($_ -match '[\s"]' -or $_ -eq '') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' '
}

# Runs a program and returns its exit code and combined output. Kills it after the timeout, so a stuck
# dialog can't hang the run.
function Invoke-Program([string]$Path, [string[]]$Arguments = @(), [string]$InputText, [int]$TimeoutSeconds = 60) {
    $info = New-Object Diagnostics.ProcessStartInfo($Path, (Join-Arguments $Arguments))
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardInput = $PSBoundParameters.ContainsKey('InputText')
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

    [pscustomobject]@{ ExitCode = $process.ExitCode; Output = ($stdout.Result + $stderr.Result).Trim() }
}

# Runs userhop.com without administrator rights. From a UAC-elevated process that takes a scheduled task
# with the limited token in this session; otherwise this process has no rights to shed and runs it directly.
function Invoke-Unelevated([string[]]$Arguments, [int]$TimeoutSeconds = 60) {
    if (-not (Test-UacElevated)) { return Invoke-Program $script:Cli $Arguments -TimeoutSeconds $TimeoutSeconds }

    $work = Join-Path $script:WorkDirectory ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $work | Out-Null
    $runner = Join-Path $work 'run.ps1'
    $quoted = ($Arguments | ForEach-Object { "'" + ($_ -replace "'", "''") + "'" }) -join ', '
    Set-Content $runner -Encoding UTF8 -Value @"
`$output = & '$($script:Cli)' @($quoted) 2>&1 | Out-String
Set-Content -LiteralPath '$work\output.txt' -Value `$output -Encoding UTF8
Set-Content -LiteralPath '$work\exit.txt' -Value `$LASTEXITCODE
"@
    $name = "UserHopTests-$([IO.Path]::GetFileName($work))"
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$runner`""
    $principal = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $name -Action $action -Principal $principal | Out-Null
    try {
        Start-ScheduledTask -TaskName $name
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while (-not (Test-Path "$work\exit.txt")) {
            if ((Get-Date) -gt $deadline) { throw "userhop $($Arguments -join ' ') (unelevated) didn't finish within $TimeoutSeconds seconds." }
            Start-Sleep -Milliseconds 200
        }

        Start-Sleep -Milliseconds 200
        [pscustomobject]@{ ExitCode = [int](Get-Content "$work\exit.txt" -Raw).Trim(); Output = (Get-Content "$work\output.txt" -Raw).Trim() }
    }
    finally {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
    }
}

function Invoke-Cli([string[]]$Arguments, [string]$InputText, [int]$TimeoutSeconds = 60) {
    if ($PSBoundParameters.ContainsKey('InputText')) { return Invoke-Program $script:Cli $Arguments -InputText $InputText -TimeoutSeconds $TimeoutSeconds }
    Invoke-Program $script:Cli $Arguments -TimeoutSeconds $TimeoutSeconds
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
    Get-Process UserHop -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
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
function New-TestAccount([string]$Name) {
    Remove-TestAccount $Name
    if (Get-LocalUser -Name $Name -ErrorAction SilentlyContinue) { throw "An account named $Name already exists." }
    $password = New-TestPassword
    $null = New-LocalUser -Name $Name -Password (ConvertTo-SecureString $password -AsPlainText -Force) -Description $script:TestAccountDescription -AccountNeverExpires -PasswordNeverExpires
    [pscustomobject]@{ Name = $Name; Password = $password; Sid = (Get-Sid $Name) }
}

function Remove-TestAccount([string]$Name) {
    $account = Get-LocalUser -Name $Name -ErrorAction SilentlyContinue
    if ($account -and $account.Description -eq $script:TestAccountDescription) { Remove-LocalUser -Name $Name }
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

function Get-UserHopEvents([datetime]$Since) {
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
    Write-Host "Running as $([Security.Principal.WindowsIdentity]::GetCurrent().Name) in session $session (console session $console), $type."
}
