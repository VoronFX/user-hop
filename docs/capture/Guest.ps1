# Helpers for the demo VM, loaded in its PowerShell Direct sessions from C:\Demo\Guest.ps1 as a script
# block, which the guest's execution policy doesn't block. Those sessions run as an administrator in
# session 0, which has no desktop; anything that needs an account's desktop runs as a step in that
# account's session.
$DemoRoot = 'C:\Demo'
$App = "$env:ProgramFiles\UserHop\UserHop.exe"
Add-Type -AssemblyName System.Drawing

function Get-Sid([string]$Name) { (Get-LocalUser $Name).SID.Value }

function Get-ProfilePath([string]$Name) { (Get-CimInstance Win32_UserProfile | Where-Object SID -eq (Get-Sid $Name)).LocalPath }

# Creates the key only if it's missing: New-Item -Force on an existing key deletes its values.
function Set-RegistryValue([string]$Key, [string]$Name, $Value, [string]$Type = 'DWord') {
    if (-not (Test-Path $Key)) { New-Item $Key -Force | Out-Null }
    New-ItemProperty $Key -Name $Name -Value $Value -PropertyType $Type -Force | Out-Null
}

# Runs $Action on $Name's registry hive, given as its path: the loaded one while the account is signed in,
# otherwise its NTUSER.DAT, loaded for the call.
function Use-UserHive([string]$Name, [scriptblock]$Action) {
    $sid = Get-Sid $Name
    if (Test-Path "Registry::HKEY_USERS\$sid") { return & $Action "Registry::HKEY_USERS\$sid" }
    # Right after a sign-out, Windows may still be unloading it.
    $deadline = (Get-Date).AddSeconds(30)
    while ($true) {
        reg load HKU\DemoProfile "$(Get-ProfilePath $Name)\NTUSER.DAT" 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { break }
        if ((Get-Date) -gt $deadline) { throw "$Name's registry hive is still in use." }
        Start-Sleep 2
    }
    try { & $Action 'Registry::HKEY_USERS\DemoProfile' }
    finally {
        # The registry provider's key handles keep the hive loaded until they're finalized.
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
        reg unload HKU\DemoProfile | Out-Null
    }
}

# A tidy desktop for $Name: a fixed wallpaper, no Task View or Copilot buttons, no notifications, and desktop
# icons only with -ShowIcons, without the Recycle Bin or Spotlight's. Windows applies it at the next
# sign-in or Explorer start.
function Set-DesktopSettings([string]$Name, [string]$Wallpaper, [switch]$ShowIcons) {
    Use-UserHive $Name {
        param($hive)
        $advanced = "$hive\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"
        foreach ($button in 'ShowTaskViewButton', 'ShowCopilotButton', 'TaskbarMn') { Set-RegistryValue $advanced $button 0 }
        Set-RegistryValue $advanced HideIcons ([int](-not $ShowIcons))
        $hidden = "$hive\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel"
        foreach ($icon in '{645FF040-5081-101B-9F08-00AA002F954E}', '{2cc5ca98-6485-489a-920e-b3e88a6ccce3}') { Set-RegistryValue $hidden $icon 1 }
        Set-RegistryValue "$hive\Software\Microsoft\Windows\CurrentVersion\PushNotifications" ToastEnabled 0
        Set-RegistryValue "$hive\Software\Policies\Microsoft\Windows\CloudContent" DisableSpotlightCollectionOnDesktop 1
        Set-RegistryValue "$hive\Software\Microsoft\Windows\CurrentVersion\Policies\System" Wallpaper $Wallpaper String
        # The policy's own numbering: 4 is Fill.
        Set-RegistryValue "$hive\Software\Microsoft\Windows\CurrentVersion\Policies\System" WallpaperStyle '4' String
    }
}

