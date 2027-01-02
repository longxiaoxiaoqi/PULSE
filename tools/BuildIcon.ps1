# Run from Windows PowerShell or pwsh to regenerate the embedded icon.
Add-Type -AssemblyName System.Drawing
function New-PulseFrame([int]$size) {
    $bitmap = [Drawing.Bitmap]::new($size,$size)
    $g = [Drawing.Graphics]::FromImage($bitmap)
    $tile = [Drawing.Drawing2D.GraphicsPath]::new()
    $wave = [Drawing.Drawing2D.GraphicsPath]::new()
    $fill = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.Point]::new(0,0),[Drawing.Point]::new(0,256),
        [Drawing.Color]::FromArgb(249,248,245),[Drawing.Color]::FromArgb(232,230,225))
    # Keep the pulse legible at tray sizes.
    $weight = if ($size -le 20) { 24 } elseif ($size -le 32) { 18 } else { 14 }
    $pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(8,79,83),$weight)
    $stream = [IO.MemoryStream]::new()
    try {
        $g.SmoothingMode = 'AntiAlias'
        $g.PixelOffsetMode = 'Half'
        $g.ScaleTransform($size/256.0,$size/256.0)
        $tile.AddArc(0,0,110,110,180,90)
        $tile.AddArc(146,0,110,110,270,90)
        $tile.AddArc(146,146,110,110,0,90)
        $tile.AddArc(0,146,110,110,90,90)
        $tile.CloseFigure()
        $g.FillPath($fill,$tile)
        $pen.StartCap = $pen.EndCap = 'Round'
        $wave.AddLine(27,140,75,140)
        $wave.AddBezier(75,140,99,140,100,88,121,88)
        $wave.AddBezier(121,88,144,88,148,158,168,158)
        $wave.AddBezier(168,158,179,158,181,139,200,139)
        $wave.AddLine(200,139,229,139)
        $g.DrawPath($pen,$wave)
        $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    } finally {
        foreach ($item in @($stream,$pen,$fill,$wave,$tile,$g,$bitmap)) { $item.Dispose() }
    }
}

$sizes = 16,20,24,32,40,48,64,96,128,256
$frames = @{}
$buffer = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($buffer)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $frames[$size] = New-PulseFrame $size
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frames[$size].Length)
        $writer.Write([int]$offset)
        $offset += $frames[$size].Length
    }
    foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
    [IO.File]::WriteAllBytes((Join-Path $PSScriptRoot '..\assets\PULSE.ico'),$buffer.ToArray())
} finally { $writer.Dispose(); $buffer.Dispose() }
