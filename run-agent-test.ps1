#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Runs the UzakEkran Agent with hardware encoder test configuration.
#>

param(
    [string]$ConfigPath = "D:\Projeler\Uzak_Ekran\apps\agent-windows\src\UzakEkran.Agent\appsettings.json",
    [switch]$Verbose
)

Write-Host "=== UzakEkran Agent Hardware Encoder Test ===" -ForegroundColor Cyan
Write-Host ""

# Check if build exists
$exePath = "D:\Projeler\Uzak_Ekran\apps\agent-windows\src\UzakEkran.Agent\bin\Debug\net8.0-windows10.0.26100\UzakEkran.Agent.exe"
if (-not (Test-Path $exePath)) {
    Write-Host "Building solution first..." -ForegroundColor Yellow
    Set-Location "D:\Projeler\Uzak_Ekran\apps\agent-windows"
    dotnet build --configuration Debug
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Build FAILED!" -ForegroundColor Red
        exit 1
    }
}

# Check appsettings.json
if (-not (Test-Path $ConfigPath)) {
    Write-Host "Creating test appsettings.json..." -ForegroundColor Yellow
    $testConfig = @{
        Agent = @{
            NodeId = "test-node-" + [Guid]::NewGuid().ToString().Substring(0,8)
            ControlPlaneUrl = "http://localhost:8080"
            PrivateKey = "test-private-key"
            PublicKey = "test-public-key"
            Capture = @{
                TargetFps = 60
                MaxBitrateKbps = 30000
                MinBitrateKbps = 500
                PreferredCodec = "h264"
                HardwareEncoding = $true
                CursorCapture = $true
                DirtyRegionTracking = $true
                KeyframeInterval = 60
            }
            Network = @{
                StunServers = "stun.l.google.com:19302,stun1.l.google.com:19302"
                TargetFrameRate = 60
                TargetBitrateKbps = 8000
                EnableHardwareEncoding = $true
                PreferredCodec = "h264"
            }
            Input = @{
                EnableInjection = $true
                HighDpiAware = $true
            }
            Logging = @{
                Level = "Debug"
                FilePath = "C:\ProgramData\UzakEkran\Logs\agent-.log"
            }
        }
    } | ConvertTo-Json -Depth 5
    $testConfig | Out-File -FilePath $ConfigPath -Encoding utf8
    Write-Host "Test config created at: $ConfigPath" -ForegroundColor Green
}

Write-Host ""
Write-Host "Starting Agent with Hardware Encoder Test..." -ForegroundColor Cyan
Write-Host "Watch for these log messages:" -ForegroundColor Yellow
Write-Host "  - 'H.264 hardware encoder initialized (stub - hardware acceleration simulated)'" -ForegroundColor Gray
Write-Host "  - 'Hardware encoder initialized: h264 (Hardware: True)'" -ForegroundColor Gray
Write-Host ""
Write-Host "Press Ctrl+C to stop" -ForegroundColor Gray
Write-Host ""

# Run the agent
& $exePath

Write-Host ""
Write-Host "Agent stopped." -ForegroundColor Cyan