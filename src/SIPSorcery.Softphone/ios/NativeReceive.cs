using System.Diagnostics;
using System.Net;
using AVFoundation;
using CoreMedia;
using CoreVideo;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using VideoToolbox;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Their video, natively (phase 2b): SIPSorcery's whole H.264 access units, Annex B, made into
/// length-prefixed samples with a format description from their SPS and PPS, decoded by
/// VideoToolbox (in hardware) and each shown on an <see cref="AVSampleBufferDisplayLayer"/> as
/// soon as it's decoded. There's no jitter buffer: a frame is shown the moment it's whole.
/// </summary>
/// <remarks>
/// After the app's been in the background the decoder and the layer can both be lost (the
/// hardware's taken away): the decoder is made again, the layer flushed, and the desktop asked
/// for a keyframe, which is also how it starts. Frames arrive on SIPSorcery's receive thread;
/// VideoToolbox decodes them on its own and calls back there, where they're shown.
/// </remarks>
public sealed class NativeReceive : IDisposable
{
    private const int KeyframeAskGapMs = 500;

    private readonly RTPSession _rtp;
    private readonly FrameTimes _frames;
    private readonly AVSampleBufferVideoRenderer _layer;
    private readonly Action<int, int> _sized;
    private readonly double _refreshMs;
    private readonly Action<IPEndPoint, uint, byte[], VideoFormat> _onFrame;
    private readonly Action<IPEndPoint, SDPMediaTypesEnum, RTPPacket> _onRtp;
    private volatile uint _theirSsrc;
    private readonly object _lock = new();
    private readonly Dictionary<uint, long> _submitted = new();
    private readonly List<double> _decodeMs = new();

    private byte[]? _sps, _pps;
    private CMVideoFormatDescription? _format;
    private VTDecompressionSession? _decoder;
    private readonly List<VTDecompressionSession> _retired = new();
    private bool _needKeyframe = true, _decoderFailed;
    private long _lastAsk;
    private CMVideoFormatDescription? _imageFormat;
    private int _width, _height;
    private bool _disposed;
    private long _in, _decoded, _shown, _errors, _dropped, _skipped, _asks, _newDecoders, _layerResets;
    private string? _lastError;

    /// <param name="layer">Where their video's shown.</param>
    /// <param name="sized">Their picture's size when it first comes or changes, on the main thread.</param>
    public NativeReceive(RTPSession rtp, FrameTimes frames, AVSampleBufferDisplayLayer layer, Action<int, int> sized)
    {
        _rtp = rtp;
        _frames = frames;
        _layer = layer.SampleBufferRenderer;
        _sized = sized;
        _refreshMs = 1000.0 / Math.Max(30, UIScreen.MainScreen.MaximumFramesPerSecond);
        _onFrame = (_, ts, frame, _) => OnFrame(ts, frame);
        rtp.OnVideoFrameReceived += _onFrame;
        // Keyframe requests go to the SSRC their video actually comes with.
        _onRtp = (_, kind, pkt) =>
        {
            if (kind == SDPMediaTypesEnum.video) _theirSsrc = pkt.Header.SyncSource;
        };
        rtp.OnRtpPacketReceived += _onRtp;
        AppLog.Write($"native video: their video decoded by VideoToolbox, hardware H.264 {(VTDecompressionSession.IsHardwareDecodeSupported(CMVideoCodecType.H264) ? "yes" : "no")}; shown as decoded, no jitter buffer");
        AskForKeyframe("to start");
    }

