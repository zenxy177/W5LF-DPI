# w5lf.ico dosyasını paneldeki kurt çiziminden üretir:  powershell -STA -File assets\simge.ps1
Add-Type -AssemblyName PresentationFramework
[xml]$doc = [IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot) 'src\Panel.xaml'), [Text.Encoding]::UTF8)
$node = $doc.SelectSingleNode("//*[@*[local-name()='Name']='Wolf']")
$moon = $node.SelectSingleNode("*[@*[local-name()='Name']='Moon']"); [void]$node.RemoveChild($moon)
# Küçük boyutlarda ayrıntı çamurlaşır: kürk açılır, göz çizgisi ve gözbebeği kalkar.
$small = $node.OuterXml -replace '#4A5A94', '#8796CC' -replace '#3A4880', '#7181BE' -replace '#2A3564', '#46558F' -replace '#8796CC" Data="M120,104', '#B4C0E8" Data="M120,104' `
    -replace 'Stroke="#131A30" StrokeThickness="4"', 'Stroke="#FFC24B" StrokeThickness="7"' -replace '<Ellipse[^>]*Width="9"[^>]*/>', ''
$full = New-Object Windows.Size 240, 240
$pngs = foreach ($s in 16, 20, 24, 32, 48, 64, 256) {
    $wolf = [Windows.Markup.XamlReader]::Parse($(if ($s -le 24) { $small } else { $node.OuterXml }))
    $wolf.Measure($full); $wolf.Arrange((New-Object Windows.Rect $full)); $wolf.UpdateLayout()
    $brush = New-Object Windows.Media.VisualBrush $wolf
    $brush.ViewboxUnits = 'Absolute'; $brush.Viewbox = New-Object Windows.Rect 4, 2, 232, 236
    [Windows.Media.RenderOptions]::SetBitmapScalingMode($brush, 'HighQuality')
    $v = New-Object Windows.Media.DrawingVisual; $c = $v.RenderOpen()
    $c.DrawRectangle($brush, $null, (New-Object Windows.Rect 0, 0, $s, $s)); $c.Close()
    $b = New-Object Windows.Media.Imaging.RenderTargetBitmap $s, $s, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($v)
    $e = New-Object Windows.Media.Imaging.PngBitmapEncoder; $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
    $m = New-Object IO.MemoryStream; $e.Save($m); , @($s, $m.ToArray())
}
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$at = 6 + 16 * $pngs.Count
foreach ($x in $pngs) { $d = [byte]($x[0] % 256); $w.Write($d); $w.Write($d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$x[1].Length); $w.Write([uint32]$at); $at += $x[1].Length }
foreach ($x in $pngs) { $w.Write([byte[]]$x[1]) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'w5lf.ico'), $o.ToArray())
