using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace UzakEkran.Agent.Encode.MediaFoundation;

/// <summary>What one H.264 encoder MFT is set up for.</summary>
internal readonly record struct H264MftSettings(int Width, int Height, int FrameRate, int BitrateKbps, int GopFrames);

/// <summary>Result of feeding one frame to an <see cref="H264MftSession"/>.</summary>
/// <summary>Milliseconds spent in each phase of one encode call.</summary>
internal struct H264EncodeTimings
{
    public double InputWaitMs;
    public double ConvertMs;
    public double SubmitMs;
    public double OutputMs;
}

internal enum H264EncodeStatus
{
    /// <summary>The frame was accepted (its output may come now or with a later frame).</summary>
    Accepted,
    /// <summary>The encoder did not ask for input in time; the frame was dropped.</summary>
    Busy,
    /// <summary>The encoder failed; the session must be recreated.</summary>
    Failed
}

/// <summary>
/// One H.264 encoder MFT configured for one frame size: NV12 in, Annex B H.264 out.
/// </summary>
/// <remarks>
/// <para>
/// Hardware encoders (Intel Quick Sync, AMD AMF, NVIDIA NVENC) are asynchronous MFTs: they ask
/// for input with METransformNeedInput and announce output with METransformHaveOutput. A
/// background thread waits for those events (IMFMediaEventGenerator.GetEvent) and only counts
/// them; every IMFTransform call is made by the caller of <see cref="Encode"/>, one at a time.
/// The Microsoft software encoder is synchronous: input, then output until it needs more input.
/// </para>
/// <para>
/// Settings are those of WebRTC screen sharing: baseline profile (any browser decodes it), no
/// B-frames, low-latency mode (one output per input), CBR at the target bitrate.
/// </para>
/// </remarks>
internal sealed unsafe class H264MftSession : IDisposable
{
    private const int InputWaitMs = 200;

    private readonly ILogger _logger;
    private IntPtr _activate;
    private IntPtr _transform;
    private IntPtr _codecApi;
    private IntPtr _eventGenerator;
    private IntPtr _shutdown;
    private uint _inputId;
    private uint _outputId;
    private bool _providesSamples;
    private uint _outputBufferSize;

    private Thread? _eventThread;
    private readonly SemaphoreSlim _needInput = new(0);
    private readonly SemaphoreSlim _haveOutput = new(0);
    private volatile int _fatal;
    private volatile bool _stopping;
    private int _pendingOutputs;
    private long _lastSampleTime = -1;
    private bool _disposed;

    public string Name { get; }
    public bool IsHardware { get; }
    public bool IsAsync { get; private set; }
    public H264MftSettings Settings { get; private set; }

    /// <summary>The H.264 profile the output type was accepted with (66 baseline, 256 constrained baseline, 0 encoder default).</summary>
    public uint Profile { get; private set; }

    private H264MftSession(ILogger logger, IntPtr activate, string name, bool hardware)
    {
        _logger = logger;
        _activate = activate;
        Name = name;
        IsHardware = hardware;
    }

