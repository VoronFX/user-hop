# Builds the checkpoint that Record-Demo.ps1 records README's switching animation in. Starts from the
# checkpoint tests\vm\Invoke-VmTests.ps1 uses (an administrator on screen, a second administrator and a
# standard account signed in, Remote Desktop enabled) and turns it into four accounts:
#   Home  (the administrator)    on screen, with big "Switch to" shortcuts on its desktop
#   Work  (the second admin)     signed in, hops to Home and Kids from its pinned UserHop's jump list
#   Kids  (the standard account) signed in, hops to Cat from UserHop's window
#   Cat   (a new standard one)   signed out, so a hop signs it in; hops to Home from a pin
# with UserHop installed from $Release, automatic sign-in on, saved passwords for each hop, an 800x600
# screen, and nothing on the desktops but UserHop. Home and Work sign in again after their accounts are
# renamed, over Remote Desktop from this PC: a window shows for a few seconds each. Takes about 5
# minutes. Run it from an account in Hyper-V Administrators.
param(
    [Parameter(Mandatory)][string]$VmName,
    [Parameter(Mandatory)][string]$BaseCheckpoint,
    [Parameter(Mandatory)][pscredential]$Admin,
    [Parameter(Mandatory)][pscredential]$SecondAdmin,
    [Parameter(Mandatory)][pscredential]$Standard,
    [string]$Checkpoint = 'UserHop demo',
    [string]$Release = (Join-Path $PSScriptRoot '..\..\artifacts\win-x64\UserHop'),
    # A square picture for Cat; without one, Cat gets a drawn cat face.
    [string]$CatPicture,
    # The VM's name for Remote Desktop; by default its computer name on Hyper-V's Default Switch.
    [string]$RemoteName,
    # Leaves the VM running if the build fails, to look at what went wrong.
    [switch]$KeepRunning)

