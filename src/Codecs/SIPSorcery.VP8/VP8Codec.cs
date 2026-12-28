//-----------------------------------------------------------------------------
// Filename: VP8Codec.cs
//
// Description: Implements a VP8 video encoder and decoder, on the port of libvpx
// in the rest of this project.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 05 Nov 2020  Aaron Clauson	Created, Dublin, Ireland.
// 28 Dec 2026  Claude          Moved to the port of libvpx's encoder and decoder.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SIPSorcery.VP8;
using SIPSorceryMedia.Abstractions;

namespace Vpx.Net
{
    /// <summary>
    /// A VP8 encoder and decoder for SIPSorcery: libvpx's realtime (one pass) VP8 encoder and its decoder,
    /// ported to C#. Each encoded frame is one VP8 frame, ready for SIPSorcery's VP8 RTP packetiser.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Frames of any size up to 16383x16383 are encoded and decoded. The encoder is created on the first frame and
    /// re-created, starting with a key frame, whenever the frame size or <see cref="Threads"/> changes. Encoder and
    /// decoder calls are each serialised internally.
    /// </para>
    /// <para>
    /// The encoder aims for <see cref="TargetBitrateKbps"/>, varying the quality. Set <see cref="BaseQIndex"/> for a
    /// fixed quantiser instead. SIPSorcery passes no timestamps, so frames are timed by their arrival and the target
    /// bitrate holds whatever the source's frame rate. For frames that don't come in real time (a file, a benchmark),
    /// set <see cref="FrameRate"/>.
    /// </para>
    /// <para>
    /// The libvpx contexts live in native memory; dispose the codec to release them.
    /// </para>
    /// </remarks>
    public unsafe class VP8Codec : IVideoEncoder, IDisposable
    {
        private const int TIMEBASE = 90000;

        /// <summary>The most threads: libvpx's limit on g_threads.</summary>
        private const int MAX_THREADS = 64;

        /// <summary>VP8 frame headers have 14 bits for each dimension.</summary>
        private const int MAX_DIMENSION = 16383;

        private const int DEFAULT_KEYFRAME_INTERVAL_FRAMES = 30;

        /// <summary>The speed libwebrtc uses on desktops.</summary>
        private const int DEFAULT_SPEED = 6;

        /// <summary><see cref="BaseQIndex"/> when the rate control chooses the quantiser.</summary>
        private const int RATE_CONTROLLED = -1;

        /// <summary>The quantiser index of each step of libvpx's 0 to 63 scale (vp8_cx_iface.c's q_trans).</summary>
        private static ReadOnlySpan<byte> QuantizerScale => new byte[]
        {
            0,  1,  2,  3,  4,  5,  7,  8,  9,  10, 12, 13, 15,  17,  18,  19,  20,  21,  23,  24,  25,  26,
            27, 28, 29, 30, 31, 33, 35, 37, 39, 41, 43, 45,  47,  49,  51,  53,  55,  57,  59,  61,  64,  67,
            70, 73, 76, 79, 82, 85, 88, 91, 94, 97, 100, 103, 106, 109, 112, 115, 118, 121, 124, 127,
        };

        private static readonly ILogger logger = SIPSorcery.LogFactory.CreateLogger<VP8Codec>();

        private static readonly List<VideoFormat> _supportedFormats = new List<VideoFormat>
        {
            new VideoFormat(VideoCodecsEnum.VP8, 100)
        };

        private readonly object _decoderLock = new object();
        private readonly object _encoderLock = new object();
        private readonly long _created = Stopwatch.GetTimestamp();

        // Native, so the encoder can keep pointers into them.
        private vpx_codec_ctx_t* _encoder;
        private vpx_codec_enc_cfg_t* _cfg;
        private vpx_image_t* _image;
        private vpx_codec_ctx_t* _decoder;
        private byte* _decoded;
        private int _decodedSize;

        // Conversion buffers re-used from frame to frame: a new array each time would be a large object
        // allocation from 640x480 up.
        private NativeBufferWriter _i420;
        private NativeBufferWriter _rgb;

        private int _width;
        private int _height;
        private long _lastPts = -1;
        private bool _configChanged;
        private volatile bool _forceKeyFrame;
        private int _targetBitrateKbps;
        private int _baseQIndex = RATE_CONTROLLED;
        private int _keyframeIntervalFrames = DEFAULT_KEYFRAME_INTERVAL_FRAMES;
        private int _framesSinceLastKeyframe;
        private int _speed = DEFAULT_SPEED;
        private int _threads;
        private int _frameRate;
        private bool _disposed;

