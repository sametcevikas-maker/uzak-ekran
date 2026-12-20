using UzakEkran.Agent.Encode.MediaFoundation;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Microsoft's H.264 decoder MFT (synchronous, software), to check that what the encoder
/// produces really decodes. Test-only.
/// </summary>
internal sealed unsafe class MfH264Decoder : IDisposable
{
    private IntPtr _activate;
    private IntPtr _transform;
    private uint _inputId;
    private uint _outputId;
    private bool _providesSamples;
    private uint _outputSize;
    private long _time;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Stride { get; private set; }

    private MfH264Decoder() { }

    public static MfH264Decoder? Create(out string error)
    {
        var input = new MfNative.RegisterTypeInfo { MajorType = MfNative.MFMediaType_Video, Subtype = MfNative.MFVideoFormat_H264 };
        IntPtr array = IntPtr.Zero;
        uint count = 0;
        var hr = MfNative.MFTEnumEx(MfNative.MFT_CATEGORY_VIDEO_DECODER,
            MfNative.MFT_ENUM_FLAG_SYNCMFT | MfNative.MFT_ENUM_FLAG_LOCALMFT | MfNative.MFT_ENUM_FLAG_SORTANDFILTER,
            &input, null, &array, &count);
        if (MfNative.Failed(hr) || count == 0)
        {
            error = $"no H.264 decoder MFT ({MfNative.Describe(hr)}, {count})";
            return null;
        }

        var decoder = new MfH264Decoder();
        var activates = (IntPtr*)array;
        decoder._activate = activates[0];
        for (var i = 1; i < count; i++) MfNative.Release(activates[i]);
        System.Runtime.InteropServices.Marshal.FreeCoTaskMem(array);

        error = decoder.Configure();
        if (error.Length == 0) return decoder;
        decoder.Dispose();
        return null;
    }

    private string Configure()
    {
        var hr = MfNative.ActivateObject(_activate, MfNative.IID_IMFTransform, out _transform);
        if (MfNative.Failed(hr)) return $"ActivateObject {MfNative.Describe(hr)}";
        if (MfNative.GetAttributes(_transform, out var attributes) >= 0 && attributes != IntPtr.Zero)
        {
            MfNative.SetUInt32(attributes, MfNative.MF_LOW_LATENCY, 1);
            MfNative.Release(attributes);
        }
        if (MfNative.GetStreamIds(_transform, out _inputId, out _outputId) < 0)
        {
            _inputId = _outputId = 0;
        }

        IntPtr type;
        hr = MfNative.MFCreateMediaType(&type);
        if (MfNative.Failed(hr)) return $"MFCreateMediaType {MfNative.Describe(hr)}";
        MfNative.SetGuid(type, MfNative.MF_MT_MAJOR_TYPE, MfNative.MFMediaType_Video);
        MfNative.SetGuid(type, MfNative.MF_MT_SUBTYPE, MfNative.MFVideoFormat_H264);
        hr = MfNative.SetInputType(_transform, _inputId, type);
        MfNative.Release(type);
        if (MfNative.Failed(hr)) return $"SetInputType {MfNative.Describe(hr)}";

        hr = SelectNv12Output();
        if (MfNative.Failed(hr)) return $"SetOutputType {MfNative.Describe(hr)}";

        MfNative.ProcessMessage(_transform, MfNative.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING);
        MfNative.ProcessMessage(_transform, MfNative.MFT_MESSAGE_NOTIFY_START_OF_STREAM);
        return string.Empty;
    }

