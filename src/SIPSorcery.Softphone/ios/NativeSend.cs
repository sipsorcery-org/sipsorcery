using System.Diagnostics;
using System.Net;
using AVFoundation;
using CoreFoundation;
using CoreMedia;
using CoreVideo;
using ObjCRuntime;
using SIPSorcery.Net;
using VideoToolbox;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Our video, natively (phase 2b): the front camera at 720p30, portrait, from an
/// <see cref="AVCaptureSession"/>, encoded by VideoToolbox (in hardware: H.264 Constrained
/// Baseline, real time, low-latency rate control, no reordering), made Annex B with SPS and PPS
/// in front of each keyframe, and sent on the call with the camera's own timestamps. A keyframe
/// request from the desktop forces one. Camera off stops the camera, so its light goes out.
/// </summary>
/// <remarks>
/// The capture session runs while the app's in the background only with multitasking camera
/// access, which iOS gives a VoIP app in Picture in Picture; it's interrupted otherwise, and the
/// log says why. The camera's frames come on a queue of their own, and VideoToolbox calls back
/// on its, where the frames are sent.
/// </remarks>
public sealed class NativeSend : IDisposable
{
    private const int BitRate = 1_500_000;

    // VideoToolbox's names for what the bindings don't have: Constrained Baseline and
    // low-latency rate control (iOS 14.5+), as the WWDC21 session on low-latency encoding sets them.
    private static readonly NSString? ProfileLevelKey, ConstrainedBaseline, LowLatencyKey, HardwareKey;

    static NativeSend()
    {
        var vt = Dlfcn.dlopen(Constants.VideoToolboxLibrary, 0);
        if (vt == IntPtr.Zero) return;
        ProfileLevelKey = Dlfcn.GetStringConstant(vt, "kVTCompressionPropertyKey_ProfileLevel");
        ConstrainedBaseline = Dlfcn.GetStringConstant(vt, "kVTProfileLevel_H264_ConstrainedBaseline_AutoLevel");
        LowLatencyKey = Dlfcn.GetStringConstant(vt, "kVTVideoEncoderSpecification_EnableLowLatencyRateControl");
        HardwareKey = Dlfcn.GetStringConstant(vt, "kVTCompressionPropertyKey_UsingHardwareAcceleratedVideoEncoder");
    }

    private readonly RTPSession _rtp;
    private readonly AVCaptureSession _session = new();
    private readonly DispatchQueue _queue = new("softphone.camera");
    private readonly CaptureDelegate _delegate;
    private readonly AVCaptureDevice? _device;
    private readonly Action<IPEndPoint, SDPMediaTypesEnum, RTCPCompoundPacket> _onReport;
    private readonly List<NSObject> _observers = new();
    private readonly object _lock = new();
    private readonly Dictionary<long, long> _submitted = new();
    private readonly List<double> _encodeMs = new();

    private VTCompressionSession? _encoder;
    private string _encoderDescription = "none yet";
    private string? _hardware;
    private volatile bool _on = true, _keyframe = true;
    private bool _disposed, _lowLatencyRefused;
    private int _width, _height;
    private long _captured, _captureDropped, _encoded, _bytes, _keyframes, _keyframeAsks, _encodeDropped, _errors, _newEncoders;
    private string? _lastError, _interruption;

    /// <summary>What the camera sees, for our corner; mirrored, as a mirror would be.</summary>
    public AVCaptureVideoPreviewLayer Preview { get; }