    /// <summary>
    /// Activates the MFT behind <paramref name="activate"/> (the session takes over that
    /// reference, also on failure) and configures it; null with <paramref name="error"/> on failure.
    /// </summary>
    public static H264MftSession? Create(ILogger logger, IntPtr activate, string name, bool hardware, H264MftSettings settings, out string error)
    {
        var session = new H264MftSession(logger, activate, name, hardware);
        try
        {
            error = session.Configure(settings);
            if (error.Length == 0)
            {
                return session;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
        }
        session.Dispose();
        return null;
    }

    private string Configure(H264MftSettings settings)
    {
        Settings = settings;
        var hr = MfNative.ActivateObject(_activate, MfNative.IID_IMFTransform, out _transform);
        if (MfNative.Failed(hr)) return $"ActivateObject {MfNative.Describe(hr)}";

        if (MfNative.GetAttributes(_transform, out var attributes) >= 0 && attributes != IntPtr.Zero)
        {
            if (MfNative.GetUInt32(attributes, MfNative.MF_TRANSFORM_ASYNC, out var isAsync) >= 0 && isAsync != 0)
            {
                IsAsync = true;
                hr = MfNative.SetUInt32(attributes, MfNative.MF_TRANSFORM_ASYNC_UNLOCK, 1);
                if (MfNative.Failed(hr))
                {
                    MfNative.Release(attributes);
                    return $"MF_TRANSFORM_ASYNC_UNLOCK {MfNative.Describe(hr)}";
                }
            }
            MfNative.SetUInt32(attributes, MfNative.MF_LOW_LATENCY, 1);
            MfNative.Release(attributes);
        }

        if (MfNative.GetStreamIds(_transform, out _inputId, out _outputId) < 0)
        {
            // E_NOTIMPL: fixed streams numbered from 0.
            _inputId = 0;
            _outputId = 0;
        }

        if (MfNative.QueryInterface(_transform, MfNative.IID_ICodecAPI, out _codecApi) < 0)
        {
            _codecApi = IntPtr.Zero;
        }

        // Rate control has to be chosen before the output type on the Microsoft encoder.
        SetCodecValue(MfNative.CODECAPI_AVEncCommonRateControlMode, MfNative.Variant.FromUInt32(MfNative.eAVEncCommonRateControlMode_CBR));
        SetCodecValue(MfNative.CODECAPI_AVEncCommonMeanBitRate, MfNative.Variant.FromUInt32((uint)settings.BitrateKbps * 1000));
        SetCodecValue(MfNative.CODECAPI_AVLowLatencyMode, MfNative.Variant.FromBool(true));
        SetCodecValue(MfNative.CODECAPI_AVEncMPVDefaultBPictureCount, MfNative.Variant.FromUInt32(0));
        SetCodecValue(MfNative.CODECAPI_AVEncMPVGOPSize, MfNative.Variant.FromUInt32((uint)Math.Max(1, settings.GopFrames)));

        // Encoders take the output type first, then the input type.
        var outputError = string.Empty;
        var outputSet = false;
        foreach (var profile in new[] { MfNative.eAVEncH264VProfile_Base, MfNative.eAVEncH264VProfile_ConstrainedBase, 0u })
        {
            foreach (var withColor in new[] { true, false })
            {
                hr = SetOutputType(settings, profile, withColor);
                if (hr >= 0)
                {
                    Profile = profile;
                    outputSet = true;
                    break;
                }
                outputError = $"SetOutputType(profile {profile}) {MfNative.Describe(hr)}";
            }
            if (outputSet) break;
        }
        if (!outputSet) return outputError;

        hr = SetInputType(settings);
        if (MfNative.Failed(hr)) return $"SetInputType(NV12 {settings.Width}x{settings.Height}) {MfNative.Describe(hr)}";

        hr = RefreshOutputInfo();
        if (MfNative.Failed(hr)) return $"GetOutputStreamInfo {MfNative.Describe(hr)}";

        if (IsAsync)
        {
            hr = MfNative.QueryInterface(_transform, MfNative.IID_IMFMediaEventGenerator, out _eventGenerator);
            if (MfNative.Failed(hr))
            {
                _eventGenerator = IntPtr.Zero;
                return $"IMFMediaEventGenerator {MfNative.Describe(hr)}";
            }
            if (MfNative.QueryInterface(_transform, MfNative.IID_IMFShutdown, out _shutdown) < 0)
            {
                _shutdown = IntPtr.Zero;
            }
            _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "H.264 MFT events" };
            _eventThread.SetApartmentState(ApartmentState.MTA);
            _eventThread.Start();
        }

        hr = MfNative.ProcessMessage(_transform, MfNative.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING);
        if (MfNative.Failed(hr)) return $"BEGIN_STREAMING {MfNative.Describe(hr)}";
        hr = MfNative.ProcessMessage(_transform, MfNative.MFT_MESSAGE_NOTIFY_START_OF_STREAM);
        if (MfNative.Failed(hr)) return $"START_OF_STREAM {MfNative.Describe(hr)}";

        return string.Empty;
    }

