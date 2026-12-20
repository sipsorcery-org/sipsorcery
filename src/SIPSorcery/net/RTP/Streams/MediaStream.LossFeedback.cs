//-----------------------------------------------------------------------------
// Filename: MediaStream.LossFeedback.cs
//
// Description: The feedback a stream's receiver sends about the RTP it lost:
// generic NACKs (RFC 4585) asking for the packets again, and key frame requests,
// Picture Loss Indications (RFC 4585) or Full Intra Requests (RFC 5104), when
// what was lost can't be repaired. And the key frame requests the sender of a
// stream receives.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net
{
    public partial class MediaStream
    {
        /// <summary>
        /// The round trip time assumed until one is measured. A stream that only receives never measures one: the
        /// round trip comes from reception reports about the packets it sends (RFC 3550 section 6.4.1).
        /// </summary>
        internal static readonly TimeSpan DefaultFeedbackRoundTripTime = TimeSpan.FromMilliseconds(100);

        /// <summary>
        /// How often the missing packets are looked at while there are any.
        /// </summary>
        internal static readonly TimeSpan NackCheckInterval = TimeSpan.FromMilliseconds(10);

        /// <summary>
        /// The least time a video frame with packets missing is held for the sender to send them again, once generic
        /// NACK is agreed. It's at least three round trips, which is two requests, up to <see cref="MaxNackReceiveWait"/>.
        /// </summary>
        internal static readonly TimeSpan MinNackReceiveWait = TimeSpan.FromMilliseconds(200);

        /// <summary>
        /// The most time a video frame with packets missing is held for the sender to send them again. A sender keeps
        /// what it sent for about this long (<see cref="RtpPacketResendBuffer.MaxAge"/>).
        /// </summary>
        internal static readonly TimeSpan MaxNackReceiveWait = TimeSpan.FromSeconds(1);

        /// <summary>
        /// The least time between two key frame requests. The sender needs a round trip and the time to encode and
        /// send a key frame, which is large, to answer one: asking again sooner only gets more key frames.
        /// </summary>
        internal static readonly TimeSpan MinKeyFrameRequestInterval = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// How many times a key frame is asked for again, after the first request, when none arrives: the request or
        /// the key frame may have been lost too.
        /// </summary>
        internal const int MAX_KEY_FRAME_REQUEST_REPEATS = 4;

        /// <summary>
        /// The most senders of Full Intra Requests whose last command sequence number is kept.
        /// </summary>
        private const int MAX_FIR_SENDERS = 16;

        private readonly object _lossFeedbackLock = new object();
        private bool _nackAgreed;
        private bool _pliAgreed;
        private bool _firAgreed;
        private RtpNackRequester _nackRequester;
        private uint _nackRequesterSsrc;
        private IRtpFecReceiveTimer _nackTimer;
        private bool _nackTimerArmed;
        private TimeSpan? _lastKeyFrameRequestAt;
        private volatile bool _awaitingKeyFrame;
        private int _keyFrameRequestRepeats;
        private byte _firSequenceNumber;
        private TimeSpan _appliedReceiveWait = TimeSpan.MinValue;
        private readonly Dictionary<uint, byte> _lastFirSequenceNumbers = new Dictionary<uint, byte>();

        /// <summary>
        /// Counters for the packets missing from the media this stream receives, and the generic NACKs and key frame
        /// requests sent for them.
        /// </summary>
        public RtpReceiveFeedbackMetrics ReceiveFeedbackMetrics { get; } = new RtpReceiveFeedbackMetrics();

        /// <summary>
        /// Fires when the remote party asks for a key frame on the media this stream sends: a Picture Loss Indication
        /// (RFC 4585 section 6.3.1), or a Full Intra Request (RFC 5104 section 4.3.1) with a new command sequence number.
        /// The application's encoder should make its next frame a key frame (<see cref="SIPSorceryMedia.Abstractions.IVideoSource.ForceKeyFrame"/>).
        /// The parameters are the stream's index and media type.
        /// </summary>
        public event Action<int, SDPMediaTypesEnum> OnKeyFrameRequestedByIndex;

        /// <summary>
        /// Whether generic NACK (RFC 4585 section 6.2.1) is agreed for the media this stream receives, so the packets
        /// missing from it are asked for again and the video frames they're in are held until they arrive.
        /// </summary>
        public bool IsNackAgreed => _nackAgreed;

        /// <summary>
        /// Whether a key frame can be asked for on the media this stream receives: a Picture Loss Indication or Full
        /// Intra Request is agreed.
        /// </summary>
        public bool CanRequestKeyFrame => _pliAgreed || _firAgreed;

        /// <summary>
        /// Takes up the loss feedback agreed for this stream: what it may send about the media it receives.
        /// </summary>
        /// <param name="capabilities">The negotiated formats for this stream.</param>
        internal void ConfigureLossFeedback(List<SDPAudioVideoMediaFormat> capabilities)
        {
            bool Agreed(string feedback) => MediaType == SDPMediaTypesEnum.video &&
                capabilities?.Any(format => format.SupportedRtcpFeedbackMessages.Contains(feedback, StringComparer.OrdinalIgnoreCase)) == true;

            lock (_lossFeedbackLock)
            {
                _nackAgreed = Agreed(SDPAudioVideoMediaFormat.RTCP_FEEDBACK_NACK);
                _pliAgreed = Agreed(SDPAudioVideoMediaFormat.RTCP_FEEDBACK_NACK_PLI);
                _firAgreed = Agreed(SDPAudioVideoMediaFormat.RTCP_FEEDBACK_CCM_FIR);

                if ((_nackAgreed || _pliAgreed || _firAgreed) && !IsClosed)
                {
                    _nackRequester ??= new RtpNackRequester();
                }
                else
                {
                    StopNackRequesterLocked();
                }
            }

            UpdateReceiveBuffer();
        }

        /// <summary>
        /// Asks the remote party for a key frame on the media this stream receives, with a Picture Loss Indication
        /// (RFC 4585 section 6.3.1) or, if only that's agreed, a Full Intra Request (RFC 5104 section 4.3.1). Call it
        /// when the video decoder can't decode what it's given. The stream asks by itself when packets are lost and
        /// can't be repaired. Requests closer together than <see cref="MinKeyFrameRequestInterval"/>, or twice a round
        /// trip, are not sent.
        /// </summary>
        /// <returns>True if a request was sent. False if neither is agreed, the remote party's SSRC isn't known yet,
        /// or a request was sent too recently.</returns>
        public bool RequestKeyFrame()
        {
            lock (_lossFeedbackLock)
            {
                if (!CanRequestKeyFrame || IsClosed)
                {
                    return false;
                }
                _awaitingKeyFrame = true;
                _keyFrameRequestRepeats = 0;
            }
            return SendKeyFrameRequest();
        }

        /// <summary>
        /// Notes a packet received from the remote party, after SRTP authentication, for the loss feedback.
        /// </summary>
        private void RecordPacketForLossFeedback(RTPHeader header)
        {
            if (_nackRequester == null)
            {
                return;
            }

            bool requestKeyFrame = false;

            lock (_lossFeedbackLock)
            {
                var requester = _nackRequester;
                uint expectedSsrc = RemoteTrack?.Ssrc ?? 0;
                if (requester == null || IsClosed || (expectedSsrc != 0 && header.SyncSource != expectedSsrc))
                {
                    return;
                }

                if (header.SyncSource != _nackRequesterSsrc)
                {
                    // A new source, or the first: the sequence numbers start again.
                    requester.Reset();
                    _nackRequesterSsrc = header.SyncSource;
                    _awaitingKeyFrame = false;
                    _keyFrameRequestRepeats = 0;
                }

                var now = LossFeedbackNow;
                switch (requester.PacketReceived(header.SequenceNumber, now))
                {
                    case RtpNackRequester.ReceivedResult.Recovered:
                        ReceiveFeedbackMetrics.RecordRecovered();
                        break;

                    case RtpNackRequester.ReceivedResult.Discontinuity:
                        logger.LogDebug("{MediaType} stream from SSRC {Ssrc} lost more packets than can be asked for, at sequence number {SequenceNumber}.",
                            MediaType, header.SyncSource, header.SequenceNumber);
                        requestKeyFrame = NoteUnrepairableLossLocked();
                        break;
                }

                if (requester.MissingCount > 0)
                {
                    ArmNackTimerLocked();
                }
            }

            if (requestKeyFrame)
            {
                SendKeyFrameRequest();
            }
        }

        /// <summary>
        /// Notes a media packet delivered, in order, to the depacketiser: a key frame ends the wait for one, and while
        /// one is still awaited it's asked for again once the last request is old enough.
        /// </summary>
        private void NoteDeliveredMedia(RTPPacket packet, SDPAudioVideoMediaFormat format)
        {
            if (!_awaitingKeyFrame)
            {
                return;
            }

            bool requestKeyFrame = false;
            bool? isKeyFrame = IsKeyFrameStart(packet.GetPayloadBytes(), format);

            lock (_lossFeedbackLock)
            {
                if (!_awaitingKeyFrame)
                {
                    return;
                }

                if (isKeyFrame != false)
                {
                    // A key frame, or a codec whose key frames can't be told: either way nothing more to wait for.
                    _awaitingKeyFrame = false;
                    _keyFrameRequestRepeats = 0;
                }
                else if (_keyFrameRequestRepeats < MAX_KEY_FRAME_REQUEST_REPEATS && IsKeyFrameRequestDueLocked(LossFeedbackNow))
                {
                    _keyFrameRequestRepeats++;
                    requestKeyFrame = true;
                }
            }

            if (requestKeyFrame)
            {
                SendKeyFrameRequest();
            }
        }

        /// <summary>
        /// Notes video frames the receive buffer gave up, or delivered with media missing before them.
        /// </summary>
        private void OnReceivedMediaLost(int frames)
        {
            ReceiveFeedbackMetrics.RecordFramesLost(frames);

            bool requestKeyFrame;
            lock (_lossFeedbackLock)
            {
                if (IsClosed)
                {
                    return;
                }
                requestKeyFrame = NoteUnrepairableLossLocked();
            }

            if (requestKeyFrame)
            {
                SendKeyFrameRequest();
            }
        }

        /// <summary>
        /// Media was lost that can't be repaired: the decoder needs a key frame.
        /// </summary>
        /// <returns>True if one should be asked for now.</returns>
        private bool NoteUnrepairableLossLocked()
        {
            if (!_pliAgreed && !_firAgreed)
            {
                return false;
            }

            _awaitingKeyFrame = true;
            _keyFrameRequestRepeats = 0;
            return IsKeyFrameRequestDueLocked(LossFeedbackNow);
        }

        private bool IsKeyFrameRequestDueLocked(TimeSpan now)
        {
            var interval = FeedbackRoundTripTime + FeedbackRoundTripTime;
            if (interval < MinKeyFrameRequestInterval)
            {
                interval = MinKeyFrameRequestInterval;
            }
            return !_lastKeyFrameRequestAt.HasValue || now - _lastKeyFrameRequestAt.Value >= interval;
        }

        /// <summary>
        /// Sends a Picture Loss Indication, or a Full Intra Request if only that's agreed, unless one was sent too
        /// recently.
        /// </summary>
        private bool SendKeyFrameRequest()
        {
            RTCPFeedback request;

            lock (_lossFeedbackLock)
            {
                uint mediaSsrc = _nackRequesterSsrc != 0 ? _nackRequesterSsrc : RemoteTrack?.Ssrc ?? 0;
                var now = LossFeedbackNow;
                if (IsClosed || (!_pliAgreed && !_firAgreed) || mediaSsrc == 0 || RtcpSession == null || !IsKeyFrameRequestDueLocked(now))
                {
                    return false;
                }

                uint senderSsrc = RtcpSession.Ssrc;
                if (_pliAgreed)
                {
                    request = new RTCPFeedback(senderSsrc, mediaSsrc, PSFBFeedbackTypesEnum.PLI);
                }
                else
                {
                    // RFC 5104 section 4.3.1.2: each new request takes the next command sequence number.
                    request = RTCPFeedback.CreateFullIntraRequest(senderSsrc, mediaSsrc, ++_firSequenceNumber);
                }
                _lastKeyFrameRequestAt = now;
            }

            if (!SendLossFeedback(request))
            {
                return false;
            }

            ReceiveFeedbackMetrics.RecordKeyFrameRequest();
            logger.LogDebug("{MediaType} stream asked SSRC {Ssrc} for a key frame with a {Request}.", MediaType, request.MediaSSRC != 0 ? request.MediaSSRC : request.FeedbackSSRC,
                request.Header.PayloadFeedbackMessageType);
            return true;
        }

        private void OnNackTimer()
        {
            var due = new List<ushort>();
            int givenUp;
            bool requestKeyFrame = false;
            uint mediaSsrc;

            lock (_lossFeedbackLock)
            {
                _nackTimerArmed = false;
                var requester = _nackRequester;
                if (requester == null || IsClosed)
                {
                    return;
                }

                var requestInterval = FeedbackRoundTripTime + ResendInFlightMargin;
                givenUp = requester.TakeDue(LossFeedbackNow, requestInterval, NackReceiveWait, _nackAgreed, due);
                mediaSsrc = _nackRequesterSsrc;

                if (givenUp > 0 && _fecReceiveBuffer == null)
                {
                    // Without a receive buffer to say which frames were lost, a lost packet is a lost frame.
                    requestKeyFrame = NoteUnrepairableLossLocked();
                }

                if (requester.MissingCount > 0)
                {
                    ArmNackTimerLocked();
                }
            }

            if (givenUp > 0)
            {
                ReceiveFeedbackMetrics.RecordGivenUp(givenUp);
            }

            if (due.Count > 0 && RtcpSession is { } rtcpSession &&
                SendLossFeedback(RTCPFeedback.CreateGenericNack(rtcpSession.Ssrc, mediaSsrc, due)))
            {
                ReceiveFeedbackMetrics.RecordNack(due.Count);
            }

            if (requestKeyFrame)
            {
                SendKeyFrameRequest();
            }

            UpdateReceiveRepairWait();
        }

        /// <summary>
        /// Sends feedback in a compound RTCP packet, after a report and the SDES CNAME (RFC 4585 section 3.1).
        /// </summary>
        private bool SendLossFeedback(RTCPFeedback feedback)
        {
            var rtcpSession = RtcpSession;
            if (rtcpSession == null || IsClosed || !HasRtpChannel() || ControlDestinationEndPoint == null ||
                (RequiresSecureContext && !IsSecurityContextReady()))
            {
                return false;
            }

            try
            {
                var report = rtcpSession.GetRtcpReport();
                report.AddFeedback(feedback);
                SendRtcpReport(report);
                return true;
            }
            catch (Exception ex)
            {
                // Sending raises OnSendReport to the application, and this runs on the NACK timer's thread, where an
                // exception would end the process. As for the RTCP report timer's reports, it's logged.
                logger.LogError(ex, "Exception sending RTCP feedback on {MediaType} stream. {ErrorMessage}", MediaType, ex.Message);
                return false;
            }
        }

        private void ArmNackTimerLocked()
        {
            if (_nackTimerArmed || IsClosed)
            {
                return;
            }
            _nackTimer ??= _fecReceiveTimerFactory?.Invoke(OnNackTimer) ?? new RtpFecReceiveTimer(OnNackTimer);
            _nackTimerArmed = true;
            _nackTimer.Change(NackCheckInterval);
        }

        private void StopNackRequesterLocked()
        {
            _nackRequester = null;
            _nackRequesterSsrc = 0;
            _awaitingKeyFrame = false;
            _nackTimerArmed = false;
            _nackTimer?.Dispose();
            _nackTimer = null;
        }

        /// <summary>
        /// Stops the loss feedback for good, when the stream closes.
        /// </summary>
        private void StopLossFeedback()
        {
            lock (_lossFeedbackLock)
            {
                StopNackRequesterLocked();
            }
        }

        /// <summary>
        /// Raises <see cref="OnKeyFrameRequestedByIndex"/> for a Picture Loss Indication (RFC 4585 section 6.3.1) or
        /// Full Intra Request (RFC 5104 section 4.3.1) received for the media this stream sends. A Full Intra Request
        /// repeating the last one's command sequence number is the same request sent again, and is ignored
        /// (RFC 5104 section 4.3.1.2).
        /// </summary>
        internal void KeyFrameRequestReceived(RTCPFeedback feedback)
        {
            uint localSsrc = LocalTrack?.Ssrc ?? 0;
            if (localSsrc == 0 || feedback.Header.PacketType != RTCPReportTypesEnum.PSFB)
            {
                return;
            }

            if (feedback.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI)
            {
                if (feedback.MediaSSRC != localSsrc)
                {
                    return;
                }
            }
            else if (feedback.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR)
            {
                int entry = Array.IndexOf(feedback.FeedbackSSRCs ?? Array.Empty<uint>(), localSsrc);
                if (entry < 0 || entry >= feedback.FirSequenceNumbers.Length)
                {
                    return;
                }

                byte sequenceNumber = feedback.FirSequenceNumbers[entry];
                lock (_lastFirSequenceNumbers)
                {
                    if (_lastFirSequenceNumbers.TryGetValue(feedback.SenderSSRC, out var last) && last == sequenceNumber)
                    {
                        return;
                    }
                    if (_lastFirSequenceNumbers.Count >= MAX_FIR_SENDERS && !_lastFirSequenceNumbers.ContainsKey(feedback.SenderSSRC))
                    {
                        // More senders than a session has: forget them, at worst taking one repeated request as new.
                        _lastFirSequenceNumbers.Clear();
                    }
                    _lastFirSequenceNumbers[feedback.SenderSSRC] = sequenceNumber;
                }
            }
            else
            {
                return;
            }

            RetransmissionMetrics.RecordKeyFrameRequest();
            OnKeyFrameRequestedByIndex?.Invoke(Index, MediaType);
        }

        /// <summary>
        /// The round trip time to time feedback by: the one measured from reception reports, or
        /// <see cref="DefaultFeedbackRoundTripTime"/> until there is one.
        /// </summary>
        private TimeSpan FeedbackRoundTripTime
        {
            get
            {
                var roundTrip = RtcpSession?.RoundTripTime ?? TimeSpan.Zero;
                return roundTrip > TimeSpan.Zero ? roundTrip : DefaultFeedbackRoundTripTime;
            }
        }

        /// <summary>
        /// How long a video frame with packets missing is held for them to be sent again: three round trips, within
        /// <see cref="MinNackReceiveWait"/> and <see cref="MaxNackReceiveWait"/>.
        /// </summary>
        private TimeSpan NackReceiveWait
        {
            get
            {
                var wait = TimeSpan.FromTicks(FeedbackRoundTripTime.Ticks * 3);
                return wait < MinNackReceiveWait ? MinNackReceiveWait : wait > MaxNackReceiveWait ? MaxNackReceiveWait : wait;
            }
        }

        /// <summary>
        /// How long the receive buffer holds a video frame with packets missing: the application's
        /// <see cref="AddBuffer"/> timeout if it set one, otherwise long enough for ULPFEC and, if agreed, generic NACK
        /// to repair it.
        /// </summary>
        private TimeSpan ReceiveRepairWait
        {
            get
            {
                if (_explicitReceiveWait.HasValue)
                {
                    return _explicitReceiveWait.Value;
                }

                var wait = FecDecoder != null ? FecConfig.MaxReceiveRepairWait : TimeSpan.Zero;
                if (_nackAgreed && NackReceiveWait > wait)
                {
                    wait = NackReceiveWait;
                }
                return wait;
            }
        }

        private TimeSpan LossFeedbackNow => _fecReceiveClock != null
            ? TimeSpan.FromMilliseconds(_fecReceiveClock())
            : ResendClock.Elapsed;

        /// <summary>
        /// Moves the receive buffer's wait on as the round trip time changes.
        /// </summary>
        private void UpdateReceiveRepairWait()
        {
            var receiver = _fecReceiveBuffer;
            var wait = ReceiveRepairWait;
            if (receiver != null && Math.Abs((wait - _appliedReceiveWait).TotalMilliseconds) >= 10)
            {
                _appliedReceiveWait = wait;
                receiver.SetRepairWait(wait);
            }
        }

        /// <summary>
        /// Whether the media of a video packet starts a key frame. Null if the codec's key frames can't be told.
        /// </summary>
        internal static bool? IsKeyFrameStart(byte[] payload, SDPAudioVideoMediaFormat format)
        {
            if (payload == null || payload.Length == 0)
            {
                return false;
            }

            string codec = format.Name();

            if (codec.Equals("VP8", StringComparison.OrdinalIgnoreCase))
            {
                // RFC 7741 section 4.2: the payload descriptor, then in the first packet of partition 0 the VP8 payload
                // header, whose P bit is 0 for a key frame.
                bool start = (payload[0] & 0x10) != 0 && (payload[0] & 0x07) == 0;
                int index = 1;
                if ((payload[0] & 0x80) != 0)
                {
                    if (payload.Length < 2)
                    {
                        return false;
                    }
                    byte extension = payload[1];
                    index = 2;
                    if ((extension & 0x80) != 0)
                    {
                        index += payload.Length > index && (payload[index] & 0x80) != 0 ? 2 : 1;
                    }
                    if ((extension & 0x40) != 0)
                    {
                        index++;
                    }
                    if ((extension & 0x30) != 0)
                    {
                        index++;
                    }
                }
                return start && index < payload.Length && (payload[index] & 0x01) == 0;
            }

            if (format.IsH264)
            {
                // RFC 6184: an IDR slice or the sequence parameter set that leads one, alone, aggregated or the start
                // of a fragmented one.
                static bool IsH264KeyNal(int type) => type == 5 || type == 7;
                int nalType = payload[0] & 0x1f;
                if (nalType >= 1 && nalType <= 23)
                {
                    return IsH264KeyNal(nalType);
                }
                if (nalType == 24)
                {
                    for (int index = 1; index + 2 < payload.Length;)
                    {
                        int size = (payload[index] << 8) | payload[index + 1];
                        if (IsH264KeyNal(payload[index + 2] & 0x1f))
                        {
                            return true;
                        }
                        index += 2 + size;
                    }
                    return false;
                }
                if (nalType == 28 || nalType == 29)
                {
                    return payload.Length > 1 && (payload[1] & 0x80) != 0 && IsH264KeyNal(payload[1] & 0x1f);
                }
                return false;
            }

            if (format.isH265 && payload.Length >= 2)
            {
                // RFC 7798: an IRAP picture or the parameter sets that lead one.
                static bool IsH265KeyNal(int type) => (type >= 16 && type <= 21) || type == 32 || type == 33;
                int nalType = (payload[0] >> 1) & 0x3f;
                if (nalType < 48)
                {
                    return IsH265KeyNal(nalType);
                }
                if (nalType == 48)
                {
                    for (int index = 2; index + 2 < payload.Length;)
                    {
                        int size = (payload[index] << 8) | payload[index + 1];
                        if (IsH265KeyNal((payload[index + 2] >> 1) & 0x3f))
                        {
                            return true;
                        }
                        index += 2 + size;
                    }
                    return false;
                }
                if (nalType == 49)
                {
                    return payload.Length > 2 && (payload[2] & 0x80) != 0 && IsH265KeyNal(payload[2] & 0x3f);
                }
                return false;
            }

            if (codec.Equals("VP9", StringComparison.OrdinalIgnoreCase))
            {
                // RFC 9628 section 4.2: the start of a frame (B) that isn't inter-picture predicted (P).
                return (payload[0] & 0x08) != 0 && (payload[0] & 0x40) == 0;
            }

            if (codec.Equals("AV1", StringComparison.OrdinalIgnoreCase))
            {
                // AV1 RTP payload format section 4.4: N, the first packet of a coded video sequence, which a key frame
                // starts.
                return (payload[0] & 0x08) != 0;
            }

            return null;
        }
    }
}
