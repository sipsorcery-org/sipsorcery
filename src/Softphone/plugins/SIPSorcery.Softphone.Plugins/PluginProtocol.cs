//-----------------------------------------------------------------------------
// Filename: PluginProtocol.cs
//
// Description: The softphone's plugin pipe: its name, its frames and its
// messages. Shared by the softphone (the host end) and by plugins (the client
// end), and written down here for plugins in other languages.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 09 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SIPSorcery.Softphone.Plugins;

/// <summary>
/// The plugin pipe, version 2 (version 1 with video added: see <b>Video</b>).
///
/// <para><b>The pipe.</b> Each softphone profile listens on a named pipe, <see cref="PipeName"/>,
/// while plugins are turned on in its Settings. Only the same Windows user can connect. A plugin
/// connects, sends <see cref="Messages.Hello"/>, and gets <see cref="Messages.Welcome"/>. The first
/// time a plugin of that name connects, the user is asked in the softphone's Settings whether to
/// let it answer calls; until then it waits (<c>approved: false</c>), and gets
/// <see cref="Messages.Approved"/> or <see cref="Messages.Denied"/>.</para>
///
/// <para><b>Frames.</b> Each frame is a 4-byte little-endian length (of what follows it), then a
/// kind byte, then the body. <see cref="JsonFrame"/>: a UTF-8 JSON object with a <c>type</c>.
/// <see cref="AudioFrame"/>: a 4-byte little-endian call id, a 4-byte little-endian sample rate,
/// then 16-bit little-endian mono PCM. <see cref="VideoFrame"/>: a 4-byte little-endian call id, a
/// 4-byte little-endian timestamp, then an encoded video frame.</para>
///
/// <para><b>Calls.</b> The softphone offers a call (<see cref="Messages.CallOffer"/>) and the
/// plugin answers <see cref="Messages.CallAccept"/> or <see cref="Messages.CallPass"/> within
/// <see cref="OfferTimeout"/>. Accepted, the softphone answers the SIP call and sends
/// <see cref="Messages.CallStart"/> with the call's sample rate; audio then flows both ways as
/// audio frames at that rate, 20 ms at a time from the softphone. The plugin sends its audio in
/// real time (a little ahead is fine; the softphone keeps at most 200 ms and drops the oldest
/// beyond that). <see cref="Messages.CallEnd"/> says the call is over for the plugin: the caller
/// hung up, the user took it over, or the plugin's own <see cref="Messages.CallHangup"/>.</para>
///
/// <para><b>Video.</b> An offer says whether the caller offered video (<c>video: true</c>). A plugin
/// that can send video lists the codecs it encodes in its accept (<c>videoCodecs</c>, from
/// <see cref="VideoCodecs"/>, best first), and the softphone answers the call with video in those
/// codecs only. <see cref="Messages.CallStart"/> then names the codec agreed
/// (<c>videoCodec</c>), or has none if the caller's phone took none of them. Video goes both ways
/// as <see cref="VideoFrame"/>s of encoded frames, which the softphone sends on and receives as
/// they are: it neither encodes nor decodes video. The plugin sends each frame as it's made, in
/// real time, starting with a keyframe, and a keyframe every few seconds besides, for phones that
/// never ask for one. Either end asks the other for a keyframe with
/// <see cref="Messages.CallKeyframe"/>. Version 1 softphones and plugins leave video out, and the
/// call is audio only.</para>
/// </summary>
public static class PluginProtocol
{
    /// <summary>The protocol version this library speaks. 2 added video; everything in 1 is unchanged.</summary>
    public const int Version = 2;

    /// <summary>A frame holding a JSON message.</summary>
    public const byte JsonFrame = 1;

    /// <summary>A frame holding a call's audio.</summary>
    public const byte AudioFrame = 2;

    /// <summary>
    /// A frame holding one encoded video frame of a call: a 4-byte little-endian call id, a 4-byte
    /// little-endian timestamp at <see cref="VideoClockRate"/>, then the frame (a VP8 or VP9 frame,
    /// or an H.264 access unit in Annex B form, start codes and all).
    /// </summary>
    public const byte VideoFrame = 3;

    /// <summary>
    /// The clock of a video frame's timestamp: 90 kHz, as RTP's. The plugin's timestamps are its
    /// own, starting anywhere and wrapping as RTP's do; the softphone carries them on from the call's.
    /// </summary>
    public const int VideoClockRate = 90000;

