# Draws the UserHop app icon (two people and a hop arrow) at each size and writes src/UserHop/UserHop.ico.
param([string]$Out = (Join-Path $PSScriptRoot "..\src\UserHop\UserHop.ico"))
Add-Type -AssemblyName System.Drawing
function Draw-Icon([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([System.Drawing.Color]::Transparent)
  $s = $size / 256.0
  $rect = New-Object System.Drawing.RectangleF (8*$s), (8*$s), (240*$s), (240*$s)
  $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 59, 130, 246)), ([System.Drawing.Color]::FromArgb(255, 29, 78, 216)), 90.0
  $g.FillEllipse($brush, $rect)
  function Person($cx, $cy, $color) {
    $b = New-Object System.Drawing.SolidBrush $color
    $g.FillEllipse($b, ($cx - 26)*$s, ($cy - 62)*$s, 52*$s, 52*$s)
    $g.FillPie($b, ($cx - 46)*$s, ($cy - 4)*$s, 92*$s, 92*$s, 180, 180)
    $b.Dispose()
  }
  Person 98 150 ([System.Drawing.Color]::FromArgb(150, 255, 255, 255))
  Person 158 166 ([System.Drawing.Color]::White)
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([Math]::Max(1.5, 13*$s))
  $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
  $g.DrawArc($pen, 74*$s, 36*$s, 104*$s, 70*$s, 200, 125)
  $tip = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
  $pts = @((New-Object System.Drawing.PointF (184*$s), (60*$s)), (New-Object System.Drawing.PointF (152*$s), (52*$s)), (New-Object System.Drawing.PointF (176*$s), (84*$s)))
  $g.FillPolygon($tip, [System.Drawing.PointF[]]$pts)
  $g.Dispose(); return $bmp
}
$sizes = 16, 24, 32, 48, 64, 256
$pngs = foreach ($size in $sizes) { $bmp = Draw-Icon $size; $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose(); ,$ms.ToArray() }
$fs = [IO.File]::Create($Out); $w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) { $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }; $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length }
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"wrote $Out ($((Get-Item $Out).Length) bytes)"