    private int SetOutputType(H264MftSettings settings, uint profile, bool withColor)
    {
        IntPtr type;
        var hr = MfNative.MFCreateMediaType(&type);
        if (MfNative.Failed(hr)) return hr;
        try
        {
            MfNative.SetGuid(type, MfNative.MF_MT_MAJOR_TYPE, MfNative.MFMediaType_Video);
            MfNative.SetGuid(type, MfNative.MF_MT_SUBTYPE, MfNative.MFVideoFormat_H264);
            SetVideoBasics(type, settings, withColor);
            MfNative.SetUInt32(type, MfNative.MF_MT_AVG_BITRATE, (uint)settings.BitrateKbps * 1000);
            if (profile != 0)
            {
                MfNative.SetUInt32(type, MfNative.MF_MT_MPEG2_PROFILE, profile);
            }
            return MfNative.SetOutputType(_transform, _outputId, type);
        }
        finally
        {
            MfNative.Release(type);
        }
    }

    private int SetInputType(H264MftSettings settings)
    {
        IntPtr type;
        var hr = MfNative.MFCreateMediaType(&type);
        if (MfNative.Failed(hr)) return hr;
        try
        {
            MfNative.SetGuid(type, MfNative.MF_MT_MAJOR_TYPE, MfNative.MFMediaType_Video);
            MfNative.SetGuid(type, MfNative.MF_MT_SUBTYPE, MfNative.MFVideoFormat_NV12);
            SetVideoBasics(type, settings, withColor: true);
            MfNative.SetUInt32(type, MfNative.MF_MT_DEFAULT_STRIDE, (uint)settings.Width);
            hr = MfNative.SetInputType(_transform, _inputId, type);
        }
        finally
        {
            MfNative.Release(type);
        }
        if (hr >= 0) return hr;

        // Some encoders only take one of their own input types: use their NV12 type with our size.
        for (uint i = 0; ; i++)
        {
            var enumHr = MfNative.GetInputAvailableType(_transform, _inputId, i, out var available);
            if (MfNative.Failed(enumHr)) return hr;
            try
            {
                if (MfNative.GetGuid(available, MfNative.MF_MT_SUBTYPE, out var subtype) >= 0 && subtype == MfNative.MFVideoFormat_NV12)
                {
                    SetVideoBasics(available, settings, withColor: false);
                    return MfNative.SetInputType(_transform, _inputId, available);
                }
            }
            finally
            {
                MfNative.Release(available);
            }
        }
    }

    private static void SetVideoBasics(IntPtr type, H264MftSettings settings, bool withColor)
    {
        MfNative.SetUInt64(type, MfNative.MF_MT_FRAME_SIZE, MfNative.Pack((uint)settings.Width, (uint)settings.Height));
        MfNative.SetUInt64(type, MfNative.MF_MT_FRAME_RATE, MfNative.Pack((uint)settings.FrameRate, 1));
        MfNative.SetUInt64(type, MfNative.MF_MT_PIXEL_ASPECT_RATIO, MfNative.Pack(1, 1));
        MfNative.SetUInt32(type, MfNative.MF_MT_INTERLACE_MODE, MfNative.MFVideoInterlace_Progressive);
        if (withColor)
        {
            // What I420Converter produces; written into the SPS (VUI) so the browser converts back the same way.
            MfNative.SetUInt32(type, MfNative.MF_MT_YUV_MATRIX, MfNative.MFVideoTransferMatrix_BT601);
            MfNative.SetUInt32(type, MfNative.MF_MT_VIDEO_NOMINAL_RANGE, MfNative.MFNominalRange_16_235);
        }
    }

