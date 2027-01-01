# Negative cases only. Neither branch starts a player or opens an endpoint.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
$root=(Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    $pilot=Join-Path $root ('Build\Incomplete package '+[Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($pilot)
    $path=Join-Path $pilot 'Launch PaxTrack.cmd'
    $cmd=Join-Path $root 'Launch PaxTrack.cmd'
    Copy-Item -LiteralPath $cmd -Destination $path
    $reply=& $path --verify
    $result=$LASTEXITCODE
    if ($result -ne 2 -or $reply -notmatch 'package is incomplete' -or (Test-Path -LiteralPath (Join-Path $pilot 'Data'))){
        throw 'Incomplete extraction was not rejected safely.'
    }
    "PASS   Incomplete release returned $result with extraction guidance and no new Data folder"
    & $cmd --not-a-diagnostic
    if ($LASTEXITCODE -ne 64){throw 'Unknown launcher flag was not rejected.'}
    "PASS   Unsupported launcher switch returned $LASTEXITCODE without launching the app"
    "Launcher SHA-256   $((Get-FileHash -LiteralPath $cmd).Hash)"
    "VERIFIED   $([DateTime]::UtcNow.ToString('O'))"
} finally { Pop-Location }
