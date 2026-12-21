//-----------------------------------------------------------------------------
// Filename: MediaStream.TransportWideCC.cs
//
// Description: Transport-wide congestion control for a stream
// (draft-holmer-rmcat-transport-wide-cc-extensions-01): the transport-wide
// sequence number on the RTP packets it sends, and the TWCC feedback about the
// ones it receives, which a sender such as a browser sets its bitrate from.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net
{
    public partial class MediaStream
    {
        /// <summary>
        /// How long after a packet arrives the feedback reporting it is sent, so packets arriving continuously are
        /// reported this often: libwebrtc's default.
        /// </summary>
        internal static readonly TimeSpan TransportFeedbackInterval = TimeSpan.FromMilliseconds(100);

        private readonly object _transportFeedbackLock = new object();
        private IRtpFecReceiveTimer _transportFeedbackTimer;
        private bool _transportFeedbackTimerArmed;

        /// <summary>
        /// The ID the transport-wide sequence number header extension was negotiated with, or 0.
        /// </summary>
        private volatile int _transportWideCCId;

        /// <summary>
        /// The state of a stream with no RTP channel, which has its own.
        /// </summary>
        private TransportWideCC _ownTransportWideCC;

        /// <summary>
        /// The transport-wide congestion control state of the stream's transport, shared with the streams bundled
        /// with it.
        /// </summary>
        internal TransportWideCC TransportWideCC =>
            rtpChannel?.TransportWideCC ?? LazyInitializer.EnsureInitialized(ref _ownTransportWideCC);

        /// <summary>
        /// The ID of the transport-wide sequence number header extension in the remote description's m= section
        /// for this stream, or 0 if it wasn't there.
        /// </summary>
        internal int RemoteTransportWideCCHeaderExtensionId
        {
            get
            {
                var extensions = RemoteTrack?.HeaderExtensions;
                if (extensions != null)
                {
                    foreach (var ext in extensions.Values)
                    {
                        if (ext is TransportWideCCExtension &&
                            string.Equals(ext.Uri, TransportWideCCExtension.RTP_HEADER_EXTENSION_URI, StringComparison.OrdinalIgnoreCase))
                        {
                            return ext.Id;
                        }
                    }
                }

                return 0;
            }
        }

        /// <summary>
        /// The ID the transport-wide sequence number header extension is negotiated with, or 0 if it isn't.
        /// </summary>
        internal int TransportWideCCHeaderExtensionId => _transportWideCCId;

        /// <summary>
        /// Starts or stops sending the transport-wide sequence number, and sending feedback about the packets that
        /// arrive with one, from the header extension in the remote description. Only for sessions whose own
        /// offers have the extension, and answers have it when the offer did.
        /// </summary>
        internal void UpdateTransportWideCCHeaderExtension()
        {
            _transportWideCCId = RemoteTransportWideCCHeaderExtensionId;
        }

        /// <summary>
        /// The ID a sent packet's transport-wide sequence number goes in: the one negotiated, otherwise the local
        /// track's own extension's, if the application gave it one. 0 for none.
        /// </summary>
        private int TransportWideCCSendId
        {
            get
            {
                int id = _transportWideCCId;
                if (id != 0)
                {
                    return id;
                }

                var extensions = LocalTrack?.HeaderExtensions;
                if (extensions != null)
                {
                    foreach (var ext in extensions.Values)
                    {
                        if (ext is TransportWideCCExtension && ext.Id >= 1 && ext.Id <= 14)
                        {
                            return ext.Id;
                        }
                    }
                }

                return 0;
            }
        }

        /// <summary>
        /// The one-byte header extension element with the next transport-wide sequence number, for a packet about
        /// to be sent, or null if the stream doesn't send it.
        /// </summary>
        private byte[] GetTransportWideCCElementToSend()
        {
            int id = TransportWideCCSendId;
            if (id == 0)
            {
                return null;
            }

            ushort sequenceNumber = TransportWideCC.NextSequenceNumber();
            var element = new byte[1 + TransportWideCCExtension.RTP_HEADER_EXTENSION_SIZE];
            element[0] = (byte)((id << 4) | (TransportWideCCExtension.RTP_HEADER_EXTENSION_SIZE - 1));
            BinaryPrimitives.WriteUInt16BigEndian(element.AsSpan(1), sequenceNumber);
            return element;
        }

        /// <summary>
        /// Records the arrival of a received packet that has a transport-wide sequence number, for the feedback.
        /// Only once it's passed SRTP authentication, so a forged packet isn't reported.
        /// </summary>
        /// <param name="header">The packet's header.</param>
        /// <param name="arrival">When the packet arrived, on <see cref="TransportWideCC.Now"/>.</param>
        private void RecordTransportWideCCArrival(RTPHeader header, TimeSpan arrival)
        {
            int id = _transportWideCCId;
            if (id == 0 || header.HeaderExtensionFlag == 0)
            {
                return;
            }

            foreach (var element in header.GetHeaderExtensions())
            {
                if (element.Id == id)
                {
                    if (element.Data?.Length == TransportWideCCExtension.RTP_HEADER_EXTENSION_SIZE &&
                        TransportWideCC.Feedback.Record(BinaryPrimitives.ReadUInt16BigEndian(element.Data), header.SyncSource, arrival))
                    {
                        lock (_transportFeedbackLock)
                        {
                            ArmTransportFeedbackTimerLocked();
                        }
                    }

                    return;
                }
            }
        }

        private void ArmTransportFeedbackTimerLocked()
        {
            if (_transportFeedbackTimerArmed || IsClosed)
            {
                return;
            }

            _transportFeedbackTimer ??= _fecReceiveTimerFactory?.Invoke(OnTransportFeedbackTimer) ?? new RtpFecReceiveTimer(OnTransportFeedbackTimer);
            _transportFeedbackTimerArmed = true;
            _transportFeedbackTimer.Change(TransportFeedbackInterval);
        }

        /// <summary>
        /// Sends the feedback about the packets that arrived since the last. The streams bundled on a transport share
        /// what it received, so the first of them to get here sends it all.
        /// </summary>
        private void OnTransportFeedbackTimer()
        {
            lock (_transportFeedbackLock)
            {
                _transportFeedbackTimerArmed = false;
            }

            var rtcpSession = RtcpSession;
            if (IsClosed || rtcpSession == null || !HasRtpChannel() || ControlDestinationEndPoint == null ||
                (RequiresSecureContext && !IsSecurityContextReady()))
            {
                return;
            }

            try
            {
                uint ssrc = rtcpSession.Ssrc;
                foreach (var feedback in TransportWideCC.Feedback.Build(ssrc))
                {
                    // A compound packet (RFC 3550 section 6.1, RFC 4585 section 3.1), since reduced size RTCP isn't
                    // negotiated: an empty receiver report, so the reception reports' intervals aren't moved, and
                    // the SDES CNAME.
                    var compound = new RTCPCompoundPacket(new RTCPReceiverReport(ssrc, null), new RTCPSDesReport(ssrc, rtcpSession.Cname))
                    {
                        TWCCFeedback = feedback
                    };

                    SendRtcpReport(compound.GetBytes());
                }
            }
            catch (Exception ex)
            {
                // This runs on the timer's thread, where an exception would end the process.
                logger.LogError(ex, "Exception sending RTCP TWCC feedback on {MediaType} stream. {ErrorMessage}", MediaType, ex.Message);
            }
        }

        /// <summary>
        /// Stops the feedback for good, when the stream closes.
        /// </summary>
        private void StopTransportFeedback()
        {
            lock (_transportFeedbackLock)
            {
                _transportFeedbackTimerArmed = false;
                _transportFeedbackTimer?.Dispose();
                _transportFeedbackTimer = null;
            }
        }
    }
}
