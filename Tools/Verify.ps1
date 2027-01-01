# Run in PowerShell 7.4+ from an isolated source checkout. Never opens a physical stream.
[CmdletBinding()]
param([switch]$Scan,[switch]$NoRestore,[switch]$Quick,[switch]$Service,[switch]$Large)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root=Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    foreach($d in 'Evidence','Evidence\Mixer','Evidence\Library','Evidence\Launcher') {
        [void][IO.Directory]::CreateDirectory((Join-Path $root $d))
    }
    $record=Join-Path $root 'Evidence\Verification.txt'
    "PaxTrack verification   $([DateTime]::UtcNow.ToString('O'))   $(dotnet --version)" | Set-Content -LiteralPath $record
    "Root   $root" | Add-Content -LiteralPath $record
    "Simulated endpoints and discard only. Read-only device discovery requested   $Scan" | Add-Content -LiteralPath $record
    function Record-PaxCheck([string]$message) {
        "PASS   $message" | Tee-Object -FilePath $record -Append
    }
    function Confirm-PaxExit([int]$code,[string]$test,[int]$expected=0) {
        if ($code -ne $expected) { throw "$test returned $code (expected $expected)" }
        Record-PaxCheck "$test   exit $code"
    }

    & .\Tests\Processing\Verify.ps1
    Record-PaxCheck 'Offline processing, pinned sources and native rebuild'
    & .\Tools\Publish.ps1 -SkipNative -NoRestore:$NoRestore | Tee-Object -FilePath .\Evidence\Publish.txt
    Record-PaxCheck 'Publish self-contained Windows release'
    [void][IO.Directory]::CreateDirectory((Join-Path $root 'Evidence\Distribution'))
    & .\Tools\Audit.ps1 | Tee-Object -FilePath .\Evidence\Distribution\Inputs.txt
    & .\Tools\Check-Launcher.ps1 | Tee-Object -FilePath .\Evidence\Distribution\Guard.txt
    Record-PaxCheck 'Dependency bytes, license copies and launcher rejection cases'
    $mixlog='Evidence\Mixer\build.txt'
    dotnet build .\Tests\Mixer\Mixer.Tests.csproj --configuration Release --no-incremental --nologo | Tee-Object -FilePath $mixlog
    Confirm-PaxExit $LASTEXITCODE 'Mixer Release build'
    $flags=@()
    $mixlog='Evidence\Mixer\checks.txt'
    if(!$Quick) { $flags+='--soak'; $mixlog='Evidence\Mixer\soak.txt' }
    dotnet .\Tests\Mixer\bin\Release\net10.0-windows\Mixer.Tests.dll @flags | Tee-Object -FilePath $mixlog
    Confirm-PaxExit $LASTEXITCODE 'Mixer timing, alignment and stress'
    & .\Tests\Audio\Verify.ps1 -Scan:$Scan -Extended:(!$Quick)
    Record-PaxCheck 'Output adapter and fault injection'
    & .\Tests\Capacity\Verify.ps1
    Record-PaxCheck 'Channel limits, seven sample rates, packet response and panic'
    $liblog='Evidence\Library\verification.txt'
    dotnet build .\Tests\Library\Library.csproj --configuration Release --no-incremental --nologo | Tee-Object -FilePath $liblog
    Confirm-PaxExit $LASTEXITCODE 'Library Release build'
    dotnet run --project .\Tests\Library\Library.csproj --no-build --configuration Release | Tee-Object -FilePath $liblog -Append
    Confirm-PaxExit $LASTEXITCODE 'Import, backup and interrupted file commit'
    & .\Tests\SetScale\Verify.ps1 -Large:$Large
    Record-PaxCheck "144 unique mono files, whole set backup, exact playback samples. Large transfer requested   $Large"
    & .\Tests\Stage\Verify.ps1
    Record-PaxCheck 'Consent, freshness, cue projection and schema'
    & .\Tests\Preflight\Verify.ps1
    Record-PaxCheck 'Set checks and output review'
    & '.\Launch PaxTrack.cmd' --verify
    Confirm-PaxExit $LASTEXITCODE 'Launcher with interactive workflow diagnostics'
    & '.\Launch PaxTrack.cmd' --verify-crash
    Confirm-PaxExit $LASTEXITCODE 'Controlled interruption of a private test session' 86
    & '.\Launch PaxTrack.cmd' --verify-restart
    Confirm-PaxExit $LASTEXITCODE 'Fresh process recovery'
    if (!$Quick) {
        & '.\Launch PaxTrack.cmd' --verify-views
        Confirm-PaxExit $LASTEXITCODE 'Sixty screen changes, hidden controls and stale state checks'
        & '.\Launch PaxTrack.cmd' --verify-soak
        Confirm-PaxExit $LASTEXITCODE 'Two-minute integrated real-time rehearsal'
    }
    if ($Service) {
        & '.\Launch PaxTrack.cmd' --verify-service
        Confirm-PaxExit $LASTEXITCODE 'Thirty-minute virtual service'
    } else {
        & '.\Launch PaxTrack.cmd' --verify-service-quick
        Confirm-PaxExit $LASTEXITCODE 'Condensed six-item virtual service'
    }
    "VERIFIED   $([DateTime]::UtcNow.ToString('O'))" | Tee-Object -FilePath $record -Append
} finally {
    Pop-Location
}
