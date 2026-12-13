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
/// The plugin pipe, version 1.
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
/// then 16-bit little-endian mono PCM.</para>
///
/// <para><b>Calls.</b> The softphone offers a call (<see cref="Messages.CallOffer"/>) and the
/// plugin answers <see cref="Messages.CallAccept"/> or <see cref="Messages.CallPass"/> within
/// <see cref="OfferTimeout"/>. Accepted, the softphone answers the SIP call and sends
/// <see cref="Messages.CallStart"/> with the call's sample rate; audio then flows both ways as
/// audio frames at that rate, 20 ms at a time from the softphone. The plugin sends its audio in
/// real time (a little ahead is fine; the softphone keeps at most 200 ms and drops the oldest
/// beyond that). <see cref="Messages.CallEnd"/> says the call is over for the plugin: the caller
/// hung up, the user took it over, or the plugin's own <see cref="Messages.CallHangup"/>.</para>
/// </summary>
public static class PluginProtocol
{
    /// <summary>The protocol version this library speaks.</summary>
    public const int Version = 1;

    /// <summary>A frame holding a JSON message.</summary>
    public const byte JsonFrame = 1;

    /// <summary>A frame holding a call's audio.</summary>
    public const byte AudioFrame = 2;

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
        /// <summary><c>{ id }</c>: takes a call offered to it.</summary>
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

        // ---- Softphone to plugin ----

        /// <summary><c>{ protocol, profile, approved }</c>: the answer to hello. Not approved yet: the user hasn't decided.</summary>
        public const string Welcome = "welcome";
        /// <summary><c>{ }</c>: the user has let the plugin answer calls.</summary>
        public const string Approved = "approved";
        /// <summary><c>{ reason }</c>: the plugin isn't allowed (or plugins were turned off); the pipe closes after it.</summary>
        public const string Denied = "denied";
        /// <summary>
        /// <c>{ id, from, name, to, account, reason }</c>: a call for the plugin, still ringing.
        /// <c>from</c> is the caller's SIP address, <c>name</c> their display name if they sent one.
        /// <c>reason</c>: "unanswered" (the user didn't answer in time), "busy" (Do not disturb is
        /// on), or "sent" (the user sent it to the plugin).
        /// </summary>
        public const string CallOffer = "call-offer";
        /// <summary><c>{ id, sampleRate, codec }</c>: the call is answered; audio frames flow at sampleRate both ways.</summary>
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
}
