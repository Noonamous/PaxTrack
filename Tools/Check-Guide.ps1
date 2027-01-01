# Validate local links in a checkout or an extracted release and inspect all captures.
[CmdletBinding()]
param([string]$PackageRoot=(Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference='Stop'
$homePath=(Resolve-Path -LiteralPath $PackageRoot).ProviderPath.TrimEnd('\')
$localLinks=0
function Find-GuideFile([string]$dir,[string]$reference) {
    $path=[Uri]::UnescapeDataString(($reference -split '#')[0])
    $file=[IO.Path]::GetFullPath($path,$dir)
    if(!$file.StartsWith($homePath+'\',[StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $file)){
        throw "Missing local target in $dir - $reference"
    }
    return $file
}
$guides=@(Get-Item -LiteralPath (Join-Path $homePath 'README.md')) + @(Get-ChildItem -LiteralPath (Join-Path $homePath 'Docs') -File -Filter '*.md')
foreach($entry in $guides){
    $contents=[IO.File]::ReadAllText($entry.FullName)
    if($contents -match '[\x00-\x08\x0b\x0c\x0e-\x1f]'){throw "Unexpected control character in $($entry.Name)"}
    foreach($link in [regex]::Matches($contents,'\]\(([^)]+)\)')){
        $path=$link.Groups[1].Value
        if($path -match '^(https?://|#)'){continue}
        [void](Find-GuideFile $entry.DirectoryName $path)
        $localLinks++
    }
}
"PASS   $localLinks local references across $($guides.Count) Markdown guides"
$html=[IO.File]::ReadAllText((Join-Path $homePath 'Review.html'))
if($html -match '<script|https?:|<iframe|<form|<object|<audio|<video'){throw 'The screen review must remain local and static.'}
$ids=[Collections.Generic.HashSet[string]]::new()
foreach($tag in [regex]::Matches($html,'<figure id="([^"]+)"')){
    if(!$ids.Add($tag.Groups[1].Value)){throw 'Repeated screen fragment.'}
}
$screens=[Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
foreach($link in [regex]::Matches($html,' (?:src|href)="([^"]+)"')){
    $ref=$link.Groups[1].Value
    if($ref.StartsWith('#')){
        if(!$ids.Contains($ref.Substring(1))){throw "Missing screen fragment - $ref"}
    }else{
        [void](Find-GuideFile $homePath $ref)
        if($ref -match '^Evidence/Screenshots/\d\d-[A-Za-z]+\.png$'){[void]$screens.Add($ref)}
    }
}
if($ids.Count -ne 21 -or $screens.Count -ne 21){throw 'Expected 21 captures and 21 review views.'}
$figures=[regex]::Matches($html,'(?s)<figure id="([^"]+)".*?</figure>')
$menu=[regex]::Matches($html,'<a href="#([^"]+)"><small>(\d+)</small>')
if($figures.Count -ne $ids.Count -or $menu.Count -ne $ids.Count){throw 'Invalid review menu.'}
for($i=0;$i -lt $figures.Count;$i++){
    $card=$figures[$i]
    $name=$card.Groups[1].Value
    $before=$figures[($i+$figures.Count-1)%$figures.Count].Groups[1].Value
    $after=$figures[($i+1)%$figures.Count].Groups[1].Value
    $label=($i+1).ToString('00')
    if($menu[$i].Groups[1].Value -cne $name -or $menu[$i].Groups[2].Value -cne $label -or
       !$card.Value.Contains("<span>$label / $($figures.Count)</span>") -or
       !$card.Value.Contains(('href="#{0}" aria-label="Previous view"' -f $before)) -or
       !$card.Value.Contains(('href="#{0}" aria-label="Next view"' -f $after))){
        throw "Incorrect review navigation at $name"
    }
}
"PASS   $($figures.Count) menu links, view numbers and previous and next destinations"
Add-Type -AssemblyName System.Drawing
foreach($relative in $screens){
    $path=Join-Path $homePath $relative
    $image=[Drawing.Image]::FromFile($path)
    try {
        if($image.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid -or $image.Width -lt 800 -or $image.Height -lt 480){throw "Unexpected capture - $relative"}
        "$((Get-FileHash -LiteralPath $path).Hash)   $($image.Width)x$($image.Height)   $relative"
    } finally {$image.Dispose()}
}
"PASS   $($screens.Count) PNG captures and static review navigation"
"VERIFIED   $([DateTime]::UtcNow.ToString('O'))"
