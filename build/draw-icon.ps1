# Draws the UserHop app icon and writes src/UserHop/UserHop.ico: two people, the front one cut out of
# the back one, and an amber swoosh hopping from one to the other. No backplate, as Windows' icon
# guidelines prefer, and scaled to fill each size.
param([string]$Out = (Join-Path $PSScriptRoot "..\src\UserHop\UserHop.ico"))
Add-Type -AssemblyName System.Drawing
$C = [System.Drawing.Color]

function New-PersonPath([float]$cx, [float]$cy) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $p.FillMode = 'Winding'
  $p.AddEllipse($cx - 26, $cy - 62, 52, 52)
  $p.AddPie($cx - 46, $cy - 4, 92, 92, 180, 180)
  return $p
}

# Follows a cubic Bezier from a point to a full-width body, ending in an arrowhead.
function New-SwooshPath($p0, $p1, $p2, $p3, [double]$halfWidth) {
  $outer = New-Object System.Collections.Generic.List[System.Drawing.PointF]
  $inner = New-Object System.Collections.Generic.List[System.Drawing.PointF]
  $steps = 48
  for ($i = 0; $i -le $steps; $i++) {
    $t = $i / $steps; $u = 1 - $t
    $x = $u*$u*$u*$p0[0] + 3*$u*$u*$t*$p1[0] + 3*$u*$t*$t*$p2[0] + $t*$t*$t*$p3[0]
    $y = $u*$u*$u*$p0[1] + 3*$u*$u*$t*$p1[1] + 3*$u*$t*$t*$p2[1] + $t*$t*$t*$p3[1]
    $dx = 3*$u*$u*($p1[0]-$p0[0]) + 6*$u*$t*($p2[0]-$p1[0]) + 3*$t*$t*($p3[0]-$p2[0])
    $dy = 3*$u*$u*($p1[1]-$p0[1]) + 6*$u*$t*($p2[1]-$p1[1]) + 3*$t*$t*($p3[1]-$p2[1])
    $length = [Math]::Sqrt($dx*$dx + $dy*$dy); $tx = $dx / $length; $ty = $dy / $length
    $w = 1.2 + ($halfWidth - 1.2) * [Math]::Pow($t, 0.7)
    $outer.Add((New-Object System.Drawing.PointF ([float]($x - $ty*$w)), ([float]($y + $tx*$w))))
    $inner.Add((New-Object System.Drawing.PointF ([float]($x + $ty*$w)), ([float]($y - $tx*$w))))
  }
  $headLength = $halfWidth * 3.4; $headHalf = $halfWidth * 2.6
  $points = New-Object System.Collections.Generic.List[System.Drawing.PointF]
  $points.AddRange($outer)
  $points.Add((New-Object System.Drawing.PointF ([float]($x - $ty*$headHalf)), ([float]($y + $tx*$headHalf))))
  $points.Add((New-Object System.Drawing.PointF ([float]($x + $tx*$headLength)), ([float]($y + $ty*$headLength))))
  $points.Add((New-Object System.Drawing.PointF ([float]($x + $ty*$headHalf)), ([float]($y - $tx*$headHalf))))
  for ($i = $inner.Count - 1; $i -ge 0; $i--) { $points.Add($inner[$i]) }
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddPolygon($points.ToArray())
  return $path
}

function New-IconBitmap([int]$size) {
  $front = New-PersonPath 160 176
  $back = New-PersonPath 98 160
  $swoosh = New-SwooshPath (76, 90) (94, 50) (150, 42) (176, 82) 9.5

  $bounds = [System.Drawing.RectangleF]::Union([System.Drawing.RectangleF]::Union($front.GetBounds(), $back.GetBounds()), $swoosh.GetBounds())
  $margin = 10
  $scale = [Math]::Min((256 - 2*$margin) / $bounds.Width, (256 - 2*$margin) / $bounds.Height) * $size / 256
  $fit = New-Object System.Drawing.Drawing2D.Matrix
  $fit.Translate($size / 2, $size / 2)
  $fit.Scale($scale, $scale)
  $fit.Translate(-($bounds.X + $bounds.Width / 2), -($bounds.Y + $bounds.Height / 2))
  foreach ($path in $front, $back, $swoosh) { $path.Transform($fit) }

  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
  $g.Clear($C::Transparent)

  $cut = $front.Clone()
  $cut.Widen((New-Object System.Drawing.Pen $C::Black, ([float](20 * $scale))))
  $region = New-Object System.Drawing.Region $front
  $region.Union($cut)
  $g.ExcludeClip($region)
  $g.FillPath((New-Object System.Drawing.SolidBrush ($C::FromArgb(147, 197, 253))), $back)
  $g.ResetClip()
  $g.FillPath((New-Object System.Drawing.Drawing2D.LinearGradientBrush $front.GetBounds(), ($C::FromArgb(59, 130, 246)), ($C::FromArgb(30, 64, 175)), 90.0), $front)
  $g.FillPath((New-Object System.Drawing.SolidBrush ($C::FromArgb(245, 158, 11))), $swoosh)
  $g.Dispose()
  return $bmp
}

# The sizes Windows asks for at common scale factors, so it rarely has to scale.
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 256
$pngs = foreach ($size in $sizes) {
  $bmp = New-IconBitmap $size
  $stream = New-Object System.IO.MemoryStream
  $bmp.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  , $stream.ToArray()
}

$file = [IO.File]::Create($Out); $w = New-Object System.IO.BinaryWriter $file
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $w.Write($png) }
$w.Close()
"wrote $Out ($((Get-Item $Out).Length) bytes)"