        /// <summary>
        /// Creates a new video encoder can encode and decode samples.
        /// </summary>
        public VP8Codec()
        { }

        /// <summary>Releases the native contexts if the codec was not disposed.</summary>
        ~VP8Codec() => Release();

        /// <inheritdoc/>
        public List<VideoFormat> SupportedFormats => _supportedFormats;

        /// <summary>Encodes the next frame as a key frame.</summary>
        public void ForceKeyFrame() => _forceKeyFrame = true;

        /// <summary>True for <see cref="VideoCodecsEnum.VP8"/>.</summary>
        public bool IsSupported(VideoCodecsEnum codec) => codec == VideoCodecsEnum.VP8;

        /// <summary>
        /// Target bitrate in kilobits per second, or 0 (the default) to choose it by frame size: about 0.1 bits a
        /// pixel at 30 frames a second, which is 0.9 Mbit/s at 640x480, 2.8 at 1280x720 and 6.2 at 1920x1080, and at
        /// least 100 kbit/s. Changes apply from the next frame. Not used when <see cref="BaseQIndex"/> is set.
        /// </summary>
        public int TargetBitrateKbps
        {
            get => _targetBitrateKbps;
            set => Set(ref _targetBitrateKbps, value, 0, int.MaxValue / 1000, nameof(TargetBitrateKbps));
        }

        /// <summary>
        /// A fixed VP8 quantiser index for every frame, in place of a target bitrate. Range [0, 127]: 0 is the highest
        /// quality and largest frames, 127 the lowest quality and smallest frames. -1, the default, leaves the
        /// quantiser to the rate control. Changes apply from the next frame.
        /// </summary>
        /// <remarks>
        /// With a fixed quantiser the bitrate follows the content, and nothing holds it to what the network can carry.
        /// libvpx's settings have 64 steps for the 128 indexes, so the nearest step is used: within one of the index
        /// asked for.
        /// </remarks>
        public int BaseQIndex
        {
            get => _baseQIndex;
            set => Set(ref _baseQIndex, value, RATE_CONTROLLED, 127, nameof(BaseQIndex));
        }

        /// <summary>
        /// Number of frames between forced keyframes. Set to 1 to force every frame to be a keyframe; 30 (default)
        /// gives one keyframe per second at 30 fps. Range [1, int.MaxValue]. Key frames are several times the size of
        /// the frames between them, so for a receiver that asks for a key frame when it loses one (RTCP PLI or FIR,
        /// answered with <see cref="ForceKeyFrame"/>) a longer interval gives better quality for the same bitrate.
        /// </summary>
        public int KeyframeIntervalFrames
        {
            get => _keyframeIntervalFrames;
            set => Set(ref _keyframeIntervalFrames, value, 1, int.MaxValue, nameof(KeyframeIntervalFrames));
        }

        /// <summary>
        /// Read-only count of the frames emitted since the last keyframe, counting the keyframe itself: 1 straight
        /// after a keyframe, and 0 before the first frame. Exposed primarily for tests and diagnostics.
        /// </summary>
        public int FramesSinceLastKeyframe => _framesSinceLastKeyframe;

        /// <summary>
        /// How fast to encode, 1 to 16: higher is faster and lower quality (libvpx's cpu-used, as a fixed speed). 6,
        /// the default, is what libwebrtc uses on desktops. Changes apply from the next frame.
        /// </summary>
        public int Speed
        {
            get => _speed;
            set => Set(ref _speed, value, 1, 16, nameof(Speed));
        }

        /// <summary>
        /// The encoder's threads, 1 to 64, or 0 (the default) to choose by frame size, no more than the processors: 8
        /// from 2560x1440 up, 4 from 1920x1080, 2 from 1280x720, else 1. Each thread encodes every nth row of
        /// macroblocks, a little behind the row above. The quality is slightly lower with more threads. A change makes
        /// the next frame a key frame. The decoder uses one thread.
        /// </summary>
        public int Threads
        {
            get => _threads;
            set
            {
                CheckRange(value, 0, MAX_THREADS, nameof(Threads));
                lock (_encoderLock)
                {
                    if (_threads != value)
                    {
                        _threads = value;
                        ReleaseEncoder();
                    }
                }
            }
        }

