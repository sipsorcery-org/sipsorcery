//-----------------------------------------------------------------------------
// Filename: IceTranscript.cs
//
// Description: A transcript of the STUN and TURN messages an RtpIceChannel sends
// and receives in a test, for the ICE golden tests: who each went to or came from
// (a TURN or STUN server, a peer directly, or a peer through a relay), its type,
// the attributes that matter, and its transaction ID, renamed t1, t2... in order of
// first appearance so that a reused ID shows. Recorded on the wire, by the proxies
// in front of the servers and by the peers' sockets, not by the channel, so that
// moving the channel's code around doesn't move the recording with it.
//
// The expected transcripts are in Expected/, one per test. To write them from the
// current code (a new test, or a deliberate change), set
// SIPSORCERY_UPDATE_ICE_GOLDEN=1 and run the tests; then review the diff of
// Expected/ like any other change. Build again before running without it: the
// tests read the copies in the output folder.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 21 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace SIPSorcery.Net.UnitTests.Golden
{
    /// <summary>
    /// The STUN and TURN messages of a test, by phase and by who the channel exchanged them with, rendered
    /// so that the same run of the same code gives the same text.
    /// </summary>
    /// <remarks>
    /// What the timers decide isn't in it. Messages to different counterparts interleave differently from run
    /// to run, so each counterpart's are listed on their own, a transaction at a time: each request in the
    /// order it went, with its answer after it, wherever the answer came among the next requests. A request
    /// sent again with the same transaction ID, and an answer the same again, show once: how often depends on
    /// the timers, and the ID is what the standards are about. A new transaction shows each time. A
    /// transaction is told by its ID and its method, as the channel gives a request of another method the ID
    /// of an earlier one. A check for consent that goes in the phase its pair was nominated in is left out: the
    /// checks' timer may tick once more before it slows down for the connected pair.
    /// </remarks>
    internal sealed class IceTranscript
    {
        public const string UPDATE_ENVIRONMENT_VARIABLE = "SIPSORCERY_UPDATE_ICE_GOLDEN";

        private const string EXPECTED_FOLDER = "Expected";

        /// <summary>The name used for an end point the test hasn't named.</summary>
        private const string UNKNOWN = "?";

        /// <summary>One STUN message on the wire.</summary>
        internal sealed class Entry
        {
            public long Sequence { get; set; }
            public string Phase => In?.Name;

            /// <summary>The phase it was recorded in.</summary>
            internal PhaseInfo In { get; set; }

            /// <summary>The server, for a message between the channel and a server; else the peer.</summary>
            public string Counterpart { get; set; }

            /// <summary>The server that relayed it, or null if it went directly.</summary>
            public string Via { get; set; }

            /// <summary>True for a message between the channel and a server, not relayed.</summary>
            public bool ToServer { get; set; }

            /// <summary>True if the channel sent it, false if the channel received it.</summary>
            public bool FromChannel { get; set; }

            public STUNMessage Message { get; set; }

            /// <summary>How a relayed message was carried: SendIndication, DataIndication or ChannelData.</summary>
            public string Wrapper { get; set; }

            public string TransactionId => Encoding.ASCII.GetString(Message.Header.TransactionId);
            public STUNMessageTypesEnum Type => Message.Header.MessageType;
        }

        internal sealed class PhaseInfo
        {
            public string Name { get; set; }

            /// <summary>The counterparts shown, or null for all of them.</summary>
            public string[] Only { get; set; }
        }

        private readonly object _lock = new object();
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<PhaseInfo> _phases = new List<PhaseInfo>();
        private readonly Dictionary<string, string> _names = new Dictionary<string, string>();
        private readonly List<string> _order = new List<string>();
        private readonly HashSet<string> _servers = new HashSet<string>();
        private readonly HashSet<string> _relays = new HashSet<string>();
        private PhaseInfo _phase;
        private long _sequence;
        private bool _stopped;

        /// <summary>
        /// Names an end point: the messages to or from it are shown under the name, and an address attribute
        /// with it shows the name. A name given again for another end point is the same counterpart.
        /// </summary>
        public void Name(IPEndPoint endPoint, string name)
        {
            lock (_lock)
            {
                _names[Key(endPoint)] = name;
                AddToOrder(name);
            }
        }

        /// <summary>Names a STUN or TURN server, listed before the peers.</summary>
        public void NameServer(string name)
        {
            lock (_lock)
            {
                _servers.Add(name);
                AddToOrder(name);
            }
        }

        /// <summary>
        /// Names a relay address a server gave: messages a peer exchanges with it are relayed ones, which the
        /// server's proxy records, and not the peer.
        /// </summary>
        public void NameRelay(IPEndPoint endPoint, string name)
        {
            lock (_lock)
            {
                _names[Key(endPoint)] = name;
                _relays.Add(Key(endPoint));
            }
        }

        /// <summary>The name of an end point, or ? if it has none.</summary>
        public string NameOf(IPEndPoint endPoint)
        {
            if (endPoint == null)
            {
                return UNKNOWN;
            }

            lock (_lock)
            {
                return _names.TryGetValue(Key(endPoint), out var name) ? name : UNKNOWN;
            }
        }

        /// <summary>
        /// Starts a phase: what's recorded from now on is listed under it.
        /// </summary>
        /// <param name="name">The heading.</param>
        /// <param name="only">The counterparts to show, servers or peers, or none for all of them. The others
        /// are left out, as the connected pair's checks for consent are while the test waits for something
        /// else: they go on at times it doesn't choose.</param>
        public void Phase(string name, params string[] only)
        {
            lock (_lock)
            {
                _phase = new PhaseInfo { Name = name, Only = only != null && only.Length > 0 ? only : null };
                _phases.Add(_phase);
            }
        }

        /// <summary>Stops recording: what comes after the last phase isn't part of the transcript.</summary>
        public void Stop()
        {
            lock (_lock)
            {
                _stopped = true;
            }
        }

        /// <summary>Whether something recorded in the current phase matches.</summary>
        public bool Has(Func<Entry, bool> match)
        {
            lock (_lock)
            {
                return _entries.Any(x => x.In == _phase && match(x));
            }
        }

        /// <summary>Records a message between the channel and a server, not relayed.</summary>
        public void RecordServer(string server, bool fromChannel, STUNMessage message) =>
            Add(new Entry { Counterpart = server, ToServer = true, FromChannel = fromChannel, Message = message });

        /// <summary>Records a message relayed between the channel and a peer, as the server's proxy saw it.</summary>
        public void RecordRelayed(string server, IPEndPoint peer, bool fromChannel, STUNMessage message, string wrapper) =>
            Add(new Entry { Counterpart = NameOf(peer), Via = server, FromChannel = fromChannel, Message = message, Wrapper = wrapper });

        /// <summary>
        /// Records a message a peer's socket sent or received. One with a relay address is left to the server's
        /// proxy, which saw it on the channel's side.
        /// </summary>
        public void RecordPeer(string peer, bool sentByPeer, STUNMessage message, IPEndPoint remote)
        {
            lock (_lock)
            {
                if (_relays.Contains(Key(remote)))
                {
                    return;
                }
            }

            Add(new Entry { Counterpart = peer, FromChannel = !sentByPeer, Message = message });
        }

        private void Add(Entry entry)
        {
            lock (_lock)
            {
                if (_stopped || _phase == null)
                {
                    return;
                }

                entry.Sequence = ++_sequence;
                entry.In = _phase;
                _entries.Add(entry);
            }
        }

        /// <summary>
        /// The transcript: a heading, then each phase with the messages exchanged with each counterpart.
        /// </summary>
        public string Render(string title, string description)
        {
            List<Entry> entries;
            List<PhaseInfo> phases;
            lock (_lock)
            {
                entries = _entries.ToList();
                phases = _phases.ToList();
            }

            var transactionNames = new Dictionary<string, string>();
            var builder = new StringBuilder();
            builder.Append("# ").Append(title).Append('\n');
            builder.Append('\n').Append(description).Append('\n');

            foreach (var phase in phases)
            {
                builder.Append('\n').Append("## ").Append(phase.Name);
                if (phase.Only != null)
                {
                    builder.Append(" (only ").Append(string.Join(", ", phase.Only)).Append(')');
                }
                builder.Append('\n');

                var inPhase = entries.Where(x => x.In == phase && (phase.Only == null || phase.Only.Contains(x.Counterpart))).ToList();
                if (inPhase.Count == 0)
                {
                    builder.Append("(nothing)\n");
                    continue;
                }

                foreach (var flow in inPhase.GroupBy(FlowName).OrderBy(x => FlowOrder(x.First())))
                {
                    builder.Append('\n').Append(flow.Key).Append('\n');
                    var seen = new HashSet<string>();
                    var started = flow.GroupBy(Transaction).ToDictionary(x => x.Key, x => x.Min(y => y.Sequence));
                    long nominated = flow.Where(x => IsCheck(x) && Nominates(x)).Select(x => x.Sequence).DefaultIfEmpty(long.MaxValue).First();
                    var consent = new HashSet<string>(flow.Where(x => IsCheck(x) && !Nominates(x)).Select(Transaction).Where(x => started[x] > nominated));

                    foreach (var entry in flow.Where(x => !consent.Contains(Transaction(x))).OrderBy(x => started[Transaction(x)]).ThenBy(x => x.Sequence))
                    {
                        string attributes = Attributes(entry.Message);
                        string once = $"{entry.FromChannel}|{entry.TransactionId}|{entry.Type}|{attributes}|{entry.Wrapper}";
                        if (!seen.Add(once))
                        {
                            continue;
                        }

                        if (!transactionNames.TryGetValue(entry.TransactionId, out var transaction))
                        {
                            transaction = "t" + (transactionNames.Count + 1);
                            transactionNames.Add(entry.TransactionId, transaction);
                        }

                        builder.Append("  ").Append(entry.FromChannel ? "->" : "<-")
                            .Append(' ').Append(entry.Type)
                            .Append(' ').Append(transaction)
                            .Append(attributes);

                        if (entry.Wrapper != null)
                        {
                            builder.Append(" [").Append(entry.Wrapper).Append(']');
                        }

                        builder.Append('\n');
                    }
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// A transaction's ID and method: a request's, or the request's an answer is to. The method is the
        /// message type without its class bits (RFC 8489 Section 5).
        /// </summary>
        private static string Transaction(Entry entry) => $"{entry.TransactionId}|{(ushort)entry.Type & 0xFEEF:X4}";

        /// <summary>A connectivity check of the channel's, or its request to a STUN server.</summary>
        private static bool IsCheck(Entry entry) => entry.FromChannel && entry.Type == STUNMessageTypesEnum.BindingRequest;

        private static bool Nominates(Entry entry) =>
            entry.Message.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.UseCandidate);

        private static string FlowName(Entry entry) =>
            entry.Via == null ? entry.Counterpart : $"{entry.Counterpart} via {entry.Via}";

        /// <summary>Servers, then peers, in the order the test named them; a peer directly, then through each relay.</summary>
        private (int, int) FlowOrder(Entry entry)
        {
            lock (_lock)
            {
                int counterpart = _order.IndexOf(entry.Counterpart);
                int via = entry.Via == null ? -1 : _order.IndexOf(entry.Via);
                return (counterpart, via);
            }
        }

        /// <summary>The attributes that matter, in a fixed order, each with a leading space.</summary>
        private string Attributes(STUNMessage message)
        {
            var builder = new StringBuilder();

            foreach (var error in message.Attributes.OfType<STUNErrorCodeAttribute>())
            {
                builder.Append(" ERROR-CODE=").Append(error.ErrorCode);
            }

            var lifetime = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Lifetime);
            if (lifetime?.Value.Length >= 4)
            {
                builder.Append(" LIFETIME=").Append(BinaryPrimitives.ReadUInt32BigEndian(lifetime.Value.Span));
            }

            var transport = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.RequestedTransport);
            if (transport?.Value.Length >= 1)
            {
                builder.Append(" REQUESTED-TRANSPORT=").Append(transport.Value.Span[0] == 17 ? "UDP" : transport.Value.Span[0] == 6 ? "TCP" : transport.Value.Span[0].ToString());
            }

            var family = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.RequestedAddressFamily);
            if (family?.Value.Length >= 1)
            {
                builder.Append(" REQUESTED-ADDRESS-FAMILY=").Append(family.Value.Span[0] == 1 ? "IPv4" : family.Value.Span[0] == 2 ? "IPv6" : family.Value.Span[0].ToString());
            }

            var channel = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.ChannelNumber);
            if (channel?.Value.Length >= 2)
            {
                builder.Append(" CHANNEL-NUMBER=0x").Append(BinaryPrimitives.ReadUInt16BigEndian(channel.Value.Span).ToString("X4"));
            }

            AppendAddress(builder, message, STUNAttributeTypesEnum.XORPeerAddress, "XOR-PEER-ADDRESS");
            AppendAddress(builder, message, STUNAttributeTypesEnum.XORRelayedAddress, "XOR-RELAYED-ADDRESS");
            AppendAddress(builder, message, STUNAttributeTypesEnum.XORMappedAddress, "XOR-MAPPED-ADDRESS");

            if (message.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.IceControlling))
            {
                builder.Append(" ICE-CONTROLLING");
            }
            if (message.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.IceControlled))
            {
                builder.Append(" ICE-CONTROLLED");
            }
            if (message.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.UseCandidate))
            {
                builder.Append(" USE-CANDIDATE");
            }

            // Long-term credentials (RFC 8489 Section 9.2), as a request to a TURN server has them once it has
            // the server's nonce. The short-term ones of a connectivity check have no REALM.
            if (message.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.Realm) &&
                message.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.Username))
            {
                builder.Append(" credentials");
            }

            return builder.ToString();
        }

        private void AppendAddress(StringBuilder builder, STUNMessage message, STUNAttributeTypesEnum type, string label)
        {
            foreach (var address in message.Attributes.Where(x => x.AttributeType == type).OfType<STUNXORAddressAttribute>())
            {
                builder.Append(' ').Append(label).Append('=').Append(NameOf(address.GetIPEndPoint()));
            }
        }

        private void AddToOrder(string name)
        {
            if (!_order.Contains(name))
            {
                _order.Add(name);
            }
        }

        private static string Key(IPEndPoint endPoint)
        {
            var address = endPoint.Address.IsIPv4MappedToIPv6 ? endPoint.Address.MapToIPv4() : endPoint.Address;
            return $"{address}:{endPoint.Port}";
        }

        /// <summary>
        /// Checks a transcript against Expected/{name}.txt. With the update environment variable set, writes
        /// it there instead (in the source tree, beside this file).
        /// </summary>
        public static void AssertMatches(string name, string actual)
        {
            actual = actual.Replace("\r\n", "\n");

            if (Environment.GetEnvironmentVariable(UPDATE_ENVIRONMENT_VARIABLE) == "1")
            {
                var sourcePath = Path.Combine(GetSourceFolder(), EXPECTED_FOLDER, name + ".txt");
                Directory.CreateDirectory(Path.GetDirectoryName(sourcePath));
                File.WriteAllText(sourcePath, actual, new UTF8Encoding(false));
                return;
            }

            var path = Path.Combine(AppContext.BaseDirectory, "net", "ICE", "Golden", EXPECTED_FOLDER, name + ".txt");
            Assert.True(File.Exists(path),
                $"No expected transcript {path}. Set {UPDATE_ENVIRONMENT_VARIABLE}=1 to write it. This run gave:\n{actual}");

            var expected = File.ReadAllText(path).Replace("\r\n", "\n");
            Assert.Equal(expected, actual);
        }

        private static string GetSourceFolder([CallerFilePath] string thisFile = null)
            => Path.GetDirectoryName(thisFile);
    }
}
