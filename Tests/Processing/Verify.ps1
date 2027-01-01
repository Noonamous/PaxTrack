# Build and exercise the pinned, offline x64 adapter. No endpoint enumeration or playback.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    [void][System.IO.Directory]::CreateDirectory((Join-Path $root 'Evidence\Processing'))
    $log = 'Evidence\Processing\Build.txt'
    $pinned = Get-Content -LiteralPath 'Notices\Stretch\SHA256SUMS.txt'
    if ($pinned.Count -ne 5) { throw 'Missing dependency hashes.' }
    foreach ($line in $pinned) {
        $parts = $line -split '  ', 2
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $parts[1]).Hash -cne $parts[0]) {
            throw "Unexpected processing dependency contents in $($parts[1])."
        }
    }
    'Verified five pinned headers and license files.' | Tee-Object -FilePath $log
    & .\Tools\Build-Stretch.cmd | Tee-Object -FilePath $log -Append
    if ($LASTEXITCODE -ne 0) { throw 'Native processing build failed.' }
    $native = (Get-FileHash -LiteralPath 'Build\PaxTrack.Stretch.dll' -Algorithm SHA256).Hash
    "Native SHA-256  $native" | Tee-Object -FilePath $log -Append
    dotnet build .\Tests\Processing\Processing.Tests.csproj -c Release --no-incremental --nologo | Tee-Object -FilePath $log -Append
    if ($LASTEXITCODE -ne 0) { throw 'Managed test build failed.' }
    $binary = 'Tests\Processing\bin\Release\net10.0-windows'
    if ((Get-FileHash -LiteralPath "$binary\PaxTrack.Stretch.dll" -Algorithm SHA256).Hash -cne $native) {
        throw 'The test folder contains a different native component.'
    }
    dotnet "$binary\Processing.Tests.dll" | Tee-Object -FilePath 'Evidence\Processing\Checks.txt'
    if ($LASTEXITCODE -ne 0) { throw 'Processing checks failed. See Evidence\Processing\Checks.txt.' }
} finally {
    Pop-Location
}
