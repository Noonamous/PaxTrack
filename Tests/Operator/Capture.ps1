# The only HWND passed here is the private player verified by Tools\Smoke.ps1.
if(!('PaxTrackWindowCheck' -as [type])) {Add-Type -Path (Join-Path $root 'Tests\Operator\Window.cs')}
Add-Type -AssemblyName System.Drawing
function Export-OperatorCapture([string]$name){
    $player.Refresh()
    if($player.HasExited -or $player.Path -ne $exe -or $name -notmatch '^[A-Za-z0-9-]+$'){throw 'Unexpected capture target.'}
    $handle=$player.MainWindowHandle
    $dimensions=[PaxTrackWindowCheck]::Dimensions($handle,$player.Id)
    $image=[Drawing.Bitmap]::new($dimensions[0],$dimensions[1],[Drawing.Imaging.PixelFormat]::Format24bppRgb)
    try {
        $canvas=[Drawing.Graphics]::FromImage($image)
        try {
            $dc=$canvas.GetHdc()
            try {
                $ok=[PaxTrackWindowCheck]::Capture($handle,$player.Id,$dc)
            } finally { $canvas.ReleaseHdc($dc) }
        } finally { $canvas.Dispose() }
        $colors=[Collections.Generic.HashSet[int]]::new()
        for($x=25;$x -lt $image.Width-25;$x+=11) {
            for($y=25;$y -lt $image.Height-25;$y+=9){[void]$colors.Add($image.GetPixel($x,$y).ToArgb())}
        }
        if(!$ok -or $colors.Count -lt 30){throw 'Windows did not return a usable player surface.'}
        $target=Join-Path $root "Evidence\Portable\$name.png"
        $image.Save($target,[Drawing.Imaging.ImageFormat]::Png)
        $hash=(Get-FileHash -LiteralPath $target).Hash
        Record-OperatorCheck "PASS   Window capture $name   $($image.Width) x $($image.Height)   SHA-256 $hash"
    } finally { $image.Dispose() }
}
