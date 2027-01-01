param([switch]$SkipNative,[switch]$NoRestore,[string]$Output = 'Release')
$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root
. .\Tools\Environment.ps1
if ($Output -notin @('Release','Build\Candidate')) { throw 'Choose the Release or Build\Candidate directory.' }
if (-not $SkipNative) {
    & .\Tools\Build-Stretch.cmd
    if($LASTEXITCODE -ne 0){ throw 'Native component build failed.' }
}
if (!(Test-Path -LiteralPath .\Build\PaxTrack.Stretch.dll)) { throw 'The pitch and tempo component has not been built.' }
$runtime='10.0.16'
if (-not $NoRestore) {
    dotnet restore .\Source\PaxTrack.csproj --configfile NuGet.Config -r win-x64 -p:SelfContained=true -p:RuntimeFrameworkVersion=$runtime --packages .\Build\NuGet --nologo
    if($LASTEXITCODE -ne 0){ throw 'Runtime restore failed.' }
}
dotnet publish .\Source\PaxTrack.csproj -c Release --no-restore -r win-x64 --self-contained true -p:RuntimeFrameworkVersion=$runtime -p:UseSharedCompilation=false --nologo -o $Output
if($LASTEXITCODE -ne 0){ throw 'PaxTrack publish failed.' }
foreach ($required in 'PaxTrack.exe','PaxTrack.dll','PaxTrack.deps.json','PaxTrack.runtimeconfig.json','PaxTrack.Stretch.dll','coreclr.dll','PresentationFramework.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $Output $required))) { throw "Missing $required" }
}
Get-FileHash -LiteralPath "$Output\PaxTrack.exe","$Output\PaxTrack.dll","$Output\PaxTrack.Stretch.dll" | Format-Table Hash,Path
