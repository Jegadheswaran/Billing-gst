# Draws the program's built-in, neutral pictures: logo.png, emblem.png, splash.png and app.ico in src\Billing.App\Assets.
# A business's own logo is not drawn here: it goes in the "logo" folder of the data folder (see Brand.cs).
param([string]$Out = "$PSScriptRoot\..\src\Billing.App\Assets")
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
function Colour($c) { [Windows.Media.ColorConverter]::ConvertFromString($c) }
function Brush($c) { New-Object Windows.Media.SolidColorBrush (Colour $c) }
$navy = '#011446'; $royal = '#0046C8'; $gold = '#F5C518'
$culture = [Globalization.CultureInfo]::InvariantCulture
function Text($g, $words, $size, $colour, $x, $y, $weight = 'SemiBold') {
  $face = New-Object Windows.Media.Typeface((New-Object Windows.Media.FontFamily('Segoe UI')), 'Normal', $weight, 'Normal')
  $t = New-Object Windows.Media.FormattedText($words, $culture, 'LeftToRight', $face, $size, (Brush $colour), 1.0)
  $g.DrawText($t, (New-Object Windows.Point(($x - $t.Width / 2), $y)))
}
# The mark: a sheet with a folded corner, three lines and a rupee sign, in a square of side $s at ($x, $y).
function Mark($g, [double]$x, [double]$y, [double]$s, $ground) {
  if ($ground) { $g.DrawRoundedRectangle((Brush $ground), $null, (New-Object Windows.Rect($x, $y, $s, $s)), ($s * 0.2), ($s * 0.2)) }
  $w = $s * 0.56; $h = $s * 0.7; $left = $x + ($s - $w) / 2; $top = $y + ($s - $h) / 2; $fold = $w * 0.3
  $sheet = [Windows.Media.Geometry]::Parse(("M{0},{1} L{2},{1} L{3},{4} L{3},{5} L{0},{5} Z" -f $left, $top, ($left + $w - $fold), ($left + $w), ($top + $fold), ($top + $h)))
  $g.DrawGeometry((Brush '#FFFFFF'), $null, $sheet)
  $g.DrawGeometry((Brush '#C9D3E6'), $null, [Windows.Media.Geometry]::Parse(("M{0},{1} L{0},{2} L{3},{2} Z" -f ($left + $w - $fold), $top, ($top + $fold), ($left + $w))))
  $pen = New-Object Windows.Media.Pen((Brush $royal), [Math]::Max(1, $s * 0.045)); $pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'
  foreach ($i in 0..2) { $ly = $top + $h * (0.36 + 0.13 * $i); $g.DrawLine($pen, (New-Object Windows.Point(($left + $w * 0.18), $ly)), (New-Object Windows.Point(($left + $w * (0.82 - 0.22 * $i)), $ly))) }
  if ($s -ge 40) {
    $face = New-Object Windows.Media.Typeface((New-Object Windows.Media.FontFamily('Segoe UI')), 'Normal', 'Bold', 'Normal')
    $r = New-Object Windows.Media.FormattedText([string][char]0x20B9, $culture, 'LeftToRight', $face, ($s * 0.2), (Brush $navy), 1.0)
    $g.DrawEllipse((Brush $gold), $null, (New-Object Windows.Point(($left + $w * 0.78), ($top + $h * 0.84))), ($s * 0.15), ($s * 0.15))
    $g.DrawText($r, (New-Object Windows.Point(($left + $w * 0.78 - $r.Width / 2), ($top + $h * 0.84 - $r.Height / 2))))
  }
}
function Save($visual, [int]$w, [int]$h, $file) {
  $target = New-Object Windows.Media.Imaging.RenderTargetBitmap($w, $h, 96, 96, [Windows.Media.PixelFormats]::Pbgra32); $target.Render($visual)
  $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder; $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($target))
  $memory = New-Object IO.MemoryStream; $encoder.Save($memory)
  if ($file) { [IO.File]::WriteAllBytes($file, $memory.ToArray()) }
  return ,$memory.ToArray()
}
# logo.png: the mark above the name, on a transparent ground (the panels behind it are navy)
$v = New-Object Windows.Media.DrawingVisual; $g = $v.RenderOpen()
Mark $g 122 40 220 $royal
Text $g 'GST Billing' 54 '#FFFFFF' 232 292
Text $g ('Invoices {0} Payments {0} Reports' -f [char]0x00B7) 20 $gold 232 366 'Normal'
$g.Close(); $null = Save $v 464 436 "$Out\logo.png"
# emblem.png: the mark alone, for the narrow menu
$v = New-Object Windows.Media.DrawingVisual; $g = $v.RenderOpen(); Mark $g 4 4 88 $royal; $g.Close(); $null = Save $v 96 96 "$Out\emblem.png"
# splash.png: shown while the program starts
$v = New-Object Windows.Media.DrawingVisual; $g = $v.RenderOpen()
$g.DrawRectangle((Brush $navy), $null, (New-Object Windows.Rect(0, 0, 640, 460)))
$g.DrawLine((New-Object Windows.Media.Pen((Brush $gold), 3)), (New-Object Windows.Point(0, 457)), (New-Object Windows.Point(640, 457)))
Mark $g 230 70 180 $royal
Text $g 'GST Billing' 46 '#FFFFFF' 320 280
Text $g ('Starting' + [char]0x2026) 18 '#AEB6C4' 320 352 'Normal'
$g.Close(); $null = Save $v 640 460 "$Out\splash.png"
# app.ico: PNG images in an icon file, one for each size Windows asks for
$sizes = 16, 24, 32, 48, 64, 256
$images = foreach ($s in $sizes) { $v = New-Object Windows.Media.DrawingVisual; $g = $v.RenderOpen(); Mark $g 0 0 $s $navy; $g.Close(); ,(Save $v $s $s $null) }
$file = New-Object IO.BinaryWriter([IO.File]::Create("$Out\app.ico"))
$file.Write([uint16]0); $file.Write([uint16]1); $file.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $side = if ($s -ge 256) { 0 } else { $s }
  $file.Write([byte]$side); $file.Write([byte]$side); $file.Write([byte]0); $file.Write([byte]0)
  $file.Write([uint16]1); $file.Write([uint16]32); $file.Write([uint32]$images[$i].Length); $file.Write([uint32]$offset); $offset += $images[$i].Length
}
foreach ($bytes in $images) { $file.Write($bytes) }
$file.Close()
"Drew logo.png, emblem.png, splash.png and app.ico in $Out"
