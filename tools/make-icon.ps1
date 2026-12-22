# Draws app.ico (every size from the same shapes). Run: powershell -File tools\make-icon.ps1
param([string]$Out = (Join-Path $PSScriptRoot '..\app.ico'), [string]$Preview = '')
Add-Type -AssemblyName System.Drawing

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath; $d = $r * 2
  $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure(); $p
}
function New-Color([int]$a, [int]$r, [int]$g, [int]$b) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }

function New-Picture([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
  $g.ScaleTransform($size / 256, $size / 256) # everything below is on a 256 grid
  $small = $size -le 24

  # Paper, with an outline so it also shows on a light taskbar
  $paper = New-RoundRect 14 14 164 164 26
  $g.FillPath((New-Object System.Drawing.SolidBrush (New-Color 255 255 253 247)), $paper)
  $g.DrawPath((New-Object System.Drawing.Pen (New-Color 255 51 65 85), $(if ($small) { 16 } else { 10 })), $paper)

  # The see-through reference on top
  $sheet = New-RoundRect 78 78 164 164 26
  $g.FillPath((New-Object System.Drawing.SolidBrush (New-Color 190 46 134 255)), $sheet)
  $g.DrawPath((New-Object System.Drawing.Pen (New-Color 255 20 92 214), $(if ($small) { 16 } else { 10 })), $sheet)

  # The stroke: solid on the paper and still visible through the reference
  if (-not $small) {
    $pen = New-Object System.Drawing.Pen (New-Color 255 255 122 69), 20
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawBezier($pen, 48, 142, 84, 30, 150, 226, 206, 116)
  }
  $g.Dispose(); $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) {
  $b = New-Picture $s; $m = New-Object IO.MemoryStream; $b.Save($m, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); , $m.ToArray()
}
$file = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $file
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $w.Write([byte]($sizes[$i] % 256)); $w.Write([byte]($sizes[$i] % 256)); $w.Write([uint16]0)
  $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
  $offset += $images[$i].Length
}
foreach ($i in $images) { $w.Write([byte[]]$i) }
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out), $file.ToArray())

if ($Preview) {
  # Each size at true pixels on dark and light, and the small ones enlarged
  $p = New-Object System.Drawing.Bitmap 900, 620; $g = [System.Drawing.Graphics]::FromImage($p)
  $g.Clear((New-Color 255 32 32 32)); $g.FillRectangle([System.Drawing.Brushes]::WhiteSmoke, 0, 310, 900, 310)
  $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
  foreach ($row in 0, 310) {
    $x = 20; foreach ($s in 16, 24, 32, 48, 64, 256) { $b = New-Picture $s; $g.DrawImage($b, $x, $row + 20, $s, $s); $x += $s + 20 }
    $x = 520; foreach ($s in 16, 24, 32) { $b = New-Picture $s; $g.DrawImage($b, $x, $row + 100, 112, 112); $x += 122 }
  }
  $p.Save($Preview)
}