[CmdletBinding()]
param(
    [switch] $Extended,
    [switch] $Scan
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    [void][System.IO.Directory]::CreateDirectory((Join-Path $root 'Evidence\Audio'))
    $file = if ($Extended) { 'Evidence\Audio\Extended.txt' } else { 'Evidence\Audio\Checks.txt' }
    $flags = @()
    if ($Scan) { $flags += '--scan' }
    if ($Extended) { $flags += '--extended' }
    "PaxTrack audio | Release | $($flags -join ' ')" | Set-Content -LiteralPath $file -Encoding utf8
    dotnet build Tests\Audio\Audio.Checks.csproj --configuration Release --disable-build-servers --verbosity minimal |
        ForEach-Object { Add-Content -LiteralPath $file -Encoding utf8 -Value $_; Write-Output $_ }
    if ($LASTEXITCODE -ne 0) { throw "Audio build failed. Review $file" }
    . .\Tools\Environment.ps1
    dotnet Tests\Audio\bin\Release\net10.0-windows\Audio.Checks.dll @flags |
        ForEach-Object { Add-Content -LiteralPath $file -Encoding utf8 -Value $_; Write-Output $_ }
    if ($LASTEXITCODE -ne 0) { throw "Audio verification failed. Review $file" }
    Add-Content -LiteralPath $file -Encoding utf8 -Value "`nInput SHA-256"
    Get-ChildItem -File -Path 'Source\Audio\*.cs','Source\Mixer\*.cs','Source\Core\Models.cs','Tests\Audio\*.cs','Tests\Audio\*.csproj','Tests\Audio\Verify.ps1' |
        Sort-Object FullName |
        ForEach-Object {
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            $name = Resolve-Path -LiteralPath $_.FullName -Relative
            Add-Content -LiteralPath $file -Encoding utf8 -Value "$hash  $name"
        }
} finally {
    Pop-Location
}