        /// <summary>
        /// The frame rate to stamp frames at, or 0 (the default) to time them by their arrival. Set it, before the
        /// first frame, when frames don't come in real time, such as encoding a file or a benchmark flat out: timed
        /// by arrival, the rate control would take the faster rate for the real one and give each frame fewer bits.
        /// </summary>
        public int FrameRate
        {
            get => _frameRate;
            set => Set(ref _frameRate, value, 0, TIMEBASE, nameof(FrameRate));
        }

        /// <summary>
        /// Has no effect. The encoder always considers intra prediction for each macroblock of an inter frame, which
        /// is what this turned on in the encoder it replaced.
        /// </summary>
        [Obsolete("The encoder always considers intra prediction. This has no effect.")]
        public bool EnableIntraFallback { get; set; }

        /// <summary>
        /// True when the decoder's picture is missing or damaged until the next key frame: the stream was joined after
        /// its key frame, or a frame was damaged or could not be decoded. A WebRTC receiver asks the sender for a key
        /// frame (an RTCP PLI). The decoder can't tell that a whole frame was lost.
        /// </summary>
        public bool KeyFrameRequired { get; private set; }

        private static void CheckRange(int value, int min, int max, string name)
        {
            if (value < min || value > max)
            {
                throw new ArgumentOutOfRangeException(name, $"{name} must be in the range [{min}, {max}].");
            }
        }

        private void Set(ref int field, int value, int min, int max, string name)
        {
            CheckRange(value, min, max, name);
            lock (_encoderLock)
            {
                _configChanged |= field != value;
                field = value;
            }
        }

        /// <summary>
        /// Encodes a raw frame. Any size is accepted; an odd width or height has its chroma planes rounded up.
        /// </summary>
        /// <returns>The encoded VP8 frame.</returns>
        public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
        {
            if (sample == null)
            {
                throw new ArgumentNullException(nameof(sample));
            }

            lock (_encoderLock)
            {
                // The array returning contract hands the caller a frame it owns outright, so copy it out of the
                // encoder's output buffer.
                return EncodeFrame(width, height, sample, pixelFormat, codec).ToArray();
            }
        }

        /// <summary>
        /// Encodes a raw frame and writes the encoded VP8 frame to a stream, without the new array per frame that
        /// <see cref="EncodeVideo(int, int, byte[], VideoPixelFormatsEnum, VideoCodecsEnum)"/> returns.
        /// </summary>
        /// <param name="width">The frame width in pixels.</param>
        /// <param name="height">The frame height in pixels.</param>
        /// <param name="sample">The raw frame in <paramref name="pixelFormat"/>.</param>
        /// <param name="pixelFormat">The pixel format of <paramref name="sample"/>.</param>
        /// <param name="codec">Must be <see cref="VideoCodecsEnum.VP8"/>.</param>
        /// <param name="output">The writable stream to write the frame to. It does not need to be seekable.</param>
        /// <returns>The length of the encoded frame written to <paramref name="output"/>. This encoder produces a
        /// frame for every input frame.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="output"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="output"/> is not writable, or the length of
        /// <paramref name="sample"/> does not match the dimensions and pixel format.</exception>
        /// <exception cref="NotSupportedException"><paramref name="codec"/> is not VP8, or the dimensions are not
        /// from 1 to 16383.</exception>
        /// <remarks>
        /// <para>
        /// The frame is assembled in the encoder's own output buffer, which is re-used for every frame, and written
        /// to <paramref name="output"/> with a single write. Input that is not I420 is converted in a re-used buffer,
        /// so nothing frame sized is allocated per frame.
        /// </para>
        /// <para>
        /// If writing to <paramref name="output"/> throws, the exception is passed on and the next frame is encoded as a
        /// key frame, as the receiver will not have the frame the encoder would otherwise predict from.
        /// </para>
        /// </remarks>
        public int EncodeVideo(int width, int height, ReadOnlySpan<byte> sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec, Stream output)
        {
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            // Checked before encoding, otherwise the frame would advance the encoder state (key frame counter and
            // reference frame) and then be lost on the write.
            if (!output.CanWrite)
            {
                throw new ArgumentException("The output stream must be writable.", nameof(output));
            }

            lock (_encoderLock)
            {
                ReadOnlySpan<byte> frame = EncodeFrame(width, height, sample, pixelFormat, codec);

                try
                {
                    output.Write(frame);
                }
                catch
                {
                    // The receiver will not get this frame, so the next one must not reference it.
                    _forceKeyFrame = true;
                    throw;
                }

                return frame.Length;
            }
        }

