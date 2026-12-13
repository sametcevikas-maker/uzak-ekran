using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Discovery test for Media Foundation H.264 hardware encoders.
/// This test documents the approach for finding Intel Quick Sync / NVENC / AMF encoders via Media Foundation.
/// The actual implementation requires SharpDX.MediaFoundation or Windows.Media.MediaFoundation APIs.
///
/// Run this test on a Windows machine with Intel GPU to see available H.264 MFTs.
/// </summary>
public sealed class MediaFoundationH264DiscoveryTests
{
    private readonly ITestOutputHelper _output;

    public MediaFoundationH264DiscoveryTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void DocumentDiscoveryApproach()
    {
        _output.WriteLine("=== H.264 Encoder Discovery Approach ===");
        _output.WriteLine("");
        _output.WriteLine("To discover H.264 hardware encoders on Windows:");
        _output.WriteLine("");
        _output.WriteLine("1. Call MFStartup() to initialize Media Foundation");
        _output.WriteLine("2. Use MFTEnumEx with:");
        _output.WriteLine("   - Category: MFT_CATEGORY_VIDEO_ENCODER ({F79EAC7D-E545-438B-BDEA-F8493E7D2D06})");
        _output.WriteLine("   - Flags: MFTEnumFlag.Hardware | MFTEnumFlag.AsyncMFT | MFTEnumFlag.SyncMFT");
        _output.WriteLine("   - Input type: MFVideoFormat_NV12");
        _output.WriteLine("   - Output type: MFVideoFormat_H264");
        _output.WriteLine("3. For each returned IMFActivate:");
        _output.WriteLine("   - Get friendly name: MFT_FRIENDLY_NAME_Attribute");
        _output.WriteLine("   - Check hardware flag: MFT_ENUM_FLAG_Attribute & MFTEnumFlag.Hardware");
        _output.WriteLine("   - Check async support: MFT_ENUM_FLAG_Attribute & MFTEnumFlag.AsyncMFT");
        _output.WriteLine("   - Enumerate input types to verify NV12 support");
        _output.WriteLine("4. Call MFShutdown() to cleanup");
        _output.WriteLine("");
        _output.WriteLine("Expected hardware MFTs on this PC (Intel UHD 600 / Celeron):");
        _output.WriteLine("  - Intel Quick Sync Video H.264 Encoder MFT");
        _output.WriteLine("  - May also have Microsoft H.264 Encoder MFT (software)");
        _output.WriteLine("");
        _output.WriteLine("Key properties to configure on the encoder MFT:");
        _output.WriteLine("  - CODECAPI_AVLowLatencyMode = true");
        _output.WriteLine("  - CODECAPI_AVBitrate = target bitrate in bits/sec");
        _output.WriteLine("  - CODECAPI_AVBitrateMode = ConstantBitRate");
        _output.WriteLine("  - CODECAPI_VIDEO_ENCODER_GOP_SIZE = keyframe interval");
        _output.WriteLine("  - Output media type: H.264 Annex B (start codes)");
        _output.WriteLine("");
        _output.WriteLine("BGRA -> NV12 conversion needed (via Direct3D11 or MFT color converter)");
        _output.WriteLine("");
        _output.WriteLine("See: https://learn.microsoft.com/en-us/windows/win32/medfound/mft-enumeration");
        _output.WriteLine("See: https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-encoder-mft");

        // Test always passes - this is documentation
        Assert.True(true);
    }

    [Fact]
    public void CheckIntelGPUPresent()
    {
        // Check if Intel GPU is present (this PC has Intel UHD 600)
        var gpuInfo = GetGpuInfo();
        _output.WriteLine($"GPU Info: {gpuInfo}");

        var hasIntel = gpuInfo.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
                       gpuInfo.Contains("UHD", StringComparison.OrdinalIgnoreCase);

        if (hasIntel)
        {
            _output.WriteLine("Intel GPU detected - Quick Sync H.264 encoder should be available");
        }
        else
        {
            _output.WriteLine("No Intel GPU detected - hardware encoder may not be available");
        }

        // Test passes regardless
        Assert.True(true);
    }

    private static string GetGpuInfo()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "wmic",
                Arguments = "path win32_VideoController get name",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            proc!.WaitForExit(5000);
            return proc.StandardOutput.ReadToEnd().Trim();
        }
        catch
        {
            return "Unable to query GPU info";
        }
    }
}