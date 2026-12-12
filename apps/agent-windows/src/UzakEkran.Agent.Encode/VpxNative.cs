using System;
using System.Runtime.InteropServices;
using vpxmd;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// The few libvpx entry points that the SIPSorceryMedia.Encoders bindings do not expose in a usable
/// form. Everything goes to the same native library (vpxmd.dll, shipped in that package).
/// </summary>
internal static class VpxNative
{
    private const string Library = "vpxmd";

    /// <summary>VPX_ENCODER_ABI_VERSION of the bundled vpxmd.dll (the value SIPSorcery's Vp8Codec uses).</summary>
    public const int EncoderAbiVersion = 23;

    /// <summary>VPX_DL_REALTIME: return as soon as possible.</summary>
    public const uint DeadlineRealtime = 1;

    /// <summary>VPX_EFLAG_FORCE_KF.</summary>
    public const int FlagForceKeyFrame = 1;

    /// <summary>VPX_FRAME_IS_KEY.</summary>
    public const uint FrameIsKey = 1;

    /// <summary>VPX_CODEC_CX_FRAME_PKT.</summary>
    public const int PacketKindFrame = 0;

    /// <summary>VPX_ERROR_RESILIENT_DEFAULT.</summary>
    public const uint ErrorResilientDefault = 1;

    // vpx_codec_cx_pkt_t on x64: kind (int) at 0, then the data union at 8.
    // data.frame: buf (void*) +0, sz (size_t) +8, pts +16, duration +24, flags +28.
    private const int PacketBufOffset = 8;
    private const int PacketSizeOffset = 16;
    private const int PacketFlagsOffset = 36;

    /// <summary>
    /// vpx_codec_control_ is variadic. On Windows x64 an integer variadic argument is passed exactly
    /// like a fixed one, so declaring the value as a third int is correct there.
    /// </summary>
    [DllImport(Library, EntryPoint = "vpx_codec_control_", CallingConvention = CallingConvention.Cdecl)]
    private static extern VpxCodecErrT CodecControlInt(IntPtr ctx, int controlId, int value);

    [DllImport(Library, EntryPoint = "vpx_codec_get_cx_data", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CodecGetCxData(IntPtr ctx, ref IntPtr iterator);

    [DllImport(Library, EntryPoint = "vpx_codec_err_to_string", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr CodecErrToString(VpxCodecErrT error);

    public static VpxCodecErrT Control(VpxCodecCtx ctx, Vp8eEncControlId control, int value)
        => CodecControlInt(ctx.__Instance, (int)control, value);

    /// <summary>
    /// Reads the next compressed frame packet. Returns false when the encoder has no more packets.
    /// Non-frame packets (stats, PSNR) are skipped.
    /// </summary>
    public static bool TryGetFramePacket(VpxCodecCtx ctx, ref IntPtr iterator, out byte[] data, out bool isKeyFrame)
    {
        while (true)
        {
            var packet = CodecGetCxData(ctx.__Instance, ref iterator);
            if (packet == IntPtr.Zero)
            {
                data = Array.Empty<byte>();
                isKeyFrame = false;
                return false;
            }

            if (Marshal.ReadInt32(packet) != PacketKindFrame)
            {
                continue;
            }

            var buffer = Marshal.ReadIntPtr(packet, PacketBufOffset);
            var size = Marshal.ReadInt64(packet, PacketSizeOffset);
            var flags = (uint)Marshal.ReadInt32(packet, PacketFlagsOffset);

            data = new byte[checked((int)size)];
            if (size > 0)
            {
                Marshal.Copy(buffer, data, 0, data.Length);
            }
            isKeyFrame = (flags & FrameIsKey) != 0;
            return true;
        }
    }

    public static string Describe(VpxCodecErrT error)
    {
        try
        {
            var text = CodecErrToString(error);
            return text == IntPtr.Zero ? error.ToString() : Marshal.PtrToStringAnsi(text) ?? error.ToString();
        }
        catch (Exception)
        {
            return error.ToString();
        }
    }
}
