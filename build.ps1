# Builds a self-contained, single-file JetKVM.exe into .\dist (no .NET install needed to run it).
# Usage: .\build.ps1 [-Runtime win-x64|win-arm64] [-SkipTests]
param(
    [ValidateSet('win-x64', 'win-arm64')] [string]$Runtime = 'win-x64',
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not $SkipTests) {
    dotnet test --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}

$out = Join-Path $PSScriptRoot "dist\$Runtime"

# A running copy locks the exe, and the SDK then fails with an unhelpful bundler error.
$exePath = Join-Path $out 'JetKVM.exe'
$running = Get-Process JetKVM -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exePath }
if ($running) {
    throw "JetKVM.exe from $out is running (PID $($running.Id -join ', ')). Close it and run the build again."
}
dotnet publish src\JetKVM.Desktop\JetKVM.Desktop.csproj --nologo -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }

$exe = Join-Path $out 'JetKVM.exe'
Write-Host ("Built {0} ({1:N1} MB)" -f $exe, ((Get-Item $exe).Length / 1MB))
