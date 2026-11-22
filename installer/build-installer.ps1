# build-installer.ps1
# Сборка self-contained публикации + NSIS-инсталлятора.
# Версия берётся из csproj — единственный источник.

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $repoRoot "CleanerProWPF\CleanerProWPF.csproj"
$publishDir = Join-Path $PSScriptRoot "publish"

# Версия из csproj — единственный источник (XML-парс, не regex по сырому тексту)
[xml]$csprojXml = Get-Content $csproj
$version = $csprojXml.Project.PropertyGroup.Version | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($version)) {
    Write-Host "ERROR: <Version> не найден в csproj" -ForegroundColor Red
    exit 1
}
Write-Host "Version from csproj: $version" -ForegroundColor Cyan

# Поиск makensis
$makensis = @("C:\Program Files (x86)\NSIS\makensis.exe", "C:\Program Files\NSIS\makensis.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $makensis) { $makensis = Get-Command makensis.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source }
if (-not $makensis) {
    Write-Host "ERROR: makensis.exe не найден (установите NSIS)" -ForegroundColor Red
    exit 1
}

# Self-contained публикация
Write-Host "Publishing (self-contained, win-x64)..." -ForegroundColor Yellow
dotnet publish $csproj -c Release -r win-x64 --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) { Write-Host "ERROR: publish failed" -ForegroundColor Red; exit 1 }

if (-not (Test-Path (Join-Path $publishDir "CleanerNeurocode.exe"))) {
    Write-Host "ERROR: CleanerNeurocode.exe не найден в публикации" -ForegroundColor Red
    exit 1
}

# Инсталлятор
Write-Host "Building installer with NSIS..." -ForegroundColor Yellow
& $makensis "/DPRODUCT_VERSION=$version" (Join-Path $PSScriptRoot "installer.nsi")
if ($LASTEXITCODE -ne 0) { Write-Host "ERROR: makensis failed" -ForegroundColor Red; exit 1 }

$setup = Join-Path $PSScriptRoot "CleanerNeurocode_${version}_Setup.exe"
Write-Host ""
Write-Host "SUCCESS: $setup" -ForegroundColor Green
Write-Host ("Size: {0:N1} MB" -f ((Get-Item $setup).Length / 1MB))
