# Scope caches and transient files to this checkout. Dot-source from the build session.
$projectHome = Split-Path -Parent $PSScriptRoot
$cacheHome = Join-Path $projectHome 'Build'
foreach ($folder in 'Temp','DotNet','NuGet','Http','Plugin','Scratch','Cache','Local','Roaming') {
    [void][System.IO.Directory]::CreateDirectory((Join-Path $cacheHome $folder))
}
$env:TMP = $env:TEMP = $env:TMPDIR = Join-Path $cacheHome 'Temp'
$env:DOTNET_CLI_HOME = Join-Path $cacheHome 'DotNet'
$env:NUGET_PACKAGES = Join-Path $cacheHome 'NuGet'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $cacheHome 'Http'
$env:NUGET_PLUGINS_CACHE_PATH = Join-Path $cacheHome 'Plugin'
$env:NUGET_SCRATCH = Join-Path $cacheHome 'Scratch'
$env:XDG_CACHE_HOME = Join-Path $cacheHome 'Cache'
$env:APPDATA = Join-Path $cacheHome 'Roaming'
$env:LOCALAPPDATA = Join-Path $cacheHome 'Local'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:UseSharedCompilation = 'false'
$env:PYTHONDONTWRITEBYTECODE = '1'
