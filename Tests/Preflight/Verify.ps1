$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Push-Location -LiteralPath $projectRoot
try {
    . .\Tools\Environment.ps1
    $results = New-Item -Path 'Evidence\Preflight' -ItemType Directory -Force
    $log = Join-Path $results.FullName 'checks.txt'
    dotnet build .\Tests\Preflight\Preflight.csproj -c Release --nologo |
        Tee-Object -FilePath $log
    if ($LASTEXITCODE -ne 0) { throw 'Preflight test build failed.' }
    dotnet .\Tests\Preflight\bin\Release\net10.0-windows\Preflight.dll |
        Tee-Object -FilePath $log -Append
    if ($LASTEXITCODE -ne 0) { throw 'Preflight checks failed.' }
    Get-ChildItem -Path Source\Core,Source\Preflight,Source\Library,Tests\Preflight -File |
        Where-Object { $_.Extension -in '.cs','.csproj','.ps1' } |
        ForEach-Object { Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256 } |
        ForEach-Object { "$($_.Hash)  $($_.Path.Substring($projectRoot.Length + 1))" } |
        Set-Content -LiteralPath (Join-Path $results.FullName 'hashes.txt') -Encoding utf8
    $context = Get-FileHash -LiteralPath 'Source\Work\SessionFiles.cs' -Algorithm SHA256
    "$($context.Hash)  Source\Work\SessionFiles.cs" |
        Add-Content -LiteralPath (Join-Path $results.FullName 'hashes.txt') -Encoding utf8
}
finally { Pop-Location }
