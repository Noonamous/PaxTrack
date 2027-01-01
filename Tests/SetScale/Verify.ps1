# Normal mode uses six four-second sources. -Large tests a physical ZIP64
# with six four-minute sources and 24 distinct mono files per song.
[CmdletBinding()]
param([switch]$Large)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    $target=Join-Path $root 'Build\SetScale'
    [void][IO.Directory]::CreateDirectory($target)
    [void][IO.Directory]::CreateDirectory((Join-Path $root 'Evidence\SetScale'))
    $scale=if($Large){'Large'}else{'Quick'}
    $record="Evidence\SetScale\$scale.txt"
    $dll=(Get-FileHash -LiteralPath '.\Release\PaxTrack.dll').Hash
    "Product SHA-256   $dll" | Set-Content -LiteralPath $record
    dotnet build .\Tests\SetScale\Scale.csproj --configuration Release --nologo --no-incremental | Tee-Object -FilePath $record -Append
    if($LASTEXITCODE -ne 0){throw 'Scale test build failed.'}
    $assembly=Join-Path $root 'Tests\SetScale\bin\Release\net10.0-windows'
    if($dll -ne (Get-FileHash -LiteralPath (Join-Path $assembly 'PaxTrack.dll')).Hash){throw 'The test assembly differs from the player.'}
    dotnet (Join-Path $assembly 'Scale.dll') $target $scale | Tee-Object -FilePath $record -Append
    if($LASTEXITCODE -ne 0){throw 'Scale test failed. Check the result file.'}
} finally { Pop-Location }
