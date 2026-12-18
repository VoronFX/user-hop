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
# dialog can't hang the run. With -Credential it runs as that local account, without loading its profile.
function Invoke-Program([string]$Path, [string[]]$Arguments = @(), [string]$InputText, [int]$TimeoutSeconds = 60, [pscredential]$Credential) {
    $info = New-Object Diagnostics.ProcessStartInfo($Path, (Join-Arguments $Arguments))
    $info.UseShellExecute = $false
    if ($Credential) {
        $info.UserName = $Credential.UserName
        $info.Password = $Credential.Password
        $info.Domain = '.'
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

# Two folders: scripts the suite runs go where only administrators can write, so no unelevated program
# can swap them; outputs of unelevated steps go where the user can write.
function New-TestFolders {
    $name = "UserHopTests-$([Guid]::NewGuid().ToString('N'))"
    $security = New-Object Security.AccessControl.DirectorySecurity
    $security.SetSecurityDescriptorSddlForm("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value))")
    $script:ScriptDirectory = [IO.Directory]::CreateDirectory((Join-Path $env:ProgramData $name), $security).FullName
    $script:WorkDirectory = (New-Item -ItemType Directory (Join-Path $env:TEMP $name)).FullName
}

# The output folder by rmdir, which deletes links in it instead of following them.
function Remove-TestFolders {
    if ($script:ScriptDirectory -and (Test-Path $script:ScriptDirectory)) { Remove-Item $script:ScriptDirectory -Recurse -Force }
    if ($script:WorkDirectory -and (Test-Path $script:WorkDirectory)) { & "$env:SystemRoot\System32\cmd.exe" /d /c rmdir /s /q "$script:WorkDirectory" }
}

# Runs PowerShell code without administrator rights and returns its output and $LASTEXITCODE. From a
# UAC-elevated process that takes a scheduled task with the limited token in this session; otherwise this
# process has no rights to shed and runs it in a child process.
function Invoke-AsUser([string]$Code, [int]$TimeoutSeconds = 60) {
    $id = [Guid]::NewGuid().ToString('N')
    $output = New-Item -ItemType Directory (Join-Path $script:WorkDirectory $id)
    $runner = Join-Path $script:ScriptDirectory "$id.ps1"
    Set-Content $runner -Encoding UTF8 -Value @"
`$global:LASTEXITCODE = 0
`$text = & { $Code } 2>&1 | Out-String
Set-Content -LiteralPath '$output\output.txt' -Value `$text -Encoding UTF8
Set-Content -LiteralPath '$output\exit.txt' -Value `$LASTEXITCODE
"@
    $powershell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    if (Test-UacElevated) {
        $name = "UserHopTests-$id"
        $action = New-ScheduledTaskAction -Execute $powershell -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$runner`""
        $principal = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $name -Action $action -Principal $principal | Out-Null
        try {
            Start-ScheduledTask -TaskName $name
            $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
            while (-not (Test-Path "$output\exit.txt")) {
                if ((Get-Date) -gt $deadline) {
                    # Ends the step's processes; only here, as a finished step may have started hooks.
                    Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
                    throw "An unelevated step didn't finish within $TimeoutSeconds seconds."
                }

                Start-Sleep -Milliseconds 200
            }
        }
        finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
    }
    else {
        $null = Invoke-Program $powershell @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $runner) -TimeoutSeconds $TimeoutSeconds
    }

    Start-Sleep -Milliseconds 200
    [pscustomobject]@{ ExitCode = [int](Get-Content "$output\exit.txt" -Raw).Trim(); Output = (Get-Content "$output\output.txt" -Raw).Trim() }
}

# userhop.com without administrator rights: add, remove and hotkey refuse to run elevated through UAC.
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

    @($windows | Where-Object { try { & $Match $_ } catch { $false } })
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

# Cleanup goes on after a failed step, so one failure can't leave UserHop installed.
function Invoke-Cleanup([string]$What, [scriptblock]$Step) {
    try { & $Step } catch { Write-Host "Cleanup: couldn't $What`: $($_.Exception.Message)" -ForegroundColor Red }
}

# Hop records, shortcuts and icons of test targets, deleted unelevated: they're in the user's own folders.
function Remove-TestHops([string[]]$Sids, [string[]]$Names) {
    $sidList = ($Sids | ForEach-Object { "'$_'" }) -join ', '
    $nameList = ($Names | ForEach-Object { "'$_'" }) -join ', '
    Invoke-AsUser @"
`$folders = (Join-Path ([Environment]::GetFolderPath('Programs')) 'UserHop'), [Environment]::GetFolderPath('DesktopDirectory')
foreach (`$sid in @($sidList)) {
    Remove-Item "HKCU:\Software\UserHop\Hops\`$sid" -ErrorAction SilentlyContinue
    Remove-Item "`$env:LOCALAPPDATA\UserHop\Icons\`$sid.ico" -ErrorAction SilentlyContinue
}
foreach (`$name in @($nameList)) { foreach (`$folder in `$folders) { Remove-Item (Join-Path `$folder "Switch to `$name.lnk") -ErrorAction SilentlyContinue } }
"@
}

$script:InstallMarker = 'HKLM:\SOFTWARE\UserHopTests'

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
        if (Test-Path 'HKLM:\SOFTWARE\UserHop') { $null = Invoke-Cli @('uninstall') }
        Remove-Item $script:InstallMarker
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
# -Disabled for accounts the tests never sign in to, so nobody can use them meanwhile.
function New-TestAccount([string]$Name, [switch]$Disabled) {
    Remove-TestAccount $Name
    if (Get-LocalUser -Name $Name -ErrorAction SilentlyContinue) { throw "An account named $Name already exists." }
    $password = New-TestPassword
    $null = New-LocalUser -Name $Name -Password (ConvertTo-SecureString $password -AsPlainText -Force) -Description $script:TestAccountDescription -AccountNeverExpires -PasswordNeverExpires -Disabled:$Disabled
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
    $state = if (Test-DesktopSession) { 'active' } else { 'not active: no hop requests' }
    Write-Host "Running as $([Security.Principal.WindowsIdentity]::GetCurrent().Name) in session $session ($state; console session $console), $type."
}