$ErrorActionPreference = 'Stop'
function Get-ShortName([pscredential]$Credential) { $Credential.UserName.Split('\')[-1] }
function Write-Step([string]$Text) { Write-Host ('{0:HH:mm:ss} {1}' -f (Get-Date), $Text) }
. (Join-Path $PSScriptRoot '..\..\tests\vm\RdpCredential.ps1')

Write-Step "Restoring '$BaseCheckpoint' of $VmName."
Restore-VMSnapshot -VMName $VmName -Name $BaseCheckpoint -Confirm:$false
if ((Get-VM $VmName).State -ne 'Running') { Start-VM $VmName }
$built = $false
try {
    $adminName = Get-ShortName $Admin
    $deadline = (Get-Date).AddMinutes(5)
    while ($true) {
        try { if (Invoke-Command -VMName $VmName -Credential $Admin { param($name) [bool](query user 2>$null | Select-String "^\s*>?$name\s+console\s+\d+\s+Active") } -ArgumentList $adminName) { break } } catch { }
        if ((Get-Date) -gt $deadline) { throw "$adminName isn't on the VM's screen." }
        Start-Sleep 3
    }
    $session = New-PSSession -VMName $VmName -Credential $Admin
    # Runs $Script in the VM with Guest.ps1's helpers.
    function Invoke-Guest([scriptblock]$Script, [object[]]$Arguments = @()) {
        Invoke-Command -Session $session -ArgumentList "$Script", $Arguments -ScriptBlock {
            param($script, $arguments)
            . ([scriptblock]::Create((Get-Content C:\Demo\Guest.ps1 -Raw)))
            & ([scriptblock]::Create($script)) @arguments
        }
    }
    $computerName = Invoke-Command -Session $session { New-Item -ItemType Directory -Force C:\Demo | Out-Null; $env:COMPUTERNAME }
    if (-not $RemoteName) { $RemoteName = "$computerName.mshome.net" }
    Copy-Item -ToSession $session -Path (Join-Path $PSScriptRoot 'Guest.ps1') -Destination C:\Demo\Guest.ps1 -Force
    Copy-Item -ToSession $session -Path (Join-Path $Release 'UserHop.exe') -Destination C:\Demo\UserHop.exe -Force
    if ($CatPicture) { Copy-Item -ToSession $session -Path $CatPicture -Destination C:\Demo\Cat.png -Force }

    Write-Step 'Installing UserHop; no OneDrive, widgets, search box or Copilot.'
    Invoke-Guest {
        # OneDrive's "Turn On Windows Backup" comes back each time a session connects; uninstalling it per
        # account waits on a UAC prompt, so it's disabled by policy instead.
        Set-RegistryValue HKLM:\SOFTWARE\Policies\Microsoft\Windows\OneDrive DisableFileSyncNGSC 1
        Get-Process OneDrive* -ErrorAction SilentlyContinue | Stop-Process -Force
        Get-ScheduledTask | Where-Object TaskName -match OneDrive | Unregister-ScheduledTask -Confirm:$false
        Set-RegistryValue HKLM:\SOFTWARE\Policies\Microsoft\Dsh AllowNewsAndInterests 0
        Set-RegistryValue 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Search' SearchOnTaskbarMode 0
        Get-AppxPackage -AllUsers Microsoft.MicrosoftOfficeHub | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName -AllUsers }
        Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq Microsoft.MicrosoftOfficeHub | Remove-AppxProvisionedPackage -Online | Out-Null
        # Edge's shortcut on every desktop.
        Remove-Item "$env:PUBLIC\Desktop\*.lnk"
        & C:\Demo\UserHop.exe install | Out-Null
        & $App sign-in on | Out-Null
    }

    Write-Step 'Renaming the accounts to Home, Work and Kids, adding Cat, and setting up their desktops.'
    # A session keeps the name it signed in with, and tasks that run as a renamed account don't find it, so
    # each account signs out before it's renamed. While any logon under its old name lasts, even this
    # PowerShell Direct session's, signing in under the new name fails for minutes; so the administrator is
    # renamed from a session of Work.
    Invoke-Guest {
        param($adminName, $secondName, $standardName, [pscredential]$standard)
        # Home keeps the wallpaper it has now, as a fixed one.
        Copy-Item "$(Get-ProfilePath $adminName)\AppData\Roaming\Microsoft\Windows\Themes\TranscodedWallpaper" "$DemoRoot\Home.jpg"
        foreach ($name in $secondName, $standardName) { Exit-Session $name }
        Rename-LocalUser $secondName -NewName Work
        Rename-LocalUser $standardName -NewName Kids
        # Cat signs in with the standard account's password.
        $null = New-LocalUser Cat -Password $standard.Password -PasswordNeverExpires
        Add-LocalGroupMember -SID S-1-5-32-545 -Member Cat
        Set-AccountPicture Work (New-LetterPicture 'W' @(0, 120, 212))
        Set-AccountPicture Kids (New-LetterPicture 'K' @(232, 117, 32))
        Set-AccountPicture Cat $(if (Test-Path "$DemoRoot\Cat.png") { [Drawing.Image]::FromFile("$DemoRoot\Cat.png") } else { New-CatPicture })
        Set-DesktopSettings Work -Wallpaper 'C:\Windows\Web\Wallpaper\Windows\img0.jpg'
        Set-DesktopSettings Kids -Wallpaper 'C:\Windows\Web\Wallpaper\ThemeD\img34.jpg'
        Set-TaskbarPins Kids
    } $adminName, (Get-ShortName $SecondAdmin), (Get-ShortName $Standard), $Standard
    Remove-PSSession $session
    $session = New-PSSession -VMName $VmName -Credential (New-Object pscredential("$computerName\Work", $SecondAdmin.Password))
    Invoke-Guest {
        param($adminName)
        Exit-Session $adminName
        Rename-LocalUser $adminName -NewName Home
        Set-AccountPicture Home (New-LetterPicture 'H' @(16, 137, 62))
        Set-DesktopSettings Home -Wallpaper "$DemoRoot\Home.jpg" -ShowIcons
    } $adminName

    # Signs $Account in over Remote Desktop from this PC and disconnects, leaving the session signed in.
    function Enter-RdpSession([string]$Account, [pscredential]$Credential) {
        $raw = Invoke-Command -Session $session { (Get-ChildItem 'Cert:\LocalMachine\Remote Desktop' | Select-Object -First 1).RawData }
        $key = "HKCU:\Software\Microsoft\Terminal Server Client\Servers\$RemoteName"
        if (-not (Test-Path $key)) { New-Item $key | Out-Null }
        Set-ItemProperty $key -Name CertHash -Value ([Security.Cryptography.SHA256]::Create().ComputeHash([byte[]]$raw)) -Type Binary
        Save-RdpCredential $RemoteName "$computerName\$Account" $Credential.Password
        try {
            $client = Start-Process mstsc.exe -ArgumentList "/v:$RemoteName", '/w:1024', '/h:700' -PassThru
            Invoke-Guest { param($account) Wait-Desktop $account -TimeoutSeconds 300 } $Account
            Start-Sleep 5
        }
        finally {
            if ($client -and -not $client.HasExited) { $client.Kill() }
            Remove-RdpCredential $RemoteName
        }
        Invoke-Guest {
            param($account)
            $deadline = (Get-Date).AddSeconds(30)
            while (-not (query user 2>$null | Select-String "^\s*>?$account\s+\d+\s+Disc")) { if ((Get-Date) -gt $deadline) { throw "$account's session didn't disconnect." }; Start-Sleep 1 }
        } $Account
    }
    Write-Step 'Signing Work and Home in again over Remote Desktop.'
    Enter-RdpSession Work $SecondAdmin
    Enter-RdpSession Home $Admin

    Write-Step 'Home on screen at 800x600; hops for Home and Work.'
    Invoke-Guest {
        param([pscredential]$admin, [pscredential]$secondAdmin, [pscredential]$standard)
        Connect-Console Home
        Invoke-As Home "& { $SetResolution } 800 600" | Out-Null
        # A task that runs as its account must be registered by that account, elevated in its own session.
        foreach ($name in 'Home', 'Work') { Invoke-As $name "exit (Start-Process '$App' -ArgumentList 'register-task', '$(Get-Sid $name)', 'user' -Wait -PassThru).ExitCode" Highest | Out-Null }
        foreach ($hop in 'Work', 'Kids', 'Cat') { Invoke-As Home "& '$App' add $hop --desktop" | Out-Null }
        Close-PasswordPrompts
        # Work is disconnected, so 'add' can't show its password prompt: it creates the hop, says so and
        # exits with an error.
        Invoke-As Work "& '$App' add Home 2>&1; & '$App' add Kids 2>&1; exit 0" | Out-Null
        Close-PasswordPrompts
        Save-Secret Home Work $secondAdmin
        Save-Secret Home Kids $standard
        Save-Secret Home Cat $standard
        Save-Secret Work Home $admin
        Save-Secret Work Kids $standard
        Set-TaskbarPins Home Work, Kids, Cat
        Set-TaskbarPins Work Home
        foreach ($name in 'Work', 'Home') { Invoke-As $name $RestartExplorer -TimeoutSeconds 90 | Out-Null }
        # Explorer keeps its own icon size, so Home's desktop gets large icons the way a user sets them.
        Invoke-As Home "$InputApi`nClick 600 200`nStart-Sleep -Milliseconds 300`nPress 0x11, 0x10, 0x32" | Out-Null
    } $Admin, $SecondAdmin, $Standard

    Write-Step 'Kids signs in and hops to Cat.'
    Invoke-Guest {
        param([pscredential]$standard)
        Add-LocalGroupMember -SID S-1-5-32-544 -Member Kids
        Invoke-As Home "& '$App' to Kids" | Out-Null
        Wait-Desktop Kids
        Start-Sleep 8
        Register-StandardTask Kids
        Invoke-As Kids "& '$App' add Cat" | Out-Null
        Close-PasswordPrompts
        Save-Secret Kids Cat $standard -System
        # Kids's session still has the administrator token; it signs in again as the standard account it is.
        Connect-Console Home
        Exit-Session Kids
        Invoke-As Home "& '$App' to Kids" | Out-Null
        Wait-Desktop Kids
        Start-Sleep 8
        Connect-Console Home
    } $Standard

    Write-Step 'Cat signs in for the first time and hops to Home, then signs out.'
    Invoke-Guest {
        param([pscredential]$admin)
        Add-LocalGroupMember -SID S-1-5-32-544 -Member Cat
        Invoke-As Home "& '$App' to Cat" | Out-Null
        Wait-Desktop Cat -TimeoutSeconds 300
        Start-Sleep 15
        Register-StandardTask Cat
        Invoke-As Cat "& '$App' add Home" | Out-Null
        Close-PasswordPrompts
        Save-Secret Cat Home $admin -System
        Set-DesktopSettings Cat -Wallpaper 'C:\Windows\Web\Wallpaper\ThemeA\img20.jpg'
        Set-TaskbarPins Cat Home
        Invoke-As Cat "& '$App' to Home" | Out-Null
        Wait-Console Home
        Exit-Session Cat
    } $Admin

    # Cat's first sign-in after its setup shows "Welcome" for several seconds longer than later ones, which
    # the demo shows.
    Write-Step 'Cat signs in once more, so the demo shows a usual sign-in; Work settles at 800x600.'
    Invoke-Guest {
        Invoke-As Home "& '$App' to Cat" | Out-Null
        Wait-Desktop Cat
        Start-Sleep 20
        Invoke-As Cat "& '$App' to Home" | Out-Null
        Wait-Console Home
        Exit-Session Cat
        Invoke-As Home "& '$App' to Work" | Out-Null
        Wait-Console Work
        Start-Sleep 4
        # Closes any File Explorer window, which only works while the session is on the screen.
        Invoke-As Work '(New-Object -ComObject Shell.Application).Windows() | ForEach-Object { $_.Quit() }' | Out-Null
        Invoke-As Work "& '$App' to Home" | Out-Null
        Wait-Console Home
        Start-Sleep 2
        Remove-Item "$DemoRoot\step.*", "$DemoRoot\run-step.ps1"
        $left = Get-CimInstance Win32_Process | Where-Object { $_.SessionId -gt 0 -and $_.Name -match '^(powershell|conhost|UserHop|UserHopW|CredentialUIBroker)\.exe$' }
        if ($left) { throw "Still running: $(($left | ForEach-Object Name) -join ', ')." }
        query user
    }
    Remove-PSSession $session

    Write-Step "Saving '$Checkpoint'."
    Get-VMSnapshot -VMName $VmName -Name $Checkpoint -ErrorAction SilentlyContinue | Remove-VMSnapshot -Confirm:$false
    Checkpoint-VM -Name $VmName -SnapshotName $Checkpoint
    $built = $true
}
finally {
    if ($session) { Remove-PSSession $session -ErrorAction SilentlyContinue }
    if ($built -or -not $KeepRunning) { Stop-VM $VmName -TurnOff -Force }
}
