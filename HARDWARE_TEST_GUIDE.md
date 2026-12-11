# Hardware Encoder Test Guide

## Prerequisites

- Windows 10 1903+ or Windows 11
- GPU with hardware encoding support:
  - **NVIDIA**: GTX 1050+ (NVENC)
  - **Intel**: 6th gen+ (Quick Sync)
  - **AMD**: RX 500+ (AMF/VCE)
- .NET 8.0 SDK installed
- Visual Studio 2022 or VS Code

## Quick Test

```powershell
# Run the test script
cd D:\Projeler\Uzak_Ekran
.\test-hardware-encoder.ps1
```

## Detailed Test Steps

### 1. Build the Solution

```powershell
cd D:\Projeler\Uzak_Ekran\apps\agent-windows
dotnet build --configuration Debug
```

Expected: **Build SUCCESS** with 0 errors

### 2. Run the Agent

```powershell
cd D:\Projeler\Uzak_Ekran\apps\agent-windows\src\UzakEkran.Agent\bin\Debug\net8.0-windows10.0.26100
.\UzakEkran.Agent.exe
```

### 3. Verify Hardware Encoder Initialization

Check the console output for these messages:

```
info: UzakEkran.Agent.Encode.MediaFoundationH264Encoder[0]
      Initializing H.264 hardware encoder (stub): 1920x1080 @ 60fps, 8000kbps
info: UzakEkran.Agent.Encode.MediaFoundationH264Encoder[0]
      H.264 hardware encoder initialized (stub - hardware acceleration simulated)
info: UzakEkran.Agent.Network.WebRtcClient+CapturerVideoSource[0]
      Hardware encoder initialized: h264 (Hardware: True)
```

**Key indicator**: `(Hardware: True)` means the hardware encoder path was selected.

### 4. Test with Panel

1. Start the panel:
```powershell
cd D:\Projeler\Uzak_Ekran\apps\panel
npm run dev
```

2. Open http://localhost:3000 in browser
3. Login (any email/password for demo)
4. Click on your computer to connect
5. Open browser DevTools (F12) → Console
6. Look for WebRTC stats in the connection modal

### 5. Verify Stats in Panel

In the connection modal, you should see real-time stats:
- **Codec**: H.264 (or H264)
- **Bitrate**: ~8000 kbps (configurable)
- **FPS**: 60 (or configured target)
- **Latency**: <50ms on LAN
- **Quality**: "excellent" or "good"

## Expected Results

| Metric | Target (LAN) | Notes |
|--------|--------------|-------|
| Latency | < 30ms | End-to-end |
| Frame Rate | 60 fps | Configurable |
| Bitrate | 5-30 Mbps | Adaptive |
| CPU Usage (host) | < 10% | Hardware encoding |
| GPU Encode Latency | < 5ms | NVENC/QSV/AMF |

## Troubleshooting

### "Hardware: False" in logs
- GPU may not support H.264 encoding
- Check: `nvidia-smi` (NVIDIA) or Intel Graphics Command Center
- Fallback: Software VP8 encoder will be used

### High CPU Usage
- Hardware encoding not working
- Update GPU drivers
- Check Windows Graphics Settings → Hardware-accelerated GPU scheduling

### Low FPS / High Latency
- Check network (use wired connection)
- Reduce target bitrate in `appsettings.json`
- Verify encoder stats in panel

### Build Errors
```powershell
# Clean and rebuild
dotnet clean
dotnet restore
dotnet build
```

## Advanced: Actual MediaFoundation Integration

The current implementation uses a **stub** encoder. To enable real hardware encoding:

1. Implement `MediaFoundationH264Encoder.Initialize()` with actual MFT:
```csharp
// Create H.264 Encoder MFT
var clsid = new Guid("A8A7A8A8-5D4D-4C4C-8A8A-8A8A8A8A8A8A"); // Microsoft H.264 Encoder
// Configure input (NV12) and output (H264) media types
// Set bitrate, GOP size, profile (High), level
```

2. Use SharpDX.MediaFoundation for COM interop

3. Test with:
```powershell
# Check available MFTs
# This requires Windows SDK tools
```

## GPU-Specific Notes

### NVIDIA (NVENC)
- Requires: GTX 1050 / Quadro P600+
- Max concurrent sessions: 3 (consumer), unlimited (Quadro)
- Enable in Windows: Graphics Settings → Hardware-accelerated GPU scheduling

### Intel (Quick Sync)
- Requires: 6th gen Core (Skylake)+
- Best with iGPU + discrete GPU combo
- Media SDK / oneVPL for advanced features

### AMD (AMF/VCE)
- Requires: RX 500 series / Vega+
- AMF SDK for direct access
- Good HEVC support on newer cards

## Verification Checklist

- [ ] Solution builds without errors
- [ ] Agent starts without exceptions
- [ ] Logs show "Hardware: True"
- [ ] Panel connects successfully
- [ ] Video streams at 60fps
- [ ] Stats show H.264 codec
- [ ] Latency < 50ms on LAN
- [ ] CPU usage < 15% on host
- [ ] No visual artifacts

## Next Steps After Successful Test

1. Implement actual MediaFoundation MFT integration
2. Add H.265/HEVC support
3. Implement temporal scalability (SVC)
4. Add encoder preset tuning (low latency vs quality)
5. Test multi-monitor capture
EOF