# Run with PowerShell 7.4 or newer from the repository root.
$ErrorActionPreference = 'Stop'
. .\Tools\Environment.ps1
$project = '.\Tests\Stage\Stage.Checks.csproj'
$binary = '.\Tests\Stage\bin\Release\net10.0-windows\Stage.Checks.dll'
$proof = '.\Evidence\Stage'
[void][System.IO.Directory]::CreateDirectory((Join-Path (Get-Location) $proof))
dotnet build $project -c Release -v minimal 2>&1 | Tee-Object -FilePath "$proof\build.txt"
if ($LASTEXITCODE -ne 0) { throw 'Stage build failed.' }
dotnet $binary 2>&1 | Tee-Object -FilePath "$proof\checks.txt"
if ($LASTEXITCODE -ne 0) { throw 'Stage checks failed.' }
$schema = '.\Docs\stage-v1.schema.json'
$specimen = '.\Docs\stage-example.json'
foreach ($document in @($specimen, "$proof\observed-v1.json")) {
    if (!(Test-Json -LiteralPath $document -SchemaFile $schema)) { throw "Schema mismatch for $document" }
    "PASS  JSON Schema validation for $document" | Tee-Object -Append -FilePath "$proof\checks.txt"
}
$negative = (Get-Content -LiteralPath $specimen -Raw).Replace('"display": {','"display": {"command":"go",')
$rejected=$false
try {
    $rejected=!(Test-Json -Json $negative -SchemaFile $schema -ErrorAction Stop)
} catch {
    if ($_.FullyQualifiedErrorId -notmatch 'InvalidJsonAgainstSchema') { throw }
    $rejected=$true
}
if (!$rejected) { throw 'Schema did not reject a control field.' }
'PASS  JSON Schema rejected an unexpected command field.' | Tee-Object -Append -FilePath "$proof\checks.txt"
