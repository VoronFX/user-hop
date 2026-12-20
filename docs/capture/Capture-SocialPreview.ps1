# Makes the repository's social preview (GitHub: Settings > Social preview) in the checkpoint
# New-DemoCheckpoint.ps1 built: Home's pinned UserHop jump list with "Switch to Cat" highlighted, next to
# the app's name and description. Home drops its Kids hop, so the list and the taskbar show Work and Cat,
# gets Windows' default wallpaper, and shows its 800x600 screen at 200%, so the card needs no upscaling.
# The jump list opens for real; this PC draws only the pointer, which Windows leaves out of screenshots.
# Takes about a minute. With -SkipCapture, it only composes the card again from the last capture.
param(
    [string]$VmName,
    # Home's credential: the administrator's password, with the account's new name.
    [pscredential]$HomeAccount,
    [string]$Checkpoint = 'UserHop demo',
    [string]$Out = (Join-Path $PSScriptRoot '..\images\social-preview.png'),
    [string]$Work = (Join-Path $PSScriptRoot '..\..\artifacts\social'),
    # From the UserHop pin's center to a spot on "Switch to Cat", right of its text, at 200%.
    [int[]]$HoverOffset = @(73, -307),
    [switch]$SkipCapture,
    # Leaves the VM running if the capture fails, to look at what went wrong.
    [switch]$KeepRunning)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
# .NET resolves relative paths against the process's folder, not PowerShell's.
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
$Work = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Work)

# Sets this session's display to $Percent scaling at once, the way Settings does, through the display
# configuration API's undocumented DPI scale requests.
$SetScale = @'
param([int]$Percent)
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class DpiScale {
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] pathInfo, ref uint modes, byte[] modeInfo, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(int[] packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(int[] packet);
    // A request for the first active display's source: type, size, adapter LUID and source id.
    static int[] Request(int type, int words) {
        uint paths, modes;
        GetDisplayConfigBufferSizes(2, out paths, out modes);
        var pathInfo = new byte[paths * 72];
        var modeInfo = new byte[modes * 64];
        if (QueryDisplayConfig(2, ref paths, pathInfo, ref modes, modeInfo, IntPtr.Zero) != 0) throw new Exception("QueryDisplayConfig failed.");
        var packet = new int[words];
        packet[0] = type; packet[1] = words * 4;
        for (int i = 0; i < 3; i++) packet[2 + i] = BitConverter.ToInt32(pathInfo, 4 * i);
        return packet;
    }
    // Steps from the recommended scale: the lowest one possible, then the current one.
    public static int[] Get() {
        var packet = Request(-3, 8);
        if (DisplayConfigGetDeviceInfo(packet) != 0) throw new Exception("Can't read the display's scale.");
        return new[] { packet[5], packet[6] };
    }
    public static void Set(int step) {
        var packet = Request(-4, 6);
        packet[5] = step;
        if (DisplayConfigSetDeviceInfo(packet) != 0) throw new Exception("Can't set the display's scale.");
    }
}
"@
$steps = 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500
$lowest = [DpiScale]::Get()[0]
[DpiScale]::Set([array]::IndexOf($steps, $Percent) + $lowest)
if ([DpiScale]::Get()[1] - $lowest -ne [array]::IndexOf($steps, $Percent)) { throw "The display didn't switch to $Percent%." }
'@

