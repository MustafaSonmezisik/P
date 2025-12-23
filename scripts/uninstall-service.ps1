# PostOra Windows Service Kaldırma Scripti
# Yönetici olarak çalıştırılmalıdır!

param(
    [string]$ServiceName = "PostOra",
    [string]$InstallPath = "C:\Services\PostOra",
    [switch]$KeepFiles
)

# Yönetici kontrolü
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Bu script Yonetici olarak calistirilmalidir!" -ForegroundColor Red
    Write-Host "PowerShell'i sag tiklayip 'Yonetici olarak calistir' secin." -ForegroundColor Yellow
    exit 1
}

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  PostOra Service Kaldirma" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host ""

# Servisi kontrol et
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if (-not $service) {
    Write-Host "Servis bulunamadi: $ServiceName" -ForegroundColor Yellow
} else {
    # Servisi durdur
    if ($service.Status -eq "Running") {
        Write-Host "Servis durduruluyor..." -ForegroundColor Yellow
        Stop-Service -Name $ServiceName -Force
        Start-Sleep -Seconds 2
    }
    
    # Servisi kaldır
    Write-Host "Servis kaldiriliyor..." -ForegroundColor Yellow
    sc.exe delete $ServiceName
    Start-Sleep -Seconds 2
    Write-Host "Servis kaldirildi." -ForegroundColor Green
}

# Dosyaları sil (isteğe bağlı)
if (-not $KeepFiles -and (Test-Path $InstallPath)) {
    Write-Host "Dosyalar siliniyor: $InstallPath" -ForegroundColor Yellow
    Remove-Item -Path $InstallPath -Recurse -Force
    Write-Host "Dosyalar silindi." -ForegroundColor Green
}

Write-Host ""
Write-Host "========================================" -ForegroundColor Green
Write-Host "  Kaldirma Tamamlandi!" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Green

