using System.Buffers.Binary;
using SIPSorcery.Net;

namespace SIPSorcery.Softphone;

/// <summary>
/// The connection test's probe stream on the wire (see docs/bandwidth-test.md): a video format of
/// its own, <c>x-sipsorcery-probe/90000</c>, on a test call's video m-line, and the packets sent on
/// it. Every probe packet is an RTP packet on the call's video stream (its SSRC and sequence
/// numbers, so the far end's RTCP covers the probe too), payload type <see cref="PayloadType"/>,
/// its RTP timestamp the send time at 90 kHz and its marker bit the end of a burst. Its payload
/// starts with a <see cref="Header"/> of <see cref="HeaderSize"/> bytes:
/// <code>
/// version | type | phase | step                  (one byte each)
/// test id                                         (32 bits)
/// probe sequence number, one counter per type     (32 bits)
/// send time, µs since the sender's test start     (32 bits)
/// burst number (16) | index in burst | burst length
/// the step's target rate, kbit/s                  (32 bits)
/// </code>
/// then the type's body. A phone that doesn't know the format turns the m-line down
/// (<c>m=video 0</c>), and the call is an ordinary audio call.
/// </summary>
public static class PathProbe
{
    public const string FormatName = "x-sipsorcery-probe";
    public const int PayloadType = 125, ClockRate = 90000, Version = 1;
    public const string Fmtp = "v=1";

    /// <summary>The RFC 6086 Info Package the results go in, and the INFO's content type.</summary>
    public const string InfoPackage = "sipsorcery-pathtest";
    public const string InfoContentType = "application/x-sipsorcery-pathtest+json";

    public const int HeaderSize = 24;
    /// <summary>A load packet's RTP payload: the library's own video packet size, which keeps under
    /// the MTU with SRTP, a TURN relay's framing, IPv6 and a VPN.</summary>
    public const int LoadSize = 1200;
    /// <summary>About how big a heartbeat is (it's padded to this, so its rate doesn't depend on what it says).</summary>
    public const int HeartbeatSize = 200;

    public enum Kind : byte { Hello = 1, Heartbeat = 2, Load = 3, Abort = 4 }

    /// <summary>The fixed part of every probe packet.</summary>
    public struct Header
    {
        public Kind Type;
        public byte Phase, Step;
        public uint TestId, Seq, SendUs;
        public ushort Burst;
        public byte Index, Count;
        public uint TargetKbps;

        public readonly void Write(Span<byte> b)
        {
            b[0] = Version;
            b[1] = (byte)Type;
            b[2] = Phase;
            b[3] = Step;
            BinaryPrimitives.WriteUInt32BigEndian(b[4..], TestId);
            BinaryPrimitives.WriteUInt32BigEndian(b[8..], Seq);
            BinaryPrimitives.WriteUInt32BigEndian(b[12..], SendUs);
            BinaryPrimitives.WriteUInt16BigEndian(b[16..], Burst);
            b[18] = Index;
            b[19] = Count;
            BinaryPrimitives.WriteUInt32BigEndian(b[20..], TargetKbps);
        }

        public static bool TryRead(ReadOnlySpan<byte> b, out Header h)
        {
            h = default;
            if (b.Length < HeaderSize || b[0] != Version || b[1] is < (byte)Kind.Hello or > (byte)Kind.Abort) return false;
            h = new Header
            {
                Type = (Kind)b[1], Phase = b[2], Step = b[3],
                TestId = BinaryPrimitives.ReadUInt32BigEndian(b[4..]),
                Seq = BinaryPrimitives.ReadUInt32BigEndian(b[8..]),
                SendUs = BinaryPrimitives.ReadUInt32BigEndian(b[12..]),
                Burst = BinaryPrimitives.ReadUInt16BigEndian(b[16..]),
                Index = b[18], Count = b[19],
                TargetKbps = BinaryPrimitives.ReadUInt32BigEndian(b[20..]),
            };
            return true;
        }
    }

    /// <summary>The probe's format, as offered and answered.</summary>
    public static SDPAudioVideoMediaFormat Format() =>
        new(SDPMediaTypesEnum.video, PayloadType, $"{FormatName}/{ClockRate}", Fmtp);

    /// <summary>
    /// Adds the probe's video line to a test call's session, its only format: the session must have
    /// no video of its own (a test call carries no camera).
    /// </summary>
    public static void AddTrack(RTPSession rtp)
    {
        if (rtp.HasVideo) throw new InvalidOperationException("A test call's session can't have video of its own.");
        rtp.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, [Format()], MediaStreamStatusEnum.SendRecv));
    }

    public static bool IsProbe(SDPAudioVideoMediaFormat f) => string.Equals(f.Name(), FormatName, StringComparison.OrdinalIgnoreCase);

    /// <summary>A video stream whose own formats are all the probe's: a test call's, which isn't video.</summary>
    public static bool ProbeOnly(MediaStream? video) =>
        video?.LocalTrack?.Capabilities is { Count: > 0 } caps && caps.All(IsProbe);

    /// <summary>An offer with the probe on a video line that isn't turned down: a test call.</summary>
    public static bool Offers(string? sdp)
    {
        if (string.IsNullOrWhiteSpace(sdp)) return false;
        try
        {
            return SDP.ParseSDPDescription(sdp).Media.Any(m => m.Media == SDPMediaTypesEnum.video && m.Port != 0
                && m.MediaFormats.Values.Any(IsProbe));
        }
        catch { return false; }
    }

    /// <summary>Both ends agreed on the probe: the call's a test call, and the far end can run the test.</summary>
    public static bool Negotiated(RTPSession rtp) =>
        rtp.HasVideo && ProbeOnly(rtp.VideoStream) &&
        rtp.VideoStream.RemoteTrack is { StreamStatus: not MediaStreamStatusEnum.Inactive } remote &&
        remote.Capabilities?.Any(IsProbe) == true &&
        (rtp is RTCPeerConnection || rtp.VideoStream.HasRtpChannel()) &&
        rtp.RemoteDescription?.Media.Any(m => m.Media == SDPMediaTypesEnum.video && m.Port != 0) == true;
}
