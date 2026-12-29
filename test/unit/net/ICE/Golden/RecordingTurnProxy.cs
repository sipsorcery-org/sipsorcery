//-----------------------------------------------------------------------------
// Filename: RecordingTurnProxy.cs
//
// Description: A proxy between an RtpIceChannel and a STUN or TURN server, over
// UDP, TCP or TLS, for the ICE golden tests. It records every STUN message that
// passes, unwrapping what's relayed (Send and Data indications, ChannelData) to
// the message inside, and can lose a request or hold back an answer as the test
// says. Over TLS it's the end the channel's TLS session ends at, so the server
// behind it, which has no TLS, is reached over TCP.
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SIPSorcery.Net.UnitTests.Golden
{
    /// <summary>
    /// Records the messages between the channel and a server, and passes them on. The network it makes is
    /// tidier than a real one in one way: each transaction gets one answer. A request the channel sends
    /// again after the server has answered it is recorded and not passed on, as if lost, and a second
    /// answer to a transaction is dropped, since how many there are depends on the timers (and the second
    /// answer to an Allocate is a 437). A transaction is told by its ID and its method, as the channel
    /// gives a request of another method the ID of an earlier one, and the server answers it.
    /// </summary>
    internal sealed class RecordingTurnProxy : IDisposable
    {
        public enum Transport { Udp, Tcp, Tls }

        private readonly IceTranscript _transcript;
        private readonly Transport _transport;
        private readonly IPEndPoint _server;
        private readonly X509Certificate2 _certificate;
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, bool> _answered = new ConcurrentDictionary<string, bool>();
        private readonly ConcurrentDictionary<ushort, IPEndPoint> _channels = new ConcurrentDictionary<ushort, IPEndPoint>();
        private readonly List<byte[]> _held = new List<byte[]>();
        private readonly TaskCompletionSource<bool> _dropped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _holding = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _holdLock = new object();
        private bool _released;

        // UDP.
        private UdpClient _udpChannelSide;
        private UdpClient _udpServerSide;
        private volatile IPEndPoint _channel;

        // TCP and TLS.
        private TcpListener _listener;
        private TcpClient _tcpChannelSide;
        private TcpClient _tcpServerSide;
        private Stream _channelStream;
        private Stream _serverStream;
        private readonly SemaphoreSlim _toChannel = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _toServer = new SemaphoreSlim(1, 1);

        /// <summary>The server's name in the transcript.</summary>
        public string Name { get; }

        /// <summary>The port the channel is given for the server.</summary>
        public int Port { get; }

        /// <summary>
        /// Requests from the channel to lose: recorded, and not passed on. Each is asked once, for the first
        /// time a transaction is seen.
        /// </summary>
        public Func<STUNMessage, bool> Drop { get; set; } = _ => false;

        /// <summary>
        /// Whether a request sent again with the transaction ID of one that <see cref="Drop"/> lost is lost
        /// too, as for a server that never answers.
        /// </summary>
        public bool DropRetransmissions { get; set; } = true;

        /// <summary>Answers from the server to hold back until <see cref="Release"/>, unrecorded until then.</summary>
        public Func<STUNMessage, bool> Hold { get; set; } = _ => false;

        /// <summary>Completes when a request has been lost by <see cref="Drop"/>.</summary>
        public Task Dropped => _dropped.Task;

        /// <summary>Completes when an answer is being held by <see cref="Hold"/>.</summary>
        public Task Holding => _holding.Task;

        public RecordingTurnProxy(IceTranscript transcript, string name, Transport transport, IPEndPoint server, X509Certificate2 certificate = null)
        {
            _transcript = transcript;
            _transport = transport;
            _server = server;
            _certificate = certificate;
            Name = name;
            transcript.NameServer(name);

            if (transport == Transport.Udp)
            {
                _udpChannelSide = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                _udpServerSide = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)_udpChannelSide.Client.LocalEndPoint).Port;

                // The server takes the proxy for the channel, and says so in a mapped address.
                transcript.Name((IPEndPoint)_udpServerSide.Client.LocalEndPoint, "channel");

                _ = Task.Run(UdpFromChannel);
                _ = Task.Run(UdpFromServer);
            }
            else
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptChannel);
            }
        }

        /// <summary>Passes on the answers held back, and every answer after them.</summary>
        public void Release()
        {
            List<byte[]> held;
            lock (_holdLock)
            {
                _released = true;
                held = _held.ToList();
                _held.Clear();
            }

            foreach (var packet in held)
            {
                Record(false, packet);
                _ = SendToChannel(packet);
            }
        }

        private async Task UdpFromChannel()
        {
            while (!_cancel.IsCancellationRequested)
            {
                UdpReceiveResult received;
                try
                {
                    received = await _udpChannelSide.ReceiveAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { continue; }

                _channel = received.RemoteEndPoint;
                if (FromChannel(received.Buffer))
                {
                    try { _udpServerSide.Send(received.Buffer, received.Buffer.Length, _server); }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException) { }
                }
            }
        }

        private async Task UdpFromServer()
        {
            while (!_cancel.IsCancellationRequested)
            {
                UdpReceiveResult received;
                try
                {
                    received = await _udpServerSide.ReceiveAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { continue; }

                if (FromServer(received.Buffer))
                {
                    await SendToChannel(received.Buffer).ConfigureAwait(false);
                }
            }
        }

        private async Task AcceptChannel()
        {
            try
            {
                _tcpChannelSide = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                _tcpServerSide = new TcpClient(AddressFamily.InterNetwork);
                await _tcpServerSide.ConnectAsync(_server.Address, _server.Port).ConfigureAwait(false);
                _transcript.Name((IPEndPoint)_tcpServerSide.Client.LocalEndPoint, "channel");

                _serverStream = _tcpServerSide.GetStream();
                Stream channelStream = _tcpChannelSide.GetStream();

                if (_transport == Transport.Tls)
                {
                    var tls = new SslStream(channelStream, false);
                    await tls.AuthenticateAsServerAsync(_certificate, false, System.Security.Authentication.SslProtocols.None, false).ConfigureAwait(false);
                    channelStream = tls;
                }

                _channelStream = channelStream;

                _ = Task.Run(() => Pump(_channelStream, true));
                _ = Task.Run(() => Pump(_serverStream, false));
            }
            catch (Exception) when (_cancel.IsCancellationRequested)
            {
            }
        }

        /// <summary>Reads framed messages, STUN or ChannelData, from one side and passes them on.</summary>
        private async Task Pump(Stream from, bool fromChannel)
        {
            var header = new byte[4];
            try
            {
                while (!_cancel.IsCancellationRequested)
                {
                    if (!await ReadExactly(from, header, 0, 4).ConfigureAwait(false))
                    {
                        return;
                    }

                    int length = (header[2] << 8) | header[3];
                    int total;
                    if (TurnChannelData.IsChannelData(header[0]))
                    {
                        // Padded to a multiple of 4 over TCP (RFC 8656 Section 12.5).
                        total = TurnChannelData.HEADER_LENGTH + length + TurnChannelData.GetPadding(length);
                    }
                    else
                    {
                        total = STUNHeader.STUN_HEADER_LENGTH + length;
                    }

                    var frame = new byte[total];
                    Buffer.BlockCopy(header, 0, frame, 0, 4);
                    if (!await ReadExactly(from, frame, 4, total - 4).ConfigureAwait(false))
                    {
                        return;
                    }

                    if (fromChannel)
                    {
                        if (FromChannel(frame))
                        {
                            await Write(_serverStream, _toServer, frame).ConfigureAwait(false);
                        }
                    }
                    else if (FromServer(frame))
                    {
                        await SendToChannel(frame).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception)
            {
                // The connection closed, or the proxy did.
            }
        }

        private static async Task<bool> ReadExactly(Stream stream, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int read = await stream.ReadAsync(buffer, offset, count).ConfigureAwait(false);
                if (read == 0)
                {
                    return false;
                }
                offset += read;
                count -= read;
            }
            return true;
        }

        private static async Task Write(Stream stream, SemaphoreSlim gate, byte[] frame)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Closed.
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task SendToChannel(byte[] packet)
        {
            if (_transport == Transport.Udp)
            {
                try { _udpChannelSide.Send(packet, packet.Length, _channel); }
                catch (ObjectDisposedException) { }
                catch (SocketException) { }
            }
            else
            {
                await Write(_channelStream, _toChannel, packet).ConfigureAwait(false);
            }
        }

        /// <summary>Records a packet from the channel, and says whether to pass it on.</summary>
        private bool FromChannel(byte[] packet)
        {
            var message = Parse(packet);
            if (message == null || IsRelayed(packet, message))
            {
                Record(true, packet);
                return true;
            }

            if (message.Header.MessageType == STUNMessageTypesEnum.ChannelBind)
            {
                var channel = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.ChannelNumber);
                var peer = message.Attributes.OfType<STUNXORAddressAttribute>().FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.XORPeerAddress);
                if (channel?.Value.Length >= 2 && peer != null)
                {
                    _channels[(ushort)((channel.Value.Span[0] << 8) | channel.Value.Span[1])] = peer.GetIPEndPoint();
                }
            }

            _transcript.RecordServer(Name, true, message);

            string transactionId = Transaction(message);
            if (_answered.ContainsKey(transactionId))
            {
                // A request sent again after its answer, which crossed it.
                return false;
            }

            if (_firstSeen.TryAdd(transactionId, true) && Drop(message))
            {
                if (DropRetransmissions)
                {
                    _lost.TryAdd(transactionId, true);
                }
                _dropped.TrySetResult(true);
                return false;
            }

            return !_lost.ContainsKey(transactionId);
        }

        private readonly ConcurrentDictionary<string, bool> _firstSeen = new ConcurrentDictionary<string, bool>();
        private readonly ConcurrentDictionary<string, bool> _lost = new ConcurrentDictionary<string, bool>();

        /// <summary>Records a packet from the server, and says whether to pass it on now.</summary>
        private bool FromServer(byte[] packet)
        {
            var message = Parse(packet);
            if (message == null || IsRelayed(packet, message))
            {
                Record(false, packet);
                return true;
            }

            string transactionId = Transaction(message);
            if (!_answered.TryAdd(transactionId, true))
            {
                // A second answer, to a request sent again.
                return false;
            }

            if (message.Header.MessageType == STUNMessageTypesEnum.AllocateSuccessResponse)
            {
                var relay = message.Attributes.OfType<STUNXORAddressAttribute>().FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.XORRelayedAddress);
                if (relay != null)
                {
                    _transcript.NameRelay(relay.GetIPEndPoint(), Name + ".relay");
                }
            }

            lock (_holdLock)
            {
                if (!_released && Hold(message))
                {
                    _held.Add(packet);
                    _holding.TrySetResult(true);
                    return false;
                }
            }

            _transcript.RecordServer(Name, false, message);
            return true;
        }

        /// <summary>Records a packet: a message for the server, or one relayed to or from a peer.</summary>
        private void Record(bool fromChannel, byte[] packet)
        {
            if (TurnChannelData.IsChannelData(packet[0]))
            {
                if (TurnChannelData.TryParse(packet, out var channelNumber, out var data) && IsStun(data) &&
                    _channels.TryGetValue(channelNumber, out var peer))
                {
                    var inner = STUNMessage.ParseSTUNMessage(data, data.Length);
                    if (inner != null)
                    {
                        _transcript.RecordRelayed(Name, peer, fromChannel, inner, "ChannelData");
                    }
                }
                return;
            }

            var message = Parse(packet);
            if (message == null)
            {
                return;
            }

            var type = message.Header.MessageType;
            if (type == STUNMessageTypesEnum.SendIndication || type == STUNMessageTypesEnum.DataIndication)
            {
                var peer = message.Attributes.OfType<STUNXORAddressAttribute>().FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.XORPeerAddress);
                var data = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Data);
                var dataBytes = data?.Value.ToArray();
                if (peer != null && IsStun(dataBytes))
                {
                    var inner = STUNMessage.ParseSTUNMessage(dataBytes, dataBytes.Length);
                    if (inner != null)
                    {
                        _transcript.RecordRelayed(Name, peer.GetIPEndPoint(), fromChannel, inner, type.ToString());
                    }
                }
                return;
            }

            _transcript.RecordServer(Name, fromChannel, message);
        }

        /// <summary>
        /// A transaction's ID and method: a request's, or the request's an answer is to. The method is the
        /// message type without its class bits (RFC 8489 Section 5).
        /// </summary>
        private static string Transaction(STUNMessage message) =>
            $"{Encoding.ASCII.GetString(message.Header.TransactionId)}|{(ushort)message.Header.MessageType & 0xFEEF:X4}";

        private static bool IsRelayed(byte[] packet, STUNMessage message) =>
            TurnChannelData.IsChannelData(packet[0]) ||
            message.Header.MessageType == STUNMessageTypesEnum.SendIndication ||
            message.Header.MessageType == STUNMessageTypesEnum.DataIndication;

        /// <summary>The STUN message in a packet, or null for ChannelData or anything that isn't STUN.</summary>
        private static STUNMessage Parse(byte[] packet)
        {
            if (packet == null || packet.Length < STUNHeader.STUN_HEADER_LENGTH || TurnChannelData.IsChannelData(packet[0]))
            {
                return null;
            }

            return IsStun(packet) ? STUNMessage.ParseSTUNMessage(packet, packet.Length) : null;
        }

        /// <summary>STUN messages begin with two zero bits (RFC 8489 Section 5), which tells them from media.</summary>
        private static bool IsStun(byte[] data) => data != null && data.Length >= STUNHeader.STUN_HEADER_LENGTH && data[0] <= 0x03;

        public void Dispose()
        {
            _cancel.Cancel();
            try { _udpChannelSide?.Dispose(); } catch { }
            try { _udpServerSide?.Dispose(); } catch { }
            try { _listener?.Stop(); } catch { }
            try { _channelStream?.Dispose(); } catch { }
            try { _tcpChannelSide?.Dispose(); } catch { }
            try { _tcpServerSide?.Dispose(); } catch { }
        }
    }
}
