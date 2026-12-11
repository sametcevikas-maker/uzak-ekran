# Hardware Encoder Test Script for UzakEkran Agent
# Run this on a Windows machine with GPU (NVIDIA/Intel/AMD)

Write-Host "=== UzakEkran Hardware Encoder Test ===" -ForegroundColor Cyan
Write-Host ""

# Check GPU
Write-Host "Detecting GPU..." -ForegroundColor Yellow
$gpu = Get-WmiObject Win32_VideoController | Select-Object Name, AdapterRAM, DriverVersion
$gpu | Format-Table -AutoSize
Write-Host ""

# Check Windows Version (WGC requires 1903+)
Write-Host "Windows Version:" -ForegroundColor Yellow
[System.Environment]::OSVersion.Version
Write-Host ""

# Check MediaFoundation
Write-Host "Checking MediaFoundation..." -ForegroundColor Yellow
$mfDll = "C:\Windows\System32\mf.dll"
if (Test-Path $mfDll) {
    Write-Host "MediaFoundation DLL found: $mfDll" -ForegroundColor Green
} else {
    Write-Host "MediaFoundation DLL NOT found!" -ForegroundColor Red
}
Write-Host ""

# Check SharpDX.MediaFoundation
Write-Host "Checking SharpDX.MediaFoundation..." -ForegroundColor Yellow
$sharpDxMf = "D:\Projeler\Uzak_Ekran\apps\agent-windows\src\UzakEkran.Agent.Encode\bin\Debug\net8.0-windows10.0.26100\SharpDX.MediaFoundation.dll"
if (Test-Path $sharpDxMf) {
    Write-Host "SharpDX.MediaFoundation found" -ForegroundColor Green
} else {
    Write-Host "SharpDX.MediaFoundation NOT found - run build first" -ForegroundColor Red
}
Write-Host ""

# Build the solution
Write-Host "Building solution..." -ForegroundColor Yellow
Set-Location "D:\Projeler\Uzak_Ekran\apps\agent-windows"
dotnet build --no-restore --configuration Debug
if ($LASTEXITCODE -ne 0) {
    Write-Host "Build FAILED!" -ForegroundColor Red
    exit 1
}
Write-Host "Build SUCCESS!" -ForegroundColor Green
Write-Host ""

# Test encoder initialization
Write-Host "Testing MediaFoundation H.264 Encoder..." -ForegroundColor Yellow
# This would require running the actual agent executable
Write-Host "To test fully, run: UzakEkran.Agent.exe" -ForegroundColor Cyan
Write-Host "Then check logs for: 'Hardware encoder initialized (Hardware: True)'" -ForegroundColor Cyan
Write-Host ""

Write-Host "=== Test Complete ===" -ForegroundColor Cyan
