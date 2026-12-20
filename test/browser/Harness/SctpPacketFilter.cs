//-----------------------------------------------------------------------------
// Filename: SctpPacketFilter.cs
//
// Description: Sits between SIPSorcery's SCTP transport and its DTLS transport,
// where the SCTP packets are plain, to drop chosen data channel messages and
// count the FORWARD TSN chunks that cross.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026	Claude Code - Opus 5.5	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Org.BouncyCastle.Tls;
using SIPSorcery.Net;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// Wraps the DTLS transport under SIPSorcery's SCTP transport. Messages are numbered text
    /// (<see cref="Format"/>); the filter drops the first packet, in one direction, that carries
    /// any part of each message <see cref="DropMessage"/> picks. A retransmission of that message
    /// goes through, so a reliable channel recovers it and a channel that doesn't retransmit loses
    /// it. Every message with a chunk in a dropped packet is recorded: a sender may split messages
    /// across packets to fill them (Chrome does), so a dropped packet can also hold the end of the
    /// message before the chosen one. The FORWARD TSN chunks (RFC 3758 section 3.2) going each way
    /// are counted. The filter also records which incoming messages reached SIPSorcery's SCTP whole
    /// and which outgoing ones SIPSorcery gave up, so that a test can tell a message lost on the way
    /// from one SIPSorcery failed to deliver.
    /// </summary>
    /// <remarks>
    /// Only SIPSorcery's side can be filtered: dropping outgoing packets tests SIPSorcery's sender
    /// against the browser's receiver, and dropping incoming ones the browser's sender against
    /// SIPSorcery's receiver.
    /// </remarks>
    public sealed class SctpPacketFilter : DatagramTransport
    {
        /// <summary>The first chunk follows the SCTP common header (RFC 9260 section 3.1).</summary>
        private const int COMMON_HEADER_LENGTH = 12;

        /// <summary>A DATA chunk's user data follows its 16 byte header (RFC 9260 section 3.3.1).</summary>
        private const int DATA_HEADER_LENGTH = 16;

        private const byte CHUNK_DATA = 0;
        private const byte CHUNK_FORWARD_TSN = 192;
        private const byte CHUNK_I_FORWARD_TSN = 194;

        /// <summary>DATA chunk flags (RFC 9260 section 3.3.1): the first and last fragments of a message.</summary>
        private const byte FLAG_BEGINNING = 0x02;
        private const byte FLAG_ENDING = 0x01;

        /// <summary>The PPID of a WebRTC string message (RFC 8831 section 8).</summary>
        private const uint PPID_STRING = 51;

        private const int NUMBER_DIGITS = 5;

        private readonly DatagramTransport _inner;
        private readonly object _lock = new object();
        private readonly HashSet<int> _droppedOnce = new HashSet<int>();
        private readonly List<int> _droppedMessages = new List<int>();
        private readonly List<string> _dropLog = new List<string>();

        /// <summary>
        /// The message each TSN seen carries, for each direction. A message's fragments have consecutive TSNs
        /// (RFC 9260 section 6.9), so one that isn't the first belongs to the message of the TSN before it.
        /// </summary>
        private readonly Dictionary<uint, int> _outgoingTsns = new Dictionary<uint, int>();
        private readonly Dictionary<uint, int> _incomingTsns = new Dictionary<uint, int>();

        /// <summary>The flags of each incoming DATA chunk the filter let through to SIPSorcery's SCTP, by TSN.</summary>
        private readonly Dictionary<uint, byte> _passedIncoming = new Dictionary<uint, byte>();

        /// <summary>The TSN of each incoming message's first chunk.</summary>
        private readonly Dictionary<int, uint> _incomingFirst = new Dictionary<int, uint>();

        /// <summary>The TSN of each outgoing message's last chunk.</summary>
        private readonly Dictionary<int, uint> _outgoingLast = new Dictionary<int, uint>();

        /// <summary>The furthest new cumulative TSN in a FORWARD TSN SIPSorcery has sent.</summary>
        private uint? _forwardCumulativeOut;

        private int _receiving;
        private long _forwardTsnOut;
        private long _forwardTsnIn;
        private long _iForwardTsnIn;

        /// <summary>Whether to drop outgoing packets (SIPSorcery sending) or incoming ones (the browser sending).</summary>
        public bool DropOutgoing { get; }

        /// <summary>Picks the message numbers to drop. Null drops nothing.</summary>
        public Func<int, bool>? DropMessage { get; set; }

        /// <summary>True once the SCTP transport's receive loop is reading through the filter.</summary>
        public bool Receiving => Volatile.Read(ref _receiving) != 0;

        /// <summary>FORWARD TSN chunks SIPSorcery has sent.</summary>
        public long ForwardTsnOut => Interlocked.Read(ref _forwardTsnOut);

        /// <summary>FORWARD TSN chunks SIPSorcery has received.</summary>
        public long ForwardTsnIn => Interlocked.Read(ref _forwardTsnIn);

        /// <summary>I-FORWARD-TSN chunks (RFC 8260) received, which SIPSorcery doesn't negotiate: there should be none.</summary>
        public long IForwardTsnIn => Interlocked.Read(ref _iForwardTsnIn);

        /// <summary>The numbers of the messages with a chunk in the packets dropped so far, each once, in order.</summary>
        public IReadOnlyList<int> DroppedMessages
        {
            get
            {
                lock (_lock)
                {
                    return _droppedMessages.Distinct().OrderBy(n => n).ToArray();
                }
            }
        }

        /// <summary>The DATA chunks of each packet dropped: TSN, message number and which fragment.</summary>
        public IReadOnlyList<string> DropLog
        {
            get
            {
                lock (_lock)
                {
                    return _dropLog.ToArray();
                }
            }
        }

        /// <summary>
        /// Whether every chunk of an incoming message was handed up to SIPSorcery's SCTP: its first and each one
        /// after it, up to its last. One that wasn't was dropped by the filter or lost on the way.
        /// </summary>
        public bool ReachedSctpWhole(int number)
        {
            lock (_lock)
            {
                if (!_incomingFirst.TryGetValue(number, out uint tsn))
                {
                    return false;
                }

                for (int i = 0; i < 1024; i++, tsn++)
                {
                    if (!_passedIncoming.TryGetValue(tsn, out byte flags))
                    {
                        return false;
                    }
                    if ((flags & FLAG_ENDING) != 0)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// Whether SIPSorcery gave up an outgoing message: a FORWARD TSN it sent took the peer's cumulative TSN past
        /// the message's last chunk (RFC 3758 section 3.5).
        /// </summary>
        public bool GivenUpBySipsorcery(int number)
        {
            lock (_lock)
            {
                return _outgoingLast.TryGetValue(number, out uint last) && _forwardCumulativeOut is uint forward && AtOrBefore(last, forward);
            }
        }

        /// <summary>TSN comparison in serial number arithmetic (RFC 1982), as TSNs wrap.</summary>
        private static bool AtOrBefore(uint tsn, uint other) => (int)unchecked(tsn - other) <= 0;

        private SctpPacketFilter(DatagramTransport inner, bool dropOutgoing)
        {
            _inner = inner;
            DropOutgoing = dropOutgoing;
        }

        /// <summary>
        /// Puts a filter under the peer connection's SCTP transport, which must have started. The
        /// transport's receive loop picks it up on its next read, within a second: wait for
        /// <see cref="Receiving"/> before relying on incoming packets going through it.
        /// </summary>
        public static SctpPacketFilter Install(RTCPeerConnection pc, bool dropOutgoing)
        {
            var sctp = pc.sctp ?? throw new InvalidOperationException("The peer connection has no SCTP transport.");
            var inner = sctp.transport ?? throw new InvalidOperationException("The SCTP transport hasn't started.");
            var filter = new SctpPacketFilter(inner, dropOutgoing);
            typeof(RTCSctpTransport).GetProperty(nameof(RTCSctpTransport.transport))!.SetValue(sctp, filter);
            return filter;
        }

        /// <summary>A numbered message: "m" and the number in five digits, padded with dots to <paramref name="size"/> characters.</summary>
        public static string Format(int number, int size) =>
            ("m" + number.ToString("D" + NUMBER_DIGITS)).PadRight(size, '.');

        /// <summary>The number of a message made by <see cref="Format"/>, or null for any other message.</summary>
        public static int? Parse(string message) =>
            message.Length > NUMBER_DIGITS && message[0] == 'm' && int.TryParse(message.AsSpan(1, NUMBER_DIGITS), out int number) ? number : null;

        private static uint ReadUInt32(ReadOnlySpan<byte> buffer, int offset) =>
            (uint)((buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3]);

        /// <summary>
        /// Looks at the chunks of an SCTP packet: counts FORWARD TSNs, notes which message each DATA
        /// chunk carries and, in the filtered direction, decides whether to drop the packet. Returns
        /// true to drop it.
        /// </summary>
        private bool Inspect(ReadOnlySpan<byte> packet, bool outgoing)
        {
            lock (_lock)
            {
                var tsns = outgoing ? _outgoingTsns : _incomingTsns;
                var chunks = new List<(uint Tsn, int Number, byte Flags)>();
                var data = new List<(uint Tsn, byte Flags)>();
                int offset = COMMON_HEADER_LENGTH;

                while (offset + 4 <= packet.Length)
                {
                    byte type = packet[offset];
                    int length = (packet[offset + 2] << 8) | packet[offset + 3];
                    if (length < 4 || offset + length > packet.Length)
                    {
                        break;
                    }

                    if (type == CHUNK_FORWARD_TSN && outgoing)
                    {
                        Interlocked.Increment(ref _forwardTsnOut);
                        if (length >= 8)
                        {
                            uint cumulative = ReadUInt32(packet, offset + 4);
                            if (_forwardCumulativeOut is not uint forward || AtOrBefore(forward, cumulative))
                            {
                                _forwardCumulativeOut = cumulative;
                            }
                        }
                    }
                    else if (type == CHUNK_FORWARD_TSN)
                    {
                        Interlocked.Increment(ref _forwardTsnIn);
                    }
                    else if (type == CHUNK_I_FORWARD_TSN && !outgoing)
                    {
                        Interlocked.Increment(ref _iForwardTsnIn);
                    }
                    else if (type == CHUNK_DATA && length > DATA_HEADER_LENGTH)
                    {
                        byte flags = packet[offset + 1];
                        uint tsn = ReadUInt32(packet, offset + 4);
                        int? number = null;

                        if ((flags & FLAG_BEGINNING) != 0)
                        {
                            if (ReadUInt32(packet, offset + 12) == PPID_STRING)
                            {
                                int prefix = Math.Min(length - DATA_HEADER_LENGTH, 1 + NUMBER_DIGITS);
                                number = Parse(Encoding.ASCII.GetString(packet.Slice(offset + DATA_HEADER_LENGTH, prefix)));
                            }
                        }
                        else if (tsns.TryGetValue(tsn - 1, out int previous))
                        {
                            number = previous;
                        }

                        data.Add((tsn, flags));
                        if (number is int n)
                        {
                            tsns[tsn] = n;
                            chunks.Add((tsn, n, flags));
                            if (!outgoing && (flags & FLAG_BEGINNING) != 0)
                            {
                                _incomingFirst.TryAdd(n, tsn);
                            }
                            if (outgoing && (flags & FLAG_ENDING) != 0)
                            {
                                _outgoingLast[n] = tsn;
                            }
                        }
                    }

                    // Chunks are padded to a multiple of four bytes (RFC 9260 section 3.2).
                    offset += (length + 3) & ~3;
                }

                // Only the first packet with any part of a chosen message is dropped: a retransmission goes
                // through. Every chosen message in the packet is marked, hence |= rather than ||.
                bool drop = false;
                var dropMessage = DropMessage;
                if (outgoing == DropOutgoing && dropMessage != null)
                {
                    foreach (int number in chunks.Select(c => c.Number).Where(dropMessage))
                    {
                        drop |= _droppedOnce.Add(number);
                    }
                }

                if (!outgoing && !drop)
                {
                    foreach (var chunk in data)
                    {
                        _passedIncoming[chunk.Tsn] = chunk.Flags;
                    }
                }

                if (drop)
                {
                    _droppedMessages.AddRange(chunks.Select(c => c.Number));
                    _dropLog.Add(string.Join(", ", chunks.Select(c =>
                        $"TSN {c.Tsn} m{c.Number}" + ((c.Flags & (FLAG_BEGINNING | FLAG_ENDING)) switch
                        {
                            FLAG_BEGINNING | FLAG_ENDING => "",
                            FLAG_BEGINNING => " first part",
                            FLAG_ENDING => " last part",
                            _ => " middle part"
                        }))));
                }
                return drop;
            }
        }

        public int GetReceiveLimit() => _inner.GetReceiveLimit();

        public int GetSendLimit() => _inner.GetSendLimit();

        public int Receive(byte[] buf, int off, int len, int waitMillis)
        {
            Volatile.Write(ref _receiving, 1);
            while (true)
            {
                int length = _inner.Receive(buf, off, len, waitMillis);
                if (length <= 0 || !Inspect(buf.AsSpan(off, length), outgoing: false))
                {
                    return length;
                }
            }
        }

        public int Receive(Span<byte> buffer, int waitMillis)
        {
            Volatile.Write(ref _receiving, 1);
            while (true)
            {
                int length = _inner.Receive(buffer, waitMillis);
                if (length <= 0 || !Inspect(buffer.Slice(0, length), outgoing: false))
                {
                    return length;
                }
            }
        }

        public void Send(byte[] buf, int off, int len)
        {
            if (!Inspect(buf.AsSpan(off, len), outgoing: true))
            {
                _inner.Send(buf, off, len);
            }
        }

        public void Send(ReadOnlySpan<byte> buffer)
        {
            if (!Inspect(buffer, outgoing: true))
            {
                _inner.Send(buffer);
            }
        }

        public void Close() => _inner.Close();
    }
}