    private int SelectNv12Output()
    {
        for (uint i = 0; ; i++)
        {
            var hr = MfNative.GetOutputAvailableType(_transform, _outputId, i, out var type);
            if (MfNative.Failed(hr)) return hr;
            try
            {
                if (MfNative.GetGuid(type, MfNative.MF_MT_SUBTYPE, out var subtype) < 0 || subtype != MfNative.MFVideoFormat_NV12)
                {
                    continue;
                }
                hr = MfNative.SetOutputType(_transform, _outputId, type);
                if (MfNative.Failed(hr)) return hr;
                if (MfNative.GetUInt64(type, MfNative.MF_MT_FRAME_SIZE, out var size) >= 0)
                {
                    Width = (int)(size >> 32);
                    Height = (int)(size & 0xFFFFFFFF);
                }
                Stride = MfNative.GetUInt32(type, MfNative.MF_MT_DEFAULT_STRIDE, out var stride) >= 0 && (int)stride > 0 ? (int)stride : Width;
                MfNative.GetOutputStreamInfo(_transform, _outputId, out var info);
                _providesSamples = (info.Flags & (MfNative.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MfNative.MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
                _outputSize = Math.Max(info.Size, (uint)(Math.Max(Width, 16) * Math.Max(Height, 16) * 2));
                return 0;
            }
            finally
            {
                MfNative.Release(type);
            }
        }
    }

    /// <summary>Feeds one access unit; returns the pictures (NV12, <see cref="Stride"/> x <see cref="Height"/>) that came out.</summary>
    public List<byte[]> Decode(byte[] accessUnit)
    {
        var hr = MfNative.CreateSampleWithBuffer((uint)accessUnit.Length, out var sample, out var buffer);
        if (MfNative.Failed(hr)) throw new InvalidOperationException($"sample {MfNative.Describe(hr)}");
        try
        {
            MfNative.Lock(buffer, out var data, out _, out _);
            accessUnit.CopyTo(new Span<byte>(data, accessUnit.Length));
            MfNative.Unlock(buffer);
            MfNative.SetCurrentLength(buffer, (uint)accessUnit.Length);
            MfNative.SetSampleTime(sample, _time);
            MfNative.SetSampleDuration(sample, 333_333);
            _time += 333_333;

            var pictures = new List<byte[]>();
            hr = MfNative.ProcessInput(_transform, _inputId, sample);
            if (hr == MfNative.MF_E_NOTACCEPTING)
            {
                pictures.AddRange(Drain(false));
                hr = MfNative.ProcessInput(_transform, _inputId, sample);
            }
            if (MfNative.Failed(hr)) throw new InvalidOperationException($"decoder ProcessInput {MfNative.Describe(hr)}");
            pictures.AddRange(Drain(false));
            return pictures;
        }
        finally
        {
            MfNative.Release(buffer);
            MfNative.Release(sample);
        }
    }

    /// <summary>Pictures still held by the decoder (end of stream).</summary>
    public List<byte[]> Flush() => Drain(true);

    private List<byte[]> Drain(bool endOfStream)
    {
        if (endOfStream)
        {
            MfNative.ProcessMessage(_transform, MfNative.MFT_MESSAGE_COMMAND_DRAIN);
        }
        var pictures = new List<byte[]>();
        for (var guard = 0; guard < 64; guard++)
        {
            IntPtr own = IntPtr.Zero;
            if (!_providesSamples)
            {
                MfNative.CreateSampleWithBuffer(_outputSize, out own, out var ownBuffer);
                MfNative.Release(ownBuffer);
            }
            var output = new MfNative.OutputDataBuffer { StreamId = _outputId, Sample = own };
            var hr = MfNative.ProcessOutput(_transform, ref output, out _);
            if (output.Events != IntPtr.Zero) MfNative.Release(output.Events);
            try
            {
                if (hr == MfNative.MF_E_TRANSFORM_NEED_MORE_INPUT) break;
                if (hr == MfNative.MF_E_TRANSFORM_STREAM_CHANGE)
                {
                    var selected = SelectNv12Output();
                    if (MfNative.Failed(selected)) throw new InvalidOperationException($"decoder output type {MfNative.Describe(selected)}");
                    continue;
                }
                if (MfNative.Failed(hr)) throw new InvalidOperationException($"decoder ProcessOutput {MfNative.Describe(hr)}");
                if (output.Sample != IntPtr.Zero)
                {
                    var bytes = MfNative.ReadSample(output.Sample);
                    if (bytes != null) pictures.Add(bytes);
                }
            }
            finally
            {
                MfNative.Release(output.Sample);
                if (own != IntPtr.Zero && own != output.Sample) MfNative.Release(own);
            }
        }
        return pictures;
    }

    public void Dispose()
    {
        MfNative.Release(_transform);
        if (_activate != IntPtr.Zero)
        {
            MfNative.ShutdownObject(_activate);
            MfNative.Release(_activate);
        }
        _transform = _activate = IntPtr.Zero;
    }
}
