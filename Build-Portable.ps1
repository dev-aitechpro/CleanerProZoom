# Build-Portable.ps1
# Портативная версия Cleaner Neurocode: self-contained ZIP — рантайм зашит, установка не требуется.
# Версия берётся из csproj — единственный источник.

$ErrorActionPreference = "Stop"
$repoRoot = $PSScriptRoot
$csproj = Join-Path $repoRoot "CleanerProWPF\CleanerProWPF.csproj"

$csprojText = Get-Content $csproj -Raw
if ($csprojText -match '<Version>([^<]+)</Version>') {
    $version = $Matches[1]
} else {
    Write-Host "ERROR: <Version> не найден в csproj" -ForegroundColor Red
    exit 1
}
Write-Host "Version from csproj: $version" -ForegroundColor Cyan

$publishDir = Join-Path $repoRoot "installer\publish"

Write-Host "Publishing self-contained (win-x64)..." -ForegroundColor Yellow
dotnet publish $csproj -c Release -r win-x64 --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) { Write-Host "ERROR: publish failed" -ForegroundColor Red; exit 1 }

if (-not (Test-Path (Join-Path $publishDir "CleanerNeurocode.exe"))) {
    Write-Host "ERROR: CleanerNeurocode.exe не найден в публикации" -ForegroundColor Red
    exit 1
}

$portableDir = "CleanerNeurocode_${version}_Portable"
$zipFile = "CleanerNeurocode_${version}_Portable.zip"

if (Test-Path $portableDir) { Remove-Item $portableDir -Recurse -Force }
if (Test-Path $zipFile) { Remove-Item $zipFile -Force }

New-Item -ItemType Directory -Force -Path $portableDir | Out-Null
Write-Host "Copying files..." -ForegroundColor Yellow
Copy-Item "$publishDir\*" -Destination $portableDir -Recurse -Force
Remove-Item -Path "$portableDir\*.pdb" -Force -ErrorAction SilentlyContinue
Remove-Item -Path "$portableDir\*.xml" -Force -ErrorAction SilentlyContinue

@"
@echo off
title Cleaner Neurocode
color 0A
echo ============================================================
echo   Cleaner Neurocode v${version}
echo   Author: Neyrokod | Neuralis (Dev_Ai Tech)
echo ============================================================
echo.
echo Starting program...
start "" "%~dp0CleanerNeurocode.exe"
"@ | Out-File -FilePath "$portableDir\RUN.bat" -Encoding OEM

@"
Cleaner Neurocode v${version} Portable
======================================
Version: ${version}
Author: Neyrokod | Neuralis (Dev_Ai Tech)
Build Date: $(Get-Date -Format 'dd.MM.yyyy HH:mm')
Runtime: .NET 8.0 встроен (self-contained) — установка и докачки не требуются

HOW TO USE:
1. Extract the ZIP archive
2. Run RUN.bat or CleanerNeurocode.exe

CONTACTS:
- Telegram: https://t.me/dev_aitech
- GitHub: https://github.com/dev-aitechpro/CleanerProZoom

(c) 2026 Neyrokod | Neuralis (Dev_Ai Tech)
"@ | Out-File -FilePath "$portableDir\version.txt" -Encoding UTF8

Write-Host "Creating ZIP archive..." -ForegroundColor Yellow
Compress-Archive -Path "$portableDir\*" -DestinationPath $zipFile -Force

Write-Host ""
Write-Host "SUCCESS: $zipFile" -ForegroundColor Green
Write-Host ("Size: {0:N1} MB" -f ((Get-Item $zipFile).Length / 1MB))
