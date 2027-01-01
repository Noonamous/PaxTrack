# Cross-check the recorded 0.1.0 tests against the supplied full release.
# Read-only. This is a consistency check and cannot authenticate the publisher.
[CmdletBinding()]
param([string]$PackageRoot=(Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference='Stop'
$base=(Resolve-Path -LiteralPath $PackageRoot).ProviderPath
function Read-PaxEvidence([string]$relative) {
    return [IO.File]::ReadAllText((Join-Path $base ('Evidence\'+$relative+'.txt'))).Replace([string][char]13,'')
}
function Assert-PaxRecord([string]$record,[string]$pattern,[string]$label) {
    if($record -cnotmatch $pattern){throw "Missing or inconsistent evidence for $label"}
}
$dll=(Get-FileHash -LiteralPath (Join-Path $base 'Release\PaxTrack.dll')).Hash
$launcher=(Get-FileHash -LiteralPath (Join-Path $base 'Launch PaxTrack.cmd')).Hash
foreach($name in 'Launcher\Run','Launcher\Endurance','SetScale\Large','SetScale\Quick','Rebuild\Compare','Distribution\Operator'){
    Assert-PaxRecord (Read-PaxEvidence $name) $dll "$name application hash"
}
Assert-PaxRecord (Read-PaxEvidence 'Launcher\Endurance') $launcher 'service launcher hash'
Assert-PaxRecord (Read-PaxEvidence 'Rebuild\Compare') 'Full managed assembly is identical\.' 'binary reproduction'
Assert-PaxRecord (Read-PaxEvidence 'Rebuild\Suite') '(?m)^VERIFIED\s' 'independent test run'
"PASS   Matching application hash for desktop, long service, scale, clean rebuild and normal launch   $dll"
"PASS   Matching service launcher   $launcher"
$desktop=Read-PaxEvidence 'Launcher\Run'
foreach($mode in 'verify','verify-crash','verify-restart','verify-views','verify-soak'){
    $detail=Read-PaxEvidence "Launcher\$mode"
    $count=[regex]::Matches($detail,'(?m)^PASS\s').Count
    $exitCode=if($mode -ceq 'verify-crash'){86}else{0}
    if(!$count){throw "Empty record for $mode"}
    Assert-PaxRecord $desktop "(?m)^Launch PaxTrack\.cmd --$mode\s+exit $exitCode\s+expected $exitCode\s+$count passed$" $mode
    "PASS   $mode   $count recorded checks, exit $exitCode"
}
$navigation=Read-PaxEvidence 'Launcher\verify-views'
Assert-PaxRecord $navigation 'VERIFIED\s*$' 'screen changes'
Assert-PaxRecord $navigation 'Sixty screen changes while playing 24 lanes' 'view workload'
Assert-PaxRecord $navigation 'A hidden button or fader cannot alter the mix' 'hidden control protection'
"PASS   Operator view transitions, silent channels and stale input protection"
foreach($brief in $false,$true){
    $name=if($brief){'verify-service-quick'}else{'verify-service'}
    $test=Read-PaxEvidence "Launcher\$name"
    Assert-PaxRecord $test 'VERIFIED\s*$' $name
    $items=[regex]::Matches($test,'(?m)^PASS  Routing test (\d+) ended without autoplay\s+(\d+) source frames\s+(\d+) wraps')
    [long]$frames=0;[long]$wraps=0
    if($items.Count -ne 6){throw "Missing items in $name"}
    for($i=0;$i -lt 6;$i++){
        if([int]$items[$i].Groups[1].Value -ne $i+1){throw "Unexpected sequence in $name"}
        $frames+=[long]$items[$i].Groups[2].Value
        $wraps+=[long]$items[$i].Groups[3].Value
    }
    $expected=if($brief){1440000}else{86400000}
    if($frames -ne $expected){throw "Wrong frame total in $name"}
    Assert-PaxRecord $test "(?m)^Elapsed .+ Frames $frames +Wraps $wraps +.*Active mask FF$" "$name totals"
    if($test -cnotmatch '(?m)^Late buffers (\d+) +Mixer overruns (\d+) +Peak render ([0-9.]+) ms +Clipped 0 +Invalid buffers 0 +Interrupted blocks (\d+) +Concurrent calls 0$'){
        throw "Incomplete timing record in $name"
    }
    $late=[long]$Matches[1];$misses=$Matches[2];$peak=$Matches[3];$interruptions=$Matches[4]
    if($test -cnotmatch '(?m)^Late pulls (\d+) +Slow fills (\d+) +Packets with both conditions (\d+)$'){throw "No timing breakdown in $name"}
    if($late -ne ([long]$Matches[1]+[long]$Matches[2]-[long]$Matches[3])){throw "Inconsistent timing totals in $name"}
    "PASS   $name   $frames frames   $wraps repeats   Late buffers $late   Mixer overruns $misses   Peak $peak ms   Interrupted blocks $interruptions"
}
$large=Read-PaxEvidence 'SetScale\Large'
Assert-PaxRecord $large 'ZIP64 directory True' 'ZIP64'
Assert-PaxRecord $large '86400000 frames +4320000 exact sample probes' 'sample comparisons'
Assert-PaxRecord $large 'VERIFIED\s*$' 'restored set'
"PASS   Large ZIP64 set, restored samples and frame totals"
$screens=Read-PaxEvidence 'Distribution\Screens'
$operator=Read-PaxEvidence 'Distribution\Operator'
$files=@(Get-ChildItem -LiteralPath (Join-Path $base 'Evidence\Screenshots') -File -Filter '*.png')
if($files.Count -ne 21){throw 'Unexpected number of screens'}
foreach($image in $files) {
    $digest=(Get-FileHash -LiteralPath $image.FullName).Hash
    Assert-PaxRecord $screens ("(?m)^$digest +\d+x\d+ +Evidence/Screenshots/"+[regex]::Escape($image.Name)+'$') $image.Name
    if($image.Name -match '^(18|19|20)-'){Assert-PaxRecord $operator $digest "pilot $($image.Name)"}
}
"PASS   21 matching captures including three recorded in the normal operator workflow"
"VERIFIED   $([datetime]::UtcNow.ToString('O'))"
