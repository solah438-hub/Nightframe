param([string]$PayloadDirectory)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $project
$stage = Join-Path $project ('.tools/installer/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$out = Join-Path $project 'artifacts'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $project 'Streamer.csproj'))).Project.PropertyGroup.Version
$assemblyInfo = Join-Path $stage 'Version.cs'
@"
[assembly: System.Reflection.AssemblyVersion("$version.0")]
[assembly: System.Reflection.AssemblyFileVersion("$version.0")]
"@ | Set-Content -LiteralPath $assemblyInfo -Encoding UTF8

if (!$PayloadDirectory) {
    $env:DOTNET_CLI_HOME = Join-Path $project '.tools/cli-home'
    $env:NUGET_PACKAGES = Join-Path $project '.tools/nuget'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $project '.tools/nuget-http'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $PayloadDirectory = Join-Path $stage 'payload'
    $dotnet = Join-Path $project '.tools/dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }
    & $dotnet publish Streamer.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $PayloadDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Nightframe publishing failed.' }
}
$PayloadDirectory = (Resolve-Path -LiteralPath $PayloadDirectory).Path
foreach ($required in 'Streamer.exe','coreclr.dll','Microsoft.UI.Xaml.dll','App.xbf','MainWindow.xbf','Streamer.pri') {
    if (!(Test-Path -LiteralPath (Join-Path $PayloadDirectory $required))) { throw "The self-contained payload is missing $required." }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = Join-Path $stage 'NightframePayload.zip'
[System.IO.Compression.ZipFile]::CreateFromDirectory($PayloadDirectory, $archive, [System.IO.Compression.CompressionLevel]::Fastest, $false)

$runtime = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$csc = Join-Path $runtime 'csc.exe'
$refs = @(
    (Join-Path $runtime 'WPF/WindowsBase.dll'),
    (Join-Path $runtime 'WPF/PresentationCore.dll'),
    (Join-Path $runtime 'WPF/PresentationFramework.dll'),
    (Join-Path $runtime 'System.Xaml.dll'),
    (Join-Path $runtime 'System.Windows.Forms.dll'),
    (Join-Path $runtime 'System.IO.Compression.dll'),
    (Join-Path $runtime 'System.Net.Http.dll'),
    (Join-Path $runtime 'Microsoft.CSharp.dll')
)
if (!(Test-Path -LiteralPath $refs[3])) { $refs[3] = Join-Path $runtime 'WPF/System.Xaml.dll' }
$compilerArgs = @('/nologo','/optimize+','/target:winexe','/platform:x64') +
    @($refs | ForEach-Object { "/reference:$_" }) +
    @("/win32icon:$(Join-Path $project 'Assets/Nightframe.ico')",
      "/resource:$(Join-Path $project 'Assets/Nightframe.png'),Nightframe.Icon",
      "/resource:$(Join-Path $project 'Assets/Arrival.png'),Nightframe.Art")
$sources = (Join-Path $PSScriptRoot 'InstallEngine.cs'), (Join-Path $PSScriptRoot 'SetupWindow.cs'), (Join-Path $project 'TmdbConnection.cs'), $assemblyInfo

$maintenance = Join-Path $stage 'Nightframe Maintenance.exe'
& $csc @compilerArgs "/out:$maintenance" @sources
if ($LASTEXITCODE -ne 0) { throw 'Maintenance wizard compiling failed.' }
$setup = Join-Path $out 'Nightframe-Setup-x64.exe'
$candidate = Join-Path $stage 'Nightframe-Setup-x64.exe'
& $csc @compilerArgs "/resource:$archive,Nightframe.Payload" "/resource:$maintenance,Nightframe.Maintenance" "/out:$candidate" @sources
if ($LASTEXITCODE -ne 0) { throw 'Nightframe Setup compiling failed.' }
[IO.File]::Move($candidate, $setup, $true)
Get-Item -LiteralPath $setup | Select-Object FullName, Length
