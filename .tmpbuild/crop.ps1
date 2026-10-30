param([string]$Png, [int]$X, [int]$Y, [int]$W, [int]$H, [int]$Z, [string]$Out)
Add-Type -AssemblyName System.Drawing
$src = New-Object System.Drawing.Bitmap($Png)
$dst = New-Object System.Drawing.Bitmap(($W * $Z), ($H * $Z))
$g = [System.Drawing.Graphics]::FromImage($dst)
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
$g.DrawImage($src, (New-Object System.Drawing.Rectangle(0, 0, ($W * $Z), ($H * $Z))), (New-Object System.Drawing.Rectangle($X, $Y, $W, $H)), [System.Drawing.GraphicsUnit]::Pixel)
$g.Dispose()
$dst.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$src.Dispose(); $dst.Dispose()
"crop=$Out size=$($W*$Z)x$($H*$Z)"