        /// <summary>
        /// Encodes a raw frame and writes the encoded VP8 frame to a buffer writer, without the new array per frame
        /// that <see cref="EncodeVideo(int, int, byte[], VideoPixelFormatsEnum, VideoCodecsEnum)"/> returns.
        /// </summary>
        /// <param name="width">The frame width in pixels.</param>
        /// <param name="height">The frame height in pixels.</param>
        /// <param name="sample">The raw frame in <paramref name="pixelFormat"/>.</param>
        /// <param name="pixelFormat">The pixel format of <paramref name="sample"/>.</param>
        /// <param name="codec">Must be <see cref="VideoCodecsEnum.VP8"/>.</param>
        /// <param name="output">The buffer writer to write the encoded frame to.</param>
        /// <returns>The number of bytes written to <paramref name="output"/>, the length of the encoded frame. This
        /// encoder produces a frame for every input frame.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="output"/> is null.</exception>
        /// <exception cref="ArgumentException">The length of <paramref name="sample"/> does not match the dimensions
        /// and pixel format.</exception>
        /// <exception cref="NotSupportedException"><paramref name="codec"/> is not VP8, or the dimensions are not
        /// from 1 to 16383.</exception>
        /// <remarks>
        /// <para>
        /// The frame is copied from the encoder's own output buffer into one span of <paramref name="output"/>,
        /// requested with the frame's length and committed with one <see cref="IBufferWriter{T}.Advance(int)"/> call.
        /// Input that is not I420 is converted in a re-used buffer, so once <paramref name="output"/> has the capacity
        /// for the frame, nothing frame sized is allocated per frame.
        /// </para>
        /// <para>
        /// If writing to <paramref name="output"/> fails, the exception is passed on and the next frame is encoded as a
        /// key frame, as the receiver will not have the frame the encoder would otherwise predict from.
        /// </para>
        /// </remarks>
        public int EncodeVideo(int width, int height, ReadOnlySpan<byte> sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec, IBufferWriter<byte> output)
        {
            // Checked before encoding, otherwise the frame would advance the encoder state (key frame counter and
            // reference frame) and then be lost on the write.
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            lock (_encoderLock)
            {
                ReadOnlySpan<byte> frame = EncodeFrame(width, height, sample, pixelFormat, codec);

                try
                {
                    // The whole frame is requested at once, so it lands in one contiguous span and the writer can
                    // size its buffer for it in one step.
                    frame.CopyTo(output.GetSpan(frame.Length));
                    output.Advance(frame.Length);
                }
                catch
                {
                    // The receiver will not get this frame, so the next one must not reference it.
                    _forceKeyFrame = true;
                    throw;
                }

                return frame.Length;
            }
        }

        /// <summary>Encodes a raw frame in unmanaged memory.</summary>
        /// <param name="rawImage">The frame. I420 has to be tightly packed; the packed formats can have a
        /// <see cref="RawImage.Stride"/>.</param>
        /// <param name="codec">Must be <see cref="VideoCodecsEnum.VP8"/>.</param>
        /// <returns>The encoded VP8 frame.</returns>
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
            int width = rawImage.Width, height = rawImage.Height;
            CheckSize(width, height);
            int bytesPerPixel = BytesPerPixel(rawImage.PixelFormat);
            int stride = bytesPerPixel > 1 && rawImage.Stride > 0 ? rawImage.Stride : width * bytesPerPixel;
            int length = bytesPerPixel > 1 ? stride * height : I420Size(width, height);
            lock (_encoderLock)
            {
                return EncodeFrame(width, height, new ReadOnlySpan<byte>((void*)rawImage.Sample, length), rawImage.PixelFormat, codec, stride).ToArray();
            }
        }

        private static int I420Size(int w, int h) => w * h + 2 * ((w + 1) / 2) * ((h + 1) / 2);

        private static int BytesPerPixel(VideoPixelFormatsEnum format) => format switch
        {
            VideoPixelFormatsEnum.Bgra or VideoPixelFormatsEnum.Rgba => 4,
            VideoPixelFormatsEnum.Bgr or VideoPixelFormatsEnum.Rgb => 3,
            _ => 1,
        };

        private static void CheckCodec(VideoCodecsEnum codec)
        {
            if (codec != VideoCodecsEnum.VP8)
            {
                throw new NotSupportedException($"This codec only handles VP8, not {codec}.");
            }
        }