# Pins UserHop and $Name's hops to $Name's taskbar, replacing every other pin. Windows applies the layout
# once, when Explorer starts after it's set, and skips shortcuts that don't exist then; so it's set once
# the hops' shortcuts exist.
function Set-TaskbarPins([string]$Name, [string[]]$Hops = @()) {
    $folder = "$(Get-ProfilePath $Name)\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\UserHop"
    $links = @('%ALLUSERSPROFILE%\Microsoft\Windows\Start Menu\Programs\UserHop\UserHop.lnk') + ($Hops | ForEach-Object { "$folder\Switch to $_.lnk" })
    Set-Content "$DemoRoot\taskbar-$Name.xml" -Encoding UTF8 @"
<?xml version="1.0" encoding="utf-8"?>
<LayoutModificationTemplate xmlns="http://schemas.microsoft.com/Start/2014/LayoutModification" xmlns:defaultlayout="http://schemas.microsoft.com/Start/2014/FullDefaultLayout" xmlns:start="http://schemas.microsoft.com/Start/2014/StartLayout" xmlns:taskbar="http://schemas.microsoft.com/Start/2014/TaskbarLayout" Version="1">
  <CustomTaskbarLayoutCollection PinListPlacement="Replace">
    <defaultlayout:TaskbarLayout>
      <taskbar:TaskbarPinList>
$(($links | ForEach-Object { "        <taskbar:DesktopApp DesktopApplicationLinkPath=`"$_`" />" }) -join "`r`n")
      </taskbar:TaskbarPinList>
    </defaultlayout:TaskbarLayout>
  </CustomTaskbarLayoutCollection>
</LayoutModificationTemplate>
"@
    Use-UserHive $Name {
        param($hive)
        Set-RegistryValue "$hive\Software\Policies\Microsoft\Windows\Explorer" StartLayoutFile "$DemoRoot\taskbar-$Name.xml" ExpandString
        Set-RegistryValue "$hive\Software\Policies\Microsoft\Windows\Explorer" LockedStartLayout 1
    }
}

# Closes the password prompts that 'userhop add' opens; the passwords are saved with Save-Secret instead.
function Close-PasswordPrompts {
    Start-Sleep 2
    Get-Process UserHop, UserHopW, CredentialUIBroker -ErrorAction SilentlyContinue | Where-Object SessionId -ne 0 | Stop-Process -Force
}

# Runs $Script as $User in that account's session, or as SYSTEM, and returns its output. Throws with the
# step's output if the step throws, or if the last program it runs exits with an error. With $Secret, the
# step finds that password in $Secret; it's passed in a file only SYSTEM and administrators can read.
# Steps run through a scheduled task under conhost --headless: powershell.exe -WindowStyle Hidden still
# flashes a window.
function Invoke-As([string]$User, [string]$Script, [ValidateSet('Limited', 'Highest')][string]$RunLevel = 'Limited',
    [int]$TimeoutSeconds = 60, [pscredential]$Secret) {
    $secretFile = "$DemoRoot\secret\password"
    if ($Secret) {
        if (-not (Test-Path "$DemoRoot\secret")) {
            $security = New-Object Security.AccessControl.DirectorySecurity
            $security.SetSecurityDescriptorSddlForm('O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
            $null = [IO.Directory]::CreateDirectory("$DemoRoot\secret", $security)
        }
        [IO.File]::WriteAllText($secretFile, $Secret.GetNetworkCredential().Password)
        $Script = "`$Secret = [IO.File]::ReadAllText('$secretFile'); Remove-Item '$secretFile'`n$Script"
    }
    Set-Content "$DemoRoot\step.ps1" $Script -Encoding UTF8
    Set-Content "$DemoRoot\run-step.ps1" -Encoding UTF8 @"
`$global:LASTEXITCODE = 0
try {
    & $DemoRoot\step.ps1 *> $DemoRoot\step.log
    Set-Content $DemoRoot\step.done "`$LASTEXITCODE"
}
catch {
    `$_ | Out-String | Add-Content $DemoRoot\step.log
    Set-Content $DemoRoot\step.done threw
}
"@
    Remove-Item "$DemoRoot\step.done", "$DemoRoot\step.log" -ErrorAction SilentlyContinue
    $action = New-ScheduledTaskAction -Execute conhost.exe -Argument "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File $DemoRoot\run-step.ps1"
    $principal = if ($User -eq 'SYSTEM') { New-ScheduledTaskPrincipal -UserId S-1-5-18 } else { New-ScheduledTaskPrincipal -UserId (Get-Sid $User) -LogonType Interactive -RunLevel $RunLevel }
    Register-ScheduledTask -TaskName DemoStep -Action $action -Principal $principal -Force | Out-Null
    try {
        Start-ScheduledTask -TaskName DemoStep
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while (-not (Test-Path "$DemoRoot\step.done")) {
            if ((Get-Date) -gt $deadline) {
                # A step left running would hold its log open, and a checkpoint would keep it.
                Get-CimInstance Win32_Process | Where-Object CommandLine -like '*run-step.ps1*' | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
                throw "The step as $User didn't finish in $TimeoutSeconds s. Its output:`n$(Get-Content "$DemoRoot\step.log" -Raw -ErrorAction SilentlyContinue)"
            }
            Start-Sleep -Milliseconds 50
        }
    }
    finally {
        Unregister-ScheduledTask -TaskName DemoStep -Confirm:$false
        Remove-Item "$DemoRoot\step.ps1", $secretFile -ErrorAction SilentlyContinue
    }
    $outcome = "$(Get-Content "$DemoRoot\step.done")".Trim()
    if ($outcome -notin '', '0') {
        $reason = if ($outcome -eq 'threw') { 'threw' } else { "ended with exit code $outcome" }
        throw "The step as $User $reason. Its output:`n$(Get-Content "$DemoRoot\step.log" -Raw)"
    }
    Get-Content "$DemoRoot\step.log"
}

function Get-SessionId([string]$User) {
    $line = query user 2>$null | Select-String "^\s*>?$User\s"
    if ($line) { [int](($line.Line.Trim() -split '\s+') | Where-Object { $_ -match '^\d+$' } | Select-Object -First 1) }
}

function Wait-Console([string]$User, [int]$TimeoutSeconds = 30) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (-not (query user 2>$null | Select-String "^\s*>?$User\s+console\s+\d+\s+Active")) {
        if ((Get-Date) -gt $deadline) { throw "$User never reached the screen." }
        Start-Sleep -Milliseconds 100
    }
}

