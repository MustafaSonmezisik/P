# PostOra Publish Scripti
# Self-contained Windows x64 build oluşturur

param(
    [string]$Configuration = "Release",
    [string]$OutputPath = "..\publish",
    [string]$Runtime = "win-x64"
)

$projectRoot = Split-Path $PSScriptRoot -Parent
$projectPath = Join-Path $projectRoot "src\PostOra.Api\PostOra.Api.csproj"
$publishPath = Join-Path $projectRoot "publish"

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  PostOra Publish" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host ""

# Mevcut publish klasörünü temizle
if (Test-Path $publishPath) {
    Write-Host "Mevcut publish klasoru temizleniyor..." -ForegroundColor Yellow
    Remove-Item -Path $publishPath -Recurse -Force
}

# Publish
Write-Host "Proje derleniyor ve yayinlaniyor..." -ForegroundColor Green
Write-Host "Konfigürasyon: $Configuration" -ForegroundColor White
Write-Host "Runtime: $Runtime" -ForegroundColor White
Write-Host ""

Set-Location $projectRoot

dotnet publish $projectPath `
    -c $Configuration `
    -o $publishPath `
    --self-contained `
    -r $Runtime `
    /p:PublishSingleFile=false `
    /p:IncludeNativeLibrariesForSelfExtract=true

if ($LASTEXITCODE -eq 0) {
    Write-Host ""
    Write-Host "========================================" -ForegroundColor Green
    Write-Host "  Publish Tamamlandi!" -ForegroundColor Green
    Write-Host "========================================" -ForegroundColor Green
    Write-Host ""
    Write-Host "Cikti: $publishPath" -ForegroundColor White
    Write-Host ""
    Write-Host "Sonraki Adimlar:" -ForegroundColor Yellow
    Write-Host "  1. Konsolda calistirmak icin:" -ForegroundColor White
    Write-Host "     cd publish; .\PostOra.Api.exe" -ForegroundColor Cyan
    Write-Host ""
    Write-Host "  2. Windows Service olarak kurmak icin:" -ForegroundColor White
    Write-Host "     .\scripts\install-service.ps1" -ForegroundColor Cyan
} else {
    Write-Host ""
    Write-Host "Publish basarisiz!" -ForegroundColor Red
    exit 1
}

