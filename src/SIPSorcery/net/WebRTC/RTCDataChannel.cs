//-----------------------------------------------------------------------------
// Filename: RTCDataChannel.cs
//
// Description: Contains an implementation for a WebRTC data channel.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// Cam Newnham (camnewnham@gmail.com)
// George Hazboun (georgehazboun925@gmail.com)
//
// History:
// 13 Jul 2020	Aaron Clauson	Created.
// 22 Mar 2021  Aaron Clauson   Refactored for new SCTP implementation.
// 29 Mar 2022  Cam Newnham     Implemented RTCDataChannelInit
// 30 Nov 2026  George Hazboun  DCEP reliability parameter and ordered sends until ACK.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The assignments for SCTP payload protocol IDs used with
    /// WebRTC data channels.
    /// </summary>
    /// <remarks>
    /// See https://tools.ietf.org/html/rfc8831#section-8
    /// </remarks>
    public enum DataChannelPayloadProtocols : uint
    {
        WebRTC_DCEP = 50,           // Data Channel Establishment Protocol (DCEP).
        WebRTC_String = 51,
        WebRTC_Binary_Partial = 52, // Deprecated.
        WebRTC_Binary = 53,
        WebRTC_String_Partial = 54, // Deprecated.
        WebRTC_String_Empty = 56,
        WebRTC_Binary_Empty = 57
    }

    /// <summary>
    /// A WebRTC data channel is generic transport service
    /// that allows peers to exchange generic data in a peer
    /// to peer manner.
    /// </summary>
    public class RTCDataChannel : IRTCDataChannel
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<RTCDataChannel>();

        public string label { get; set; }

        public bool ordered { get; set; }

        public ushort? maxPacketLifeTime
        {
            get => _maxPacketLifeTime;
            set
            {
                _maxPacketLifeTime = value;
                _partialReliability = CreatePartialReliability();
            }
        }

        public ushort? maxRetransmits
        {
            get => _maxRetransmits;
            set
            {
                _maxRetransmits = value;
                _partialReliability = CreatePartialReliability();
            }
        }

        public string protocol { get; set; }

        public bool negotiated { get; set; }

        public ushort? id { get; set; }

        public RTCDataChannelState readyState { get; internal set; } = RTCDataChannelState.connecting;

        public ulong bufferedAmount => _transport?.RTCSctpAssociation?.SendBufferedAmount ?? 0;

        public ulong bufferedAmountLowThreshold { get; set; }
        public string binaryType { get; set; }

        //public long MaxMessageSize { get; set; }

        public string Error { get; private set; }

        public bool IsOpened { get; internal set; } = false;

        private RTCSctpTransport _transport;

        private ushort? _maxPacketLifeTime;
        private ushort? _maxRetransmits;

        /// <summary>
        /// Rebuilt whenever <see cref="maxRetransmits"/> or <see cref="maxPacketLifeTime"/> is set,
        /// so sends don't allocate a policy per message.
        /// </summary>
        private SctpPartialReliability _partialReliability = SctpPartialReliability.Reliable;

        /// <summary>
        /// Set once the DCEP ACK, or any other message, has been received on the channel. Until
        /// then user messages MUST be sent ordered (RFC8832 6).
        /// </summary>
        private volatile bool _hasReceivedFromPeer;

        /// <summary>
        /// Whether there's an SCTP association to send on. While one is taking the place of another, the remote peer
        /// having replaced its transport, an open channel stays open and what it sends is queued.
        /// </summary>
        private bool IsReadyToSend =>
            _transport.state == RTCSctpTransportState.Connected || (IsOpened && _transport.IsReestablishing);

        private readonly object _closeLock = new object();

        public event Action onopen;
        //public event Action onbufferedamountlow;
        public event Action<string> onerror;
        //public event Action onclosing;
        public event Action onclose;
        public event OnDataChannelMessageDelegate onmessage;

        public RTCDataChannel(RTCSctpTransport transport, RTCDataChannelInit init = null)
        {
            _transport = transport;

            if (init == null) {
                ordered = true;
                return;
            }
            ordered = init.ordered ?? true;
            maxPacketLifeTime = init.maxPacketLifeTime;
            maxRetransmits = init.maxRetransmits;
            protocol = init.protocol ?? "";
            negotiated = init.negotiated ?? false;
            id = init.id;
        }

        internal void GotAck()
        {
            logger.LogDebug("Data channel for label {label} now open.", label);
            _hasReceivedFromPeer = true;
            IsOpened = true;
            readyState = RTCDataChannelState.open;
            onopen?.Invoke();
        }

        /// <summary>
        /// Sets the error message is there was a problem creating the data channel.
        /// </summary>
        internal void SetError(string error)
        {
            Error = error;
            onerror?.Invoke(error);
        }

        public void close()
        {
            if (!SetClosed())
            {
                // W3C WebRTC section 6.2, close(): nothing to do once closed.
                return;
            }

            logger.LogDebug("Data channel with id {id} has been closed", id);
            onclose?.Invoke();
        }

        /// <summary>
        /// Announces the data channel as closed after its SCTP transport has closed (W3C WebRTC section 6.2.5): a
        /// channel that isn't already closed becomes closed, gets an error event if the transport closed with an
        /// error, and then a close event.
        /// </summary>
        /// <param name="error">The error the transport closed with, or null if it closed without one.</param>
        internal void AnnounceClosed(string error)
        {
            if (!SetClosed())
            {
                return;
            }

            logger.LogDebug("Data channel with id {id} closed with its SCTP transport{Error}.", id, error != null ? $", {error}" : string.Empty);

            if (error != null)
            {
                SetError(error);
            }

            onclose?.Invoke();
        }

        /// <summary>
        /// Moves the channel to the closed state.
        /// </summary>
        /// <returns>True if this call closed it, false if it was already closed.</returns>
        private bool SetClosed()
        {
            lock (_closeLock)
            {
                if (readyState == RTCDataChannelState.closed)
                {
                    return false;
                }

                IsOpened = false;
                readyState = RTCDataChannelState.closed;
                return true;
            }
        }

        /// <summary>
        /// Sends a string data payload on the data channel.
        /// </summary>
        /// <param name="message">The string message to send.</param>
        public void send(string message)
        {
            if (message != null && Encoding.UTF8.GetByteCount(message) > _transport.maxMessageSize)
            {
                throw new ApplicationException($"Data channel {label} was requested to send data of length {Encoding.UTF8.GetByteCount(message)} that exceeded the maximum allowed message size of {_transport.maxMessageSize}.");
            }
            else if (!IsReadyToSend)
            {
                logger.LogWarning("WebRTC data channel send failed due to SCTP transport in state {TransportState}.", _transport.state);
            }
            else
            {
                lock (this)
                {
                    if (string.IsNullOrEmpty(message))
                    {
                        SendUserMessage(DataChannelPayloadProtocols.WebRTC_String_Empty, new byte[] { 0x00 }, 0, 1);
                    }
                    else
                    {
                        var buffer = Encoding.UTF8.GetBytes(message);
                        SendUserMessage(DataChannelPayloadProtocols.WebRTC_String, buffer, 0, buffer.Length);
                    }
                }
            }
        }

        /// <summary>
        /// Sends a binary data payload on the data channel.
        /// </summary>
        /// <param name="data">The data to send.</param>
        /// <param name="offset">The offset in <paramref name="data"/> at which to begin sending. Defaults to 0.</param>
        /// <param name="count">The number of bytes to send. Defaults to -1, meaning all bytes from <paramref name="offset"/> to the end of the array.</param>
        public void send(byte[] data, int offset = 0, int count = -1)
        {
            int effectiveCount = count < 0 ? data.Length - offset : count;

            if (effectiveCount > _transport.maxMessageSize)
            {
                throw new ApplicationException($"Data channel {label} was requested to send data of length {effectiveCount} that exceeded the maximum allowed message size of {_transport.maxMessageSize}.");
            }
            else if (!IsReadyToSend)
            {
                logger.LogWarning("WebRTC data channel send failed due to SCTP transport in state {TransportState}.", _transport.state);
            }
            else
            {
                lock (this)
                {
                    if (effectiveCount == 0)
                    {
                        SendUserMessage(DataChannelPayloadProtocols.WebRTC_Binary_Empty, new byte[] { 0x00 }, 0, 1);
                    }
                    else
                    {
                        SendUserMessage(DataChannelPayloadProtocols.WebRTC_Binary, data, offset, effectiveCount);
                    }
                }
            }
        }

        /// <summary>
        /// Sends an OPEN Data Channel Establishment Protocol (DCEP) message
        /// to open a data channel on the remote peer for send/receive.
        /// </summary>
        internal void SendDcepOpen()
        {
            (var channelType, var reliability) = GetDcepChannelType();

            var dcepOpen = new DataChannelOpenMessage()
            {
                MessageType = (byte)DataChannelMessageTypes.OPEN,
                ChannelType = (byte)channelType,
                Reliability = reliability,
                Label = label,
                Protocol = protocol,
            };

            lock (this)
            {
                _transport.RTCSctpAssociation.SendData(id.GetValueOrDefault(),
                       (uint)DataChannelPayloadProtocols.WebRTC_DCEP,
                       dcepOpen.GetBytes());
            }
        }

        /// <summary>
        /// Sends an ACK response for a Data Channel Establishment Protocol (DCEP)
        /// control message.
        /// </summary>
        internal void SendDcepAck()
        {
            lock (this)
            {
                _transport.RTCSctpAssociation.SendData(id.GetValueOrDefault(),
                       (uint)DataChannelPayloadProtocols.WebRTC_DCEP,
                       new byte[] { (byte)DataChannelMessageTypes.ACK });
            }
        }

        /// <summary>
        /// Event handler for an SCTP data chunk being received for this data channel.
        /// </summary>
        internal void GotData(ushort streamID, ushort streamSeqNum, uint ppID, byte[] data)
        {
            //logger.LogTrace($"WebRTC data channel GotData stream ID {streamID}, stream seqnum {streamSeqNum}, ppid {ppID}, label {label}.");

            _hasReceivedFromPeer = true;

            // If the ppID is not recognised default to binary.
            DataChannelPayloadProtocols payloadType = DataChannelPayloadProtocols.WebRTC_Binary;

            if (Enum.IsDefined(typeof(DataChannelPayloadProtocols), ppID))
            {
                payloadType = (DataChannelPayloadProtocols)ppID;
            }

            onmessage?.Invoke(this, (DataChannelPayloadProtocols)ppID, data);
        }

        /// <summary>
        /// Records that the channel was opened by the peer, so its DCEP OPEN has already been
        /// received and messages can be sent with the channel's ordering (RFC8832 6).
        /// </summary>
        internal void GotDcepOpen()
        {
            _hasReceivedFromPeer = true;
        }

        /// <summary>
        /// Sends a user message with the channel's reliability. All messages are sent ordered until
        /// the peer has been heard from on the channel (RFC8832 6).
        /// </summary>
        private void SendUserMessage(DataChannelPayloadProtocols ppid, byte[] data, int offset, int count)
        {
            bool unordered = !ordered && _hasReceivedFromPeer;

            _transport.RTCSctpAssociation.SendData(id.GetValueOrDefault(),
                (uint)ppid,
                data,
                offset,
                count,
                unordered,
                _partialReliability);
        }

        /// <summary>
        /// Maps the W3C reliability attributes to an SCTP partial reliability policy.
        /// </summary>
        private SctpPartialReliability CreatePartialReliability()
        {
            if (maxRetransmits.HasValue)
            {
                return new SctpPartialReliability.LimitedRetransmissions(maxRetransmits.Value);
            }
            else if (maxPacketLifeTime.HasValue)
            {
                return new SctpPartialReliability.Timed(maxPacketLifeTime.Value);
            }
            else
            {
                return SctpPartialReliability.Reliable;
            }
        }

        /// <summary>
        /// Gets the DCEP OPEN channel type and reliability parameter for this channel (RFC8832 5.1).
        /// </summary>
        private (DataChannelTypes channelType, uint reliability) GetDcepChannelType()
        {
            switch (_partialReliability)
            {
                case SctpPartialReliability.LimitedRetransmissions limited:
                    return (ordered ? DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_REXMIT : DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_REXMIT_UNORDERED,
                        limited.MaxRetransmissions);
                case SctpPartialReliability.Timed timed:
                    return (ordered ? DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_TIMED : DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_TIMED_UNORDERED,
                        timed.LifetimeMilliseconds);
                case SctpPartialReliability.FullyReliable _:
                    // The reliability parameter MUST be 0 for reliable channels.
                    return (ordered ? DataChannelTypes.DATA_CHANNEL_RELIABLE : DataChannelTypes.DATA_CHANNEL_RELIABLE_UNORDERED, 0);
                default:
                    throw new InvalidOperationException("Unhandled SCTP partial reliability policy.");
            }
        }

        /// <summary>
        /// Gets the channel settings described by a DCEP OPEN message received from the peer.
        /// </summary>
        /// <param name="streamID">The stream the OPEN was received on.</param>
        /// <param name="channelType">The OPEN channel type.</param>
        /// <param name="reliability">The OPEN reliability parameter.</param>
        internal static RTCDataChannelInit GetInitFromDcepOpen(ushort streamID, DataChannelTypes channelType, uint reliability)
        {
            // The W3C attributes are 16 bit, user agents may clamp larger values.
            ushort clamped = (ushort)Math.Min(reliability, ushort.MaxValue);

            switch (channelType)
            {
                case DataChannelTypes.DATA_CHANNEL_RELIABLE:
                    return new RTCDataChannelInit { id = streamID, ordered = true };
                case DataChannelTypes.DATA_CHANNEL_RELIABLE_UNORDERED:
                    return new RTCDataChannelInit { id = streamID, ordered = false };
                case DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_REXMIT:
                    return new RTCDataChannelInit { id = streamID, ordered = true, maxRetransmits = clamped };
                case DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_REXMIT_UNORDERED:
                    return new RTCDataChannelInit { id = streamID, ordered = false, maxRetransmits = clamped };
                case DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_TIMED:
                    return new RTCDataChannelInit { id = streamID, ordered = true, maxPacketLifeTime = clamped };
                case DataChannelTypes.DATA_CHANNEL_PARTIAL_RELIABLE_TIMED_UNORDERED:
                    return new RTCDataChannelInit { id = streamID, ordered = false, maxPacketLifeTime = clamped };
                default:
                    throw new ArgumentOutOfRangeException(nameof(channelType), channelType, "Unknown DCEP channel type.");
            }
        }
    }
}
