param([switch]$BuildOnly, [string[]]$AppArguments = @())

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/cli-home'
$localSdk = Join-Path $PSScriptRoot '.tools/dotnet'
$dotnet = Join-Path $localSdk 'dotnet.exe'
if (Test-Path -LiteralPath $dotnet) {
    $env:DOTNET_ROOT = $localSdk
    $env:DOTNET_ROOT_X64 = $localSdk
} else { $dotnet = 'dotnet' }
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot '.tools/nuget'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $PSScriptRoot '.tools/nuget-http'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& $dotnet build -p:Platform=x64 -o bin/Nightframe-Update
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (!$BuildOnly) {
    & (Join-Path $PSScriptRoot 'bin/Nightframe-Update/Streamer.exe') @AppArguments
}
