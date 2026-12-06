// The MJPEG hop: an optional stage between SIPSorcery's decoder and its encoder. Browsers can't
// send or receive MJPEG over WebRTC, so it can't be leg A's or leg B's codec. Instead each decoded
// frame is JPEG encoded, sent as RFC 2435 RTP from one SIPSorcery RTPSession to another, put back
// together by SIPSorcery's depacketiser and JPEG decoded, and only then encoded for page B:
//
//   decode → BGR → JPEG → RTPSession (sendonly) ── relay ──► RTPSession (recvonly) → JPEG → BGR → encode
//
// Everything is on this machine (127.0.0.1). The relay between the two sessions is there for the
// hop's loss slider: it drops RTP packets on their way to the receiving session (RTCP always gets
// through). MJPEG has no keyframes and nothing asks for a resend, so a frame that loses a packet
// is dropped whole by the depacketiser and the next one arrives intact.
//
// The JPEG codec is Windows' own (GDI+), so the hop needs nothing installed. Its JPEGs are
// baseline, 4:2:0, with the standard Huffman tables: what RFC 2435 can carry. RFC 2435 gives the
// width and height in 8 pixel blocks, a byte each, so frames over 2040x2040 (4K) can't be sent.

using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.TranscodeLoop;

internal sealed class MjpegHop : IDisposable
{
    /// <summary>The largest width and height RFC 2435 can carry.</summary>
    public const int MaxDimension = 2040;

    private static readonly ImageCodecInfo JpegEncoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>A frame on its way across the hop, and what the chain needs back with it.</summary>
    public readonly record struct Sent(uint Ts, double SentAt, double ArrivedMs, int Number);

    private readonly RTPSession _tx, _rx;
    private readonly Socket _txSide, _rxSide;
    private readonly Action<string> _log;
    private readonly EncoderParameters _quality;
    private readonly MemoryStream _jpeg = new();
    private readonly ConcurrentQueue<Sent> _inFlight = new();
    private IPEndPoint? _txAt, _rxAt;
    private volatile bool _closed;
    private ushort _lastSeq;
    private bool _haveSeq;

    public int Quality { get; }

    /// <summary>Percent of the hop's RTP packets dropped on their way to the receiving session.</summary>
    public volatile float LossPercent;

    /// <summary>A whole JPEG frame out of the receiving session's depacketiser, with what was sent with it. On the session's receive thread.</summary>
    public event Action<byte[], Sent>? FrameReceived;

    private long _framesSent, _framesReceived, _framesLost, _bytesSent, _packetsSent, _packetsLost, _packetsDropped;
    public long FramesSent => Interlocked.Read(ref _framesSent);
    public long FramesReceived => Interlocked.Read(ref _framesReceived);
    /// <summary>Frames sent that never came out of the depacketiser: one of their packets was lost, so it dropped them.</summary>
    public long FramesLost => Interlocked.Read(ref _framesLost);
    public long BytesSent => Interlocked.Read(ref _bytesSent);
    /// <summary>RTP packets the sending session sent, counted by the relay.</summary>
    public long PacketsSent => Interlocked.Read(ref _packetsSent);
    /// <summary>Gaps in the RTP sequence numbers the receiving session saw: the relay's drops and any others.</summary>
    public long PacketsLost => Interlocked.Read(ref _packetsLost);
    /// <summary>Packets the relay dropped for the loss slider.</summary>
    public long PacketsDropped => Interlocked.Read(ref _packetsDropped);

    public readonly Timings TransitMs = new();

    public MjpegHop(int quality, int width, int height, Action<string> log)
    {
        if (width > MaxDimension || height > MaxDimension)
            throw new ArgumentException($"RFC 2435 can carry frames up to {MaxDimension}x{MaxDimension}, not {width}x{height}");
        Quality = quality;
        _log = log;
        _quality = new EncoderParameters(1);
        _quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);

