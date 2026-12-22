using System.Net;
using System.Net.Sockets;
using BenchmarkDotNet.Attributes;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace RtpBenchmarks.Benchmarks;

/// <summary>
/// What counting a stream's packets (MediaStream.GetCounters) costs each packet, against the same stream when nothing
/// has asked for the counts. There's no SRTP and, but for the send over a socket, no network, so the counting is as
/// large a part of the whole as it can be.
/// </summary>
[MemoryDiagnoser]
[HideColumns("Error", "Median", "RatioSD")]
public class RtpStreamCountersBenchmarks
{
    private const int AudioPayloadLength = 160;     // 20 ms of G.711.
    private const int VideoPayloadLength = 1200;    // A full packet of a video frame.
    private const int VideoPayloadType = 96;
    private const int AudioLevelId = 1;

    private static readonly IPEndPoint Remote = new(IPAddress.Loopback, 9);

    /// <summary>Drops what's sent, so a send is only the library's own work.</summary>
    private sealed class DroppingChannel() : RTPChannel(false, IPAddress.Loopback, 0)
    {
        public override SocketError Send(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, byte[] buffer) => SocketError.Success;
    }

    private readonly byte[] _audio = new byte[AudioPayloadLength];
    private readonly byte[] _video = new byte[VideoPayloadLength];
    private RTPChannel _channel = null!;
    private RTPChannel _socket = null!;
    private UdpClient _sink = null!;
    private AudioStream _audioStream = null!;
    private AudioStream _audioStreamOnSocket = null!;
    private VideoStream _videoStream = null!;
    private byte[] _audioPacket = null!;
    private byte[] _videoPacket = null!;

    [Params(false, true)]
    public bool Counting { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _channel = new DroppingChannel();
        _socket = new RTPChannel(false, IPAddress.Loopback, 0);
        _sink = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));

        _audioStream = Prepare(new AudioStream(new RtpSessionConfig(), 0), _channel, Remote,
            new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU));
        _audioStreamOnSocket = Prepare(new AudioStream(new RtpSessionConfig(), 0), _socket, (IPEndPoint)_sink.Client.LocalEndPoint!,
            new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU));
        _videoStream = Prepare(new VideoStream(new RtpSessionConfig(), 0), _channel, Remote,
            new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, VideoPayloadType, "VP8/90000"));

        // As WebRTC audio has it: an audio level in every packet.
        _audioPacket = CreatePacket((int)SDPWellKnownMediaFormatsEnum.PCMU, _audio, [0x10, 0x7F, 0x00, 0x00]);

        // A packet from the middle of a VP8 frame.
        _videoPacket = CreatePacket(VideoPayloadType, _video, null);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _channel.Dispose();
        _socket.Dispose();
        _sink.Dispose();
    }

    private T Prepare<T>(T stream, RTPChannel channel, IPEndPoint destination, SDPAudioVideoMediaFormat format) where T : MediaStream
    {
        var kind = stream.MediaType;
        stream.LocalTrack = new MediaStreamTrack(kind, false, [format], headerExtensions: kind == SDPMediaTypesEnum.audio
            ? new Dictionary<int, RTPHeaderExtension> { [AudioLevelId] = new AudioLevelExtension(AudioLevelId) }
            : null);
        stream.RemoteTrack = new MediaStreamTrack(kind, true, [format]);
        stream.DestinationEndPoint = destination;
        stream.AddRtpChannel(channel);
        if (Counting)
        {
            stream.GetCounters();
        }
        return stream;
    }

    private static byte[] CreatePacket(int payloadType, byte[] payload, byte[]? extensions)
    {
        var packet = new RTPPacket(payload.Length);
        packet.Header.PayloadType = payloadType;
        packet.Header.SyncSource = 1234;
        if (extensions != null)
        {
            packet.Header.HeaderExtensionFlag = 1;
            packet.Header.ExtensionProfile = RTPHeader.ONE_BYTE_EXTENSION_PROFILE;
            packet.Header.ExtensionLength = (ushort)(extensions.Length / 4);
            packet.Header.ExtensionPayload = extensions;
        }
        return packet.GetBytes();
    }

    [Benchmark]
    public void SendAudio() => _audioStream.SendAudio(AudioPayloadLength, _audio);

    [Benchmark]
    public void SendAudioOnSocket() => _audioStreamOnSocket.SendAudio(AudioPayloadLength, _audio);

    [Benchmark]
    public void SendVideo() => _videoStream.SendVp8Frame(3000, VideoPayloadType, _video);

    // The header is parsed for each packet, as the session does before it hands one to its stream.
    [Benchmark]
    public void ReceiveAudio() => _audioStream.OnReceiveRTPPacket(new RTPHeader(_audioPacket), 0, Remote, _audioPacket);

    [Benchmark]
    public void ReceiveVideo() => _videoStream.OnReceiveRTPPacket(new RTPHeader(_videoPacket), 0, Remote, _videoPacket);
}