# Waits for $User's desktop after a sign-in.
function Wait-Desktop([string]$User, [int]$TimeoutSeconds = 120) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (-not (Get-Process explorer -IncludeUserName -ErrorAction SilentlyContinue | Where-Object UserName -like "*\$User")) {
        if ((Get-Date) -gt $deadline) { throw "$User's desktop didn't start." }
        Start-Sleep -Milliseconds 250
    }
}

# Puts $User's session on the screen without a hop: SYSTEM may connect any session.
function Connect-Console([string]$User) {
    Invoke-As SYSTEM "tscon $(Get-SessionId $User) /dest:console" | Out-Null
    Wait-Console $User
}

function Exit-Session([string]$User) {
    if ($id = Get-SessionId $User) { logoff $id }
    $deadline = (Get-Date).AddSeconds(60)
    while (Get-SessionId $User) { if ((Get-Date) -gt $deadline) { throw "$User didn't sign out." }; Start-Sleep 1 }
}

# Saves a hop's password the way UserHop's SecretStore does: UTF-16, DPAPI-encrypted by the owner's hop task
# identity (the owner, or SYSTEM for a standard account's task) with entropy naming owner and target. Saving
# it directly skips UserHop's password prompt, which can't be answered from a script.
function Save-Secret([string]$Owner, [string]$Target, [pscredential]$Credential, [switch]$System) {
    $script = @"
`$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security
`$entropy = [Text.Encoding]::UTF8.GetBytes('UserHop/v1/$(Get-Sid $Owner)/$(Get-Sid $Target)')
`$blob = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::Unicode.GetBytes(`$Secret), `$entropy, 'CurrentUser')
`$key = 'HKLM:\SOFTWARE\UserHop\Secrets\$(Get-Sid $Owner)'
# Not New-Item -Force: on an existing key it deletes the owner's other passwords.
if (-not (Test-Path `$key)) { New-Item `$key | Out-Null }
New-ItemProperty `$key -Name '$(Get-Sid $Target)' -Value `$blob -PropertyType Binary -Force | Out-Null
"@
    if ($System) { Invoke-As SYSTEM $script -Secret $Credential | Out-Null }
    else { Invoke-As $Owner $script Highest -Secret $Credential | Out-Null }
}