    /// <summary>The video codecs a plugin can send: what it lists in <c>videoCodecs</c>, and what <c>videoCodec</c> names.</summary>
    public static class VideoCodecs
    {
        /// <summary>VP8 (RFC 7741): each frame as the encoder wrote it.</summary>
        public const string VP8 = "VP8";
        /// <summary>H.264 (RFC 6184), Constrained Baseline: each access unit in Annex B form.</summary>
        public const string H264 = "H264";
        /// <summary>
        /// VP9 (RFC 9628), profile 0: each frame as the encoder wrote it, a superframe as one. A
        /// softphone from before VP9 leaves it out of the plugin's codecs.
        /// </summary>
        public const string VP9 = "VP9";

        /// <summary>Every codec there is, in the softphone's order of preference.</summary>
        public static readonly IReadOnlyList<string> All = [H264, VP8, VP9];

        /// <summary>The names in <paramref name="names"/> that are codecs here, in their order and spelt as in <see cref="All"/>, each once.</summary>
        public static IReadOnlyList<string> Known(IEnumerable<string?>? names)
        {
            var known = new List<string>();
            foreach (var name in names ?? [])
            {
                var codec = All.FirstOrDefault(c => c.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (codec != null && !known.Contains(codec)) known.Add(codec);
            }
            return known;
        }
    }

    /// <summary>The largest frame either end accepts.</summary>
    public const int MaxFrameBytes = 4 * 1024 * 1024;

    /// <summary>The softphone's profile when it's started without <c>--profile</c>.</summary>
    public const string DefaultProfile = "default";

    /// <summary>How long the softphone waits for an answer to <see cref="Messages.CallOffer"/>.</summary>
    public static readonly TimeSpan OfferTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The pipe a softphone profile listens on for plugins. Pipe names are machine-wide, so it
    /// carries the Windows session: a plugin finds the softphone of the user it runs as.
    /// </summary>
    public static string PipeName(string profile = DefaultProfile, int? sessionId = null) =>
        $"SIPSorcery.Softphonev2.{sessionId ?? Process.GetCurrentProcess().SessionId}.{profile}.plugins";

    /// <summary>The <c>type</c> of each JSON message.</summary>
    public static class Messages
    {
        // ---- Plugin to softphone ----

        /// <summary><c>{ protocol, name, description }</c>: the plugin's first message. The name is what the user sees and approves.</summary>
        public const string Hello = "hello";
        /// <summary>
        /// <c>{ id, videoCodecs }</c>: takes a call offered to it. <c>videoCodecs</c>, if the offer
        /// has video: the codecs the plugin sends video in, best first (see <see cref="VideoCodecs"/>);
        /// left out or empty, the call is answered audio only.
        /// </summary>
        public const string CallAccept = "call-accept";
        /// <summary><c>{ id }</c>: doesn't take it; the call goes on as if there were no plugin.</summary>
        public const string CallPass = "call-pass";
        /// <summary><c>{ id }</c>: hangs up on the caller.</summary>
        public const string CallHangup = "call-hangup";
        /// <summary><c>{ id, text }</c>: what's happening on the call, in a few words, for the softphone's call card ("Taking a message").</summary>
        public const string CallStatus = "call-status";
        /// <summary><c>{ id, speaker, text }</c>: a line of the conversation (speaker "caller" or "agent"), shown on the call card.</summary>
        public const string CallTranscript = "call-transcript";
        /// <summary><c>{ id, text }</c>: what the call came to, kept with its entry in the softphone's call history ("Left a 12 s message").</summary>
        public const string CallNotes = "call-notes";
        /// <summary><c>{ text }</c>: a line for the softphone's log (its Diagnostics).</summary>
        public const string Log = "log";

        // ---- Both ways ----

        /// <summary>
        /// <c>{ id }</c>: send a keyframe. From the softphone: the caller's phone asked for one (it
        /// lost some of the plugin's video, or has just started on it); the plugin's next frame
        /// should be one. From the plugin: it wants one of the caller's video, and the softphone
        /// asks the caller's phone. Only on a call with video.
        /// </summary>
        public const string CallKeyframe = "call-keyframe";

        // ---- Softphone to plugin ----