    // On SIPSorcery's receive thread. The decoder's handed the frame outside the lock: it may
    // wait for its callbacks, which take it.
    private void OnFrame(uint ts, byte[] accessUnit)
    {
        VTDecompressionSession? decoder = null;
        CMSampleBuffer? sample = null;
        bool idr = false;
        lock (_lock)
        {
            if (_disposed) return;
            _in++;
            try
            {
                (decoder, sample, idr) = Prepare(ts, accessUnit);
            }
            catch (Exception ex)
            {
                _errors++;
                _lastError = $"{ex.GetType().Name}: {ex.Message}";
            }
        }
        EndRetired();
        if (decoder == null || sample == null) return;

        VTStatus status;
        try
        {
            status = decoder.DecodeFrame(sample, VTDecodeFrameFlags.EnableAsynchronousDecompression | VTDecodeFrameFlags.OneTimeRealTimePlayback, IntPtr.Zero, out _);
        }
        catch (ObjectDisposedException)
        {
            return;     // the call ended meanwhile
        }
        finally
        {
            sample.Dispose();
        }
        lock (_lock)
        {
            if (status == VTStatus.Ok)
            {
                if (idr && decoder == _decoder) _needKeyframe = false;
                return;
            }
            _errors++;
            _lastError = $"decode: {status}";
            // The hardware decoder goes when the app's in the background: start again from a keyframe.
            if (decoder == _decoder) DropDecoder();
            AskForKeyframe($"the decoder failed ({status})");
        }
        EndRetired();
    }

    // Under _lock: the frame as a sample for the decoder, made if need be, or nothing if it
    // can't be decoded yet.
    private (VTDecompressionSession?, CMSampleBuffer?, bool Idr) Prepare(uint ts, byte[] accessUnit)
    {
        if (_decoderFailed)
        {
            _decoderFailed = false;
            DropDecoder();
        }

        // Annex B to 4-byte lengths, keeping their parameter sets aside for the format.
        byte[]? sps = null, pps = null;
        bool idr = false;
        using var sample = new MemoryStream(accessUnit.Length + 16);
        foreach (var nal in H264Packetiser.ParseNals(accessUnit))
        {
            var bytes = nal.NAL;
            if (bytes.Length == 0) continue;
            switch (bytes[0] & 0x1f)
            {
                case 7: sps = bytes; continue;
                case 8: pps = bytes; continue;
                case 9: continue;                   // access unit delimiter
                case 5: idr = true; break;
            }
            int n = bytes.Length;
            sample.WriteByte((byte)(n >> 24));
            sample.WriteByte((byte)(n >> 16));
            sample.WriteByte((byte)(n >> 8));
            sample.WriteByte((byte)n);
            sample.Write(bytes, 0, n);
        }

        if (sps != null && pps != null && (_sps == null || _pps == null || !sps.AsSpan().SequenceEqual(_sps) || !pps.AsSpan().SequenceEqual(_pps)))
        {
            var format = CMVideoFormatDescription.FromH264ParameterSets(new List<byte[]> { sps, pps }, 4, out var formatError);
            if (format == null)
            {
                _errors++;
                _lastError = $"their SPS and PPS: {formatError}";
                return default;
            }
            _sps = sps;
            _pps = pps;
            _format?.Dispose();
            _format = format;
            DropDecoder();
            AppLog.Write($"native video: their stream {format.Dimensions.Width}x{format.Dimensions.Height}, profile-level {sps.Skip(1).Take(3).Aggregate("", (s, b) => s + b.ToString("x2"))}");
        }

        if (_format == null || (_needKeyframe && !idr) || sample.Length == 0)
        {
            _skipped++;
            AskForKeyframe(_format == null ? "no SPS and PPS yet" : "waiting for one");
            return default;
        }

        if (_decoder == null)
        {
            _decoder = VTDecompressionSession.Create(OnDecoded, _format, null, null);
            if (_decoder == null)
            {
                _errors++;
                _lastError = "couldn't make a decoder";
                return default;
            }
            _decoder.SetDecompressionProperties(new VTDecompressionProperties { RealTime = true });
            _newDecoders++;
        }

        // CoreMedia's own memory, allocated now and the frame copied in: the decoder reads it
        // later, on its own thread. (Built from a managed array without AssureMemoryNow, the
        // block was never allocated, and every frame failed with -12707.)
        var data = sample.GetBuffer().AsSpan(0, (int)sample.Length);
        using var block = CMBlockBuffer.FromMemoryBlock(IntPtr.Zero, (nuint)data.Length, null, 0, (nuint)data.Length, CMBlockBufferFlags.AssureMemoryNow, out var blockError);
        if (block == null)
        {
            _errors++;
            _lastError = $"block buffer: {blockError}";
            return default;
        }
        unsafe
        {
            fixed (byte* bytes = data) blockError = block.ReplaceDataBytes((IntPtr)bytes, 0, (nuint)data.Length);
        }
        if (blockError != CMBlockBufferError.None)
        {
            _errors++;
            _lastError = $"block buffer copy: {blockError}";
            return default;
        }
        var timing = new[] { new CMSampleTimingInfo { PresentationTimeStamp = new CMTime(ts, 90000), Duration = CMTime.Invalid, DecodeTimeStamp = CMTime.Invalid } };
        var buffer = CMSampleBuffer.CreateReady(block, _format, 1, timing, new[] { (nuint)data.Length }, out var sampleError);
        if (buffer == null)
        {
            _errors++;
            _lastError = $"sample buffer: {sampleError}";
            return default;
        }

        if (_submitted.Count > 64) _submitted.Clear();
        _submitted[ts] = Stopwatch.GetTimestamp();
        return (_decoder, buffer, idr);
    }

