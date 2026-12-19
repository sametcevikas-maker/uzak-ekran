using System;
using System.Runtime.InteropServices;

namespace UzakEkran.Agent.Encode.MediaFoundation;

/// <summary>
/// The small part of Media Foundation the H.264 encoder needs, called through the COM vtables
/// directly. SharpDX.MediaFoundation is not used for this: its Transform.ProcessOutput never
/// copies the MFT's output sample back, so the output of a hardware encoder (which allocates
/// its own samples) is lost and leaked.
/// </summary>
/// <remarks>
/// Every method returns the HRESULT; pointers are raw COM pointers the caller releases with
/// <see cref="Release"/>. Vtable slots follow mfobjects.h / mftransform.h / strmif.h.
/// </remarks>
internal static unsafe class MfNative
{
    // ---- HRESULTs ----
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int MF_E_INVALIDMEDIATYPE = unchecked((int)0xC00D36B4);
    public const int MF_E_NOTACCEPTING = unchecked((int)0xC00D36B5);
    public const int MF_E_NO_MORE_TYPES = unchecked((int)0xC00D36B9);
    public const int MF_E_ATTRIBUTENOTFOUND = unchecked((int)0xC00D36E6);
    public const int MF_E_NO_EVENTS_AVAILABLE = unchecked((int)0xC00D3E80);
    public const int MF_E_SHUTDOWN = unchecked((int)0xC00D3E85);
    public const int MF_E_TRANSFORM_TYPE_NOT_SET = unchecked((int)0xC00D6D60);
    public const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
    public const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);

    public static bool Failed(int hr) => hr < 0;

    // ---- MFStartup ----
    public const int MF_VERSION = 0x00020070;
    public const int MFSTARTUP_LITE = 1;

    // ---- MFTEnumEx flags ----
    public const uint MFT_ENUM_FLAG_SYNCMFT = 0x1;
    public const uint MFT_ENUM_FLAG_ASYNCMFT = 0x2;
    public const uint MFT_ENUM_FLAG_HARDWARE = 0x4;
    public const uint MFT_ENUM_FLAG_LOCALMFT = 0x10;
    public const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x40;

    // ---- MFT messages, stream flags, events ----
    public const int MFT_MESSAGE_COMMAND_FLUSH = 0;
    public const int MFT_MESSAGE_COMMAND_DRAIN = 1;
    public const int MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000;
    public const int MFT_MESSAGE_NOTIFY_END_STREAMING = 0x10000001;
    public const int MFT_MESSAGE_NOTIFY_END_OF_STREAM = 0x10000002;
    public const int MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;

    public const uint MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x100;
    public const uint MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES = 0x200;

    public const uint MEError = 1;
    public const uint METransformNeedInput = 601;
    public const uint METransformHaveOutput = 602;
    public const uint METransformDrainComplete = 603;

    public const uint MF_EVENT_FLAG_NO_WAIT = 1;
    public const uint MF_16_BYTE_ALIGNMENT = 0xF;

    // ---- GUIDs ----
    public static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid MFT_CATEGORY_VIDEO_DECODER = new("d6c02d4b-6833-45b4-971a-05a4b04bab91");
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_NV12 = new("3231564e-0000-0010-8000-00aa00389b71");

    public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MF_MT_YUV_MATRIX = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    public static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    public static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");

    public static readonly Guid MF_TRANSFORM_ASYNC = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
    public static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    public static readonly Guid MF_LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid MFT_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    public static readonly Guid MFT_ENUM_HARDWARE_VENDOR_ID_Attribute = new("3aecb0cc-035b-4bcc-8185-2b8d551ef3af");

    public static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    public static readonly Guid IID_IMFMediaEventGenerator = new("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d");
    public static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    public static readonly Guid IID_IMFShutdown = new("97ec2ea4-0e42-4937-97ac-9d6d328824e1");

    public static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid CODECAPI_AVEncCommonQualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");

    public const uint eAVEncCommonRateControlMode_CBR = 0;
    public const uint eAVEncH264VProfile_Base = 66;
    public const uint eAVEncH264VProfile_ConstrainedBase = 256;
    public const uint eAVEncH264VProfile_Main = 77;
    public const uint MFVideoInterlace_Progressive = 2;
    public const uint MFVideoTransferMatrix_BT601 = 2;
    public const uint MFNominalRange_16_235 = 2;

    // ---- Structures ----
    [StructLayout(LayoutKind.Sequential)]
    public struct RegisterTypeInfo
    {
        public Guid MajorType;
        public Guid Subtype;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputStreamInfo
    {
        public uint Flags;
        public uint Size;
        public uint Alignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputDataBuffer
    {
        public uint StreamId;
        public IntPtr Sample;
        public uint Status;
        public IntPtr Events;
    }

    /// <summary>VARIANT (24 bytes on x64) for the few ICodecAPI value types used here.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct Variant
    {
        public const ushort VT_BOOL = 11;
        public const ushort VT_UI4 = 19;

        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public uint UInt32;
        [FieldOffset(8)] public short Bool;

        public static Variant FromUInt32(uint value) => new() { Vt = VT_UI4, UInt32 = value };
        public static Variant FromBool(bool value) => new() { Vt = VT_BOOL, Bool = (short)(value ? -1 : 0) };
    }

    // ---- mfplat.dll ----
    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFTEnumEx(Guid category, uint flags, RegisterTypeInfo* inputType, RegisterTypeInfo* outputType, IntPtr* activates, uint* count);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMediaType(IntPtr* mediaType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateSample(IntPtr* sample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateAlignedMemoryBuffer(uint maxLength, uint alignmentFlags, IntPtr* buffer);

    // ---- IUnknown ----
    public static void Release(IntPtr unknown)
    {
        if (unknown != IntPtr.Zero)
        {
            Marshal.Release(unknown);
        }
    }

    public static int QueryInterface(IntPtr unknown, Guid iid, out IntPtr result) =>
        Marshal.QueryInterface(unknown, ref iid, out result);

    private static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    // ---- IMFAttributes (also IMFMediaType, IMFSample, IMFActivate, IMFMediaEvent) ----
    public static int GetUInt32(IntPtr attributes, Guid key, out uint value)
    {
        uint v = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(attributes, 7))(attributes, &key, &v);
        value = v;
        return hr;
    }

    public static int GetUInt64(IntPtr attributes, Guid key, out ulong value)
    {
        ulong v = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Slot(attributes, 8))(attributes, &key, &v);
        value = v;
        return hr;
    }

    public static int GetGuid(IntPtr attributes, Guid key, out Guid value)
    {
        Guid v = default;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attributes, 10))(attributes, &key, &v);
        value = v;
        return hr;
    }

    public static string? GetString(IntPtr attributes, Guid key)
    {
        IntPtr text = IntPtr.Zero;
        uint length = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint*, int>)Slot(attributes, 13))(attributes, &key, &text, &length);
        if (Failed(hr) || text == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return Marshal.PtrToStringUni(text, (int)length);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    public static byte[]? GetBlob(IntPtr attributes, Guid key)
    {
        uint size = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(attributes, 14))(attributes, &key, &size);
        if (Failed(hr) || size == 0)
        {
            return null;
        }
        var blob = new byte[size];
        uint written = 0;
        fixed (byte* p = blob)
        {
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, uint, uint*, int>)Slot(attributes, 15))(attributes, &key, p, size, &written);
        }
        return Failed(hr) ? null : blob.AsSpan(0, (int)written).ToArray();
    }

    public static int SetUInt32(IntPtr attributes, Guid key, uint value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value);

    public static int SetUInt64(IntPtr attributes, Guid key, ulong value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &key, value);

    public static int SetGuid(IntPtr attributes, Guid key, Guid value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value);

    public static ulong Pack(uint high, uint low) => ((ulong)high << 32) | low;

    // ---- IMFActivate ----
    public static int ActivateObject(IntPtr activate, Guid iid, out IntPtr result)
    {
        IntPtr p = IntPtr.Zero;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(activate, 33))(activate, &iid, &p);
        result = p;
        return hr;
    }

    public static int ShutdownObject(IntPtr activate) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(activate, 34))(activate);

    // ---- IMFTransform ----
    public static int GetStreamIds(IntPtr transform, out uint inputId, out uint outputId)
    {
        uint i = 0, o = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, uint, uint*, int>)Slot(transform, 5))(transform, 1, &i, 1, &o);
        inputId = i;
        outputId = o;
        return hr;
    }

    public static int GetOutputStreamInfo(IntPtr transform, uint streamId, out OutputStreamInfo info)
    {
        OutputStreamInfo v = default;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, OutputStreamInfo*, int>)Slot(transform, 7))(transform, streamId, &v);
        info = v;
        return hr;
    }

    public static int GetAttributes(IntPtr transform, out IntPtr attributes)
    {
        IntPtr p = IntPtr.Zero;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(transform, 8))(transform, &p);
        attributes = p;
        return hr;
    }

    public static int GetInputAvailableType(IntPtr transform, uint streamId, uint index, out IntPtr mediaType)
    {
        IntPtr p = IntPtr.Zero;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Slot(transform, 13))(transform, streamId, index, &p);
        mediaType = p;
        return hr;
    }

    public static int GetOutputAvailableType(IntPtr transform, uint streamId, uint index, out IntPtr mediaType)
    {
        IntPtr p = IntPtr.Zero;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Slot(transform, 14))(transform, streamId, index, &p);
        mediaType = p;
        return hr;
    }

    public static int SetInputType(IntPtr transform, uint streamId, IntPtr mediaType, uint flags = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Slot(transform, 15))(transform, streamId, mediaType, flags);

    public static int SetOutputType(IntPtr transform, uint streamId, IntPtr mediaType, uint flags = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Slot(transform, 16))(transform, streamId, mediaType, flags);

    public static int GetOutputCurrentType(IntPtr transform, uint streamId, out IntPtr mediaType)
    {
        IntPtr p = IntPtr.Zero;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(transform, 18))(transform, streamId, &p);
        mediaType = p;
        return hr;
    }

    public static int ProcessMessage(IntPtr transform, int message, nuint param = 0) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int, nuint, int>)Slot(transform, 23))(transform, message, param);

    public static int ProcessInput(IntPtr transform, uint streamId, IntPtr sample) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)Slot(transform, 24))(transform, streamId, sample, 0);

    public static int ProcessOutput(IntPtr transform, ref OutputDataBuffer buffer, out uint status)
    {
        uint s = 0;
        int hr;
        fixed (OutputDataBuffer* b = &buffer)
        {
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, OutputDataBuffer*, uint*, int>)Slot(transform, 25))(transform, 0, 1, b, &s);
        }
        status = s;
        return hr;
    }

    // ---- IMFSample ----
    public static int SetSampleTime(IntPtr sample, long hns) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 36))(sample, hns);

    public static int SetSampleDuration(IntPtr sample, long hns) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 38))(sample, hns);

    public static int ConvertToContiguousBuffer(IntPtr sample, out IntPtr buffer)
    {
        IntPtr p = IntPtr.Zero;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(sample, 41))(sample, &p);
        buffer = p;
        return hr;
    }

    public static int AddBuffer(IntPtr sample, IntPtr buffer) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buffer);

    // ---- IMFMediaBuffer ----
    public static int Lock(IntPtr buffer, out byte* data, out uint maxLength, out uint currentLength)
    {
        byte* p = null;
        uint max = 0, current = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &p, &max, &current);
        data = p;
        maxLength = max;
        currentLength = current;
        return hr;
    }

    public static int Unlock(IntPtr buffer) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer);

    public static int SetCurrentLength(IntPtr buffer, uint length) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(buffer, 6))(buffer, length);

    // ---- IMFMediaEventGenerator / IMFMediaEvent ----
    public static int GetEvent(IntPtr generator, uint flags, out IntPtr mediaEvent)
    {
        IntPtr p = IntPtr.Zero;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(generator, 3))(generator, flags, &p);
        mediaEvent = p;
        return hr;
    }

    public static int GetEventType(IntPtr mediaEvent, out uint type)
    {
        uint t = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Slot(mediaEvent, 33))(mediaEvent, &t);
        type = t;
        return hr;
    }

    public static int GetEventStatus(IntPtr mediaEvent, out int status)
    {
        int s = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Slot(mediaEvent, 35))(mediaEvent, &s);
        status = s;
        return hr;
    }

    // ---- ICodecAPI ----
    public static int CodecApiSetValue(IntPtr codecApi, Guid api, Variant value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Variant*, int>)Slot(codecApi, 9))(codecApi, &api, &value);

    // ---- IMFShutdown ----
    public static int Shutdown(IntPtr shutdown) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(shutdown, 3))(shutdown);

    /// <summary>Creates a sample holding one 16-byte aligned memory buffer of <paramref name="length"/> bytes.</summary>
    public static int CreateSampleWithBuffer(uint length, out IntPtr sample, out IntPtr buffer)
    {
        sample = IntPtr.Zero;
        buffer = IntPtr.Zero;
        IntPtr s = IntPtr.Zero, b = IntPtr.Zero;
        var hr = MFCreateAlignedMemoryBuffer(length, MF_16_BYTE_ALIGNMENT, &b);
        if (Failed(hr)) return hr;
        hr = MFCreateSample(&s);
        if (Failed(hr))
        {
            Release(b);
            return hr;
        }
        hr = AddBuffer(s, b);
        if (Failed(hr))
        {
            Release(b);
            Release(s);
            return hr;
        }
        sample = s;
        buffer = b;
        return hr;
    }

    /// <summary>Copies the bytes of a sample (all of its buffers, in order).</summary>
    public static byte[]? ReadSample(IntPtr sample)
    {
        if (Failed(ConvertToContiguousBuffer(sample, out var buffer)))
        {
            return null;
        }
        try
        {
            if (Failed(Lock(buffer, out var data, out _, out var length)))
            {
                return null;
            }
            try
            {
                return new ReadOnlySpan<byte>(data, (int)length).ToArray();
            }
            finally
            {
                Unlock(buffer);
            }
        }
        finally
        {
            Release(buffer);
        }
    }

    public static string Describe(int hr) => hr switch
    {
        MF_E_INVALIDMEDIATYPE => "MF_E_INVALIDMEDIATYPE",
        MF_E_NOTACCEPTING => "MF_E_NOTACCEPTING",
        MF_E_NO_MORE_TYPES => "MF_E_NO_MORE_TYPES",
        MF_E_SHUTDOWN => "MF_E_SHUTDOWN",
        MF_E_TRANSFORM_TYPE_NOT_SET => "MF_E_TRANSFORM_TYPE_NOT_SET",
        MF_E_TRANSFORM_STREAM_CHANGE => "MF_E_TRANSFORM_STREAM_CHANGE",
        MF_E_TRANSFORM_NEED_MORE_INPUT => "MF_E_TRANSFORM_NEED_MORE_INPUT",
        E_NOTIMPL => "E_NOTIMPL",
        _ => $"0x{hr:X8}"
    };
}