    private int RefreshOutputInfo()
    {
        var hr = MfNative.GetOutputStreamInfo(_transform, _outputId, out var info);
        if (MfNative.Failed(hr)) return hr;
        _providesSamples = (info.Flags & (MfNative.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MfNative.MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
        var minimum = (uint)(Settings.Width * Settings.Height * 3 / 2 + 65536);
        _outputBufferSize = Math.Max(info.Size, minimum);
        return hr;
    }

    private void SetCodecValue(Guid api, MfNative.Variant value)
    {
        if (_codecApi == IntPtr.Zero) return;
        var hr = MfNative.CodecApiSetValue(_codecApi, api, value);
        if (MfNative.Failed(hr))
        {
            _logger.LogDebug("H.264 encoder {Name} ignored codec setting {Api}: {Error}", Name, api, MfNative.Describe(hr));
        }
    }

    /// <summary>Sets the target bitrate while encoding.</summary>
    public void SetBitrate(int bitrateKbps)
    {
        Settings = Settings with { BitrateKbps = bitrateKbps };
        SetCodecValue(MfNative.CODECAPI_AVEncCommonMeanBitRate, MfNative.Variant.FromUInt32((uint)bitrateKbps * 1000));
    }

    /// <summary>
    /// Converts a BGRA frame of exactly <see cref="Settings"/> size to NV12 (or takes an NV12
    /// frame as it is, <paramref name="nv12Input"/>) and feeds it to the encoder; access units
    /// that come out are added to <paramref name="outputs"/>.
    /// </summary>
    /// <param name="timeHns">Presentation time in 100 ns units (made strictly increasing here).</param>
    /// <param name="outputWaitMs">How long to wait for this frame's output (asynchronous encoders).</param>
    public H264EncodeStatus Encode(ReadOnlySpan<byte> bgra, int strideBytes, long timeHns, bool keyframe, int outputWaitMs, List<byte[]> outputs, bool nv12Input = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LastTimings = default;
        if (_fatal != 0) return H264EncodeStatus.Failed;

        var phase = Stopwatch.GetTimestamp();
        if (IsAsync)
        {
            // An asynchronous MFT may only get input after asking for it.
            var gotInput = _needInput.Wait(InputWaitMs);
            LastTimings.InputWaitMs = Stopwatch.GetElapsedTime(phase).TotalMilliseconds;
            if (!gotInput)
            {
                CollectSignalledOutputs(outputs);
                return H264EncodeStatus.Busy;
            }
            if (_fatal != 0) return H264EncodeStatus.Failed;
        }

        var size = (uint)(Settings.Width * Settings.Height * 3 / 2);
        var hr = MfNative.CreateSampleWithBuffer(size, out var sample, out var buffer);
        if (MfNative.Failed(hr))
        {
            _logger.LogWarning("H.264: could not allocate an input sample: {Error}", MfNative.Describe(hr));
            if (IsAsync) _needInput.Release();
            return H264EncodeStatus.Failed;
        }

        try
        {
            hr = MfNative.Lock(buffer, out var data, out _, out _);
            if (MfNative.Failed(hr)) return H264EncodeStatus.Failed;
            try
            {
                phase = Stopwatch.GetTimestamp();
                if (nv12Input)
                {
                    // Already NV12 at the session size (converted on the GPU): a plain copy.
                    bgra[..(int)size].CopyTo(new Span<byte>(data, (int)size));
                }
                else
                {
                    I420Converter.BgraToNv12(bgra, Settings.Width, Settings.Height, strideBytes, new Span<byte>(data, (int)size));
                }
                LastTimings.ConvertMs = Stopwatch.GetElapsedTime(phase).TotalMilliseconds;
            }
            finally
            {
                MfNative.Unlock(buffer);
            }
            MfNative.SetCurrentLength(buffer, size);

            var time = Math.Max(timeHns, _lastSampleTime + 1);
            _lastSampleTime = time;
            MfNative.SetSampleTime(sample, time);
            MfNative.SetSampleDuration(sample, 10_000_000L / Math.Max(1, Settings.FrameRate));

            if (keyframe)
            {
                SetCodecValue(MfNative.CODECAPI_AVEncVideoForceKeyFrame, MfNative.Variant.FromUInt32(1));
            }

            phase = Stopwatch.GetTimestamp();
            hr = MfNative.ProcessInput(_transform, _inputId, sample);
            LastTimings.SubmitMs = Stopwatch.GetElapsedTime(phase).TotalMilliseconds;
            if (hr == MfNative.MF_E_NOTACCEPTING && !IsAsync)
            {
                // A synchronous MFT holding output: take it, then the input fits.
                DrainSync(outputs);
                hr = MfNative.ProcessInput(_transform, _inputId, sample);
            }
            if (MfNative.Failed(hr))
            {
                _logger.LogWarning("H.264 encoder {Name} refused a frame: {Error}", Name, MfNative.Describe(hr));
                return H264EncodeStatus.Failed;
            }
        }
        finally
        {
            MfNative.Release(buffer);
            MfNative.Release(sample);
        }

        phase = Stopwatch.GetTimestamp();
        if (IsAsync)
        {
            _pendingOutputs++;
            var before = outputs.Count;
            var deadline = Environment.TickCount64 + Math.Max(0, outputWaitMs);
            while (outputs.Count == before)
            {
                var remaining = (int)Math.Max(0, deadline - Environment.TickCount64);
                if (!_haveOutput.Wait(remaining)) break;
                if (_fatal != 0) return H264EncodeStatus.Failed;
                if (ProcessOneOutput(outputs) == OutputResult.Failed) return H264EncodeStatus.Failed;
            }
            CollectSignalledOutputs(outputs);
        }
        else
        {
            if (DrainSync(outputs) == OutputResult.Failed) return H264EncodeStatus.Failed;
        }
        LastTimings.OutputMs = Stopwatch.GetElapsedTime(phase).TotalMilliseconds;

        return _fatal != 0 ? H264EncodeStatus.Failed : H264EncodeStatus.Accepted;
    }

    /// <summary>
    /// Where the last <see cref="Encode"/> spent its time: waiting for the asynchronous MFT to
    /// ask for input, BGRA to NV12 on the CPU, ProcessInput, and waiting for / reading output.
    /// </summary>
    public H264EncodeTimings LastTimings;

    /// <summary>Takes the outputs the asynchronous MFT has already announced, without waiting.</summary>
    private void CollectSignalledOutputs(List<byte[]> outputs)
    {
        while (_fatal == 0 && _haveOutput.Wait(0))
        {
            if (ProcessOneOutput(outputs) == OutputResult.Failed) return;
        }
    }

    private OutputResult DrainSync(List<byte[]> outputs)
    {
        for (var i = 0; i < 16; i++)
        {
            var result = ProcessOneOutput(outputs);
            if (result is OutputResult.NeedMoreInput or OutputResult.Failed) return result;
        }
        return OutputResult.Produced;
    }

    private enum OutputResult { Produced, NeedMoreInput, StreamChanged, Failed }

    private OutputResult ProcessOneOutput(List<byte[]> outputs)
    {
        IntPtr ownSample = IntPtr.Zero;
        if (!_providesSamples)
        {
            var allocHr = MfNative.CreateSampleWithBuffer(_outputBufferSize, out ownSample, out var ownBuffer);
            MfNative.Release(ownBuffer);
            if (MfNative.Failed(allocHr)) return OutputResult.Failed;
        }

        var data = new MfNative.OutputDataBuffer { StreamId = _outputId, Sample = ownSample };
        var hr = MfNative.ProcessOutput(_transform, ref data, out _);
        if (data.Events != IntPtr.Zero)
        {
            MfNative.Release(data.Events);
        }

        try
        {
            if (hr == MfNative.MF_E_TRANSFORM_NEED_MORE_INPUT)
            {
                return OutputResult.NeedMoreInput;
            }
            if (hr == MfNative.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                // The encoder wants its output type confirmed again (some hardware MFTs do this
                // after the first frame); take its first proposal.
                if (MfNative.GetOutputAvailableType(_transform, _outputId, 0, out var proposed) >= 0)
                {
                    MfNative.SetOutputType(_transform, _outputId, proposed);
                    MfNative.Release(proposed);
                }
                RefreshOutputInfo();
                _logger.LogInformation("H.264 encoder {Name} changed its output format", Name);
                return OutputResult.StreamChanged;
            }
            if (MfNative.Failed(hr))
            {
                _logger.LogWarning("H.264 encoder {Name}: ProcessOutput failed: {Error}", Name, MfNative.Describe(hr));
                return OutputResult.Failed;
            }

            var sample = data.Sample;
            if (sample == IntPtr.Zero)
            {
                return OutputResult.Produced;
            }
            var bytes = MfNative.ReadSample(sample);
            if (bytes is { Length: > 0 })
            {
                outputs.Add(bytes);
                if (_pendingOutputs > 0) _pendingOutputs--;
            }
            return OutputResult.Produced;
        }
        finally
        {
            // Our own sample, or the one the MFT handed over (with a reference that is ours now).
            var returned = data.Sample;
            MfNative.Release(returned);
            if (ownSample != IntPtr.Zero && ownSample != returned)
            {
                MfNative.Release(ownSample);
            }
        }
    }

    /// <summary>The sequence header (SPS/PPS) the encoder reports on its output type, if any.</summary>
    public byte[]? GetSequenceHeader()
    {
        if (MfNative.GetOutputCurrentType(_transform, _outputId, out var type) < 0) return null;
        try
        {
            return MfNative.GetBlob(type, MfNative.MF_MT_MPEG_SEQUENCE_HEADER);
        }
        finally
        {
            MfNative.Release(type);
        }
    }

    /// <summary>Outputs announced but not yet taken (asynchronous encoders).</summary>
    public int PendingOutputs => _pendingOutputs;

    private void EventLoop()
    {
        while (!_stopping)
        {
            var hr = MfNative.GetEvent(_eventGenerator, 0, out var mediaEvent);
            if (MfNative.Failed(hr))
            {
                if (!_stopping)
                {
                    _logger.LogWarning("H.264 encoder {Name}: event queue failed: {Error}", Name, MfNative.Describe(hr));
                    _fatal = hr;
                }
                break;
            }

            MfNative.GetEventType(mediaEvent, out var type);
            MfNative.GetEventStatus(mediaEvent, out var status);
            MfNative.Release(mediaEvent);

            switch (type)
            {
                case MfNative.METransformNeedInput:
                    _needInput.Release();
                    break;
                case MfNative.METransformHaveOutput:
                    _haveOutput.Release();
                    break;
                case MfNative.MEError:
                    _logger.LogWarning("H.264 encoder {Name} reported an error: {Error}", Name, MfNative.Describe(status));
                    _fatal = status != 0 ? status : unchecked((int)0x80004005);
                    break;
            }

            if (_fatal != 0)
            {
                break;
            }
        }

        // Wake an Encode call waiting for an event that will not come.
        _needInput.Release();
        _haveOutput.Release();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;

        var threadDone = true;
        if (_transform != IntPtr.Zero)
        {
            MfNative.ProcessMessage(_transform, MfNative.MFT_MESSAGE_NOTIFY_END_STREAMING);
        }
        if (_shutdown != IntPtr.Zero)
        {
            // Ends the event queue: the blocked GetEvent returns MF_E_SHUTDOWN.
            MfNative.Shutdown(_shutdown);
        }
        if (_eventThread != null)
        {
            threadDone = _eventThread.Join(2000);
            if (!threadDone)
            {
                _logger.LogWarning("H.264 encoder {Name} did not stop its event queue; leaving it to the process", Name);
            }
        }

        if (threadDone)
        {
            MfNative.Release(_eventGenerator);
            MfNative.Release(_shutdown);
            MfNative.Release(_codecApi);
            MfNative.Release(_transform);
            if (_activate != IntPtr.Zero)
            {
                MfNative.ShutdownObject(_activate);
                MfNative.Release(_activate);
            }
        }
        _eventGenerator = _shutdown = _codecApi = _transform = _activate = IntPtr.Zero;
        if (threadDone)
        {
            _needInput.Dispose();
            _haveOutput.Dispose();
        }
    }
}
