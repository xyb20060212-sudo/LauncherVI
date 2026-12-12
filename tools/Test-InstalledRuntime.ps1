[CmdletBinding()]
param([string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'LauncherVI.csproj'
$prereqProject = Join-Path $root 'bootstrap\Prereq\LauncherVI.Prereq.csproj'
$publishRoot = Join-Path (Split-Path $root -Parent) '.preview\installed-runtime-test'
$appDir = Join-Path $publishRoot 'app'
$prereqDir = Join-Path $publishRoot 'prereq'
$dotnet = if ($env:LAUNCHER_DOTNET) { $env:LAUNCHER_DOTNET } elseif ($env:DOTNET_ROOT) { Join-Path $env:DOTNET_ROOT 'dotnet.exe' } else { 'dotnet' }

if (Test-Path $publishRoot) { Remove-Item $publishRoot -Recurse -Force }
New-Item -ItemType Directory -Path $publishRoot -Force | Out-Null

Write-Host '== Publish self-contained Windows App SDK + .NET app'
& $dotnet publish $project -c $Configuration -r win-x64 --self-contained true `
    -p:Platform=x64 -p:WindowsAppSDKSelfContained=true -p:LauncherSelfContained=true `
    -p:LauncherSkipNativeBootstrap=true -p:PublishSingleFile=false -o $appDir `
    "-p:UpdateTrustConfigurationFile=$((Resolve-Path (Join-Path $root 'Updates\trust.alpha.json')).Path)" -v minimal
if ($LASTEXITCODE -ne 0) { throw "App publish failed with exit code $LASTEXITCODE" }

Write-Host '== Publish prerequisite checker'
& $dotnet publish $prereqProject -c $Configuration -o $prereqDir -p:Platform=x64 -v minimal
if ($LASTEXITCODE -ne 0) { throw "Prerequisite publish failed with exit code $LASTEXITCODE" }

$runtimeConfig = Join-Path $appDir 'LauncherVI.runtimeconfig.json'
if (-not (Test-Path $runtimeConfig)) { throw 'Missing LauncherVI.runtimeconfig.json.' }
$config = Get-Content $runtimeConfig -Raw | ConvertFrom-Json
if (-not $config.runtimeOptions.includedFrameworks) { throw 'App publish is not self-contained.' }
$requiredRuntime = @(
    'hostfxr.dll',
    'hostpolicy.dll',
    'coreclr.dll',
    'System.Private.CoreLib.dll',
    'Microsoft.Windows.SDK.NET.dll',
    'Microsoft.WindowsAppRuntime.dll',
    'Microsoft.UI.Xaml.dll',
    'Microsoft.WindowsAppRuntime.pri',
    'WinRT.Runtime.dll'
)
foreach ($required in $requiredRuntime) {
    if (-not (Test-Path (Join-Path $appDir $required))) { throw "Missing self-contained runtime file: $required" }
}
$sizeMB = [math]::Round(((Get-ChildItem $appDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), 1)
Write-Host ("Self-contained app payload size: {0:N1} MB" -f $sizeMB)
if ($sizeMB -lt 80) { throw "Payload only $sizeMB MB - runtime appears missing." }
Write-Host "Installed app output: $appDir"
Write-Host "Prerequisite checker output: $prereqDir"
Write-Host 'PASS: bundled .NET + Windows App SDK; no machine-wide Windows App Runtime required.'