if (-not $SkipCapture) {
    if (-not ($VmName -and $HomeAccount)) { throw 'A capture needs -VmName and -HomeAccount.' }
    New-Item -ItemType Directory -Force $Work | Out-Null
    Restore-VMSnapshot -VMName $VmName -Name $Checkpoint -Confirm:$false
    if ((Get-VM $VmName).State -ne 'Running') { Start-VM $VmName }
    $captured = $false
    try {
        $deadline = (Get-Date).AddMinutes(2)
        while ($true) {
            try { $session = New-PSSession -VMName $VmName -Credential $HomeAccount; break } catch { if ((Get-Date) -gt $deadline) { throw }; Start-Sleep 2 }
        }
        Copy-Item -ToSession $session -Path (Join-Path $PSScriptRoot 'Guest.ps1') -Destination C:\Demo\Guest.ps1 -Force
        $pin = Invoke-Command -Session $session -ArgumentList $SetScale, $HoverOffset {
            param($setScale, $hoverOffset)
            . ([scriptblock]::Create((Get-Content C:\Demo\Guest.ps1 -Raw)))
            $wallpaper = 'C:\Windows\Web\Wallpaper\Windows\img0.jpg'
            Invoke-As Home "& '$App' remove Kids" | Out-Null
            Set-TaskbarPins Home Work, Cat
            Use-UserHive Home { param($hive) Set-RegistryValue "$hive\Software\Microsoft\Windows\CurrentVersion\Policies\System" Wallpaper $wallpaper String }
            Invoke-As Home "& { $SetResolution } 1600 1200" | Out-Null
            Invoke-As Home "& { $setScale } 200" | Out-Null
            Invoke-As Home $RestartExplorer -TimeoutSeconds 90 | Out-Null
            # Explorer leaves the drawn wallpaper alone when it restarts.
            Invoke-As Home @"
Add-Type -Namespace Native -Name Wallpaper -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SystemParametersInfo(int action, int param, string value, int flags);'
if (-not [Native.Wallpaper]::SystemParametersInfo(20, 0, '$wallpaper', 3)) { throw "The wallpaper didn't change." }
"@ | Out-Null
            # A restarted Explorer draws a keyboard focus outline in the first jump list it opens, so the list
            # opens once before the capture. A list item shows its tooltip about 0.4 s into a hover, and at
            # once if it showed one last time, so that open hovers nothing and the capture follows the hover.
            # SetCursorPos alone doesn't highlight the item under the pointer; a real move does.
            Invoke-As Home @"
Add-Type -Namespace Native -Name Dpi -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
[Native.Dpi]::SetProcessDPIAware() | Out-Null
$InputApi
`$x, `$y = Find-Pin UserHop
function Open-JumpList {
    [Native.Input]::SetCursorPos(`$x, `$y) | Out-Null
    Start-Sleep -Milliseconds 300
    Push 8 16
    Start-Sleep -Milliseconds 1500
}
Open-JumpList
[Native.Input]::SetCursorPos(1300, 300) | Out-Null
Start-Sleep 1
Click 1300 300
Start-Sleep 6
Open-JumpList
[Native.Input]::SetCursorPos(`$x + $($hoverOffset[0]) - 1, `$y + $($hoverOffset[1])) | Out-Null
Start-Sleep -Milliseconds 200
[Native.Input]::mouse_event(1, 1, 0, 0, [IntPtr]::Zero)
Start-Sleep -Milliseconds 100
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
`$bounds = [Windows.Forms.Screen]::PrimaryScreen.Bounds
`$screen = New-Object Drawing.Bitmap(`$bounds.Width, `$bounds.Height, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
`$graphics = [Drawing.Graphics]::FromImage(`$screen)
`$graphics.CopyFromScreen(0, 0, 0, 0, `$screen.Size)
`$graphics.Dispose()
`$screen.Save('$DemoRoot\screen.png', [Drawing.Imaging.ImageFormat]::Png)
"`$x,`$y"
"@ -TimeoutSeconds 60
        }
        Copy-Item -FromSession $session -Path C:\Demo\screen.png -Destination "$Work\screen.png" -Force
        @{ Pin = [int[]]("$(@($pin)[-1])".Trim() -split ',') } | ConvertTo-Json | Set-Content "$Work\screen.json"
        $captured = $true
    }
    finally {
        if ($session) { Remove-PSSession $session }
        if ($captured -or -not $KeepRunning) { Stop-VM $VmName -TurnOff -Force }
    }
}

