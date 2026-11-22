# Build-Portable.ps1
# Создание портативной версии Cleaner Neurocode

$ErrorActionPreference = "Stop"

Write-Host "========================================" -ForegroundColor Gray
Write-Host "  Cleaner Neurocode - Portable Builder" -ForegroundColor Magenta
Write-Host "========================================" -ForegroundColor Gray
Write-Host ""

# Путь к собранным файлам
$releasePath = "CleanerProWPF\bin\Release\net8.0-windows"

# Проверка наличия файлов
if (-not (Test-Path "$releasePath\CleanerNeurocode.exe")) {
    Write-Host "ERROR: CleanerNeurocode.exe not found!" -ForegroundColor Red
    Write-Host "Build project in Release first." -ForegroundColor Yellow
    Write-Host "Run: dotnet build -c Release" -ForegroundColor Gray
    exit 1
}

Write-Host "Found: $releasePath\CleanerNeurocode.exe" -ForegroundColor Green

# Создаём папку для портативной версии
$portableDir = "CleanerNeurocode_v1.1_Portable"
$zipFile = "CleanerNeurocode_v1.1_Portable.zip"

# Очистка
if (Test-Path $portableDir) { Remove-Item -Path $portableDir -Recurse -Force }
if (Test-Path $zipFile) { Remove-Item -Path $zipFile -Force }

# Создаём папку
New-Item -ItemType Directory -Force -Path $portableDir | Out-Null

# Копируем все файлы
Write-Host "Copying files..." -ForegroundColor Yellow
Copy-Item "$releasePath\*" -Destination $portableDir -Recurse -Force

# Удаляем лишние файлы
Remove-Item -Path "$portableDir\*.pdb" -Force -ErrorAction SilentlyContinue
Remove-Item -Path "$portableDir\*.xml" -Force -ErrorAction SilentlyContinue

# Создаём RUN.bat
@"
@echo off
title Cleaner Neurocode
color 0A
echo ============================================================
echo   Cleaner Neurocode v1.1
echo   Author: Neyrokod | Neuralis (Dev_Ai Tech)
echo ============================================================
echo.
echo Starting program...
start "" "%~dp0CleanerNeurocode.exe"
"@ | Out-File -FilePath "$portableDir\RUN.bat" -Encoding OEM

# Создаём version.txt
@"
Cleaner Neurocode v1.1 Portable
===============================
Version: 1.1
Author: Neyrokod | Neuralis (Dev_Ai Tech)
Build Date: $(Get-Date -Format 'dd.MM.yyyy HH:mm')
Framework: .NET 8.0 (requires .NET Desktop Runtime until v1.1 self-contained release)

HOW TO USE:
1. Extract the ZIP archive
2. Run RUN.bat or CleanerNeurocode.exe

CONTACTS:
- Telegram: https://t.me/dev_aitech
- GitHub: https://github.com/dev-aitechpro/CleanerProZoom

(c) 2026 Neyrokod | Neuralis (Dev_Ai Tech)
"@ | Out-File -FilePath "$portableDir\version.txt" -Encoding UTF8

# Создаём ZIP архив
Write-Host "Creating ZIP archive..." -ForegroundColor Yellow
Compress-Archive -Path "$portableDir\*" -DestinationPath $zipFile -Force

Write-Host ""
Write-Host "========================================" -ForegroundColor Gray
Write-Host "  SUCCESS!" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Gray
Write-Host ""
Write-Host "Portable version created:" -ForegroundColor Cyan
Write-Host "  $zipFile" -ForegroundColor White
Write-Host ""
Write-Host "Size: $([math]::Round((Get-Item $zipFile).Length / 1MB, 2)) MB" -ForegroundColor Gray
Write-Host ""
Write-Host "To test:" -ForegroundColor Yellow
Write-Host "  1. Extract $zipFile" -ForegroundColor White
Write-Host "  2. Run $portableDir\RUN.bat" -ForegroundColor White
Write-Host ""

pause