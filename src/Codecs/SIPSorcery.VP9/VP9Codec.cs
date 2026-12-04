//-----------------------------------------------------------------------------
// Filename: VP9Codec.cs
//
// Description: A VP9 video encoder and decoder for SIPSorcery, built on the
// managed port of libvpx's VP9 realtime encoder and decoder.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 28 Nov 2026  Claude          FrameRate, and 8 encoder threads for frames wide enough for 8 tile columns.
// 29 Nov 2026  Claude          Row based multi-threading, encoder threads by frame size up to 16, I420
//                              frames encoded in place rather than copied.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.VP9;

/// <summary>
/// A VP9 encoder and decoder for SIPSorcery: libvpx's realtime (one pass, CBR) VP9 encoder and its
/// full 8-bit decoder, ported to C#. Each encoded frame is one VP9 frame, ready for SIPSorcery's VP9
/// RTP packetiser.
/// </summary>
/// <remarks>
/// <para>
/// The encoder is created on the first frame and re-created, starting with a key frame, whenever the
/// frame size changes. Encoder and decoder calls are each serialised internally.
/// </para>
/// <para>
/// SIPSorcery passes no timestamps, so frames are timed by their arrival: the rate control follows
/// the rate frames actually come in at, and the target bitrate holds whatever the source's frame rate.
/// For frames that don't come in real time (a file, a benchmark), set <see cref="FrameRate"/>.
/// </para>
/// <para>
/// It uses libwebrtc's VP9 encoder settings, with one change to libvpx: when two flat areas of a
/// 32x32 or 64x64 block change by equal and opposite amounts, libvpx's realtime CBR mode decision
/// skips the block's residual and leaves it showing the previous frame, as Chromium's VP9 encoder
/// does on a test card's barcode. This encoder codes such blocks (the port's tools/fixes.py;
/// benchmarks/TranscodeLoop/README.md has the details).
/// </para>
/// <para>
/// The libvpx contexts live in native memory; dispose the codec to release them.
/// </para>
/// </remarks>
public sealed unsafe class VP9Codec : IVideoEncoder
{
    /// <summary>The RTP payload type SIPSorcery suggests for VP9.</summary>
    public const int VP9_SUGGESTED_FORMAT_ID = 98;

    private const int TIMEBASE = 90000;

    /// <summary>The most threads: libvpx's MAX_NUM_THREADS.</summary>
    private const int MAX_THREADS = 64;

    private readonly List<VideoFormat> _supportedFormats = new List<VideoFormat> { new VideoFormat(VideoCodecsEnum.VP9, VP9_SUGGESTED_FORMAT_ID) };
    private readonly object _encoderLock = new object();
    private readonly object _decoderLock = new object();
    private readonly long _created = Stopwatch.GetTimestamp();

    // Native, so the encoder can keep pointers into them.
    private vpx_codec_ctx_t* _encoder;
    private vpx_codec_enc_cfg_t* _cfg;
    private vpx_image_t* _image;
    private vpx_codec_ctx_t* _decoder;
    private byte* _decoded;
    private int _decodedSize;
    private NativeBufferWriter _rgb;
    private NativeBufferWriter _i420;

    private int _width;
    private int _height;
    private long _lastPts = -1;
    private bool _forceKeyFrame;
    private int _targetBitrateKbps;
    private int _speed;
    private int _keyFrameInterval;
    private int _threads;
    private int _frameRate;
    private bool _disposed;