# A standard account's hop task runs as SYSTEM. An administrator who registers one for another account is
# asked to confirm, which a script can't answer; registered by the account itself while briefly an
# administrator, it's the same task without the question. So $Name must be signed in as an administrator;
# it's a standard account again afterwards.
function Register-StandardTask([string]$Name) {
    Invoke-As $Name "exit (Start-Process '$App' -ArgumentList 'register-task', '$(Get-Sid $Name)', 'system' -Wait -PassThru).ExitCode" Highest | Out-Null
    Remove-LocalGroupMember -SID S-1-5-32-544 -Member $Name
}

# Account pictures the way Windows stores them: a file per size, listed under the account's SID. The
# sign-in screen uses sizes that UserHop's shortcuts don't, so all of them are written.
function Set-AccountPicture([string]$Name, [Drawing.Image]$Picture) {
    $sid = Get-Sid $Name
    $folder = "$env:PUBLIC\AccountPictures\$sid"
    $key = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\$sid"
    New-Item -ItemType Directory -Force $folder | Out-Null
    foreach ($size in 32, 40, 48, 64, 96, 192, 208, 240, 424, 448, 1080) {
        $bitmap = New-Object Drawing.Bitmap($size, $size)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.InterpolationMode = 'HighQualityBicubic'
        $graphics.DrawImage($Picture, 0, 0, $size, $size)
        $graphics.Dispose()
        $bitmap.Save("$folder\Image$size.png", [Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
        Set-RegistryValue $key "Image$size" "$folder\Image$size.png" String
    }
}

function New-LetterPicture([string]$Letter, [int[]]$Rgb) {
    $size = 448
    $bitmap = New-Object Drawing.Bitmap($size, $size)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.TextRenderingHint = 'AntiAliasGridFit'
    $top = [Drawing.Color]::FromArgb($Rgb[0], $Rgb[1], $Rgb[2])
    $bottom = [Drawing.Color]::FromArgb([int]($Rgb[0] * 0.7), [int]($Rgb[1] * 0.7), [int]($Rgb[2] * 0.7))
    $graphics.FillRectangle((New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.Rectangle(0, 0, $size, $size)), $top, $bottom, 90)), 0, 0, $size, $size)
    $format = New-Object Drawing.StringFormat
    $format.Alignment = 'Center'; $format.LineAlignment = 'Center'
    $graphics.DrawString($Letter, (New-Object Drawing.Font('Segoe UI Semibold', ($size * 0.42), [Drawing.FontStyle]::Regular, [Drawing.GraphicsUnit]::Pixel)), [Drawing.Brushes]::White, (New-Object Drawing.RectangleF(0, 0, $size, $size)), $format)
    $graphics.Dispose()
    $bitmap
}

# A white cat face on gray, for when no photo is given.
function New-CatPicture {
    $size = 448
    $bitmap = New-Object Drawing.Bitmap($size, $size)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.Clear([Drawing.Color]::FromArgb(96, 104, 120))
    function Get-Point([double]$x, [double]$y) { New-Object Drawing.PointF(($x * $size), ($y * $size)) }
    $white = [Drawing.Brushes]::White
    $pink = New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(255, 182, 193))
    $dark = New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(40, 40, 48))
    $graphics.FillPolygon($white, [Drawing.PointF[]]@((Get-Point 0.22 0.52), (Get-Point 0.25 0.14), (Get-Point 0.47 0.34)))
    $graphics.FillPolygon($white, [Drawing.PointF[]]@((Get-Point 0.78 0.52), (Get-Point 0.75 0.14), (Get-Point 0.53 0.34)))
    $graphics.FillEllipse($white, ($size * 0.2), ($size * 0.28), ($size * 0.6), ($size * 0.52))
    $graphics.FillPolygon($pink, [Drawing.PointF[]]@((Get-Point 0.27 0.44), (Get-Point 0.28 0.24), (Get-Point 0.41 0.35)))
    $graphics.FillPolygon($pink, [Drawing.PointF[]]@((Get-Point 0.73 0.44), (Get-Point 0.72 0.24), (Get-Point 0.59 0.35)))
    $graphics.FillEllipse($dark, ($size * 0.35), ($size * 0.46), ($size * 0.08), ($size * 0.12))
    $graphics.FillEllipse($dark, ($size * 0.57), ($size * 0.46), ($size * 0.08), ($size * 0.12))
    $graphics.FillPolygon($pink, [Drawing.PointF[]]@((Get-Point 0.46 0.62), (Get-Point 0.54 0.62), (Get-Point 0.5 0.67)))
    $graphics.Dispose()
    $bitmap
}

