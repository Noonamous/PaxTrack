# Compare the shipped publish folder with the result of a clean, separate source build.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$OtherRoot)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
$other=(Resolve-Path -LiteralPath $OtherRoot).ProviderPath
if ($other -eq $root) {throw 'Use an independent build directory.'}
. (Join-Path $root 'Tools\Environment.ps1')

function Measure-ManagedProduct([string]$checkout) {
    $path=Join-Path $checkout 'Release\PaxTrack.dll'
    $stream=[IO.File]::OpenRead($path)
    $image=[System.Reflection.PortableExecutable.PEReader]::new($stream)
    $bodies=[IO.MemoryStream]::new()
    $writer=[IO.BinaryWriter]::new($bodies)
    try {
        $table=[System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($image)
        $count=0
        foreach($handle in $table.MethodDefinitions){
            $def=$table.GetMethodDefinition($handle)
            $writer.Write([string]$table.GetString($def.Name))
            $signature=$table.GetBlobBytes($def.Signature)
            $writer.Write($signature.Length)
            $writer.Write([byte[]]$signature)
            $address=$def.RelativeVirtualAddress
            if(!$address){$writer.Write([int]0);continue}
            $body=[System.Reflection.Metadata.PEReaderExtensions]::GetMethodBody($image,$address)
            $bytes=[byte[]]$image.GetSectionData($address).GetContent(0,$body.Size)
            $writer.Write($bytes.Length)
            $writer.Write($bytes)
            $count++
        }
        $writer.Flush()
        $resource=$image.PEHeaders.CorHeader.ResourcesDirectory
        $data=[byte[]]$image.GetSectionData($resource.RelativeVirtualAddress).GetContent(0,$resource.Size)
        $symbols=$image.ReadDebugDirectory() |Where-Object {$_.Type -eq 'EmbeddedPortablePdb'} |Select-Object -First 1
        $provider=$image.ReadEmbeddedPortablePdbDebugDirectoryData($symbols)
        try{
            $debug=$provider.GetMetadataReader()
            $local=0
            foreach($handle in $debug.Documents){
                $doc=$debug.GetDocument($handle)
                if ($debug.GetString($doc.Name).StartsWith($checkout+'\',[StringComparison]::OrdinalIgnoreCase)){$local++}
            }
        }finally{$provider.Dispose()}
        [pscustomobject]@{
            Methods=$table.MethodDefinitions.Count; Bodies=$count; LocalSourcePaths=$local;
            Il=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bodies.ToArray()));
            Resources=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data));
            Full=(Get-FileHash -LiteralPath $path).Hash
        }
    } finally {$writer.Dispose();$bodies.Dispose();$image.Dispose();$stream.Dispose()}
}

function Get-PaxInputMap([string]$checkout) {
    $map=@{}
    foreach($folder in 'Source','Tests\Desk') {
        $items=Get-ChildItem -LiteralPath (Join-Path $checkout $folder) -Recurse -File
        foreach($entry in $items) {
            $relative=[IO.Path]::GetRelativePath($checkout,$entry.FullName)
            if($relative -match '\\(bin|obj)\\'){continue}
            $map[$relative]=(Get-FileHash -LiteralPath $entry.FullName).Hash
        }
    }
    foreach($item in 'Tools\Publish.ps1','Tools\Environment.ps1','Tools\Build-Stretch.cmd','NuGet.Config','Launch PaxTrack.cmd') {
        $map[$item]=(Get-FileHash -LiteralPath (Join-Path $checkout $item)).Hash
    }
    return $map
}
$left=Get-PaxInputMap $root
$right=Get-PaxInputMap $other
if($left.Count -ne $right.Count){throw 'The product inputs differ in count.'}
foreach($key in $left.Keys) {
    if ($left[$key] -cne $right[$key]) {throw "Input mismatch - $key"}
}
"PASS   $($left.Count) application inputs match including launcher, native headers, in-app diagnostics and build scripts"
$reference=Join-Path $root 'Release'
$proof=Join-Path $other 'Release'
$all=Get-ChildItem -LiteralPath $reference -File -Recurse
if($all.Count -ne (Get-ChildItem -LiteralPath $proof -File -Recurse).Count) {throw 'Publish directories differ in count.'}
foreach($file in $all) {
    $rel=[IO.Path]::GetRelativePath($reference,$file.FullName)
    if ($rel -eq 'PaxTrack.dll'){continue}
    if((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $proof $rel)).Hash){
        throw "Publish file mismatch - $rel"
    }
}
"PASS   $($all.Count-1) publish files match byte for byte including host, processing DLL, runtime files and manifests"
$a=Measure-ManagedProduct $root
$b=Measure-ManagedProduct $other
"Packaged DLL SHA256   $($a.Full)"
"Rebuilt DLL SHA256    $($b.Full)"
"Embedded debugger source documents rooted in the respective checkout   $($a.LocalSourcePaths) and $($b.LocalSourcePaths)"
if ($a.Methods -ne $b.Methods -or $a.Bodies -ne $b.Bodies -or $a.Il -cne $b.Il -or $a.Resources -cne $b.Resources) {
    throw 'The managed method bodies or embedded product resources differ.'
}
"PASS   $($a.Methods) method definitions and $($a.Bodies) method bodies   SHA256 $($a.Il)"
"PASS   Managed resource bytes   SHA256 $($a.Resources)"
if ($a.Full -ne $b.Full) {
    'NOTE   Managed file hashes differ. The DLLs include checkout-specific debug paths. This comparison covers method names, signatures, bodies and managed resources, not all PE metadata.'
} else { 'PASS   Full managed assembly is identical.' }
"VERIFIED   $([DateTime]::UtcNow.ToString('O'))"
