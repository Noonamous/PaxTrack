$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    [void][IO.Directory]::CreateDirectory((Join-Path $root 'Evidence\Capacity'))
    $log=Join-Path $root 'Evidence\Capacity\results.txt'
    dotnet build .\Tests\Capacity\Capacity.csproj --configuration Release --nologo --no-incremental | Tee-Object -FilePath $log
    if ($LASTEXITCODE -ne 0) {throw 'Capacity harness build failed.'}
    dotnet .\Tests\Capacity\bin\Release\net10.0-windows\Capacity.dll | Tee-Object -FilePath $log -Append
    if ($LASTEXITCODE -ne 0) {throw 'Capacity harness reported a failure.'}
} finally { Pop-Location }