    // On VideoToolbox's thread.
    private void OnDecoded(IntPtr sourceFrame, VTStatus status, VTDecodeInfoFlags flags, CVImageBuffer? image, CMTime pts, CMTime duration)
    {
        uint ts = (uint)pts.Value;
        double ms;
        lock (_lock)
        {
            if (_disposed) { image?.Dispose(); return; }
            ms = _submitted.Remove(ts, out var at) ? Stopwatch.GetElapsedTime(at).TotalMilliseconds : -1;
            if (status != VTStatus.Ok)
            {
                // The next frame makes a new decoder: not here, in the decoder's own callback.
                _errors++;
                _lastError = $"decoded: {status}";
                _decoderFailed = true;
                AskForKeyframe($"a frame failed to decode ({status})");
                image?.Dispose();
                return;
            }
            if (image == null || flags.HasFlag(VTDecodeInfoFlags.FrameDropped))
            {
                _dropped++;
                image?.Dispose();
                return;
            }
            _decoded++;
            if (ms >= 0) _decodeMs.Add(ms);
            try
            {
                Show(ts, pts, image);
            }
            catch (Exception ex)
            {
                _errors++;
                _lastError = $"show: {ex.GetType().Name}: {ex.Message}";
            }
            finally
            {
                image.Dispose();
            }
        }
    }

    // Under _lock.
    private void Show(uint ts, CMTime pts, CVImageBuffer image)
    {
        if (_imageFormat == null || !_imageFormat.VideoMatchesImageBuffer(image))
        {
            _imageFormat?.Dispose();
            _imageFormat = CMVideoFormatDescription.CreateForImageBuffer(image, out _);
            if (_imageFormat == null) return;
            var size = _imageFormat.Dimensions;
            if (size.Width != _width || size.Height != _height)
            {
                (_width, _height) = (size.Width, size.Height);
                UIApplication.SharedApplication.BeginInvokeOnMainThread(() => _sized(size.Width, size.Height));
            }
        }

        var timing = new CMSampleTimingInfo { PresentationTimeStamp = pts, Duration = CMTime.Invalid, DecodeTimeStamp = CMTime.Invalid };
        using var sample = CMSampleBuffer.CreateReadyWithImageBuffer(image, _imageFormat, ref timing, out _);
        if (sample == null) return;
        var attachments = sample.GetSampleAttachments(true);
        if (attachments is [{ } first, ..]) first.DisplayImmediately = true;

        // The layer fails when the app's been in the background; flushing it brings it back.
        if (_layer.Status == AVQueuedSampleBufferRenderingStatus.Failed)
        {
            _layerResets++;
            _lastError = $"the display layer failed: {_layer.Error?.LocalizedDescription}";
            _layer.Flush();
        }
        _layer.Enqueue(sample);
        double now = DesktopClock.UnixMs();
        _shown++;
        // Shown at the next screen refresh, near enough; the screenshots of the clocks are the check.
        _frames.Shown(ts, now + _refreshMs);
    }