        /// <summary><c>{ protocol, profile, approved }</c>: the answer to hello. Not approved yet: the user hasn't decided.</summary>
        public const string Welcome = "welcome";
        /// <summary><c>{ }</c>: the user has let the plugin answer calls.</summary>
        public const string Approved = "approved";
        /// <summary><c>{ reason }</c>: the plugin isn't allowed (or plugins were turned off); the pipe closes after it.</summary>
        public const string Denied = "denied";
        /// <summary>
        /// <c>{ id, from, name, to, account, reason, video }</c>: a call for the plugin, still ringing.
        /// <c>from</c> is the caller's SIP address, <c>name</c> their display name if they sent one.
        /// <c>reason</c>: "unanswered" (the user didn't answer in time), "busy" (Do not disturb is
        /// on), or "sent" (the user sent it to the plugin). <c>video</c>: the caller offered video
        /// (and the softphone takes video calls), so the plugin can answer with video.
        /// </summary>
        public const string CallOffer = "call-offer";
        /// <summary>
        /// <c>{ id, sampleRate, codec, videoCodec }</c>: the call is answered; audio frames flow at
        /// sampleRate both ways. <c>videoCodec</c>: the video codec agreed (see <see cref="VideoCodecs"/>),
        /// and video frames flow both ways in it; null if the call has no video.
        /// </summary>
        public const string CallStart = "call-start";
        /// <summary><c>{ id, reason }</c>: the call is over for the plugin. reason: "hung-up" (the caller), "taken-over" (the user), "ended" (anything else).</summary>
        public const string CallEnd = "call-end";
        /// <summary><c>{ id, digit }</c>: a key the caller pressed (0-9, *, #, A-D).</summary>
        public const string CallDtmf = "call-dtmf";
    }

    /// <summary>The <c>reason</c> of <see cref="Messages.CallOffer"/>.</summary>
    public static class OfferReasons
    {
        public const string Unanswered = "unanswered";
        public const string Busy = "busy";
        public const string Sent = "sent";
    }

    /// <summary>The <c>reason</c> of <see cref="Messages.CallEnd"/>.</summary>
    public static class EndReasons
    {
        public const string HungUp = "hung-up";
        public const string TakenOver = "taken-over";
        public const string Ended = "ended";
    }

    /// <summary>An audio frame's body: call id, sample rate, PCM.</summary>
    public static byte[] AudioBody(int callId, int sampleRate, ReadOnlySpan<short> pcm)
    {
        var body = new byte[8 + pcm.Length * 2];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), callId);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), sampleRate);
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.AsBytes(pcm).CopyTo(body.AsSpan(8));
        }
        else
        {
            for (int i = 0; i < pcm.Length; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(8 + i * 2, 2), pcm[i]);
            }
        }
        return body;
    }

    /// <summary>Reads an audio frame's body. False if it's too short to be one.</summary>
    public static bool TryReadAudio(ReadOnlySpan<byte> body, out int callId, out int sampleRate, out short[] pcm)
    {
        if (body.Length < 8)
        {
            (callId, sampleRate, pcm) = (0, 0, Array.Empty<short>());
            return false;
        }
        callId = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4));
        sampleRate = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4, 4));
        var data = body.Slice(8);
        pcm = new short[data.Length / 2];
        if (BitConverter.IsLittleEndian)
        {
            data.Slice(0, pcm.Length * 2).CopyTo(MemoryMarshal.AsBytes(pcm.AsSpan()));
        }
        else
        {
            for (int i = 0; i < pcm.Length; i++)
            {
                pcm[i] = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(i * 2, 2));
            }
        }
        return true;
    }

    /// <summary>A video frame's body: call id, timestamp (at <see cref="VideoClockRate"/>), the encoded frame.</summary>
    public static byte[] VideoBody(int callId, uint timestamp, ReadOnlySpan<byte> frame)
    {
        var body = new byte[8 + frame.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), callId);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4, 4), timestamp);
        frame.CopyTo(body.AsSpan(8));
        return body;
    }

    /// <summary>Reads a video frame's body. False if it's too short to be one, or holds no frame.</summary>
    public static bool TryReadVideo(ReadOnlySpan<byte> body, out int callId, out uint timestamp, out byte[] frame)
    {
        if (body.Length <= 8)
        {
            (callId, timestamp, frame) = (0, 0, Array.Empty<byte>());
            return false;
        }
        callId = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4));
        timestamp = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
        frame = body.Slice(8).ToArray();
        return true;
    }
}
