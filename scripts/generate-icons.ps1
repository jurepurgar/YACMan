[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$icoPath = Join-Path $repositoryRoot 'src\YACMan.App\YACMan.ico'
$imageDirectory = Join-Path $repositoryRoot 'installers\msix\Images'

function New-RoundedRectangle {
	param([float]$X, [float]$Y, [float]$Width, [float]$Height, [float]$Radius)
	$path = [System.Drawing.Drawing2D.GraphicsPath]::new()
	$diameter = $Radius * 2
	$path.AddArc($X, $Y, $diameter, $diameter, 180, 90)
	$path.AddArc($X + $Width - $diameter, $Y, $diameter, $diameter, 270, 90)
	$path.AddArc($X + $Width - $diameter, $Y + $Height - $diameter, $diameter, $diameter, 0, 90)
	$path.AddArc($X, $Y + $Height - $diameter, $diameter, $diameter, 90, 90)
	$path.CloseFigure()
	return $path
}

function New-IconBitmap {
	param([int]$Size)
	$canvas = [System.Drawing.Bitmap]::new(1024, 1024, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
	$graphics = [System.Drawing.Graphics]::FromImage($canvas)
	$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
	$graphics.Clear([System.Drawing.Color]::Transparent)
	$graphics.ScaleTransform(8, 8)
	$screen = New-RoundedRectangle 12 12 105 84 18
	$screenOpening = New-RoundedRectangle 25 25 79 58 6
	$screen.AddPath($screenOpening, $false)
	$gradient = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
		[System.Drawing.Rectangle]::new(12, 12, 105, 104),
		[System.Drawing.Color]::FromArgb(80, 182, 232),
		[System.Drawing.Color]::FromArgb(49, 88, 189), 55)
	$stand = [System.Drawing.Pen]::new($gradient, 12)
	$arrow = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(20, 163, 156), 14)
	try {
		$stand.StartCap = $stand.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
		$arrow.StartCap = $arrow.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
		$arrow.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
		$graphics.FillPath($gradient, $screen)
		$graphics.DrawLine($stand, 67, 93, 67, 109)
		$graphics.DrawLine($stand, 37, 110, 97, 110)
		$graphics.DrawLine($arrow, 7, 60, 69, 60)
		$graphics.DrawLines($arrow, [System.Drawing.PointF[]]@(
			[System.Drawing.PointF]::new(50, 36), [System.Drawing.PointF]::new(74, 60),
			[System.Drawing.PointF]::new(50, 84)))
	}
	finally {
		$arrow.Dispose(); $stand.Dispose(); $gradient.Dispose()
		$screenOpening.Dispose(); $screen.Dispose(); $graphics.Dispose()
	}
	$result = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
	$resize = [System.Drawing.Graphics]::FromImage($result)
	try {
		$resize.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
		$resize.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
		$resize.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
		$resize.DrawImage($canvas, 0, 0, $Size, $Size)
	}
	finally {
		$resize.Dispose(); $canvas.Dispose()
	}
	return $result
}

function Get-PngBytes {
	param([int]$Size)
	$bitmap = New-IconBitmap $Size
	$stream = [System.IO.MemoryStream]::new()
	try {
		$bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
		return ,$stream.ToArray()
	}
	finally {
		$stream.Dispose(); $bitmap.Dispose()
	}
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @($sizes | ForEach-Object { ,(Get-PngBytes $_) })
$stream = [System.IO.File]::Create($icoPath)
$writer = [System.IO.BinaryWriter]::new($stream)
try {
	$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
	$offset = 6 + 16 * $sizes.Count
	for ($index = 0; $index -lt $sizes.Count; $index++) {
		$dimension = $sizes[$index] % 256
		$writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
		$writer.Write([byte]0); $writer.Write([byte]0)
		$writer.Write([uint16]1); $writer.Write([uint16]32)
		$writer.Write([uint32]$images[$index].Length); $writer.Write([uint32]$offset)
		$offset += $images[$index].Length
	}
	foreach ($image in $images) {
		$writer.Write([byte[]]$image)
	}
}
finally {
	$writer.Dispose(); $stream.Dispose()
}

$assets = @{
	'StoreLogo.png' = 50
	'Square150x150Logo.scale-200.png' = 300
	'Square44x44Logo.scale-200.png' = 88
	'Square44x44Logo.targetsize-16_altform-unplated.png' = 16
	'Square44x44Logo.targetsize-24_altform-unplated.png' = 24
	'Square44x44Logo.targetsize-32_altform-unplated.png' = 32
	'Square44x44Logo.targetsize-48_altform-unplated.png' = 48
	'Square44x44Logo.targetsize-256_altform-unplated.png' = 256
}
foreach ($asset in $assets.GetEnumerator()) {
	[System.IO.File]::WriteAllBytes((Join-Path $imageDirectory $asset.Key), (Get-PngBytes $asset.Value))
}
Write-Host 'Generated YACMan executable and MSIX icons.'