    /// <summary>Sends the camera. Off stops it, light and all.</summary>
    public bool On
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            _keyframe = true;
            _queue.DispatchAsync(() =>
            {
                if (_disposed) return;
                if (value) _session.StartRunning();
                else _session.StopRunning();
            });
        }
    }

    /// <summary>On the main thread, once the call's answered with video.</summary>
    public NativeSend(RTPSession rtp)
    {
        _rtp = rtp;
        _delegate = new CaptureDelegate(this);

        _session.BeginConfiguration();
        // The call's audio session is CallKit's: the camera mustn't touch it.
        _session.AutomaticallyConfiguresApplicationAudioSession = false;
        if (_session.CanSetSessionPreset(AVCaptureSession.Preset1280x720)) _session.SessionPreset = AVCaptureSession.Preset1280x720;
        _device = AVCaptureDevice.GetDefaultDevice(AVCaptureDeviceType.BuiltInWideAngleCamera, AVMediaTypes.Video, AVCaptureDevicePosition.Front);
        if (_device != null && AVCaptureDeviceInput.FromDevice(_device, out var inputError) is { } input && _session.CanAddInput(input))
        {
            _session.AddInput(input);
        }
        else
        {
            AppLog.Write($"native video: no front camera to use ({_device?.LocalizedName ?? "none"})");
        }

        var output = new AVCaptureVideoDataOutput
        {
            AlwaysDiscardsLateVideoFrames = true,
            UncompressedVideoSetting = new AVVideoSettingsUncompressed { PixelFormatType = CVPixelFormatType.CV420YpCbCr8BiPlanarFullRange },
        };
        output.SetSampleBufferDelegate(_delegate, _queue);
        if (_session.CanAddOutput(output)) _session.AddOutput(output);
        if (output.ConnectionFromMediaType(AVMediaTypes.Video.GetConstant()!) is { } connection)
        {
            // Portrait, and not mirrored: they see us as others would.
            if (connection.IsVideoRotationAngleSupported(90)) connection.VideoRotationAngle = 90;
            if (connection.SupportsVideoMirroring)
            {
                connection.AutomaticallyAdjustsVideoMirroring = false;
                connection.VideoMirrored = false;
            }
        }
        // In Picture in Picture the camera can carry on (iOS 18 SDK and the voip background mode).
        bool multitasking = false;
        if (OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst() && _session.MultitaskingCameraAccessSupported)
        {
            _session.MultitaskingCameraAccessEnabled = true;
            multitasking = _session.MultitaskingCameraAccessEnabled;
        }
        _session.CommitConfiguration();

        if (_device != null && _device.LockForConfiguration(out _))
        {
            _device.ActiveVideoMinFrameDuration = new CMTime(1, 30);
            _device.UnlockForConfiguration();
        }

        Preview = new AVCaptureVideoPreviewLayer(_session) { VideoGravity = AVLayerVideoGravity.ResizeAspectFill };
        if (Preview.Connection is { } previewConnection && previewConnection.IsVideoRotationAngleSupported(90)) previewConnection.VideoRotationAngle = 90;

        Observe(AVCaptureSession.WasInterruptedNotification, n =>
        {
            var reason = n.UserInfo?[AVCaptureSession.InterruptionReasonKey] is NSNumber r ? ((AVCaptureSessionInterruptionReason)(long)r.NIntValue).ToString() : "no reason given";
            _interruption = reason;
            AppLog.Write($"native video: the camera was interrupted: {reason}");
        });
        Observe(AVCaptureSession.InterruptionEndedNotification, _ =>
        {
            _interruption = null;
            _keyframe = true;
            AppLog.Write("native video: the camera's back");
        });
        Observe(AVCaptureSession.RuntimeErrorNotification, n =>
        {
            var error = n.UserInfo?[AVCaptureSession.ErrorKey] as NSError;
            AppLog.Write($"native video: the camera failed: {error?.LocalizedDescription ?? "no error given"}");
        });

        _onReport = (_, kind, report) =>
        {
            if (WantsKeyframe(report, _rtp.VideoLocalTrack?.Ssrc))
            {
                Interlocked.Increment(ref _keyframeAsks);
                _keyframe = true;
            }
        };
        rtp.OnReceiveReport += _onReport;

        AppLog.Write($"native video: our camera {_device?.LocalizedName ?? "none"} at {_session.SessionPreset}, " +
            $"multitasking camera access {(multitasking ? "on" : "not supported")}; " +
            $"H.264 {(ConstrainedBaseline != null ? "Constrained Baseline" : "Baseline")}, {BitRate / 1000} kbit/s, low-latency rate control {(LowLatencyKey != null ? "asked for" : "not available")}");
        _queue.DispatchAsync(() =>
        {
            if (!_disposed && _on) _session.StartRunning();
        });
    }

    private void Observe(NSString name, Action<NSNotification> handler) =>
        _observers.Add(NSNotificationCenter.DefaultCenter.AddObserver(name, handler, _session));

    private static bool WantsKeyframe(RTCPCompoundPacket report, uint? ourSsrc) =>
        report.FeedbackMessages.Any(f => f.Header.PacketType == RTCPReportTypesEnum.PSFB &&
            f.Header.PayloadFeedbackMessageType is PSFBFeedbackTypesEnum.PLI or PSFBFeedbackTypesEnum.FIR &&
            (ourSsrc == null || f.MediaSSRC == ourSsrc || f.MediaSSRC == 0));

    // On the camera's queue.
    private void OnCaptured(CMSampleBuffer sample)
    {
        Interlocked.Increment(ref _captured);
        if (!_on || _disposed) return;
        using var image = sample.GetImageBuffer();
        using var format = sample.GetVideoFormatDescription();
        if (image == null || format == null) return;
        var size = format.Dimensions;

        if (_encoder == null || size.Width != _width || size.Height != _height)
        {
            EndEncoder();
            _encoder = CreateEncoder(size.Width, size.Height);
            if (_encoder == null) return;
            (_width, _height) = (size.Width, size.Height);
            _keyframe = true;
        }

        var pts = sample.PresentationTimeStamp;
        NSDictionary? properties = null;
        if (_keyframe)
        {
            _keyframe = false;
            properties = new VTEncodeFrameOptions { ForceKeyFrame = true }.Dictionary;
        }
        lock (_lock)
        {
            if (_submitted.Count > 64) _submitted.Clear();
            _submitted[pts.Value] = Stopwatch.GetTimestamp();
        }
        var status = _encoder.EncodeFrame(image, pts, CMTime.Invalid, properties, IntPtr.Zero, out _);
        if (status == VTStatus.Ok) return;
        lock (_lock)
        {
            _errors++;
            _lastError = $"encode: {status}";
        }
        // The hardware encoder goes when the app's in the background: make a new one next frame.
        EndEncoder();
    }

    // On the camera's queue.
    private VTCompressionSession? CreateEncoder(int width, int height)
    {
        var spec = LowLatencyKey != null
            ? new VTVideoEncoderSpecification(new NSMutableDictionary { { LowLatencyKey, NSNumber.FromBoolean(true) } })
            : new VTVideoEncoderSpecification();
        var encoder = VTCompressionSession.Create(width, height, CMVideoCodecType.H264, OnEncoded, spec, (NSDictionary?)null);
        if (encoder == null && LowLatencyKey != null)
        {
            if (!_lowLatencyRefused) AppLog.Write("native video: no low-latency encoder; trying the ordinary one");
            _lowLatencyRefused = true;
            encoder = VTCompressionSession.Create(width, height, CMVideoCodecType.H264, OnEncoded, new VTVideoEncoderSpecification(), (NSDictionary?)null);
        }
        if (encoder == null)
        {
            lock (_lock)
            {
                _errors++;
                _lastError = "couldn't make an encoder";
            }
            return null;
        }

        var problems = new List<string>();
        void Check(string what, VTStatus status)
        {
            if (status != VTStatus.Ok) problems.Add($"{what} {status}");
        }
        Check("properties", encoder.SetCompressionProperties(new VTCompressionProperties
        {
            RealTime = true,
            AllowFrameReordering = false,
            AverageBitRate = BitRate,
            ExpectedFrameRate = 30,
            MaxKeyFrameIntervalDuration = 10,
        }));
        if (ProfileLevelKey != null && ConstrainedBaseline != null) Check("profile", encoder.SetProperty(ProfileLevelKey, ConstrainedBaseline));
        else Check("profile", encoder.SetCompressionProperties(new VTCompressionProperties { ProfileLevel = VTProfileLevel.H264BaselineAutoLevel }));
        Check("prepare", encoder.PrepareToEncodeFrames());

        _hardware = null;
        _encoderDescription = $"{width}x{height}{(problems.Count > 0 ? $", refused: {string.Join(", ", problems)}" : "")}";
        Interlocked.Increment(ref _newEncoders);
        AppLog.Write($"native video: encoder {_encoderDescription}");
        return encoder;
    }

    // On the camera's queue.
    private void EndEncoder()
    {
        if (_encoder == null) return;
        _encoder.Dispose();     // which invalidates it
        _encoder = null;
    }

    // On VideoToolbox's thread.
    private void OnEncoded(IntPtr sourceFrame, VTStatus status, VTEncodeInfoFlags flags, CMSampleBuffer? buffer)
    {
        try
        {
            if (status != VTStatus.Ok || buffer == null || flags.HasFlag(VTEncodeInfoFlags.FrameDropped))
            {
                lock (_lock)
                {
                    if (status != VTStatus.Ok) { _errors++; _lastError = $"encoded: {status}"; }
                    else _encodeDropped++;
                }
                return;
            }

            var pts = buffer.PresentationTimeStamp;
            var attachments = buffer.GetSampleAttachments(false);
            bool key = attachments is not [{ } first, ..] || first.NotSync != true;
            using var data = buffer.GetDataBuffer();
            if (data == null) return;
            data.CopyDataBytes(0, data.DataLength, out byte[]? avcc);
            if (avcc == null) return;
            using var format = key ? buffer.GetVideoFormatDescription() : null;
            var frame = ToAnnexB(avcc, format);

            // The camera's clock as the RTP clock: 90 kHz, wrapping.
            uint ts = unchecked((uint)(long)Math.Round(pts.Seconds * 90000));
            if (!_disposed) _rtp.SendVideoAt(ts, frame);

            lock (_lock)
            {
                if (_submitted.Remove(pts.Value, out var at)) _encodeMs.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
                _encoded++;
                _bytes += frame.Length;
                if (key) _keyframes++;
            }
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                _errors++;
                _lastError = $"send: {ex.GetType().Name}: {ex.Message}";
            }
        }
        finally
        {
            buffer?.Dispose();
        }
    }

    // VideoToolbox's 4-byte lengths to Annex B start codes, with the SPS and PPS first on a keyframe.
    private static byte[] ToAnnexB(byte[] avcc, CMVideoFormatDescription? format)
    {
        using var output = new MemoryStream(avcc.Length + 64);
        void Nal(ReadOnlySpan<byte> nal)
        {
            output.Write([0, 0, 0, 1]);
            output.Write(nal);
        }
        if (format != null)
        {
            format.GetH264ParameterSet(0, out var count, out _, out _);
            for (nuint i = 0; i < count; i++)
            {
                if (format.GetH264ParameterSet(i, out _, out _, out _) is { } set) Nal(set);
            }
        }
        int at = 0;
        while (at + 4 <= avcc.Length)
        {
            int length = (avcc[at] << 24) | (avcc[at + 1] << 16) | (avcc[at + 2] << 8) | avcc[at + 3];
            at += 4;
            if (length <= 0 || at + length > avcc.Length) break;
            Nal(avcc.AsSpan(at, length));
            at += length;
        }
        return output.ToArray();
    }

    /// <summary>The last few seconds, for the log, and starts the next window.</summary>
    public string Describe(double seconds)
    {
        // Whether it's in hardware is known once it's encoding, if the encoder says at all.
        if (_hardware == null && _encoder is { } encoder && _encoded > 0)
        {
            try
            {
                var value = HardwareKey != null ? encoder.GetProperty(HardwareKey) : null;
                _hardware = value is NSNumber hw ? hw.BoolValue ? "yes" : "no" : $"not reported ({value?.GetType().Name ?? "nothing"})";
            }
            catch (Exception ex)
            {
                _hardware = $"not reported ({ex.GetType().Name})";
            }
            AppLog.Write($"native video: encoder in hardware {_hardware}");
        }
        lock (_lock)
        {
            var parts = new List<string>
            {
                $"ours {_width}x{_height}: camera {(_on ? _session.Running ? "running" : "not running" : "off")}{(_interruption != null ? $" (interrupted: {_interruption})" : "")}, " +
                $"captured {Interlocked.Exchange(ref _captured, 0) / seconds:0.0} fps, encoded {_encoded / seconds:0.0} fps, {_bytes * 8 / seconds / 1000:0} kbit/s",
            };
            if (_encodeMs.Count > 0)
            {
                var sorted = _encodeMs.ToArray();
                Array.Sort(sorted);
                parts.Add($"encode {sorted[sorted.Length / 2]:0.0} ms (95% within {sorted[(int)(0.95 * (sorted.Length - 1))]:0.0})");
            }
            parts.Add($"{_keyframes} keyframes ({Interlocked.Exchange(ref _keyframeAsks, 0)} asked for)");
            if (Interlocked.Exchange(ref _captureDropped, 0) is var late and > 0) parts.Add($"{late} late from the camera");
            if (_encodeDropped > 0) parts.Add($"{_encodeDropped} dropped by the encoder");
            if (_errors > 0) parts.Add($"{_errors} errors, the last {_lastError}");
            if (_newEncoders > 1) parts.Add($"encoder made {_newEncoders} times");
            _encoded = _bytes = _keyframes = _encodeDropped = _errors = 0;
            _encodeMs.Clear();
            return string.Join(", ", parts);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _rtp.OnReceiveReport -= _onReport;
        foreach (var observer in _observers) NSNotificationCenter.DefaultCenter.RemoveObserver(observer);
        _queue.DispatchAsync(() =>
        {
            _session.StopRunning();
            EndEncoder();
        });
    }

    private sealed class CaptureDelegate(NativeSend owner) : AVCaptureVideoDataOutputSampleBufferDelegate
    {
        private int _failures;

        public override void DidOutputSampleBuffer(AVCaptureOutput captureOutput, CMSampleBuffer sampleBuffer, AVCaptureConnection connection)
        {
            try
            {
                owner.OnCaptured(sampleBuffer);
            }
            catch (Exception ex)
            {
                if (++_failures <= 3) AppLog.Write($"native video: a camera frame failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                // Hand the camera's buffer back now, or it runs out of them.
                sampleBuffer.Dispose();
            }
        }

        public override void DidDropSampleBuffer(AVCaptureOutput captureOutput, CMSampleBuffer sampleBuffer, AVCaptureConnection connection)
        {
            Interlocked.Increment(ref owner._captureDropped);
            sampleBuffer.Dispose();
        }
    }
}
