$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$sdk = Join-Path $workspace 'work/dotnet'
$env:DOTNET_ROOT = $sdk
$env:PATH = "$sdk;$env:PATH"
$env:DOTNET_CLI_HOME = Join-Path $workspace 'work/cli'
$env:NUGET_PACKAGES = Join-Path $workspace 'work/packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $workspace 'work/nuget-http'
$env:APPDATA = Join-Path $workspace 'work/appdata'
Push-Location $PSScriptRoot
try {
    & "$sdk/dotnet.exe" build FreeTimePlanner.slnx -m:1 -p:UseSharedCompilation=false -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    & "$sdk/dotnet.exe" test FreeTimePlanner.slnx --no-build --no-restore -m:1
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    & "$sdk/dotnet.exe" run --project src/FreeTimePlanner.Web --no-build --launch-profile http
} finally { Pop-Location }
