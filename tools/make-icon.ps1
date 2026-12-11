# Прави иконата и логото на MaxaWipe: стилът и цветовете на MaxaBlock / MaxaVault
# (тъмносин #0F2A4A, зелен щит #22C55E, бяло „M“), но във формата на КОШЧЕ (решение на Оги, 28.11.2026).
# Фонът е прозрачен. Мрежа 88×88 като при MaxaBlock.
# Резултат: src\MaxaWipe.App\Assets\maxawipe.ico (16–256 px) и logo.png (256 px).
# Пуска се с Windows PowerShell (ползва вградения WPF – нищо не се инсталира).
param([string]$OutDir = (Join-Path $PSScriptRoot "..\src\MaxaWipe.App\Assets"))
Add-Type -AssemblyName PresentationCore, WindowsBase
New-Item -ItemType Directory -Force $OutDir | Out-Null

function Render([int]$size) {
  $dv = New-Object System.Windows.Media.DrawingVisual
  $dc = $dv.RenderOpen()
  $s = $size / 88.0
  $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform($s, $s)))
  $blue = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.Color]::FromRgb(0x0F, 0x2A, 0x4A))
  $green = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.Color]::FromRgb(0x22, 0xC5, 0x5E))

  # Дръжка на капака (дъга).
  $hpen = New-Object System.Windows.Media.Pen ($blue), 6
  $hpen.StartLineCap = 'Round'; $hpen.EndLineCap = 'Round'
  $dc.DrawGeometry($null, $hpen, [System.Windows.Media.Geometry]::Parse("M34,17 L34,11 Q34,8 37,8 L51,8 Q54,8 54,11 L54,17"))
  # Капак.
  $dc.DrawRoundedRectangle($blue, $null, (New-Object System.Windows.Rect(10, 15, 68, 11)), 4, 4)
  # Тяло (стеснява се надолу).
  $dc.DrawGeometry($blue, $null, [System.Windows.Media.Geometry]::Parse("M16,30 L72,30 L66,79 Q65.5,84 60,84 L28,84 Q22.5,84 22,79 Z"))
  # Зелен щит върху тялото.
  $dc.DrawGeometry($green, $null, [System.Windows.Media.Geometry]::Parse("M44,36 L61,42 L61,55 C61,66 53,73 44,78 C35,73 27,66 27,55 L27,42 Z"))
  # Бяло „M“.
  $pen = New-Object System.Windows.Media.Pen ([System.Windows.Media.Brushes]::White), 4
  $pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'; $pen.LineJoin = 'Round'
  $dc.DrawGeometry($null, $pen, [System.Windows.Media.Geometry]::Parse("M36,64 L36,49 L44,58 L52,49 L52,64"))

  $dc.Pop(); $dc.Close()
  $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
  $rtb.Render($dv)
  $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
  $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))
  $ms = New-Object System.IO.MemoryStream
  $enc.Save($ms)
  return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @{}
foreach ($sz in $sizes) { $pngs[$sz] = Render $sz }
[IO.File]::WriteAllBytes((Join-Path $OutDir "logo.png"), $pngs[256])

# ICO с PNG вътре (поддържа се от Windows Vista нататък).
$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($sz in $sizes) {
  $d = $pngs[$sz]
  $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz }))); $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
  $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
  $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
  $offset += $d.Length
}
foreach ($sz in $sizes) { $bw.Write($pngs[$sz]) }
$bw.Flush()
[IO.File]::WriteAllBytes((Join-Path $OutDir "maxawipe.ico"), $ms.ToArray())
"Готово: " + ((Get-ChildItem $OutDir | ForEach-Object { "$($_.Name) ($($_.Length) байта)" }) -join ', ')
