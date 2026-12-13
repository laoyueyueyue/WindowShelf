Add-Type -AssemblyName System.Drawing
function New-ShelfRect([float]$x,[float]$y,[float]$w,[float]$h,[float]$r) {
 $p=[Drawing.Drawing2D.GraphicsPath]::new()
 $d=2*$r
 $p.AddArc($x,$y,$d,$d,180,90)
 $p.AddArc(($x+$w-$d),$y,$d,$d,270,90)
 $p.AddArc(($x+$w-$d),($y+$h-$d),$d,$d,0,90)
 $p.AddArc($x,($y+$h-$d),$d,$d,90,90)
 $p.CloseFigure()
 return $p
}
$items=foreach ($n in @(16,20,24,32,40,48,64,128,256)) {
 $b=[Drawing.Bitmap]::new($n,$n)
 $g=[Drawing.Graphics]::FromImage($b)
 $g.SmoothingMode='AntiAlias'
 $g.ScaleTransform(($n/100),($n/100))
 $grad=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,100,100),[Drawing.Color]::FromArgb(37,194,184),[Drawing.Color]::FromArgb(9,86,120),60)
 $g.FillPath($grad,(New-ShelfRect 1 1 98 98 24))
 $g.FillPath([Drawing.Brushes]::White,(New-ShelfRect 31 21 38 8 4))
 $g.FillPath([Drawing.Brushes]::White,(New-ShelfRect 22 36 56 8 4))
 $g.FillPath([Drawing.Brushes]::White,(New-ShelfRect 15 51 70 29 8))
 $g.FillPath($grad,(New-ShelfRect 37 47 26 16 6))
 $ms=[IO.MemoryStream]::new()
 $b.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
 [pscustomobject]@{Size=$n%256; Data=$ms.ToArray()}
 $g.Dispose();$b.Dispose();$grad.Dispose();$ms.Dispose()
}
$wr=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot '..\src\Shelf.ico')))
$wr.Write([int16]0);$wr.Write([int16]1);$wr.Write([int16]$items.Count)
$offset=6+16*$items.Count
foreach ($i in $items) {
 $wr.Write([byte]$i.Size);$wr.Write([byte]$i.Size);$wr.Write([int16]0)
 $wr.Write([int16]1);$wr.Write([int16]32);$wr.Write([int]$i.Data.Length);$wr.Write([int]$offset)
 $offset+=$i.Data.Length
}
foreach ($i in $items){$wr.Write($i.Data)}
$wr.Dispose()