    /// <summary>Creates a codec.</summary>
    /// <param name="targetBitrateKbps">Target bitrate in kilobits per second.</param>
    /// <param name="speed">
    /// libvpx's cpu-used for realtime encoding, 5 to 9: higher is faster and lower quality. libwebrtc uses 7
    /// for most resolutions.
    /// </param>
    /// <param name="keyFrameInterval">The most frames between key frames.</param>
    /// <param name="threads">
    /// The encoder's and the decoder's threads, or 0 to choose. The encoder splits each frame into a tile
    /// column per thread (as many as the frame's width allows, 256 pixels or more each), and with more
    /// than one thread shares the tiles' superblock rows out between the threads (libvpx's row based
    /// multi-threading), each row a superblock behind the one above; it filters and packs the frame on
    /// them too. The decoder decodes a stream's tile columns side by side. 0 picks the encoder's by frame
    /// size, no more than the processors: 16 from 2560x1440 up, 8 from 1920x1080, 4 from 1280x720, 2 from
    /// 640x360, else 1. It gives the decoder up to 4 (a stream gets no more than it has tile columns).
    /// </param>
    public VP9Codec(int targetBitrateKbps = 1000, int speed = 7, int keyFrameInterval = 3000, int threads = 0)
    {
        if (targetBitrateKbps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetBitrateKbps));
        }
        if (speed < 5 || speed > 9)
        {
            throw new ArgumentOutOfRangeException(nameof(speed), "The realtime encoder's speeds are 5 to 9.");
        }
        if (keyFrameInterval <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(keyFrameInterval));
        }
        if (threads < 0 || threads > MAX_THREADS)
        {
            throw new ArgumentOutOfRangeException(nameof(threads), $"0 to choose, or 1 to {MAX_THREADS}.");
        }
        _targetBitrateKbps = targetBitrateKbps;
        _speed = speed;
        _keyFrameInterval = keyFrameInterval;
        _threads = threads;
    }

    /// <summary>The encoder's threads: the ones set, else <see cref="ThreadsForFrameSize"/>'s.</summary>
    private int EncoderThreads(int width, int height) =>
        _threads > 0 ? _threads : ThreadsForFrameSize(width, height, Environment.ProcessorCount);

    /// <summary>
    /// The threads a frame size is encoded on when the codec chooses them, no more than the processors.
    /// libwebrtc stops at 4 (LibvpxVp9Encoder::NumberOfThreads), for native libvpx; this port's threads
    /// are slower, and the library is mostly for client machines, where the encoder's latency counts
    /// and it is the one encode. Measured on a 10 core i9-10900, 1080p at 8 Mbps: 4 threads encode about
    /// 78 frames a second of a film and 39 of a busy moving pattern, 8 threads about 110 and 56, and
    /// more than 8 no more than a tenth faster for half as much CPU again. 1920x1080 has room for 4 tile
    /// columns, so its 8 threads share rows; 2560x1440 and up have room for 8 and get 16.
    /// </summary>
    internal static int ThreadsForFrameSize(int width, int height, int cores)
    {
        long pixels = (long)width * height;
        int threads = pixels >= 2560 * 1440 ? 16
            : pixels >= 1920 * 1080 ? 8
            : pixels >= 1280 * 720 ? 4
            : pixels >= 640 * 360 ? 2
            : 1;
        return Math.Max(1, Math.Min(threads, cores));
    }

    /// <summary>The decoder's threads, which it uses for streams with tile columns.</summary>
    private int DecoderThreads() => _threads > 0 ? _threads : Math.Min(Environment.ProcessorCount, 4);

    /// <summary>Releases the native contexts if the codec was not disposed.</summary>
    ~VP9Codec() => Release();

    /// <inheritdoc/>
    public List<VideoFormat> SupportedFormats => _supportedFormats;

    /// <summary>Target bitrate in kilobits per second. Changes apply from the next frame.</summary>
    public int TargetBitrateKbps
    {
        get => _targetBitrateKbps;
        set
        {
            if (value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            lock (_encoderLock)
            {
                _targetBitrateKbps = value;
                if (_encoder != null)
                {
                    _cfg->rc_target_bitrate = (uint)value;
                    Check(vpx_codec_enc_config_set(_encoder, _cfg), _encoder, "vpx_codec_enc_config_set");
                }
            }
        }
    }

    /// <summary>
    /// The frame rate to stamp frames at, or 0 (the default) to time them by their arrival. Set it, before
    /// the first frame, when frames don't come in real time, such as encoding a file or a benchmark flat
    /// out: timed by arrival, the rate control would take the faster rate for the real one and give each
    /// frame fewer bits.
    /// </summary>
    public int FrameRate
    {
        get => _frameRate;
        set
        {
            if (value < 0 || value > TIMEBASE)
            {
                throw new ArgumentOutOfRangeException(nameof(value), $"0 to time frames by their arrival, or 1 to {TIMEBASE}.");
            }
            lock (_encoderLock)
            {
                _frameRate = value;
            }
        }
    }

    /// <summary>True for <see cref="VideoCodecsEnum.VP9"/>.</summary>
    public bool IsSupported(VideoCodecsEnum codec) => codec == VideoCodecsEnum.VP9;

    /// <inheritdoc/>
    public void ForceKeyFrame() => _forceKeyFrame = true;

    /// <inheritdoc/>
    /// <returns>The encoded frame, or null if the rate control dropped it.</returns>
    public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
    {
        if (sample == null)
        {
            throw new ArgumentNullException(nameof(sample));
        }
        CheckCodec(codec);
        if (pixelFormat == VideoPixelFormatsEnum.I420)
        {
            fixed (byte* p = sample)
            {
                return Encode(width, height, p, sample.Length);
            }
        }
        lock (_encoderLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(VP9Codec));
            }
            // Converted into a buffer kept for the next frame: a new array each frame would be a
            // large-object allocation (and a gen 2 collection every few frames) from 640x480 up.
            _i420 ??= new NativeBufferWriter();
            _i420.Reset();
            int length = PixelConverter.ToI420(_i420, width, height, width * BytesPerPixel(pixelFormat), sample, pixelFormat);
            return Encode(width, height, _i420.Pointer, length);
        }
    }

    /// <inheritdoc/>
    /// <returns>The encoded frame, or null if the rate control dropped it.</returns>
    public byte[] EncodeVideoFaster(RawImage rawImage, VideoCodecsEnum codec)
    {
        if (rawImage == null)
        {
            throw new ArgumentNullException(nameof(rawImage));
        }
        if (rawImage.Sample == IntPtr.Zero)
        {
            throw new ArgumentException("The image has no pixel data.", nameof(rawImage));
        }
        CheckCodec(codec);
        if (rawImage.PixelFormat == VideoPixelFormatsEnum.I420)
        {
            return Encode(rawImage.Width, rawImage.Height, (byte*)rawImage.Sample, I420Size(rawImage.Width, rawImage.Height));
        }
        return EncodeVideo(rawImage.Width, rawImage.Height, rawImage.GetBuffer(), rawImage.PixelFormat, codec);
    }

    private static int I420Size(int w, int h) => w * h + 2 * ((w + 1) / 2) * ((h + 1) / 2);

    private static int BytesPerPixel(VideoPixelFormatsEnum format) => format switch
    {
        VideoPixelFormatsEnum.Bgra or VideoPixelFormatsEnum.Rgba => 4,
        VideoPixelFormatsEnum.Bgr or VideoPixelFormatsEnum.Rgb => 3,
        _ => 1,
    };

    private byte[] Encode(int width, int height, byte* i420, int length)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException($"A {width}x{height} frame can't be encoded.");
        }
        if (length < I420Size(width, height))
        {
            throw new ArgumentException($"The sample is too small for a {width}x{height} I420 frame.");
        }
        lock (_encoderLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(VP9Codec));
            }
            EnsureEncoder(width, height);

            // The encoder reads the tightly packed I420 where it is: it copies the frame into its
            // own (bordered) buffer as the encode starts, a row's width at a time, and keeps no
            // pointer to it. vpx_img_wrap rounds an odd width's luma stride up, so the strides
            // are set here.
            int cw = (width + 1) / 2, ch = (height + 1) / 2;
            if (vpx_img_wrap(_image, VPX_IMG_FMT_I420, (uint)width, (uint)height, 1, i420) == null)
            {
                throw new InvalidOperationException($"A {width}x{height} I420 frame can't be wrapped.");
            }
            _image->planes[0] = i420;
            _image->planes[1] = i420 + width * height;
            _image->planes[2] = i420 + width * height + cw * ch;
            _image->stride[0] = width;
            _image->stride[1] = cw;
            _image->stride[2] = cw;

            long pts, duration;
            if (_frameRate > 0)
            {
                // Stamped at the set rate, one frame after the last.
                duration = TIMEBASE / _frameRate;
                pts = _lastPts < 0 ? 0 : _lastPts + duration;
            }
            else
            {
#if NETSTANDARD2_1
                pts = (long)((Stopwatch.GetTimestamp() - _created) * (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency)) * 9 / 1000;
#else
                pts = Stopwatch.GetElapsedTime(_created).Ticks * 9 / 1000;   // 90 kHz
#endif
                if (pts <= _lastPts)
                {
                    pts = _lastPts + 1;
                }
                duration = _lastPts < 0 ? TIMEBASE / 30 : Math.Max(1, pts - _lastPts);
            }
            _lastPts = pts;
            int flags = 0;
            if (_forceKeyFrame)
            {
                _forceKeyFrame = false;
                flags |= VPX_EFLAG_FORCE_KF;
            }
            Check(vpx_codec_encode(_encoder, _image, pts, (uint)duration, flags, VPX_DL_REALTIME), _encoder, "vpx_codec_encode");

            byte[] frame = null;
            void* iter = null;
            vpx_codec_cx_pkt_t* pkt;
            while ((pkt = vpx_codec_get_cx_data(_encoder, &iter)) != null)
            {
                if (pkt->kind != VPX_CODEC_CX_FRAME_PKT)
                {
                    continue;
                }
                var data = new ReadOnlySpan<byte>(pkt->data.frame.buf, (int)pkt->data.frame.sz);
                if (frame == null)
                {
                    frame = data.ToArray();
                }
                else
                {
                    var joined = new byte[frame.Length + data.Length];
                    frame.CopyTo(joined, 0);
                    data.CopyTo(joined.AsSpan(frame.Length));
                    frame = joined;
                }
            }
            return frame;
        }
    }

    private void EnsureEncoder(int width, int height)
    {
        if (_encoder != null && _width == width && _height == height)
        {
            return;
        }
        ReleaseEncoder();

        vpx_codec_iface_t* iface = vp9_cx_iface.vpx_codec_vp9_cx();
        _cfg = (vpx_codec_enc_cfg_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_enc_cfg_t));
        Check(vpx_codec_enc_config_default(iface, _cfg, 0), null, "vpx_codec_enc_config_default");
        _cfg->g_w = (uint)width;
        _cfg->g_h = (uint)height;
        _cfg->g_timebase.num = 1;
        _cfg->g_timebase.den = TIMEBASE;
        int threads = EncoderThreads(width, height);
        _cfg->g_threads = (uint)threads;
        _cfg->g_lag_in_frames = 0;
        _cfg->g_error_resilient = 0;
        _cfg->g_pass = VPX_RC_ONE_PASS;
        _cfg->rc_end_usage = VPX_CBR;
        _cfg->rc_target_bitrate = (uint)_targetBitrateKbps;
        _cfg->rc_min_quantizer = 2;
        _cfg->rc_max_quantizer = 52;
        _cfg->rc_undershoot_pct = 50;
        _cfg->rc_overshoot_pct = 50;
        _cfg->rc_buf_sz = 1000;
        _cfg->rc_buf_initial_sz = 500;
        _cfg->rc_buf_optimal_sz = 600;
        _cfg->rc_dropframe_thresh = 0;
        _cfg->kf_mode = VPX_KF_AUTO;
        _cfg->kf_min_dist = 0;
        _cfg->kf_max_dist = (uint)_keyFrameInterval;

        _encoder = (vpx_codec_ctx_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_ctx_t));
        vpx_codec_err_t res = vpx_codec_enc_init_ver(_encoder, iface, _cfg, 0, VPX_ENCODER_ABI_VERSION);
        if (res != VPX_CODEC_OK)
        {
            string detail = Detail(_encoder);
            NativeMemory.Free(_encoder);
            _encoder = null;
            throw new InvalidOperationException($"The VP9 encoder could not be created for {width}x{height}: {detail}");
        }
        Check(vpx_codec_control_(_encoder, VP8E_SET_CPUUSED, _speed), _encoder, "VP8E_SET_CPUUSED");
        Check(vpx_codec_control_(_encoder, VP9E_SET_AQ_MODE, 3), _encoder, "VP9E_SET_AQ_MODE");   // cyclic refresh
        Check(vpx_codec_control_(_encoder, VP9E_SET_NOISE_SENSITIVITY, 0), _encoder, "VP9E_SET_NOISE_SENSITIVITY");
        // A tile column per thread (log2 of the count; the encoder caps it by the frame width), and
        // row based multi-threading, as libwebrtc turns on: the threads share out the tiles'
        // superblock rows, so there can be more threads than tile columns.
        Check(vpx_codec_control_(_encoder, VP9E_SET_TILE_COLUMNS, BitOperations.Log2((uint)threads)), _encoder, "VP9E_SET_TILE_COLUMNS");
        Check(vpx_codec_control_(_encoder, VP9E_SET_ROW_MT, threads > 1 ? 1 : 0), _encoder, "VP9E_SET_ROW_MT");

        // The header Encode points at each frame.
        _image = (vpx_image_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_image_t));
        _width = width;
        _height = height;
        _forceKeyFrame = false;   // a new encoder starts with a key frame
    }

    /// <summary>
    /// True when the last frame did not decode: the stream was joined after its key frame, or data was
    /// lost or damaged. The decoder rejects frames until the next key frame, so a WebRTC receiver asks
    /// the sender for one (an RTCP PLI). Cleared by the next frame that decodes.
    /// </summary>
    public bool KeyFrameRequired { get; private set; }

    /// <summary>Decodes one VP9 frame (or superframe).</summary>
    /// <param name="encodedSample">The frame, as SIPSorcery's VP9 depacketiser assembles it.</param>
    /// <param name="pixelFormat">
    /// <see cref="VideoPixelFormatsEnum.I420"/>, <see cref="VideoPixelFormatsEnum.Rgb"/> or
    /// <see cref="VideoPixelFormatsEnum.Bgr"/>. Any other format gets BGR; each sample's
    /// <see cref="VideoSample.PixelFormat"/> says which it is.
    /// </param>
    /// <param name="codec">Must be <see cref="VideoCodecsEnum.VP9"/>.</param>
    /// <returns>
    /// The shown picture, or nothing if the frame shows none or could not be decoded. I420 samples are
    /// the Y plane followed by the U and V planes, each row packed (profile 1 streams have their chroma
    /// point sampled down to 4:2:0). BGR and RGB samples are 3 bytes a pixel, each row padded to a
    /// multiple of 4 bytes as <see cref="PixelConverter"/> writes them.
    /// </returns>
    public IEnumerable<VideoSample> DecodeVideo(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
    {
        var samples = new List<VideoSample>();
        lock (_decoderLock)
        {
            if (!Decode(encodedSample, codec, out int w, out int h))
            {
                return samples;
            }
            VideoPixelFormatsEnum format = OutputFormat(pixelFormat);
            byte[] i420 = new byte[I420Size(w, h)];
            Marshal.Copy((IntPtr)_decoded, i420, 0, i420.Length);
            samples.Add(new VideoSample
            {
                Width = (uint)w,
                Height = (uint)h,
                Sample = format switch
                {
                    VideoPixelFormatsEnum.I420 => i420,
                    VideoPixelFormatsEnum.Rgb => PixelConverter.I420toRGB(i420, w, h, out _),
                    _ => PixelConverter.I420toBGR(i420, w, h, out _),
                },
                PixelFormat = format,
            });
        }
        return samples;
    }

    /// <summary>Decodes one VP9 frame (or superframe) into a buffer the codec re-uses.</summary>
    /// <param name="encodedSample">The frame, as SIPSorcery's VP9 depacketiser assembles it.</param>
    /// <param name="pixelFormat">As for <see cref="DecodeVideo"/>.</param>
    /// <param name="codec">Must be <see cref="VideoCodecsEnum.VP9"/>.</param>
    /// <returns>
    /// The shown picture, laid out as <see cref="DecodeVideo"/> describes, or nothing. Its
    /// <see cref="RawImage.Sample"/> points at memory the codec re-uses: it is only valid until the next
    /// decode call.
    /// </returns>
    public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
    {
        var images = new List<RawImage>();
        lock (_decoderLock)
        {
            if (!Decode(encodedSample, codec, out int w, out int h))
            {
                return images;
            }
            VideoPixelFormatsEnum format = OutputFormat(pixelFormat);
            if (format == VideoPixelFormatsEnum.I420)
            {
                images.Add(new RawImage { Width = w, Height = h, Stride = w, Sample = (IntPtr)_decoded, PixelFormat = format });
                return images;
            }
            var i420 = new ReadOnlySpan<byte>(_decoded, I420Size(w, h));
            _rgb ??= new NativeBufferWriter();
            _rgb.Reset();
            int stride;
            if (format == VideoPixelFormatsEnum.Rgb)
            {
                PixelConverter.I420toRGB(_rgb, i420, w, h, out stride);
            }
            else
            {
                PixelConverter.I420toBGR(_rgb, i420, w, h, out stride);
            }
            images.Add(new RawImage { Width = w, Height = h, Stride = stride, Sample = (IntPtr)_rgb.Pointer, PixelFormat = format });
        }
        return images;
    }

    private static VideoPixelFormatsEnum OutputFormat(VideoPixelFormatsEnum requested) => requested switch
    {
        VideoPixelFormatsEnum.I420 => VideoPixelFormatsEnum.I420,
        VideoPixelFormatsEnum.Rgb => VideoPixelFormatsEnum.Rgb,
        _ => VideoPixelFormatsEnum.Bgr,
    };

    /// <summary>
    /// Decodes a frame and leaves its shown picture, as packed I420, in <see cref="_decoded"/>. Returns
    /// false if the frame shows no picture or did not decode. Called holding the decoder lock.
    /// </summary>
    private bool Decode(byte[] encodedSample, VideoCodecsEnum codec, out int w, out int h)
    {
        if (encodedSample == null)
        {
            throw new ArgumentNullException(nameof(encodedSample));
        }
        CheckCodec(codec);
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(VP9Codec));
        }
        w = h = 0;
        if (_decoder == null)
        {
            _decoder = (vpx_codec_ctx_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_ctx_t));
            vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = (uint)DecoderThreads() };
            vpx_codec_err_t res = vpx_codec_dec_init_ver(_decoder, vp9_dx_iface.vpx_codec_vp9_dx(), &cfg, 0, VPX_DECODER_ABI_VERSION);
            if (res != VPX_CODEC_OK)
            {
                NativeMemory.Free(_decoder);
                _decoder = null;
                throw new InvalidOperationException("The VP9 decoder could not be created.");
            }
        }
        fixed (byte* p = encodedSample)
        {
            if (vpx_codec_decode(_decoder, p, (uint)encodedSample.Length, null, 0) != VPX_CODEC_OK)
            {
                KeyFrameRequired = true;
                return false;
            }
        }
        KeyFrameRequired = false;

        // A superframe shows at most one picture; keep the last if there are more.
        vpx_image_t* img = null, next;
        void* iter = null;
        while ((next = vpx_codec_get_frame(_decoder, &iter)) != null)
        {
            img = next;
        }
        if (img == null)
        {
            return false;
        }

        w = (int)img->d_w;
        h = (int)img->d_h;
        int size = I420Size(w, h);
        if (size > _decodedSize)
        {
            NativeMemory.Free(_decoded);
            _decoded = (byte*)NativeMemory.Alloc((nuint)size);
            _decodedSize = size;
        }
        byte* dst = _decoded;
        for (int plane = 0; plane < 3; plane++)
        {
            int pw = plane == 0 ? w : (w + 1) / 2;
            int ph = plane == 0 ? h : (h + 1) / 2;
            // Profile 1 streams (4:4:4, 4:2:2, 4:4:0) are point sampled down to 4:2:0.
            int xs = plane == 0 ? 0 : 1 - (int)img->x_chroma_shift;
            int ys = plane == 0 ? 0 : 1 - (int)img->y_chroma_shift;
            byte* src = img->planes[plane];
            for (int r = 0; r < ph; r++)
            {
                byte* row = src + (r << ys) * img->stride[plane];
                if (xs == 0)
                {
                    Buffer.MemoryCopy(row, dst, pw, pw);
                }
                else
                {
                    for (int c = 0; c < pw; c++)
                    {
                        dst[c] = row[c << xs];
                    }
                }
                dst += pw;
            }
        }
        return true;
    }

    /// <summary>
    /// An <see cref="IBufferWriter{T}"/> over native memory, so <see cref="PixelConverter"/> can convert
    /// into a buffer a <see cref="RawImage"/> can point at. Only <see cref="GetSpan"/> is supported.
    /// </summary>
    private sealed class NativeBufferWriter : IBufferWriter<byte>, IDisposable
    {
        private int _capacity;
        private int _written;

        public byte* Pointer { get; private set; }

        public void Reset() => _written = 0;

        public void Advance(int count) => _written += count;

        public Memory<byte> GetMemory(int sizeHint = 0) => throw new NotSupportedException();

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            int need = _written + Math.Max(sizeHint, 1);
            if (need > _capacity)
            {
                byte* grown = (byte*)NativeMemory.Alloc((nuint)need);
                if (_written > 0)
                {
                    Buffer.MemoryCopy(Pointer, grown, need, _written);
                }
                NativeMemory.Free(Pointer);
                Pointer = grown;
                _capacity = need;
            }
            return new Span<byte>(Pointer + _written, _capacity - _written);
        }

        public void Dispose()
        {
            NativeMemory.Free(Pointer);
            Pointer = null;
            _capacity = 0;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    private void Release()
    {
        lock (_encoderLock)
        {
            lock (_decoderLock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                ReleaseEncoder();
                if (_decoder != null)
                {
                    vpx_codec_destroy(_decoder);
                    NativeMemory.Free(_decoder);
                    _decoder = null;
                }
                NativeMemory.Free(_decoded);
                _decoded = null;
                _decodedSize = 0;
                _rgb?.Dispose();
                _rgb = null;
                _i420?.Dispose();
                _i420 = null;
            }
        }
    }

    private void ReleaseEncoder()
    {
        if (_encoder != null)
        {
            vpx_codec_destroy(_encoder);
            NativeMemory.Free(_encoder);
            _encoder = null;
        }
        if (_image != null)
        {
            vpx_img_free(_image);
            NativeMemory.Free(_image);
            _image = null;
        }
        if (_cfg != null)
        {
            NativeMemory.Free(_cfg);
            _cfg = null;
        }
        _lastPts = -1;
    }

    private static void CheckCodec(VideoCodecsEnum codec)
    {
        if (codec != VideoCodecsEnum.VP9)
        {
            throw new NotSupportedException($"This codec only handles VP9, not {codec}.");
        }
    }

    private static string Detail(vpx_codec_ctx_t* ctx) =>
        ctx == null ? "" : (Tab.ToStr(vpx_codec_error_detail(ctx)) ?? Tab.ToStr(vpx_codec_error(ctx)) ?? "");

    private static void Check(vpx_codec_err_t res, vpx_codec_ctx_t* ctx, string what)
    {
        if (res != VPX_CODEC_OK)
        {
            throw new InvalidOperationException($"{what} failed ({res}): {Detail(ctx)}");
        }
    }
}
