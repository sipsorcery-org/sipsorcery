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
/// request from the desktop forces one (one a second at most). Camera off stops the camera, so
/// its light goes out.
///
/// How much it sends follows the far end's RTCP reports on our video and sound
/// (<see cref="VideoRate"/>): the encoder's bitrate, and at lower rates a smaller picture (the
/// encoder made at that size, VideoToolbox scaling the camera's frames to it) at 15 frames a
/// second, or none at all while the uplink can't carry the sound with it.
/// </summary>
/// <remarks>
/// The capture session runs while the app's in the background only with multitasking camera
/// access, which iOS gives a VoIP app in Picture in Picture; it's interrupted otherwise, and the
/// log says why. The camera's frames come on a queue of their own, and VideoToolbox calls back
/// on its, where the frames are sent.
/// </remarks>
public sealed class NativeSend : IDisposable
{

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

    // How much to send (from their reports) and what the encoder was last given; the camera's queue
    // has these, but the rate itself, which takes the reports on the RTCP thread.
    private readonly VideoRate _rate = new();
    private readonly long _started = Stopwatch.GetTimestamp();
    private VideoRate.Setting _applied;
    private int _encWidth, _encHeight, _scaledFailures;
    private bool _scaling = true;
    private double _lastFrameAt = double.NegativeInfinity;
    private long _lastForcedKey, _rateChanges, _encoderFrames, _checkSize, _firstSentAt;
    // What the encoder has made lately, for the rate (under _lock).
    private readonly Queue<(long At, int Bytes)> _recent = new();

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
            Adapt(report);
        };
        rtp.OnReceiveReport += _onReport;

        AppLog.Write($"native video: our camera {_device?.LocalizedName ?? "none"} at {_session.SessionPreset}, " +
            $"multitasking camera access {(multitasking ? "on" : "not supported")}; " +
            $"H.264 {(ConstrainedBaseline != null ? "Constrained Baseline" : "Baseline")}, low-latency rate control {(LowLatencyKey != null ? "asked for" : "not available")}; " +
            $"starting at {VideoRate.StartKbps} kbit/s, then as their reports say ({VideoRate.MinKbps} to {VideoRate.MaxKbps})");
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

    private TimeSpan Now => Stopwatch.GetElapsedTime(_started);

    // Their receiver reports on our video and our sound, to the rate. On the RTCP thread.
    private void Adapt(RTCPCompoundPacket report)
    {
        if (!_on || _disposed) return;
        uint? video = _rtp.VideoLocalTrack?.Ssrc, audio = _rtp.AudioLocalTrack?.Ssrc;
        var blocks = (report.ReceiverReport?.ReceptionReports ?? []).Concat(report.SenderReport?.ReceptionReports ?? []);
        foreach (var rr in blocks)
        {
            bool ours = rr.SSRC == video;
            if (!ours && rr.SSRC != audio) continue;
            TimeSpan? rtt = null;
            if (rr.LastSenderReportTimestamp != 0 &&
                (ours ? (MediaStream)_rtp.VideoStream : _rtp.AudioStream)?.RtcpSession is { } rtcp && rtcp.RoundTripTime > TimeSpan.Zero)
            {
                // RFC 3550 6.4.1: the library works it out from this report before raising it, on the
                // clock its sender reports are stamped from.
                rtt = rtcp.RoundTripTime;
            }
            if (_rate.OnReport(ours, rr.FractionLost / 256.0, rtt, SentKbps(), Now) is { } change)
            {
                Interlocked.Increment(ref _rateChanges);
                AppLog.Write($"native video: {change}{Shape(_rate.Current)}");
            }
        }
    }

    // What the encoder has made over the last 5 s (less, early on), in kbit/s.
    private double SentKbps()
    {
        lock (_lock)
        {
            long now = Stopwatch.GetTimestamp(), from = now - 5 * Stopwatch.Frequency;
            while (_recent.Count > 0 && _recent.Peek().At < from) _recent.Dequeue();
            if (_firstSentAt == 0) return 0;
            double window = Math.Min(5, Stopwatch.GetElapsedTime(_firstSentAt).TotalSeconds);
            if (window < 0.5) return 0;
            long bytes = 0;
            foreach (var (_, b) in _recent) bytes += b;
            return bytes * 8 / window / 1000;
        }
    }

    // ", 360x640 at 15 fps", for the log: the encoder's size for a setting.
    private string Shape(VideoRate.Setting s) => s.Paused || _width == 0 ? "" :
        _scaling ? $", {Even(_width * s.Scale)}x{Even(_height * s.Scale)} at {s.Fps} fps" : $", {_width}x{_height} at {s.Fps} fps";

    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);

    // On the camera's queue.
    private void OnCaptured(CMSampleBuffer sample)
    {
        Interlocked.Increment(ref _captured);
        if (!_on || _disposed) return;
        if (_rate.Poll(Now) is { } resumed)
        {
            Interlocked.Increment(ref _rateChanges);
            _keyframe = true;
            AppLog.Write($"native video: {resumed}{Shape(_rate.Current)}");
        }
        var want = _rate.Current;
        if (want.Paused) return;
        using var image = sample.GetImageBuffer();
        using var format = sample.GetVideoFormatDescription();
        if (image == null || format == null) return;
        var size = format.Dimensions;
        var pts = sample.PresentationTimeStamp;

        // Under 30 frames a second, a frame goes once its time has come on the camera's clock: at
        // 15, every other one.
        double at = pts.Seconds;
        if (want.Fps < 30 && at - _lastFrameAt < 1.0 / want.Fps - 0.005) return;

        // The picture's size for the rate: an encoder of that size, which scales the camera's frames.
        var (width, height) = _scaling ? (Even(size.Width * want.Scale), Even(size.Height * want.Scale)) : (size.Width, size.Height);
        if (_encoder == null || size.Width != _width || size.Height != _height || width != _encWidth || height != _encHeight)
        {
            EndEncoder();
            (_width, _height) = (size.Width, size.Height);
            _encoder = CreateEncoder(width, height, want);
            if (_encoder == null) return;
            (_encWidth, _encHeight, _applied) = (width, height, want);
            _keyframe = true;
        }
        else if (want.Kbps != _applied.Kbps || want.Fps != _applied.Fps)
        {
            var changed = _encoder.SetCompressionProperties(new VTCompressionProperties { AverageBitRate = want.Kbps * 1000, ExpectedFrameRate = want.Fps });
            if (changed != VTStatus.Ok) AppLog.Write($"native video: the encoder wouldn't take {want.Kbps} kbit/s at {want.Fps} fps: {changed}");
            _applied = want;
        }
        _lastFrameAt = at;

        NSDictionary? properties = null;
        // A keyframe when asked, but one a second at most: with heavy loss the far end asks again
        // and again, and each is many frames' worth.
        if (_keyframe && Stopwatch.GetElapsedTime(_lastForcedKey).TotalSeconds >= 1)
        {
            _keyframe = false;
            _lastForcedKey = Stopwatch.GetTimestamp();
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
        // Smaller encoders that take none of the camera's frames, three running: send them at the
        // camera's size. (Any encoder fails in the background; that's the line after this.)
        if (width != size.Width && Interlocked.Read(ref _encoderFrames) == 0 && ++_scaledFailures >= 3)
        {
            _scaling = false;
            AppLog.Write($"native video: encoders at {width}x{height} failed on the camera's {size.Width}x{size.Height} frames 3 times running ({status}); sending the camera's size from now on");
        }
        // The hardware encoder goes when the app's in the background: make a new one next frame.
        EndEncoder();
    }

    // On the camera's queue.
    private VTCompressionSession? CreateEncoder(int width, int height, VideoRate.Setting want)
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
            AverageBitRate = want.Kbps * 1000,
            ExpectedFrameRate = want.Fps,
            MaxKeyFrameIntervalDuration = 10,
        }));
        if (ProfileLevelKey != null && ConstrainedBaseline != null) Check("profile", encoder.SetProperty(ProfileLevelKey, ConstrainedBaseline));
        else Check("profile", encoder.SetCompressionProperties(new VTCompressionProperties { ProfileLevel = VTProfileLevel.H264BaselineAutoLevel }));
        Check("prepare", encoder.PrepareToEncodeFrames());

        _hardware = null;
        _encoderDescription = $"{width}x{height}{(width != _width ? $" (from the camera's {_width}x{_height})" : "")}, {want.Kbps} kbit/s, {want.Fps} fps" +
            $"{(problems.Count > 0 ? $", refused: {string.Join(", ", problems)}" : "")}";
        Interlocked.Increment(ref _newEncoders);
        Interlocked.Exchange(ref _encoderFrames, 0);
        Interlocked.Exchange(ref _checkSize, 1);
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
            if (Interlocked.Increment(ref _encoderFrames) == 1) _scaledFailures = 0;
            // The first keyframe from a new encoder: did it make the size it was asked for?
            if (format != null && Interlocked.Exchange(ref _checkSize, 0) == 1 &&
                format.Dimensions is var made && (made.Width != _encWidth || made.Height != _encHeight))
            {
                AppLog.Write($"native video: asked the encoder for {_encWidth}x{_encHeight}, it made {made.Width}x{made.Height}");
            }
            var frame = ToAnnexB(avcc, format);

            // The camera's clock as the RTP clock: 90 kHz, wrapping.
            uint ts = unchecked((uint)(long)Math.Round(pts.Seconds * 90000));
            if (!_disposed) _rtp.SendVideoAt(ts, frame);

            lock (_lock)
            {
                if (_submitted.Remove(pts.Value, out var at)) _encodeMs.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
                _encoded++;
                _bytes += frame.Length;
                long now = Stopwatch.GetTimestamp();
                _recent.Enqueue((now, frame.Length));
                while (_recent.Peek().At < now - 5 * Stopwatch.Frequency) _recent.Dequeue();
                if (_firstSentAt == 0) _firstSentAt = now;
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
                $"ours {_width}x{_height}{(_encoder != null && (_encWidth != _width || _encHeight != _height) ? $" sent as {_encWidth}x{_encHeight}" : "")}: camera {(_on ? _session.Running ? "running" : "not running" : "off")}{(_interruption != null ? $" (interrupted: {_interruption})" : "")}, " +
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
            var rate = _rate.Current;
            parts.Add(rate.Paused ? "paused: the uplink can't carry it with the sound" : $"aiming at {rate.Kbps} kbit/s, {rate.Fps} fps");
            if (Interlocked.Exchange(ref _rateChanges, 0) is var changes and > 0) parts.Add($"{changes} rate changes");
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
