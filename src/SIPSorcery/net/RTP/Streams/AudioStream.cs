//-----------------------------------------------------------------------------
// Filename: AudioStream.cs
//
// Description: Define an Audio media stream (which inherits MediaStream) to focus an Audio specific treatment
// The goal is to simplify RTPSession class
//
// Author(s):
// Christophe Irles
//
// History:
// 05 Apr 2022	Christophe Irles        Created (based on existing code from previous RTPSession class)
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    public class AudioStream : MediaStream
    {
        private const uint DEFAULT_AUDIO_SAMPLE_DURATION_MILLISECONDS = 20;

        protected static readonly ILogger logger = LogFactory.CreateLogger<AudioStream>();
        protected bool rtpEventInProgress = false;

        private bool sendingFormatFound = false;

        private bool _rtpPreviousTimestampSet = false;

        /// <summary>
        /// The RTP timestamp for the previously received RTP packet. Used to calculate the
        /// duration of the RTP packet in RTP timestamp units.
        /// </summary>
        private uint _rtpPreviousTimestamp = 0;

        /// <summary>
        /// The audio format negotiated for the audio stream by the SDP offer/answer exchange.
        /// </summary>
        public SDPAudioVideoMediaFormat NegotiatedFormat { get; private set; }

        /// <summary>
        /// Gets fired when the remote SDP is received and the set of common audio formats is set.
        /// </summary>
        public event Action<int, List<AudioFormat>> OnAudioFormatsNegotiatedByIndex;

        public event Action<EncodedAudioFrame> OnAudioFrameReceived;

        /// <summary>
        /// Gets the handlers of the owning RTP session's own audio frame event, null if it has none. The session does
        /// not subscribe to <see cref="OnAudioFrameReceived"/>, as then a frame would be created for every packet
        /// whether or not anyone uses it.
        /// </summary>
        internal Func<Action<EncodedAudioFrame>> GetSessionFrameHandler { get; set; }

        /// <summary>
        /// The audio format of the last frame received, with the SDP format it was made from. Making one parses the
        /// SDP attribute, which is not worth repeating for every packet.
        /// </summary>
        private (SDPAudioVideoMediaFormat Sdp, AudioFormat Audio)? _receivedFormat;

        /// <summary>
        /// Indicates whether this session is using audio.
        /// </summary>
        public bool HasAudio
        {
            get
            {
                return (LocalTrack != null && LocalTrack.StreamStatus != MediaStreamStatusEnum.Inactive)
                  || (RemoteTrack != null && RemoteTrack.StreamStatus != MediaStreamStatusEnum.Inactive);
            }
        }

        public AudioStream(RtpSessionConfig config, int index) : base(config, index)
        {
            MediaType = SDPMediaTypesEnum.audio;
        }

        /// <summary>
        /// Sends an audio sample to the remote peer.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the audio sample. This
        /// value is added to the previous RTP timestamp when building the RTP header. After a pause in
        /// sending, the timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        public void SendAudio(uint durationRtpUnits, ArraySegment<byte> sample)
        {
            EnsureSendingFormat();
            SendAudioFrame(durationRtpUnits, NegotiatedFormat.ID, sample);
        }

        /// <summary>
        /// Sends an audio sample to the remote peer with an explicit RTP timestamp.
        /// </summary>
        /// <param name="rtpTimestamp">The RTP timestamp of the sample's first audio sample, in the sending format's
        /// clock rate.</param>
        /// <param name="durationRtpUnits">The length of this sample in RTP timestamp units (its sample count), not the
        /// gap to the next sample. Used to space the RTP packets if the sample has to be split across several packets.</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        /// <remarks>
        /// Use this instead of the duration based method when the presentation time of each sample is known (e.g. live
        /// or relayed sources). Afterwards the track timestamp is <paramref name="rtpTimestamp"/> plus the duration,
        /// where the next sample starts.
        /// </remarks>
        public void SendAudioAt(uint rtpTimestamp, uint durationRtpUnits, ArraySegment<byte> sample)
        {
            EnsureSendingFormat();
            SendAudioFrameCore(rtpTimestamp, durationRtpUnits, NegotiatedFormat.ID, sample);
        }

        /// <summary>
        /// Sends an audio sample to the remote peer with an explicit RTP timestamp.
        /// See <see cref="SendAudioAt(uint, uint, ArraySegment{byte})"/>.
        /// </summary>
        /// <param name="rtpTimestamp">The RTP timestamp of the sample's first audio sample.</param>
        /// <param name="durationRtpUnits">The length of this sample in RTP timestamp units.</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        public void SendAudioAt(uint rtpTimestamp, uint durationRtpUnits, byte[] sample)
        {
            SendAudioAt(rtpTimestamp, durationRtpUnits, new ArraySegment<byte>(sample));
        }

        private void EnsureSendingFormat()
        {
            if (!sendingFormatFound)
            {
                NegotiatedFormat = GetSendingFormat();
                sendingFormatFound = true;
            }
        }

        internal override void ResetSendingFormat()
        {
            // NegotiatedFormat keeps its value until the next send replaces it, so a send already under
            // way on another thread doesn't pick up an empty format.
            sendingFormatFound = false;
        }

        /// <summary>
        /// Sends an audio sample to the remote peer.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the audio sample. This
        /// value is added to the previous RTP timestamp when building the RTP header. After a pause in
        /// sending, the timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        public void SendAudio(uint durationRtpUnits, byte[] sample)
        {
            SendAudio(durationRtpUnits, new ArraySegment<byte>(sample));
        }

        /// <summary>
        /// Sends an audio sample to the remote peer, with the time it was captured.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the audio sample. This value is added
        /// to the previous RTP timestamp when building the RTP header, so the audio stays sample accurate. After a
        /// pause in capturing, the timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        /// <param name="captureTimestamp">When the sample's first audio sample was captured, from
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>. A time after this call is taken as now.</param>
        /// <remarks>
        /// The RTCP sender reports pair the sample's RTP timestamp with when it was captured rather than when it was
        /// sent, so the time it took to encode doesn't put it that much later at the remote party, against the other
        /// streams of the session. If abs-capture-time has been agreed, see <see cref="AbsCaptureTimeExtension"/>, the
        /// capture time is sent with the sample.
        /// </remarks>
        public void SendAudio(uint durationRtpUnits, byte[] sample, long captureTimestamp)
        {
            SendAudio(durationRtpUnits, new ArraySegment<byte>(sample), captureTimestamp);
        }

        /// <summary>
        /// Sends an audio sample to the remote peer, with the time it was captured.
        /// See <see cref="SendAudio(uint, byte[], long)"/>.
        /// </summary>
        /// <param name="durationRtpUnits">The duration in RTP timestamp units of the audio sample.</param>
        /// <param name="sample">The audio sample to set as the RTP packet payload.</param>
        /// <param name="captureTimestamp">When the sample's first audio sample was captured, from
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.</param>
        public void SendAudio(uint durationRtpUnits, ArraySegment<byte> sample, long captureTimestamp)
        {
            _sendingCaptureTimestamp = captureTimestamp;

            try
            {
                SendAudio(durationRtpUnits, sample);
            }
            finally
            {
                _sendingCaptureTimestamp = null;
            }
        }

        /// <summary>
        /// Sends an audio packet to the remote party.
        /// </summary>
        /// <param name="duration">The duration of the audio payload in timestamp units. This value
        /// gets added onto the timestamp being set in the RTP header. After a pause in sending, the
        /// timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="payloadTypeID">The payload ID to set in the RTP header.</param>
        /// <param name="bufferSegment">The audio payload to send.</param>
        public void SendAudioFrame(uint duration, int payloadTypeID, ArraySegment<byte> bufferSegment)
        {
            SendAudioFrameCore(null, duration, payloadTypeID, bufferSegment);
        }

        /// <param name="rtpTimestamp">An explicit RTP timestamp for the frame's first sample, or null to use (and
        /// advance) the track timestamp exactly as the duration based method always has.</param>
        private void SendAudioFrameCore(uint? rtpTimestamp, uint duration, int payloadTypeID, ArraySegment<byte> bufferSegment)
        {
            if (CheckIfCanSendRtpRaw())
            {
                if (rtpEventInProgress)
                {
                    //logger.LogWarning(nameof(SendAudioFrame) + " an RTPEvent is in progress.");
                    return;
                }

                PrepareSendTimestamp(rtpTimestamp);

                try
                {
                    // Basic RTP audio formats (such as G711, G722) do not have a concept of frames. The payload of the RTP packet is
                    // considered a single frame. This results in a problem is the audio frame being sent is larger than the MTU. In 
                    // that case the audio frame must be split across mutliple RTP packets. Unlike video frames there's no way to 
                    // indicate that a series of RTP packets are correlated to the same timestamp. For that reason if an audio buffer
                    // is supplied that's larger than MTU it will be split and the timestamp will be adjusted to best fit each RTP 
                    // payload.
                    // See https://github.com/sipsorcery/sipsorcery/issues/394.

                    int maxPayload = RTPSession.RTP_MAX_PAYLOAD;
                    int totalPackets = (bufferSegment.Count + maxPayload - 1) / maxPayload;

                    uint totalIncrement = 0;
                    uint startTimestamp = LocalTrack.Timestamp; // Keep track of where we started.

                    for (int index = 0; index < totalPackets; index++)
                    {
                        int offset = index * maxPayload;
                        int payloadLength = Math.Min(maxPayload, bufferSegment.Count - offset);

                        double fraction = (double)payloadLength / bufferSegment.Count;
                        uint packetDuration = (uint)Math.Round(fraction * duration);

                        // RFC3551 specifies that for audio the marker bit should always be 0 except for when returning
                        // from silence suppression. For video the marker bit DOES get set to 1 for the last packet
                        // in a frame.
                        int markerBit = 0;
#if NETCOREAPP2_1_OR_GREATER && !NETFRAMEWORK
                        var memorySegment = bufferSegment.Slice(offset, payloadLength);
#else
                        // The offset is relative to the start of the segment, as it is for Slice above.
                        var memorySegment = new ArraySegment<byte>(bufferSegment.Array!, bufferSegment.Offset + offset, payloadLength);
#endif
                        // Send this packet at the current LocalTrack.Timestamp, or for an explicit timestamp at the
                        // frame's timestamp plus the portion already sent.
                        SendRtpRaw(memorySegment, rtpTimestamp.HasValue ? rtpTimestamp.Value + totalIncrement : LocalTrack.Timestamp, markerBit, payloadTypeID, true);

                        // After sending, increment the timestamp by this packet's portion.
                        // This ensures the timestamp increments for the next packet, including the first one.
                        totalIncrement += packetDuration;
                        if (rtpTimestamp.HasValue)
                        {
                            // Keep the track at the end of what's been sent, in case a later packet fails.
                            LocalTrack.Timestamp = rtpTimestamp.Value + totalIncrement;
                        }
                        else
                        {
                            LocalTrack.Timestamp += packetDuration;
                        }
                    }

                    if (rtpTimestamp.HasValue)
                    {
                        // Leave the track timestamp where the next frame starts.
                        LocalTrack.Timestamp = rtpTimestamp.Value + duration;
                    }
                    else if (totalIncrement != duration)
                    {
                        // After all packets are sent, correct if we haven't incremented exactly by `duration`.
                        // Add or subtract the difference so total increment equals duration.
                        LocalTrack.Timestamp += (duration - totalIncrement);
                    }
                }
                catch (SocketException sockExcp)
                {
                    logger.LogError(sockExcp, "SocketException SendAudioFrame. {ErrorMessage}", sockExcp.Message);
                }
            }
        }

        /// <summary>
        /// Sends an audio packet to the remote party.
        /// </summary>
        /// <param name="duration">The duration of the audio payload in timestamp units. This value
        /// gets added onto the timestamp being set in the RTP header. After a pause in sending, the
        /// timestamp is first moved on by the time that passed (RFC 3550 section 5.1).</param>
        /// <param name="payloadTypeID">The payload ID to set in the RTP header.</param>
        /// <param name="buffer">The audio payload to send.</param>
        public void SendAudioFrame(uint duration, int payloadTypeID, byte[] buffer)
        {
            SendAudioFrame(duration, payloadTypeID, new ArraySegment<byte>(buffer));
        }

        /// <summary>
        /// Sends an RTP event for a DTMF tone as per RFC2833. Sending the event requires multiple packets to be sent.
        /// This method will hold onto the socket until all the packets required for the event have been sent. The send
        /// can be cancelled using the cancellation token.
        /// </summary>
        /// <param name="rtpEvent">The RTP event to send.</param>
        /// <param name="cancellationToken">CancellationToken to allow the operation to be cancelled prematurely.</param>
        /// <param name="clockRate">To send an RTP event the clock rate of the underlying stream needs to be known.</param>
        /// <param name="samplePeriod">The sample period in milliseconds being used for the media stream that the event 
        /// is being inserted into. Should be set to 50ms if main media stream is dynamic or sample period is unknown.</param>
        public async Task SendDtmfEvent(RTPEvent rtpEvent, CancellationToken cancellationToken, int clockRate = RTPSession.DEFAULT_AUDIO_CLOCK_RATE, int samplePeriod = RTPSession.RTP_EVENT_DEFAULT_SAMPLE_PERIOD_MS)
        {
            if (CheckIfCanSendRtpRaw())
            {
                if (rtpEventInProgress)
                {
                    logger.LogWarning("{Method} an RTPEvent is already in progress.", nameof(SendDtmfEvent));
                    return;
                }

                try
                {
                    rtpEventInProgress = true;

                    // All the packets of an event have the timestamp at which it started (RFC 4733 section 2.5.1.2),
                    // also if the track's moves on meanwhile. It is how the remote party knows it is still the same one.
                    uint timestamp = LocalTrack.Timestamp;

                    void SendPackets(int count, bool isStart)
                    {
                        byte[] buffer = rtpEvent.GetEventPayload();

                        for (int i = 0; i < count; i++)
                        {
                            // Set marker bit for the first packet in the event.
                            SendRtpRaw(buffer, timestamp, isStart && i == 0 ? 1 : 0, rtpEvent.PayloadTypeID, true);
                        }
                    }

                    // The RTP timestamp step corresponding to the sampling period. This can change depending
                    // on the codec being used. For example using PCMU with a sampling frequency of 8000Hz and a sample period of 50ms
                    // the timestamp step is 400 (8000 / (1000 / 50)). For a sample period of 20ms it's 160 (8000 / (1000 / 20)).
                    ushort rtpTimestampStep = (ushort)(clockRate * samplePeriod / 1000);

                    // If only the minimum number of packets are being sent then they are both the start and end of the event.
                    rtpEvent.EndOfEvent = (rtpEvent.TotalDuration <= rtpTimestampStep);
                    // The DTMF tone is generally multiple RTP events. Each event has a duration of the RTP timestamp step.
                    rtpEvent.Duration = rtpTimestampStep;

                    cancellationToken.ThrowIfCancellationRequested();
                    SendPackets(RTPEvent.DUPLICATE_COUNT, isStart: true);

                    try
                    {
                        await Task.Delay(samplePeriod, cancellationToken).ConfigureAwait(false);

                        if (!rtpEvent.EndOfEvent)
                        {
                            // Send the progressive event packets 
                            while ((rtpEvent.Duration + rtpTimestampStep) < rtpEvent.TotalDuration)
                            {
                                rtpEvent.Duration += rtpTimestampStep;
                                SendPackets(1, isStart: false);

                                await Task.Delay(samplePeriod, cancellationToken).ConfigureAwait(false);
                            }

                            rtpEvent.Duration = rtpEvent.TotalDuration;
                        }
                    }
                    finally
                    {
                        // Send the end of event packets, also for an event cut short: without them the remote party
                        // would take it as a key still pressed.
                        if (!rtpEvent.EndOfEvent)
                        {
                            rtpEvent.EndOfEvent = true;
                            SendPackets(RTPEvent.DUPLICATE_COUNT, isStart: false);
                        }

                        LocalTrack.Timestamp += rtpEvent.Duration;
                    }
                }
                catch (SocketException sockExcp)
                {
                    logger.LogError(sockExcp, "SocketException SendDtmfEvent. {ErrorMessage}", sockExcp.Message);
                }
                catch (OperationCanceledException)
                {
                    logger.LogWarning("SendDtmfEvent was cancelled by caller.");
                }
                finally
                {
                    rtpEventInProgress = false;
                }
            }
        }

        /// <summary>
        /// Sends a DTMF tone as an RTP event to the remote party.
        /// </summary>
        /// <param name="key">The DTMF tone to send.</param>
        /// <param name="ct">RTP events can span multiple RTP packets. This token can
        /// be used to cancel the send.</param>
        /// <remarks>Nothing is sent when the negotiated audio has no telephone-event format
        /// (<see cref="MediaStream.NegotiatedRtpEventPayloadID"/> is zero).</remarks>
        public virtual Task SendDtmf(byte key, CancellationToken ct)
        {
            if (NegotiatedRtpEventPayloadID == 0)
            {
                // Payload type 0 is PCMU: the far end would play the events as audio.
                logger.LogWarning("{Method} DTMF not sent, the audio stream has no telephone-event format.", nameof(SendDtmf));
                return Task.CompletedTask;
            }

            var dtmfEvent = new RTPEvent(key, false, RTPEvent.DEFAULT_VOLUME, RTPSession.DTMF_EVENT_DURATION, NegotiatedRtpEventPayloadID);
            return SendDtmfEvent(dtmfEvent, ct);
        }

        /// <summary>
        /// Raises <see cref="OnAudioFormatsNegotiatedByIndex"/> with the agreed codecs, each with the fmtp the
        /// remote party gave it (what it asked us to send), if there are any.
        /// </summary>
        public void CheckAudioFormatsNegotiation()
        {
            var codecs = LocalTrack == null ? null : GetAgreedFormatsWithTheirFmtp()?
                .Where(x => !string.Equals(x.Name(), SDP.TELEPHONE_EVENT_ATTRIBUTE, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (codecs?.Count > 0)
            {
                OnAudioFormatsNegotiatedByIndex?.Invoke(Index, codecs.Select(x => x.ToAudioFormat()).ToList());
            }
        }

        protected override void ProcessRtpPacket(IPEndPoint remoteEndPoint, RTPPacket rtpPacket, SDPAudioVideoMediaFormat format)
        {
            //logger.LogDebug("AudioStream ProcessRtpPacket from {ep}, ssrc {ssrc}, seqnum {seqnum}.", remoteEndPoint, rtpPacket.Header.SyncSource, rtpPacket.Header.SequenceNumber);

            var streamHandler = OnAudioFrameReceived;
            var sessionHandler = GetSessionFrameHandler?.Invoke();

            if (streamHandler != null || sessionHandler != null)
            {
                var audioFormat = GetAudioFormat(format);

                if (!audioFormat.IsEmpty())
                {
                    uint durationMilliseconds = _rtpPreviousTimestampSet switch
                    {
                        true => RtpTimestampExtensions.ToDurationMillisecondsInt(rtpPacket.Header.GetTimestampDelta(_rtpPreviousTimestamp), audioFormat.RtpClockRate),
                        false => DEFAULT_AUDIO_SAMPLE_DURATION_MILLISECONDS
                    };

                    // the session subscribed first, so it hears first as it did when it was a subscriber
                    var frame = new EncodedAudioFrame(Index, audioFormat, durationMilliseconds, rtpPacket.Payload, rtpPacket.Header.Timestamp);
                    sessionHandler?.Invoke(frame);
                    streamHandler?.Invoke(frame);
                }
            }

            RaiseOnRtpPacketReceivedByIndex(remoteEndPoint, rtpPacket);

            _rtpPreviousTimestamp = rtpPacket.Header.Timestamp;

            if (!_rtpPreviousTimestampSet)
            {
                _rtpPreviousTimestampSet = true;
            }
        }

        private AudioFormat GetAudioFormat(SDPAudioVideoMediaFormat format)
        {
            if (_receivedFormat is not { } received || received.Sdp.ID != format.ID ||
                received.Sdp.Rtpmap != format.Rtpmap || received.Sdp.Fmtp != format.Fmtp)
            {
                received = (format, format.ToAudioFormat());
                _receivedFormat = received;
            }

            return received.Audio;
        }
    }
}