    // Under _lock. Ended by EndRetired, outside it: ending a decoder waits for its callbacks,
    // which take the lock.
    private void DropDecoder()
    {
        if (_decoder == null) return;
        _retired.Add(_decoder);
        _decoder = null;
        _needKeyframe = true;
    }

    private void EndRetired()
    {
        VTDecompressionSession[] retired;
        lock (_lock)
        {
            if (_retired.Count == 0) return;
            retired = _retired.ToArray();
            _retired.Clear();
        }
        // Disposing a session invalidates it.
        foreach (var decoder in retired) decoder.Dispose();
    }

    /// <summary>Asks the desktop for a keyframe, at most every half second.</summary>
    private void AskForKeyframe(string why)
    {
        long now = Environment.TickCount64;
        if (now - _lastAsk < KeyframeAskGapMs) return;
        if (_rtp.IsClosed || _rtp.VideoLocalTrack == null) return;
        uint ssrc = _theirSsrc != 0 ? _theirSsrc : _rtp.VideoRemoteTrack?.Ssrc ?? 0;
        if (ssrc == 0) return;
        _lastAsk = now;
        _asks++;
        _rtp.SendRtcpFeedback(SDPMediaTypesEnum.video, new RTCPFeedback(_rtp.VideoLocalTrack.Ssrc, ssrc, PSFBFeedbackTypesEnum.PLI));
        if (_asks <= 3 || _asks % 20 == 0) AppLog.Write($"native video: asked them for a keyframe ({why}; {_asks} so far)");
    }

    /// <summary>The last few seconds, for the log, and starts the next window.</summary>
    public string Describe(double seconds)
    {
        lock (_lock)
        {
            var parts = new List<string>
            {
                $"theirs {_width}x{_height}: in {_in / seconds:0.0} fps, decoded {_decoded / seconds:0.0}, shown {_shown / seconds:0.0}",
            };
            if (_decodeMs.Count > 0)
            {
                var sorted = _decodeMs.ToArray();
                Array.Sort(sorted);
                parts.Add($"decode {sorted[sorted.Length / 2]:0.0} ms (95% within {sorted[(int)(0.95 * (sorted.Length - 1))]:0.0})");
            }
            if (_skipped > 0) parts.Add($"{_skipped} skipped waiting for a keyframe");
            if (_dropped > 0) parts.Add($"{_dropped} dropped by the decoder");
            if (_errors > 0) parts.Add($"{_errors} errors, the last {_lastError}");
            if (_newDecoders > 1) parts.Add($"decoder made {_newDecoders} times");
            if (_layerResets > 0) parts.Add($"display layer reset {_layerResets} times");
            parts.Add($"{_asks} keyframe requests");
            parts.Add($"layer {_layer.Status.ToString().ToLowerInvariant()}");
            _in = _decoded = _shown = _skipped = _dropped = _errors = 0;
            _decodeMs.Clear();
            return string.Join(", ", parts);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _rtp.OnVideoFrameReceived -= _onFrame;
            _rtp.OnRtpPacketReceived -= _onRtp;
            DropDecoder();
        }
        EndRetired();
        lock (_lock)
        {
            _format?.Dispose();
            _imageFormat?.Dispose();
        }
        try { _layer.FlushWithRemovalOfDisplayedImage(true, () => { }); } catch { }
    }
}