# GitHub's template for the card asks for everything that matters at least this far from its edges.
$width, $height, $margin = 1280, 640, 80
$shotSize = New-Object Drawing.Size(660, 480)
$pin = (Get-Content "$Work\screen.json" -Raw | ConvertFrom-Json).Pin
$screen = [Drawing.Bitmap]::FromFile("$Work\screen.png")
$shot = New-Object Drawing.Bitmap($shotSize.Width, $shotSize.Height, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [Drawing.Graphics]::FromImage($shot)
# The list opens centered over the pin, and the crop keeps the taskbar along its bottom.
$crop = New-Object Drawing.Rectangle(($pin[0] - [int]($shotSize.Width / 2)), ($screen.Height - $shotSize.Height), $shotSize.Width, $shotSize.Height)
$g.DrawImage($screen, (New-Object Drawing.Rectangle(0, 0, $shotSize.Width, $shotSize.Height)), $crop, [Drawing.GraphicsUnit]::Pixel)
$screen.Dispose()
$g.SmoothingMode = 'AntiAlias'
$g.TranslateTransform([float]($pin[0] + $HoverOffset[0] - $crop.X), [float]($pin[1] + $HoverOffset[1] - $crop.Y))
$g.ScaleTransform(2, 2)
$arrow = [Drawing.PointF[]]@(
    (New-Object Drawing.PointF(0, 0)), (New-Object Drawing.PointF(0, 17)), (New-Object Drawing.PointF(4.2, 13)),
    (New-Object Drawing.PointF(7.2, 19.6)), (New-Object Drawing.PointF(9.8, 18.4)), (New-Object Drawing.PointF(6.9, 12)),
    (New-Object Drawing.PointF(12.3, 12)))
$outline = New-Object Drawing.Pen([Drawing.Color]::Black, 1.2)
$outline.LineJoin = 'Round'
$g.FillPolygon([Drawing.Brushes]::White, $arrow)
$g.DrawPolygon($outline, $arrow)
$g.Dispose()

function New-RoundedRectangle([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $y, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($x + $w - 2 * $r, $y, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($x + $w - 2 * $r, $y + $h - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($x, $y + $h - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $path
}

$card = New-Object Drawing.Bitmap($width, $height, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
$g = [Drawing.Graphics]::FromImage($card)
$g.Clear([Drawing.Color]::FromArgb(243, 243, 243))
$g.SmoothingMode = 'AntiAlias'
$g.InterpolationMode = 'HighQualityBicubic'
$x, $y = ($width - $margin - $shotSize.Width), $margin
# A soft shadow: the screenshot's shape drawn at a sixteenth of the size and scaled back up, which blurs it.
$scale = 16
$shadow = New-Object Drawing.Bitmap([int]($width / $scale), [int]($height / $scale))
$sg = [Drawing.Graphics]::FromImage($shadow)
$sg.SmoothingMode = 'AntiAlias'
$sg.FillPath((New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(50, 0, 0, 0))), (New-RoundedRectangle ($x / $scale) (($y + 8) / $scale) ($shotSize.Width / $scale) ($shotSize.Height / $scale) (20 / $scale)))
$sg.Dispose()
$g.DrawImage($shadow, 0, 0, $width, $height)
# Clamped, or the antialiased bottom edge picks up the wallpaper from the top row.
$brush = New-Object Drawing.TextureBrush($shot, [Drawing.Drawing2D.WrapMode]::Clamp)
$brush.TranslateTransform($x, $y)
$g.FillPath($brush, (New-RoundedRectangle $x $y $shotSize.Width $shotSize.Height 20))

# The icon's 256 px image is a PNG inside the .ico, which .NET Framework's Icon can't read: an entry's
# width byte is 0 for 256, and its size and offset follow at bytes 8 and 12.
$ico = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot '..\..\src\UserHop\UserHop.ico'))
$entry = 6 + 16 * @(0..([BitConverter]::ToUInt16($ico, 4) - 1) | Where-Object { $ico[6 + 16 * $_] -eq 0 })[0]
$png = New-Object IO.MemoryStream($ico, [BitConverter]::ToInt32($ico, $entry + 12), [BitConverter]::ToInt32($ico, $entry + 8))
$g.DrawImage([Drawing.Image]::FromStream($png), $margin, 102, 104, 104)
$g.TextRenderingHint = 'AntiAlias'
$format = [Drawing.StringFormat]::GenericTypographic
$g.DrawString('UserHop', (New-Object Drawing.Font('Segoe UI', 84, [Drawing.FontStyle]::Bold, [Drawing.GraphicsUnit]::Pixel)), (New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(28, 28, 28))), ($margin - 4), 216, $format)
$body = New-Object Drawing.Font('Segoe UI', 38, [Drawing.FontStyle]::Regular, [Drawing.GraphicsUnit]::Pixel)
$lines = 'One-click switch', 'between Windows', 'user accounts,', 'no password prompt.'
for ($i = 0; $i -lt $lines.Count; $i++) {
    $g.DrawString($lines[$i], $body, (New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(70, 70, 70))), $margin, (344 + 48 * $i), $format)
}
$g.Dispose()
$card.Save($Out, [Drawing.Imaging.ImageFormat]::Png)
'{0:N0} KB: {1}' -f ((Get-Item $Out).Length / 1KB), $Out
