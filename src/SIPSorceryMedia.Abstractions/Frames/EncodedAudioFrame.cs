//-----------------------------------------------------------------------------
// Filename: EncodedAudioFrame.cs
//
// Description: Represents an encoded audio frame received from the RTP transport.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 30 May 2025  Aaron Clauson   Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License and the additional
// BDS BY-NC-SA restriction, see included LICENSE.md file.
//-----------------------------------------------------------------------------

namespace SIPSorceryMedia.Abstractions;

/// <summary>
/// Represents an encoded media frame. Typically received from the RTP transport.
/// </summary>
public class EncodedAudioFrame
{
    public EncodedAudioFrame(int mediaStreamIndex, AudioFormat mediaformat, uint durationMilliSeconds, byte[] encodedMedia)
    {
        MediaStreamIndex = mediaStreamIndex;
        AudioFormat = mediaformat;
        DurationMilliSeconds = durationMilliSeconds;
        EncodedAudio = encodedMedia;
    }

    /// <summary>
    /// Creates a frame received from the RTP transport.
    /// </summary>
    /// <param name="mediaStreamIndex">The index of the media stream the frame was received on.</param>
    /// <param name="mediaformat">The format of the encoded audio.</param>
    /// <param name="durationMilliSeconds">The duration of the frame.</param>
    /// <param name="encodedMedia">The encoded audio.</param>
    /// <param name="rtpTimestamp">The RTP timestamp of the packet the frame was received in.</param>
    public EncodedAudioFrame(int mediaStreamIndex, AudioFormat mediaformat, uint durationMilliSeconds, byte[] encodedMedia, uint rtpTimestamp)
        : this(mediaStreamIndex, mediaformat, durationMilliSeconds, encodedMedia)
    {
        RtpTimestamp = rtpTimestamp;
    }

    public int MediaStreamIndex { get; }

    public AudioFormat AudioFormat { get; }

    public uint DurationMilliSeconds { get; }

    public byte[] EncodedAudio { get; }

    /// <summary>
    /// For a frame received from the RTP transport, the RTP timestamp of the packet it was received in, which
    /// stands for the time its first sample was taken. Null for a frame that wasn't received over RTP.
    /// </summary>
    public uint? RtpTimestamp { get; }
}
