$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$sdk = Join-Path $workspace 'work/dotnet'
if (Test-Path "$sdk/dotnet.exe") {
    $env:DOTNET_ROOT = $sdk
    $env:DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR = $sdk
    $env:PATH = "$sdk;$env:PATH"
}
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$ide = & $vswhere -latest -property productPath
if (-not $ide) { throw 'Visual Studio was not found. Open FreeTimePlanner.slnx manually.' }
Start-Process -FilePath $ide -ArgumentList ('"' + (Join-Path $PSScriptRoot 'FreeTimePlanner.slnx') + '"')
