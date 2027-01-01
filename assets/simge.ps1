# w5lf.ico dosyasını üretir (kurt gözü).
Add-Type -AssemblyName System.Drawing
$pngs = foreach ($s in 16, 20, 24, 32, 48, 64, 256) {
    $b = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($s / 100, $s / 100)
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddBezier(1, 50, 24, 4, 76, 4, 99, 50); $p.AddBezier(99, 50, 76, 96, 24, 96, 1, 50)
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#10161C'))), $p)
    $amber = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#F2B33D'))
    $g.FillEllipse($amber, 21, 21, 58, 58)
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#10161C'))), 43, 26, 14, 48)
    $g.Dispose(); $m = New-Object IO.MemoryStream; $b.Save($m, 'Png'); , @($s, $m.ToArray())
}
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$at = 6 + 16 * $pngs.Count
foreach ($x in $pngs) { $d = [byte]($x[0] % 256); $w.Write($d); $w.Write($d); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$x[1].Length); $w.Write([uint32]$at); $at += $x[1].Length }
foreach ($x in $pngs) { $w.Write([byte[]]$x[1]) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'w5lf.ico'), $o.ToArray())