        private static void CheckSize(int width, int height)
        {
            if (width <= 0 || width > MAX_DIMENSION || height <= 0 || height > MAX_DIMENSION)
            {
                throw new NotSupportedException($"Width and height must be from 1 to {MAX_DIMENSION}. Got {width}x{height}.");
            }
        }

        /// <summary>
        /// Encodes one frame. Every encode method goes through here so they all check their arguments the same way and
        /// produce the same frames. Must be called with <see cref="_encoderLock"/> held, and the frame consumed before
        /// it is released: it is the encoder's own buffer.
        /// </summary>
        private ReadOnlySpan<byte> EncodeFrame(int width, int height, ReadOnlySpan<byte> sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec, int stride = 0)
        {
            CheckCodec(codec);
            CheckSize(width, height);
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(VP8Codec));
            }

            // PixelConverter needs the source row stride in bytes, which for packed formats is not the width.
            if (pixelFormat != VideoPixelFormatsEnum.I420)
            {
                _i420 ??= new NativeBufferWriter();
                _i420.Reset();
                PixelConverter.ToI420(_i420, width, height, stride > 0 ? stride : width * BytesPerPixel(pixelFormat), sample, pixelFormat);
                sample = _i420.Written;
            }
            if (sample.Length != I420Size(width, height))
            {
                throw new ArgumentException(
                    $"I420 buffer length {sample.Length} does not match expected {I420Size(width, height)} for {width}x{height}.");
            }

            fixed (byte* i420 = sample)
            {
                return EncodeI420(width, height, i420);
            }
        }

        private ReadOnlySpan<byte> EncodeI420(int width, int height, byte* i420)
        {
            EnsureEncoder(width, height);

            // The encoder reads the tightly packed I420 where it is: it copies the frame into its own (bordered)
            // buffer as the encode starts and keeps no pointer to it. vpx_img_wrap rounds an odd width's luma stride
            // up, so the strides are set here.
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
                pts = Stopwatch.GetElapsedTime(_created).Ticks * 9 / 1000;   // 90 kHz
                if (pts <= _lastPts)
                {
                    pts = _lastPts + 1;
                }
                duration = _lastPts < 0 ? TIMEBASE / 30 : Math.Max(1, pts - _lastPts);
            }
            _lastPts = pts;

            // The interval is counted here as well as given to the encoder, which counts from its own key frames.
            bool forceKey = _forceKeyFrame || _framesSinceLastKeyframe == 0 || _framesSinceLastKeyframe >= _keyframeIntervalFrames;
            _forceKeyFrame = false;

            vpx_codec_err_t res = vpx_codec_encode(_encoder, _image, pts, (uint)duration, forceKey ? VPX_EFLAG_FORCE_KF : 0, VPX_DL_REALTIME);
            if (res != VPX_CODEC_OK)
            {
                string detail = Detail(_encoder);
                ReleaseEncoder();   // Its reference frames can't be relied on. The next frame starts again.
                throw new InvalidOperationException($"The VP8 encode of a {width}x{height} frame failed ({res}): {detail}");
            }

            void* iter = null;
            vpx_codec_cx_pkt_t* pkt;
            while ((pkt = vpx_codec_get_cx_data(_encoder, &iter)) != null)
            {
                if (pkt->kind == VPX_CODEC_CX_FRAME_PKT)
                {
                    // Partitions are not output one by one, so the frame is one packet.
                    bool isKey = (pkt->data.frame.flags & VPX_FRAME_IS_KEY) != 0;
                    _framesSinceLastKeyframe = isKey ? 1 : _framesSinceLastKeyframe + 1;
                    return new ReadOnlySpan<byte>(pkt->data.frame.buf, (int)pkt->data.frame.sz);
                }
            }
            throw new InvalidOperationException("The VP8 encoder produced no frame.");   // Frame dropping is off.
        }

        /// <summary>The bitrate for a frame size when none is set: 0.1 bits a pixel at 30 frames a second.</summary>
        internal static int DefaultBitrateKbps(int width, int height) => (int)Math.Max(100, (long)width * height * 3 / 1000);

        /// <summary>The threads a frame size is encoded on when the codec chooses them.</summary>
        internal static int ThreadsForFrameSize(int width, int height, int cores)
        {
            long pixels = (long)width * height;
            int threads = pixels >= 2560 * 1440 ? 8
                : pixels >= 1920 * 1080 ? 4
                : pixels >= 1280 * 720 ? 2
                : 1;
            return Math.Max(1, Math.Min(threads, cores));
        }

        /// <summary>The settings that can change while encoding.</summary>
        private void Configure()
        {
            _cfg->rc_target_bitrate = (uint)(_targetBitrateKbps > 0 ? _targetBitrateKbps : DefaultBitrateKbps(_width, _height));
            _cfg->kf_max_dist = (uint)_keyframeIntervalFrames;
            _cfg->rc_min_quantizer = 2;
            _cfg->rc_max_quantizer = 56;
            if (_baseQIndex >= 0)
            {
                int nearest = 0;
                for (int i = 1; i < QuantizerScale.Length; i++)
                {
                    if (Math.Abs(QuantizerScale[i] - _baseQIndex) < Math.Abs(QuantizerScale[nearest] - _baseQIndex))
                    {
                        nearest = i;
                    }
                }
                _cfg->rc_min_quantizer = (uint)nearest;
                _cfg->rc_max_quantizer = (uint)nearest;
            }
        }

        private void EnsureEncoder(int width, int height)
        {
            if (_encoder != null && _width == width && _height == height)
            {
                if (_configChanged)
                {
                    _configChanged = false;
                    Configure();
                    Check(vpx_codec_enc_config_set(_encoder, _cfg), "vpx_codec_enc_config_set");
                    Check(vpx_codec_control_(_encoder, VP8E_SET_CPUUSED, -_speed), "VP8E_SET_CPUUSED");
                }
                return;
            }
            ReleaseEncoder();
            _width = width;
            _height = height;

            // libwebrtc's settings for one layer (LibvpxVp8Encoder::InitEncode), but for the key frame interval, and
            // for dropping frames, which it does by default.
            vpx_codec_iface_t* iface = vp8_cx_iface.vpx_codec_vp8_cx();
            _cfg = (vpx_codec_enc_cfg_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_enc_cfg_t));
            Check(vpx_codec_enc_config_default(iface, _cfg, 0), "vpx_codec_enc_config_default");
            _cfg->g_w = (uint)width;
            _cfg->g_h = (uint)height;
            _cfg->g_timebase.num = 1;
            _cfg->g_timebase.den = TIMEBASE;
            _cfg->g_threads = (uint)(_threads > 0 ? _threads : ThreadsForFrameSize(width, height, Environment.ProcessorCount));
            _cfg->g_lag_in_frames = 0;
            _cfg->g_error_resilient = 0;
            _cfg->g_pass = VPX_RC_ONE_PASS;
            _cfg->rc_end_usage = VPX_CBR;
            _cfg->rc_undershoot_pct = 100;
            _cfg->rc_overshoot_pct = 15;
            _cfg->rc_buf_sz = 1000;
            _cfg->rc_buf_initial_sz = 500;
            _cfg->rc_buf_optimal_sz = 600;
            _cfg->rc_dropframe_thresh = 0;
            _cfg->rc_resize_allowed = 0;
            _cfg->kf_mode = VPX_KF_AUTO;
            _cfg->kf_min_dist = 0;
            Configure();
            _configChanged = false;

            _encoder = (vpx_codec_ctx_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_ctx_t));
            vpx_codec_err_t res = vpx_codec_enc_init_ver(_encoder, iface, _cfg, 0, VPX_ENCODER_ABI_VERSION);
            if (res != VPX_CODEC_OK)
            {
                string detail = Detail(_encoder);
                NativeMemory.Free(_encoder);
                _encoder = null;
                throw new InvalidOperationException($"The VP8 encoder could not be created for {width}x{height} ({res}): {detail}");
            }
            // Negative: a fixed speed. A positive one is adjusted by the clock.
            Check(vpx_codec_control_(_encoder, VP8E_SET_CPUUSED, -_speed), "VP8E_SET_CPUUSED");
            Check(vpx_codec_control_(_encoder, VP8E_SET_STATIC_THRESHOLD, 1), "VP8E_SET_STATIC_THRESHOLD");
            Check(vpx_codec_control_(_encoder, VP8E_SET_TOKEN_PARTITIONS, 0), "VP8E_SET_TOKEN_PARTITIONS");
            // Key frames of up to 9 frames' worth of bits: half the optimal buffer, at 30 frames a second.
            Check(vpx_codec_control_(_encoder, VP8E_SET_MAX_INTRA_BITRATE_PCT, 900), "VP8E_SET_MAX_INTRA_BITRATE_PCT");

            // The header EncodeI420 points at each frame.
            _image = (vpx_image_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_image_t));
        }

        /// <summary>Decodes one VP8 frame.</summary>
        /// <param name="frame">The frame, as SIPSorcery's VP8 depacketiser assembles it.</param>
        /// <param name="pixelFormat">
        /// <see cref="VideoPixelFormatsEnum.I420"/>, <see cref="VideoPixelFormatsEnum.Rgb"/> or
        /// <see cref="VideoPixelFormatsEnum.Bgr"/>. Any other format gets BGR; each sample's
        /// <see cref="VideoSample.PixelFormat"/> says which it is.
        /// </param>
        /// <param name="codec">Must be <see cref="VideoCodecsEnum.VP8"/>.</param>
        /// <returns>
        /// The picture, or nothing if the frame shows none or could not be decoded. I420 samples are the Y plane
        /// followed by the U and V planes, each row packed. BGR and RGB samples are 3 bytes a pixel, each row padded to
        /// a multiple of 4 bytes as <see cref="PixelConverter"/> writes them.
        /// </returns>
        public IEnumerable<VideoSample> DecodeVideo(byte[] frame, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
        {
            var samples = new List<VideoSample>();
            lock (_decoderLock)
            {
                if (Decode(frame, codec, out int w, out int h))
                {
                    VideoPixelFormatsEnum format = OutputFormat(pixelFormat);
                    samples.Add(new VideoSample
                    {
                        Width = (uint)w,
                        Height = (uint)h,
                        Sample = Picture(format, w, h, out _).ToArray(),
                        PixelFormat = format,
                    });
                }
            }
            return samples;
        }

        /// <summary>Decodes one VP8 frame into a buffer the codec re-uses.</summary>
        /// <param name="encodedSample">The frame, as SIPSorcery's VP8 depacketiser assembles it.</param>
        /// <param name="pixelFormat">As for <see cref="DecodeVideo"/>.</param>
        /// <param name="codec">Must be <see cref="VideoCodecsEnum.VP8"/>.</param>
        /// <returns>
        /// The picture, laid out as <see cref="DecodeVideo"/> describes, or nothing. Its <see cref="RawImage.Sample"/>
        /// points at memory the codec re-uses: it is only valid until the next decode call, or until the codec is
        /// disposed.
        /// </returns>
        public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
        {
            var images = new List<RawImage>();
            lock (_decoderLock)
            {
                if (Decode(encodedSample, codec, out int w, out int h))
                {
                    VideoPixelFormatsEnum format = OutputFormat(pixelFormat);
                    // Native memory, so the pointer outlives the span.
                    fixed (byte* p = Picture(format, w, h, out int stride))
                    {
                        images.Add(new RawImage { Width = w, Height = h, Stride = stride, Sample = (IntPtr)p, PixelFormat = format });
                    }
                }
            }
            return images;
        }

        private static VideoPixelFormatsEnum OutputFormat(VideoPixelFormatsEnum requested) => requested switch
        {
            VideoPixelFormatsEnum.I420 => VideoPixelFormatsEnum.I420,
            VideoPixelFormatsEnum.Rgb => VideoPixelFormatsEnum.Rgb,
            _ => VideoPixelFormatsEnum.Bgr,
        };

        /// <summary>The picture <see cref="Decode"/> left, in the format to return it in.</summary>
        private ReadOnlySpan<byte> Picture(VideoPixelFormatsEnum format, int w, int h, out int stride)
        {
            var i420 = new ReadOnlySpan<byte>(_decoded, I420Size(w, h));
            if (format == VideoPixelFormatsEnum.I420)
            {
                stride = w;
                return i420;
            }
            _rgb ??= new NativeBufferWriter();
            _rgb.Reset();
            if (format == VideoPixelFormatsEnum.Rgb)
            {
                PixelConverter.I420toRGB(_rgb, i420, w, h, out stride);
            }
            else
            {
                PixelConverter.I420toBGR(_rgb, i420, w, h, out stride);
            }
            return _rgb.Written;
        }

        /// <summary>
        /// Decodes a frame and leaves its picture, as packed I420, in <see cref="_decoded"/>. Returns false if the
        /// frame shows no picture or did not decode. Called holding the decoder lock.
        /// </summary>
        private bool Decode(byte[] frame, VideoCodecsEnum codec, out int w, out int h)
        {
            if (frame == null)
            {
                throw new ArgumentNullException(nameof(frame));
            }
            CheckCodec(codec);
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(VP8Codec));
            }
            w = h = 0;
            if (frame.Length == 0)
            {
                return false;   // To libvpx, a flush.
            }
            if (_decoder == null)
            {
                _decoder = (vpx_codec_ctx_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_ctx_t));
                vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = 1 };
                if (vpx_codec_dec_init_ver(_decoder, vp8_dx_iface.vpx_codec_vp8_dx(), &cfg, 0, VPX_DECODER_ABI_VERSION) != VPX_CODEC_OK)
                {
                    NativeMemory.Free(_decoder);
                    _decoder = null;
                    throw new InvalidOperationException("The VP8 decoder could not be created.");
                }
            }

            vpx_codec_err_t res;
            fixed (byte* p = frame)
            {
                res = vpx_codec_decode(_decoder, p, (uint)frame.Length, null, 0);
            }
            // Set for a frame cut short, and for those that predict from it, up to the next key frame.
            int corrupted = 0;
            if (res == VPX_CODEC_OK && vpx_codec_control_(_decoder, VP8D_GET_FRAME_CORRUPTED, (nint)(&corrupted)) != VPX_CODEC_OK)
            {
                corrupted = 0;
            }
            bool needsKey = res != VPX_CODEC_OK || corrupted != 0;
            if (needsKey && !KeyFrameRequired)
            {
                logger.LogWarning("VP8 decode of a {Length} byte frame failed or was incomplete ({Result}). A key frame is needed.", frame.Length, res);
            }
            KeyFrameRequired = needsKey;
            if (res != VPX_CODEC_OK)
            {
                return false;
            }

            void* iter = null;
            vpx_image_t* img = vpx_codec_get_frame(_decoder, &iter);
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
                _decoded = null;
                _decodedSize = 0;
                _decoded = (byte*)NativeMemory.Alloc((nuint)size);
                _decodedSize = size;
            }
            byte* dst = _decoded;
            for (int plane = 0; plane < 3; plane++)
            {
                int pw = plane == 0 ? w : (w + 1) / 2;
                int ph = plane == 0 ? h : (h + 1) / 2;
                for (int r = 0; r < ph; r++)
                {
                    Buffer.MemoryCopy(img->planes[plane] + r * img->stride[plane], dst, pw, pw);
                    dst += pw;
                }
            }
            return true;
        }

        /// <summary>
        /// An <see cref="IBufferWriter{T}"/> over native memory, so <see cref="PixelConverter"/> can convert into a
        /// buffer the encoder, or a <see cref="RawImage"/>, can point at. Only <see cref="GetSpan"/> is supported.
        /// </summary>
        private sealed class NativeBufferWriter : IBufferWriter<byte>, IDisposable
        {
            private byte* _buffer;
            private int _capacity;
            private int _written;

            public ReadOnlySpan<byte> Written => new ReadOnlySpan<byte>(_buffer, _written);

            public void Reset() => _written = 0;

            public void Advance(int count) => _written += count;

            public Memory<byte> GetMemory(int sizeHint = 0) => throw new NotSupportedException();

            public Span<byte> GetSpan(int sizeHint = 0)
            {
                int need = _written + Math.Max(sizeHint, 1);
                if (need > _capacity)
                {
                    _buffer = (byte*)NativeMemory.Realloc(_buffer, (nuint)need);
                    _capacity = need;
                }
                return new Span<byte>(_buffer + _written, _capacity - _written);
            }

            public void Dispose()
            {
                NativeMemory.Free(_buffer);
                _buffer = null;
                _capacity = 0;
                _written = 0;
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
                    _i420?.Dispose();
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
            NativeMemory.Free(_image);
            _image = null;
            NativeMemory.Free(_cfg);
            _cfg = null;
            _lastPts = -1;
            _framesSinceLastKeyframe = 0;
        }

        private static string Detail(vpx_codec_ctx_t* ctx) =>
            ctx == null ? "" : (Tab.ToStr(vpx_codec_error_detail(ctx)) ?? Tab.ToStr(vpx_codec_error(ctx)) ?? "");

        /// <summary>A setting the encoder refused: the checks on the properties should leave none.</summary>
        private void Check(vpx_codec_err_t res, string what)
        {
            if (res != VPX_CODEC_OK)
            {
                string detail = Detail(_encoder);
                ReleaseEncoder();
                throw new InvalidOperationException($"{what} failed ({res}): {detail}");
            }
        }
    }
}
