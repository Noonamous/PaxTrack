[CmdletBinding()]
param([ValidateRange(10,3600)][int]$Seconds=600)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    [void][IO.Directory]::CreateDirectory((Join-Path $root 'Evidence\ClockProbe'))
    $output=if($Seconds -ge 600){'Evidence\ClockProbe\Paired.txt'}else{'Evidence\ClockProbe\Short.txt'}
    dotnet build .\Tests\ClockProbe\ClockProbe.csproj --configuration Release --nologo --no-incremental | Tee-Object -FilePath $output
    if($LASTEXITCODE -ne 0){ throw 'Clock comparison build failed.' }
    dotnet .\Tests\ClockProbe\bin\Release\net10.0-windows\ClockProbe.dll $Seconds | Tee-Object -FilePath $output -Append
    if($LASTEXITCODE -ne 0){throw 'Clock comparison failed.'}
} finally { Pop-Location }
