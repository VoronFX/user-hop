# Turns a recording from Record-Demo.ps1 into README's animated WebP. Draws a pointer where the real one
# was (Hyper-V's screen capture leaves it out) and a ripple at each click, and shortens each wait for the
# next step to $Pause on the new desktop. Everything from a click to the next desktop keeps its real speed;
# sign-ins show at $FadeFps, which halves their share of the file. Switches between signed-in desktops keep
# every frame, since their dark frames last only 40-80 ms. Needs ffmpeg in Path.
param(
    [string]$In = (Join-Path $PSScriptRoot '..\..\artifacts\demo'),
    [string]$Out = (Join-Path $PSScriptRoot '..\images\switching.webp'),
    [int]$Quality = 80,
    [int]$Fps = 25,
    [double]$LeadIn = 0.6,     # before the pointer first moves
    [double]$Approach = 0.5,   # the pointer's travel to each target
    [double]$Pause = 0.6,      # on each desktop after a switch, before the pointer moves again
    [double]$Tail = 0.6,       # after the last click
    [double]$FadeFps = 8)      # during a sign-in: fades, lock and sign-in screens

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
# .NET resolves relative paths against the process's folder, not PowerShell's.
$In = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($In)
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)

$meta = Get-Content "$In\meta.json" -Raw | ConvertFrom-Json
$width, $height = $meta.Size
$offset = ($meta.Before.Offset + $meta.After.Offset) / 2
$frames = Get-Content "$In\frames.txt" | ForEach-Object { $n, $t = $_ -split '\|'; [pscustomobject]@{ N = [int]$n; T = [long]$t / 1e7 } }
$moves = @(); $clicks = @()
foreach ($line in Get-Content "$In\events.txt") {
    $step, $kind, $ticks, $x, $y = $line -split '\|'
    $pointerEvent = [pscustomobject]@{ Step = $step; Kind = $kind; T = ([long]$ticks - $offset) / 1e7; P = [double[]]@($x, $y) }
    if ($kind -eq 'move') { $moves += $pointerEvent } else { $clicks += $pointerEvent }
}
# Each step's last click switches. The deselect click only clears the desktop's selection, so the last
# frame matches the first; it gets no ripple.
$hopClicks = @($clicks | Where-Object Kind -ne 'deselect' | Group-Object Step | ForEach-Object { $_.Group[-1] } | Sort-Object T)

$bitmap = New-Object Drawing.Bitmap($width, $height, [Drawing.Imaging.PixelFormat]::Format16bppRgb565)
function Read-Frame($frame) {
    $bytes = [IO.File]::ReadAllBytes(('{0}\frames\{1:D4}.raw' -f $In, $frame.N))
    $data = $bitmap.LockBits((New-Object Drawing.Rectangle(0, 0, $width, $height)), 'WriteOnly', $bitmap.PixelFormat)
    [Runtime.InteropServices.Marshal]::Copy($bytes, 0, $data.Scan0, $width * $height * 2)
    $bitmap.UnlockBits($data)
}
# When the screen leaves the desktop after a click, recognized by its light taskbar, and when the next
# desktop is up: the first frame with a light taskbar again.
function Find-Desktop([double]$after) {
    $left = $null
    foreach ($frame in $frames | Where-Object T -gt $after) {
        Read-Frame $frame
        $desktop = $bitmap.GetPixel(60, $height - 10).GetBrightness() -gt 0.8
        if (-not $desktop) { if ($null -eq $left) { $left = $frame.T } }
        elseif ($null -ne $left) { return [pscustomobject]@{ Left = $left; Arrived = $frame.T } }
    }
    throw "No desktop after $after s."
}

# The pointer starts at $meta.Rest, then arrives at each target when the real one did and stays there.
$path = @(@{ T = $moves[0].T - $Approach; P = [double[]]$meta.Rest })
foreach ($move in $moves) {
    $path += @{ T = $move.T - $Approach; P = $path[-1].P }
    $path += @{ T = $move.T; P = $move.P }
}
function Get-Pointer([double]$t) {
    if ($t -le $path[0].T) { return $path[0].P }
    for ($i = 1; $i -lt $path.Count; $i++) {
        if ($t -le $path[$i].T) {
            $a = $path[$i - 1]; $b = $path[$i]
            if ($b.T -le $a.T) { return $b.P }
            $u = ($t - $a.T) / ($b.T - $a.T)
            $eased = if ($u -lt 0.5) { 4 * $u * $u * $u } else { 1 - [Math]::Pow(-2 * $u + 2, 3) / 2 }
            return @(($a.P[0] + ($b.P[0] - $a.P[0]) * $eased), ($a.P[1] + ($b.P[1] - $a.P[1]) * $eased))
        }
    }
    $path[-1].P
}

