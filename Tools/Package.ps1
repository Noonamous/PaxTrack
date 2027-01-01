# Allowlisted portable release. All scratch files remain inside this checkout.
[CmdletBinding()]
param([switch]$SkipOperator,[switch]$ReplaceGenerated,[switch]$Candidate,[switch]$SourceOnly,[switch]$WindowCapture)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
Push-Location -LiteralPath $root
try {
    . .\Tools\Environment.ps1
    $version=([xml](Get-Content -LiteralPath .\Source\PaxTrack.csproj -Raw)).Project.PropertyGroup.Version
    if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid release version.'}
    $id=[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,6)
    $dist = if ($Candidate) {Join-Path $root "Build\Candidates\$id"} else {Join-Path $root 'Packages'}
    $record=if ($Candidate) {$dist} else {Join-Path $root 'Evidence\Portable'}
    [void][IO.Directory]::CreateDirectory($dist)
    [void][IO.Directory]::CreateDirectory($record)
    $report=Join-Path $record 'Archive.txt'
    $utf8=[Text.UTF8Encoding]::new($false)
    "PaxTrack $version   $id" | Set-Content -LiteralPath $report
    $records=[Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    function Register-ArchiveFile([string]$relative) {
        $rel=$relative.Replace('\','/')
        if ($rel -match '(^|/)(Data|obj|bin|Build|Packages|Temp|Scratch|Run-[a-f0-9]+)/' -or $rel -match '(^|/)\.{1,2}(/|$)|^/|[\\:]|\.(wav|wma|mp3|m4a|aac|flac|paxtrack|mid|midi|zip|user|pdb|log|nupkg)$') {
            throw "Unexpected path - $rel"
        }
        $path=Join-Path $root $rel
        $info=Get-Item -LiteralPath $path -Force
        if ($info.PSIsContainer -or $info.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw "Expected ordinary file - $rel"}
        $records.Add($rel,(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash)
    }
    foreach ($file in '.gitignore','Launch PaxTrack.cmd','NuGet.Config','README.md','Review.html','START HERE.txt','LICENSE','NOTICES.txt') {Register-ArchiveFile $file}
    $sources=@{
        'Source'='\.(cs|csproj|h|cpp|xaml)$|^Source/(packages\.lock\.json|Brand/Dove\.(ico|png))$'
        'Tests'='\.(cs|csproj|ps1)$'
        'Tools'='\.(cmd|ps1)$'
        'Notices'='\.(txt|md)$'
        'Docs'='\.(md|json)$'
        'Evidence'='^Evidence/((Audio|Library|Mixer|Processing|Stage|Preflight|Launcher|Capacity|Endurance|Rebuild|Distribution|SetScale|ClockProbe)/[A-Za-z0-9_-]+\.txt|Stage/observed-v1\.json|Screenshots/\d\d-[A-Za-z0-9_-]+\.png|Publish\.txt|Verification\.txt)$'
    }
    foreach($folder in $sources.Keys) {
        foreach($file in Get-ChildItem -LiteralPath $folder -Recurse -File) {
            $rel=[IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/')
            if($rel -match '/(obj|bin|Temp|Scratch|Run-[a-f0-9]+)/'){continue}
            if($rel -eq 'Evidence/Launcher/verify-service.txt' -and (Get-Content -LiteralPath $file.FullName -Tail 1) -ne 'VERIFIED'){
                if(!$Candidate){throw 'Finish the extended verification first.'}
                continue
            }
            if($rel -match $sources[$folder]) {Register-ArchiveFile $rel}
        }
    }
    function Export-PaxPackage([string]$kind,[string]$check) {
        $name="PaxTrack-$version-$kind.zip"
        $staging=Join-Path $root "Build\$check check $id"
        [void][IO.Directory]::CreateDirectory($staging)
        $archive=Join-Path $staging $name
        $manifest=Join-Path $staging 'PACKAGE-SHA256.txt'
        $lines=foreach($rel in $records.Keys){$records[$rel]+'  '+$rel}
        [IO.File]::WriteAllText($manifest,($lines -join [Environment]::NewLine)+[Environment]::NewLine,$utf8)
        $zip=[IO.Compression.ZipFile]::Open($archive,[IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($rel in @($records.Keys)+@('PACKAGE-SHA256.txt')) {
                $inputFile=if ($rel -eq 'PACKAGE-SHA256.txt'){$manifest}else{Join-Path $root $rel}
                $entry=$zip.CreateEntry("PaxTrack/$rel",[IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime=[DateTimeOffset]::new(2026,12,27,0,0,0,[TimeSpan]::Zero)
                $sourceStream=[IO.File]::OpenRead($inputFile)
                try {
                    $destination=$entry.Open()
                    try {$sourceStream.CopyTo($destination)} finally {$destination.Dispose()}
                } finally {$sourceStream.Dispose()}
            }
        } finally { $zip.Dispose() }
        [IO.Compression.ZipFile]::ExtractToDirectory($archive,$staging)
        $extraction=Join-Path $staging 'PaxTrack'
        if((Get-FileHash -LiteralPath (Join-Path $extraction 'PACKAGE-SHA256.txt')).Hash -ne (Get-FileHash -LiteralPath $manifest).Hash) {throw 'Manifest changed in transport.'}
        $result=& .\Tools\Check-Package.ps1 -PackageRoot $extraction -Fresh
        $result | Add-Content -LiteralPath $report
        Write-Host $result
        $hash=(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        $target=Join-Path $dist $name
        $sidecar="$target.sha256"
        if((Test-Path -LiteralPath $target) -or (Test-Path -LiteralPath $sidecar)){
            if(!$ReplaceGenerated){ throw "Archive exists. Preserve it or explicitly select -ReplaceGenerated for a verified build." }
            if(!(Test-Path -LiteralPath $sidecar) -or !(Test-Path -LiteralPath $target)){throw 'The old pair is incomplete.'}
            $prior=(Get-Content -LiteralPath $sidecar -Raw).Trim()
            if($prior -cne ((Get-FileHash -LiteralPath $target).Hash+'  '+$name)){throw 'Existing archive differs from its record. Preserving it.'}
            $old=Join-Path $root "Build\Package history\$id"
            [void][IO.Directory]::CreateDirectory($old)
            Move-Item -LiteralPath $target -Destination $old
            Move-Item -LiteralPath $sidecar -Destination $old
        }
        [IO.File]::Move($archive,$target)
        [IO.File]::WriteAllText($sidecar,$hash+'  '+$name+[Environment]::NewLine,$utf8)
        if((Get-FileHash -LiteralPath $target).Hash -cne $hash){throw 'Final archive verification failed.'}
        $status="$hash  $name  $((Get-Item -LiteralPath $target).Length) bytes"
        $status | Add-Content -LiteralPath $report
        Write-Host $status
        return $extraction
    }
    $sourceCopy=Export-PaxPackage 'source' 'Source'
    if ($SourceOnly) {
        "Source extraction   $sourceCopy" | Add-Content -LiteralPath $report
        "VERIFIED   $([DateTime]::UtcNow.ToString('O'))" | Tee-Object -FilePath $report -Append
        return
    }
    $runtime=Get-Content -LiteralPath '.\Release\PaxTrack.deps.json' -Raw | ConvertFrom-Json -AsHashtable
    $tree=$runtime.targets[$runtime.runtimeTarget.name]
    $allow=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in 'PaxTrack.exe','PaxTrack.dll','PaxTrack.deps.json','PaxTrack.runtimeconfig.json','PaxTrack.Stretch.dll') { [void]$allow.Add($name) }
    foreach ($package in $tree.Values) {
        foreach ($group in 'runtime','native') {
            if($null -ne $package[$group]){foreach ($file in $package[$group].Keys){[void]$allow.Add([IO.Path]::GetFileName($file))}}
        }
    }
    foreach($file in $allow){Register-ArchiveFile "Release/$file"}
    $copy=Export-PaxPackage 'win-x64' 'Package'
    "Full extraction   $copy" | Add-Content -LiteralPath $report
    "Source extraction   $sourceCopy" | Add-Content -LiteralPath $report
    if(!$SkipOperator) {
        & .\Tools\Smoke.ps1 -PackageRoot $copy -FileWorkflow -WindowCapture:$WindowCapture
        "PASS   Three normal launches, a cleanly saved mute, native import, marker, repeat, backup and restore" | Add-Content -LiteralPath $report
    }
    "VERIFIED   $([DateTime]::UtcNow.ToString('O'))" | Tee-Object -FilePath $report -Append
} finally {
    Pop-Location
}
