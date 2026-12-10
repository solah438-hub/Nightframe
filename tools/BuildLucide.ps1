param([Parameter(Mandatory)][string]$Python)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $project 'Assets'
$icons = Join-Path $assets 'Icons'
$records = Get-Content -Raw -LiteralPath (Join-Path $icons 'Lucide.geometry.json') | ConvertFrom-Json
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$pen = [Windows.Media.Pen]::new([Windows.Media.Brushes]::Black, 2)
$pen.StartLineCap = $pen.EndLineCap = [Windows.Media.PenLineCap]::Round
$pen.LineJoin = [Windows.Media.PenLineJoin]::Round

foreach ($record in $records) {
    $geometries = @(
        foreach ($shape in $record.shapes) {
            switch ($shape.shape) {
                path { [Windows.Media.Geometry]::Parse($shape.d) }
                circle { [Windows.Media.EllipseGeometry]::new([Windows.Point]::new($shape.cx,$shape.cy),$shape.r,$shape.r) }
                rect {
                    $corner = [double]$shape.rx
                    [Windows.Media.RectangleGeometry]::new([Windows.Rect]::new($shape.x,$shape.y,$shape.width,$shape.height),$corner,$corner)
                }
                default { throw "Unsupported SVG geometry: $($shape.shape)" }
            }
        }
    )
    $contours = @(
        foreach ($geometry in $geometries) {
            $flattened = $geometry.GetWidenedPathGeometry($pen).GetFlattenedPathGeometry(.02,[Windows.Media.ToleranceType]::Absolute)
            foreach ($figure in $flattened.Figures) {
                $points = @(,$figure.StartPoint)
                foreach ($segment in $figure.Segments) {
                    if ($segment -is [Windows.Media.LineSegment]) { $points += $segment.Point }
                    else { $points += @($segment.Points) }
                }
                if ($points.Count -ge 3) {
                    $coordinates = @($points | ForEach-Object { ,@($_.X,$_.Y) })
                    ,$coordinates
                }
            }
        }
    )
    $record | Add-Member -NotePropertyName contours -NotePropertyValue $contours

    if ($record.name -eq 'Clapperboard') {
        $logo = [Windows.Media.DrawingVisual]::new()
        $drawing = $logo.RenderOpen()
        $background = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString('#152325'))
        $edge = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString('#405955'))
        $gold = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString('#EBC282'))
        $drawing.DrawRoundedRectangle($background,[Windows.Media.Pen]::new($edge,.45),[Windows.Rect]::new(.65,.65,22.7,22.7),5,5)
        $drawing.PushTransform([Windows.Media.TranslateTransform]::new(4,4))
        $drawing.PushTransform([Windows.Media.ScaleTransform]::new(.67,.67))
        $mark = $pen.Clone()
        $mark.Brush = $gold
        foreach ($geometry in $geometries) { $drawing.DrawGeometry($null,$mark,$geometry) }
        $drawing.Pop()
        $drawing.Pop()
        $drawing.Close()
        $visual = [Windows.Media.DrawingVisual]::new()
        $visual.Transform = [Windows.Media.ScaleTransform]::new(256/24,256/24)
        $visual.Children.Add($logo)
        $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(256,256,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($visual)
        $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $stream = [IO.MemoryStream]::new()
        $encoder.Save($stream)
        $png=$stream.ToArray()
        [IO.File]::WriteAllBytes((Join-Path $assets 'Nightframe.png'),$png)
        $stream.Dispose()
        $icon=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $assets 'Nightframe.ico')))
        try {
            $icon.Write([uint16]0); $icon.Write([uint16]1); $icon.Write([uint16]1)
            $icon.Write([uint32]0); $icon.Write([uint16]1); $icon.Write([uint16]32)
            $icon.Write([uint32]$png.Length); $icon.Write([uint32]22); $icon.Write($png)
        } finally { $icon.Dispose() }
    }
}
$work = Join-Path $project '.tools'
[IO.Directory]::CreateDirectory($work) | Out-Null
$outline = Join-Path $work 'lucide-outlines.json'
$records | ConvertTo-Json -Depth 12 -Compress | Set-Content -LiteralPath $outline -Encoding utf8
$env:PYTHONPATH = Join-Path $work 'icon-python'
& $Python (Join-Path $PSScriptRoot 'build_lucide_font.py') $outline $icons
exit $LASTEXITCODE
