# Check the exact restored packs, published dependencies and attribution files.
# Run from a self-contained source build on Windows PowerShell 7.4+.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    function Read-PaxSum([string]$line) {
        if($line -cnotmatch '^([A-F0-9]{64})  ([A-Za-z0-9._\\-]+)$' -or $Matches[2].Contains('..')){throw 'Invalid fingerprint entry.'}
        return [pscustomobject]@{Digest=$Matches[1];Name=$Matches[2]}
    }
    function Test-PaxFile([string]$file,[string]$digest) {
        if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne $digest){throw "Unexpected bytes in $file"}
    }
    function Get-PaxEntryHash([IO.Compression.ZipArchiveEntry]$entry) {
        $stream=$entry.Open()
        try { return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
    }
    $pins=@{
        'microsoft.netcore.app.host.win-x64'='Host'
        'microsoft.netcore.app.runtime.win-x64'='Runtime'
        'microsoft.windowsdesktop.app.runtime.win-x64'='Desktop'
    }
    $targets=Get-Content -LiteralPath .\Release\PaxTrack.deps.json -Raw | ConvertFrom-Json -AsHashtable
    $providers=@{}
    foreach($entry in $targets.targets[$targets.runtimeTarget.name].GetEnumerator()){
        if($entry.Key -notmatch '^runtimepack\.(.+)$'){continue}
        $name=$Matches[1]
        foreach($kind in 'runtime','native'){
            foreach($listed in $entry.Value[$kind].Keys){$providers.Add([IO.Path]::GetFileName($listed),$name)}
        }
    }
    $required=@{}
    foreach($file in Get-ChildItem .\Release -Recurse -File){
        if($file.Directory.FullName -ne (Join-Path $root 'Release')){throw "Unexpected release subdirectory $($file.Directory.Name)"}
        if($file.Name -notin @('PaxTrack.dll','PaxTrack.exe','PaxTrack.deps.json','PaxTrack.runtimeconfig.json','PaxTrack.Stretch.dll')){
            $required[$file.Name]=$file.FullName
        }
    }
    $total=$required.Count
    if($total -lt 1 -or $total -ne $providers.Count){throw 'Published runtime count differs from the dependency manifest.'}
    $licenses=0
    foreach($line in Get-Content -LiteralPath .\Notices\DotNet\SHA256SUMS.txt) {
        $pin=Read-PaxSum $line
        if($pin.Name -cnotmatch '^([a-z0-9.-]+)\.([0-9]+\.[0-9]+\.[0-9]+)\.nupkg$'){throw 'Unexpected runtime coordinate.'}
        $package,$version=$Matches[1],$Matches[2]
        if(!$pins.ContainsKey($package)){throw "Unexpected pack $package"}
        $key=$pins[$package]
        $pins.Remove($package)
        $file=Join-Path $env:NUGET_PACKAGES "$package\$version\$($pin.Name)"
        Test-PaxFile $file $pin.Digest
        $zip=[IO.Compression.ZipFile]::OpenRead($file)
        try {
            $count=0
            foreach($entry in $zip.Entries) {
                if($entry.FullName -match '^(LICENSE(\.TXT)?|THIRD-PARTY-NOTICES\.TXT)$'){
                    $dest=if($entry.Name -match '^LICENSE'){"$key-LICENSE.txt"}else{"$key-THIRD-PARTY-NOTICES.txt"}
                    Test-PaxFile (Join-Path $root "Notices\DotNet\$dest") (Get-PaxEntryHash $entry)
                    $licenses++
                }
                if($entry.FullName -notmatch '^runtimes/win-x64/(native|lib/net10\.0)/[^/]+$'){continue}
                # Core includes a WindowsBase facade. Use the exact provider selected by the WPF dependency manifest.
                if(!$required.ContainsKey($entry.Name) -or $providers[$entry.Name] -ne "$package/$version"){continue}
                Test-PaxFile $required[$entry.Name] (Get-PaxEntryHash $entry)
                $required.Remove($entry.Name)
                $count++
            }
            "PASS   $($pin.Name)   SHA-256 $($pin.Digest)   $count unchanged release files"
        } finally {$zip.Dispose()}
    }
    if($pins.Count -or $licenses -ne 5){throw 'A required pack or notice was not checked.'}
    if($required.Count){throw "Unmatched runtime files   $($required.Keys -join ', ')"}
    "PASS   $total published dependencies match pack entries byte for byte. The stamped app host is verified by clean rebuild."
    Test-PaxFile '.\Notices\DotNet\WPF-THIRD-PARTY-NOTICES.txt' 'D23DBA2FEE20C6B59D8F7088EE9ED372459C952A319B7CA90F3EEC370CC76EB9'
    "PASS   All $licenses package notice files and the upstream WPF notice"
    $sourceCount=0
    foreach($line in Get-Content -LiteralPath .\Notices\Stretch\SHA256SUMS.txt) {
        $pin=Read-PaxSum $line
        if($pin.Name -notmatch '^(Source\\Processing\\vendor|Notices\\Stretch)\\'){throw 'Invalid source fingerprint path.'}
        Test-PaxFile (Join-Path $root $pin.Name) $pin.Digest
        $sourceCount++
    }
    if($sourceCount -ne 5){throw 'Incomplete source fingerprints.'}
    'PASS   Three Signalsmith headers and two upstream licenses'
    Test-PaxFile '.\Release\PaxTrack.Stretch.dll' (Get-FileHash -LiteralPath '.\Build\PaxTrack.Stretch.dll').Hash
    'PASS   Native processing library equals the locally built bridge'
    "VERIFIED   $([DateTime]::UtcNow.ToString('O'))"
} finally { Pop-Location }
