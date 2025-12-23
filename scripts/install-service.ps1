# PostOra Windows Service Kurulum Scripti
# Yönetici olarak çalıştırılmalıdır!

param(
    [string]$ServiceName = "PostOra",
    [string]$DisplayName = "PostOra Migration Service",
    [string]$Description = "Oracle to PostgreSQL Data Migration Service",
    [string]$InstallPath = "C:\Services\PostOra"
)

# Yönetici kontrolü
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Bu script Yonetici olarak calistirilmalidir!" -ForegroundColor Red
    Write-Host "PowerShell'i sag tiklayip 'Yonetici olarak calistir' secin." -ForegroundColor Yellow
    exit 1
}

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  PostOra Service Kurulumu" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host ""

# Mevcut servisi kontrol et
$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existingService) {
    Write-Host "Mevcut servis bulundu. Durduruluyor..." -ForegroundColor Yellow
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    
    Write-Host "Mevcut servis kaldiriliyor..." -ForegroundColor Yellow
    sc.exe delete $ServiceName
    Start-Sleep -Seconds 2
}

# Kurulum klasörünü oluştur
if (-not (Test-Path $InstallPath)) {
    Write-Host "Kurulum klasoru olusturuluyor: $InstallPath" -ForegroundColor Green
    New-Item -ItemType Directory -Path $InstallPath -Force | Out-Null
}

# Publish edilmiş dosyaları kontrol et
$publishPath = Join-Path $PSScriptRoot "..\publish"
$exePath = Join-Path $publishPath "PostOra.Api.exe"

if (-not (Test-Path $exePath)) {
    Write-Host "Publish klasoru bulunamadi!" -ForegroundColor Red
    Write-Host "Once projeyi publish edin:" -ForegroundColor Yellow
    Write-Host "  dotnet publish src/PostOra.Api/PostOra.Api.csproj -c Release -o publish --self-contained -r win-x64" -ForegroundColor White
    exit 1
}

# Dosyaları kopyala
Write-Host "Dosyalar kopyalaniyor..." -ForegroundColor Green
Copy-Item -Path "$publishPath\*" -Destination $InstallPath -Recurse -Force

# Servisi oluştur
$servicePath = Join-Path $InstallPath "PostOra.Api.exe"
Write-Host "Servis olusturuluyor..." -ForegroundColor Green

$params = @{
    Name = $ServiceName
    BinaryPathName = $servicePath
    DisplayName = $DisplayName
    Description = $Description
    StartupType = "Automatic"
}

New-Service @params

# Servisi başlat
Write-Host "Servis baslatiliyor..." -ForegroundColor Green
Start-Service -Name $ServiceName

# Sonuç
$service = Get-Service -Name $ServiceName
Write-Host ""
Write-Host "========================================" -ForegroundColor Green
Write-Host "  Kurulum Tamamlandi!" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Green
Write-Host ""
Write-Host "Servis Adi: $ServiceName" -ForegroundColor White
Write-Host "Durum: $($service.Status)" -ForegroundColor White
Write-Host "Kurulum Yolu: $InstallPath" -ForegroundColor White
Write-Host ""
Write-Host "Web Arayuzu: http://localhost:5000" -ForegroundColor Cyan
Write-Host "Hangfire: http://localhost:5000/hangfire" -ForegroundColor Cyan
Write-Host ""
Write-Host "Servis Yonetimi:" -ForegroundColor Yellow
Write-Host "  Durdur: Stop-Service $ServiceName" -ForegroundColor White
Write-Host "  Baslat: Start-Service $ServiceName" -ForegroundColor White
Write-Host "  Yeniden Baslat: Restart-Service $ServiceName" -ForegroundColor White