# For steps that move the pointer, click or press keys.
$InputApi = @'
Add-Type -Namespace Native -Name Input -MemberDefinition @"
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(int flags, int dx, int dy, int data, IntPtr extra);
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, int flags, IntPtr extra);
"@
# Presses and releases a mouse button, given as mouse_event's down and up flags: 2, 4 for the left one,
# 8, 16 for the right one.
function Push([int]$down, [int]$up) {
    [Native.Input]::mouse_event($down, 0, 0, 0, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 70
    [Native.Input]::mouse_event($up, 0, 0, 0, [IntPtr]::Zero)
}
function Click([int]$x, [int]$y) {
    [Native.Input]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 200
    Push 2 4
}
function Press([byte[]]$keys) {
    foreach ($key in $keys) { [Native.Input]::keybd_event($key, 0, 0, [IntPtr]::Zero) }
    [array]::Reverse($keys)
    foreach ($key in $keys) { [Native.Input]::keybd_event($key, 0, 2, [IntPtr]::Zero) }
}
# A taskbar pin's center, by name. UI Automation finds pins, but not desktop icons, and hangs looking for a
# jump list's items, so those are clicked at fixed spots.
function Find-Pin([string]$name) {
    Add-Type -AssemblyName UIAutomationClient
    $element = [Windows.Automation.AutomationElement]
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $taskbar = $element::RootElement.FindFirst('Children', (New-Object Windows.Automation.PropertyCondition($element::ClassNameProperty, 'Shell_TrayWnd')))
        $pin = $taskbar.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition($element::NameProperty, "$name pinned")))
        if ($pin) { $bounds = $pin.Current.BoundingRectangle; return [int]($bounds.X + $bounds.Width / 2), [int]($bounds.Y + $bounds.Height / 2) }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    throw "No '$name' pin."
}
'@

# Switches this session's screen to $Width x $Height.
$SetResolution = @'
param([int]$Width, [int]$Height)
Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
public static class Display {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency, ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettings(ref DEVMODE dm, int flags);
}
"@
$mode = New-Object Display+DEVMODE
$mode.Size = [Runtime.InteropServices.Marshal]::SizeOf([type][Display+DEVMODE])
[Display]::EnumDisplaySettings($null, -1, [ref]$mode) | Out-Null
$mode.PelsWidth = $Width; $mode.PelsHeight = $Height; $mode.Fields = 0x180000
if ([Display]::ChangeDisplaySettings([ref]$mode, 1) -ne 0) { throw "The screen can't show ${Width}x$Height." }
'@

# Restarts this session's Explorer. Without its saved icon positions, it arranges the desktop by name.
$RestartExplorer = @'
$mine = [Diagnostics.Process]::GetCurrentProcess().SessionId
Get-Process explorer | Where-Object SessionId -eq $mine | Stop-Process -Force
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\Shell\Bags\1\Desktop' -Name IconLayouts -ErrorAction SilentlyContinue
# Windows starts the shell again by itself, sometimes only after 20 seconds or more. Starting it here
# instead opens a File Explorer window when Windows does so too.
$deadline = (Get-Date).AddSeconds(60)
while (-not (Get-Process explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $mine)) {
    if ((Get-Date) -gt $deadline) { throw "Windows didn't restart the shell." }
    Start-Sleep 1
}
Start-Sleep 5
'@
