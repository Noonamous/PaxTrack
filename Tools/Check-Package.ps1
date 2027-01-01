# Verify an extraction against the manifest supplied inside the archive.
[CmdletBinding()]
param([string]$PackageRoot=(Split-Path -Parent $PSScriptRoot),[switch]$Fresh)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $PackageRoot).ProviderPath.TrimEnd('\')
$manifest=Join-Path $folder 'PACKAGE-SHA256.txt'
$expected=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
function Test-PaxNode([string]$path) {
    $item=Get-Item -LiteralPath $path -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {throw "A link is not a package file - $path"}
}
Test-PaxNode $folder
Test-PaxNode $manifest
foreach($item in Get-Content -LiteralPath $manifest -Encoding utf8) {
    if ($item -cnotmatch '^([0-9A-F]{64})  (.+)$') {throw 'Invalid digest row'}
    $digest=$Matches[1]
    $rel=$Matches[2]
    if(!$expected.Add($rel) -or $rel -match '[\\:]|(^|/)\.{1,2}(/|$)|^/|//|[\x00-\x1F]' -or $rel -match '(^|/)(Data|obj|bin|Build|Packages)/') {
        throw "Invalid or duplicate package path - $rel"
    }
    $path=$folder
    foreach ($part in $rel.Split('/')) {
        $path=Join-Path $path $part
        Test-PaxNode $path
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $digest) {throw "Content changed - $rel"}
}
foreach ($required in 'Launch PaxTrack.cmd','LICENSE','NOTICES.txt','Source/PaxTrack.csproj','Tools/Publish.ps1','Tests/Desk/Scenarios.cs','Docs/Stage.md','Source/Brand/Dove.ico','Notices/Stretch/Origins.txt','Notices/DotNet/Origins.txt') {
    if (!$expected.Contains($required)) {throw "Expected file absent - $required"}
}
if ($expected.Contains('Release/PaxTrack.exe')) {
    foreach($name in 'PaxTrack.dll','PaxTrack.deps.json','PaxTrack.runtimeconfig.json','PaxTrack.Stretch.dll','coreclr.dll','hostfxr.dll','PresentationFramework.dll') {
        if (!$expected.Contains("Release/$name")) {throw "Runtime file absent - $name"}
    }
    $kind='win-x64'
} else { $kind='source' }
if ($Fresh) {
    $all=Get-ChildItem -LiteralPath $folder -Force -Recurse -File
    foreach ($path in $all.FullName) {
        $rel=[IO.Path]::GetRelativePath($folder,$path).Replace('\','/')
        if($rel -ne 'PACKAGE-SHA256.txt' -and !$expected.Contains($rel)){throw "Unlisted file in fresh copy - $rel"}
    }
    if ($all.Count -ne ($expected.Count+1) -or (Test-Path (Join-Path $folder 'Data'))) {throw 'This extraction is not clean.'}
}
"PASS   $kind   $($expected.Count) files checked against SHA-256 manifest   $folder"