$cuts = @(); $signIns = @()
foreach ($hopClick in $hopClicks) {
    $switch = Find-Desktop $hopClick.T
    $desktop = $switch.Arrived
    if ($desktop - $switch.Left -gt 1) { $signIns += [pscustomobject]@{ From = $switch.Left; To = $desktop + 0.3 } }
    $next = $moves | Where-Object T -gt $hopClick.T | Select-Object -First 1
    if ($next -and $next.T - $Approach -gt $desktop + $Pause) { $cuts += [pscustomobject]@{ From = $desktop + $Pause; Length = $next.T - $Approach - $desktop - $Pause } }
}
$start = $moves[0].T - $Approach - $LeadIn
$end = [Math]::Max((Find-Desktop $hopClicks[-1].T).Arrived, ($moves + $clicks | Measure-Object T -Maximum).Maximum) + $Tail
if ($start -lt $frames[0].T -or $end -gt $frames[-1].T) { throw "The recording doesn't cover the animation." }
$cutTotal = ($cuts | Measure-Object Length -Sum).Sum

$arrow = [Drawing.PointF[]]@(
    (New-Object Drawing.PointF(0, 0)), (New-Object Drawing.PointF(0, 17)), (New-Object Drawing.PointF(4.2, 13)),
    (New-Object Drawing.PointF(7.2, 19.6)), (New-Object Drawing.PointF(9.8, 18.4)), (New-Object Drawing.PointF(6.9, 12)),
    (New-Object Drawing.PointF(12.3, 12)))
$outline = New-Object Drawing.Pen([Drawing.Color]::Black, 1.2)
$outline.LineJoin = 'Round'
$ripples = foreach ($click in $clicks | Where-Object Kind -ne 'deselect') {
    $click
    if ($click.Kind -eq 'double') { [pscustomobject]@{ T = $click.T + 0.13; P = $click.P } }
}

Remove-Item -Recurse -Force "$In\png" -ErrorAction SilentlyContinue
New-Item -ItemType Directory "$In\png" | Out-Null
$count = [int][Math]::Floor(($end - $start - $cutTotal) * $Fps)
$j = 0
for ($k = 0; $k -lt $count; $k++) {
    $t = $start + $k / $Fps
    foreach ($cut in $cuts) { if ($t -ge $cut.From) { $t += $cut.Length } }
    $screenTime = $t
    foreach ($signIn in $signIns) {
        if ($t -gt $signIn.From -and $t -lt $signIn.To) { $screenTime = $signIn.From + [Math]::Floor(($t - $signIn.From) * $FadeFps) / $FadeFps }
    }
    while ($j + 1 -lt $frames.Count -and $frames[$j + 1].T -le $screenTime) { $j++ }
    Read-Frame $frames[$j]
    $frame = New-Object Drawing.Bitmap($width, $height, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [Drawing.Graphics]::FromImage($frame)
    $g.DrawImage($bitmap, 0, 0, $width, $height)
    $g.SmoothingMode = 'AntiAlias'
    $p = Get-Pointer $t
    foreach ($ripple in $ripples) {
        $age = $t - $ripple.T
        if ($age -ge 0 -and $age -lt 0.4) {
            $radius = 8 + 24 * ($age / 0.4)
            $ring = New-Object Drawing.Pen([Drawing.Color]::FromArgb([int](200 * (1 - $age / 0.4)), 255, 255, 255), 3)
            $g.DrawEllipse($ring, [float]($ripple.P[0] - $radius), [float]($ripple.P[1] - $radius), [float](2 * $radius), [float](2 * $radius))
            $ring.Dispose()
        }
    }
    $g.TranslateTransform([float]$p[0], [float]$p[1])
    $g.FillPolygon([Drawing.Brushes]::White, $arrow)
    $g.DrawPolygon($outline, $arrow)
    $g.Dispose()
    $frame.Save(('{0}\png\{1:D4}.png' -f $In, $k), [Drawing.Imaging.ImageFormat]::Png)
    $frame.Dispose()
}

# libwebp_anim stores a repeated frame once, with a longer duration.
ffmpeg -hide_banner -loglevel error -y -framerate $Fps -i "$In\png\%04d.png" -c:v libwebp_anim -lossless 0 -quality $Quality -loop 0 $Out
if ($LASTEXITCODE) { throw 'ffmpeg failed.' }
'{0:N1} s, {1:N0} KB: {2}' -f ($count / $Fps), ((Get-Item $Out).Length / 1KB), (Resolve-Path $Out)