        // Payload type 26, JPEG's static one. RTCP multiplexed, so the relay has one port per side.
        var format = new VideoFormat(VideoCodecsEnum.JPEG, 26);
        _tx = new RTPSession(false, true, false, IPAddress.Loopback);
        _tx.addTrack(new MediaStreamTrack(format, MediaStreamStatusEnum.SendOnly));
        _rx = new RTPSession(false, true, false, IPAddress.Loopback);
        _rx.addTrack(new MediaStreamTrack(format, MediaStreamStatusEnum.RecvOnly));
        // A JPEG frame is reassembled whole before it's handed on, in a buffer of this size; one
        // that doesn't fit is dropped. 1 MB unless told otherwise, which a 1080p frame at quality 90 could pass.
        _rx.MaxReconstructedVideoFrameSize = Math.Max(1 << 20, width * height * 2);
        _rx.OnRtpPacketReceived += (_, kind, pkt) => { if (kind == SDPMediaTypesEnum.video) CountPacket(pkt); };
        _rx.OnVideoFrameReceived += (_, ts, frame, _) => OnFrame(ts, frame);

        _txSide = Bind();
        _rxSide = Bind();
    }

    private static Socket Bind()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        // Room for a burst of a big frame's packets, so the relay itself loses none.
        s.ReceiveBufferSize = s.SendBufferSize = 8 << 20;
        // Don't let an ICMP port unreachable (a session that has closed) end the receive loop.
        const int SIO_UDP_CONNRESET = -1744830452;
        s.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null);
        return s;
    }

    /// <summary>Negotiates the two sessions with each other, puts the relay between them and starts them.</summary>
    public async Task StartAsync()
    {
        var offer = _tx.CreateOffer(IPAddress.Loopback);
        if (_rx.SetRemoteDescription(SdpType.offer, offer) != SetDescriptionResultEnum.OK) throw new InvalidOperationException("the MJPEG hop's receiving session refused the offer");
        var answer = _rx.CreateAnswer(IPAddress.Loopback);
        if (_tx.SetRemoteDescription(SdpType.answer, answer) != SetDescriptionResultEnum.OK) throw new InvalidOperationException("the MJPEG hop's sending session refused the answer");

        _txAt = new IPEndPoint(IPAddress.Loopback, offer.Media.First(m => m.Media == SDPMediaTypesEnum.video).Port);
        _rxAt = new IPEndPoint(IPAddress.Loopback, answer.Media.First(m => m.Media == SDPMediaTypesEnum.video).Port);
        var txSide = (IPEndPoint)_txSide.LocalEndPoint!;
        var rxSide = (IPEndPoint)_rxSide.LocalEndPoint!;
        // Each session is told the relay is the other, so their packets (RTP one way, RTCP both) go through it.
        _tx.SetDestination(SDPMediaTypesEnum.video, txSide, txSide);
        _rx.SetDestination(SDPMediaTypesEnum.video, rxSide, rxSide);
        new Thread(() => Pump(_txSide, _rxSide, _rxAt, fromSender: true)) { IsBackground = true, Name = "mjpeg relay to receiver" }.Start();
        new Thread(() => Pump(_rxSide, _txSide, _txAt, fromSender: false)) { IsBackground = true, Name = "mjpeg relay to sender" }.Start();

        await _tx.Start();
        await _rx.Start();
        _log($"mjpeg hop: quality {Quality}, 127.0.0.1:{_txAt.Port} → relay {txSide.Port}/{rxSide.Port} → 127.0.0.1:{_rxAt.Port}");
    }

    private void Pump(Socket from, Socket to, IPEndPoint destination, bool fromSender)
    {
        var buffer = new byte[2048];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!_closed)
        {
            int n;
            try { n = from.ReceiveFrom(buffer, ref any); }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }
            // RTP, not RTCP (RFC 5761: RTCP's packet types are 192 to 223 in the second byte).
            if (fromSender && n >= 12 && buffer[1] is < 192 or > 223)
            {
                Interlocked.Increment(ref _packetsSent);
                if (LossPercent > 0 && Random.Shared.NextDouble() * 100 < LossPercent)
                {
                    Interlocked.Increment(ref _packetsDropped);
                    continue;
                }
            }
            try { to.SendTo(buffer, 0, n, SocketFlags.None, destination); }
            catch (SocketException) { /* the session is closing */ }
            catch (ObjectDisposedException) { return; }
        }
    }

    /// <summary>A tightly packed BGR frame as a JPEG, in a buffer reused for the next one: send it before encoding another.</summary>
    public unsafe ReadOnlySpan<byte> Encode(byte[] bgr, int width, int height)
    {
        int stride = width * 3;
        // GDI+ wants rows a multiple of 4 bytes apart.
        byte[] rows = bgr;
        int padded = (stride + 3) & ~3;
        if (padded != stride)
        {
            rows = new byte[padded * height];
            for (int y = 0; y < height; y++) Buffer.BlockCopy(bgr, y * stride, rows, y * padded, stride);
        }
        _jpeg.SetLength(0);
        fixed (byte* p = rows)
        {
            using var bitmap = new Bitmap(width, height, padded, PixelFormat.Format24bppRgb, (nint)p);
            bitmap.Save(_jpeg, JpegEncoder, _quality);
        }
        return new ReadOnlySpan<byte>(_jpeg.GetBuffer(), 0, (int)_jpeg.Length);
    }

    /// <summary>Packetises and sends a JPEG frame (RFC 2435) with this RTP timestamp.</summary>
    public void Send(uint ts, ReadOnlySpan<byte> jpeg, double arrivedMs, int number)
    {
        if (_closed) return;
        // Queued before it's sent, so it's there when the receiving session hands the frame on.
        _inFlight.Enqueue(new Sent(ts, Clock.NowMs, arrivedMs, number));
        while (_inFlight.Count > 300) _inFlight.TryDequeue(out _);
        _tx.SendVideoAt(ts, jpeg);
        Interlocked.Increment(ref _framesSent);
        Interlocked.Add(ref _bytesSent, jpeg.Length);
    }

    private void CountPacket(RTPPacket pkt)
    {
        ushort seq = pkt.Header.SequenceNumber;
        if (_haveSeq)
        {
            ushort step = (ushort)(seq - _lastSeq);
            if (step > 32768) return;   // late, behind the newest: reordered (loopback doesn't, much)
            if (step > 1 && step < 3000) Interlocked.Add(ref _packetsLost, step - 1);
        }
        (_lastSeq, _haveSeq) = (seq, true);
    }

    private void OnFrame(uint ts, byte[] jpeg)
    {
        if (_closed) return;
        Interlocked.Increment(ref _framesReceived);
        // Loopback keeps the order, so frames sent before this one and not yet seen were dropped.
        while (_inFlight.TryDequeue(out var sent))
        {
            if (sent.Ts == ts)
            {
                TransitMs.Add(Clock.NowMs - sent.SentAt);
                FrameReceived?.Invoke(jpeg, sent);
                return;
            }
            Interlocked.Increment(ref _framesLost);
        }
        // Not one we sent (or sent so long ago it was forgotten): handed on without its details.
        FrameReceived?.Invoke(jpeg, new Sent(ts, Clock.NowMs, Clock.NowMs, -1));
    }

    /// <summary>A JPEG decoded to tightly packed BGR, into a buffer from <paramref name="rent"/> (given the size it needs).</summary>
    public static (byte[] Bgr, int Width, int Height) Decode(byte[] jpeg, Func<int, byte[]> rent)
    {
        using var stream = new MemoryStream(jpeg, writable: false);
        using var bitmap = new Bitmap(stream);
        int w = bitmap.Width, h = bitmap.Height, row = w * 3;
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var bgr = rent(row * h);
            for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, bgr, y * row, row);
            return (bgr, w, h);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _tx.Close("chain closed");
        _rx.Close("chain closed");
        _tx.Dispose();
        _rx.Dispose();
        _txSide.Dispose();
        _rxSide.Dispose();
        _quality.Dispose();
        _jpeg.Dispose();
    }
}
