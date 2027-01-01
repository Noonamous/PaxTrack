# Run on the packaging workstation with both original ZIPs and their sidecars.
[CmdletBinding()]
param([string]$Directory)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
if(!$Directory){$Directory=Join-Path $root 'Packages'}
$version=([xml](Get-Content -LiteralPath (Join-Path $root 'Source\PaxTrack.csproj') -Raw)).Project.PropertyGroup.Version
$entries=@{}
foreach($kind in 'source','win-x64'){
    $name="PaxTrack-$version-$kind.zip"
    $file=Join-Path $Directory $name
    $hash=(Get-FileHash -LiteralPath $file).Hash
    if((Get-Content -LiteralPath "$file.sha256" -Raw).Trim() -cne "$hash  $name"){throw "Sidecar mismatch in $name"}
    $archive=[IO.Compression.ZipFile]::OpenRead($file)
    try{
        $known=@{}
        foreach($entry in $archive.Entries){
            if($entry.FullName -cnotmatch '^PaxTrack/([^\\:]+)$'){throw "Unexpected path in $name"}
            $path=$Matches[1]
            if($path -match '(^|/)(\.{1,2}|Data|Build|Packages|obj|bin)/|//|\.(wav|flac|mp3|aac|m4a|wma|mid|midi|paxtrack|zip|log|pdb|nupkg)$'){
                throw "Unexpected product file - $path"
            }
            $stream=$entry.Open()
            try{$digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}
            finally{$stream.Dispose()}
            $known.Add($path,$digest)
            if($path -ne 'PACKAGE-SHA256.txt'){
                $local=Join-Path $root $path
                if((Get-FileHash -LiteralPath $local).Hash -cne $digest){throw "Mismatch with release checkout - $path"}
            }
        }
        if(!$known.ContainsKey('PACKAGE-SHA256.txt')){throw "No integrity manifest in $name"}
        $known.Remove('PACKAGE-SHA256.txt')
        $entries[$kind]=$known
        "PASS   $name   $($known.Count) payload files match the workspace and the archive digest matches the sidecar"
        "$hash  $name"
    } finally {$archive.Dispose()}
}
$source=$entries['source']
$full=$entries['win-x64']
foreach($key in $source.Keys){
    if($key.StartsWith('Release/',[StringComparison]::OrdinalIgnoreCase)){throw 'Runtime found in source archive.'}
    if($full[$key] -cne $source[$key]){throw "The archives do not share an identical source file - $key"}
}
$extra=@($full.Keys |Where-Object {!$source.ContainsKey($_)})
if($extra.Count -eq 0 -or @($extra|Where-Object {$_ -notmatch '^Release/[^/]+$'}).Count){throw 'Unexpected differences between source and full packages.'}
foreach($required in '.gitignore','Launch PaxTrack.cmd','Review.html','START HERE.txt','Source/Brand/Dove.png','Docs/stage-v1.schema.json','Tools/Check-Package.ps1','Tools/Check-Evidence.ps1','Tests/Desk/Views.cs','Docs/Rehearsal.md','LICENSE','NOTICES.txt','Tests/SetScale/Program.cs','Notices/Stretch/Signalsmith-Stretch-LICENSE.txt'){
    if(!$source.ContainsKey($required)){throw "Missing component - $required"}
}
if(@($source.Keys|Where-Object {$_ -like 'Evidence/Screenshots/*.png'}).Count -ne 21){throw 'Screen gallery is incomplete.'}
if(!$full.ContainsKey('Release/PaxTrack.exe') -or !$full.ContainsKey('Release/PaxTrack.Stretch.dll')){throw 'Player or processing DLL missing.'}
"PASS   All $($source.Count) shared files identical. Only the $($extra.Count) Release files are added in the player package."
'PASS   No personal set directory, media file, ZIP, compiler cache or development symbols file in either archive.'
"VERIFIED   $([DateTime]::UtcNow.ToString('O'))"
