# Builds GlassDock.
#   powershell -ExecutionPolicy Bypass -File build.ps1            # debug build (fast) -> src\GlassDock\bin\Debug
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Release   # release build      -> artifacts\GlassDock
#
# The build runs at idle CPU priority with a single MSBuild node and no build
# servers left running, so it does not slow down a game in the foreground.
param([switch]$Release)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source }
if (-not $dotnet) { throw ".NET 10 SDK not found: https://dotnet.microsoft.com/download" }
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_CLI_UI_LANGUAGE = 'en'

$project = "$root\src\GlassDock\GlassDock.csproj"
if ($Release) {
    # Self-contained: the output runs on any PC without a .NET install.
    $cmd = "publish `"$project`" -c Release --self-contained true -o `"$root\artifacts\GlassDock`""
} else {
    $cmd = "build `"$project`" -c Debug"
}
$log = "$root\artifacts\build.log"
New-Item -ItemType Directory -Force "$root\artifacts" | Out-Null

# 'start /LOW' runs dotnet (and every compiler process it spawns) at idle priority.
cmd /c "start `"`" /LOW /B /WAIT `"$dotnet`" $cmd -m:1 --disable-build-servers -nologo > `"$log`" 2>&1"
$errors = Select-String -Path $log -Pattern ': error ' | ForEach-Object { $_.Line } | Select-Object -Unique
if ($errors) { $errors; throw "Build failed (see $log)" }
Write-Host "Build succeeded." -ForegroundColor Green
