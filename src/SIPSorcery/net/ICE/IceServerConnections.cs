//-----------------------------------------------------------------------------
// Filename: IceServerConnections.cs
//
// Description: The TCP and TLS connections of an RTP ICE channel to its STUN and
// TURN servers.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 28 Dec 2026  Aaron Clauson   Created, from RtpIceChannel.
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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

/// <summary>
/// An RTP ICE channel's connections to the STUN and TURN servers it reaches over TCP or TLS, one for
/// each server's URI: its socket, what reads from it (an <see cref="IceTcpReceiver"/>, or a read loop on
/// a TLS stream), and the <see cref="TurnTcpSendQueue"/> that writes to it.
/// </summary>
/// <remarks>
/// The sockets are made with the channel, and connected, with the TLS handshake, on the first send to
/// the server, on the thread that sends. What's received is passed on to the channel a message at a time.
/// </remarks>
internal sealed class IceServerConnections
{
    private static readonly ILogger logger = LogFactory.CreateLogger<IceServerConnections>();

    /// <summary>
    /// The most RTP, in bytes, waiting to go to a TURN server over TCP or TLS, however recent.
    /// <see cref="RtpIceChannel.TURN_TCP_MAX_MEDIA_DELAY"/> is the limit that normally applies; this one stops a
    /// burst from taking unbounded memory.
    /// </summary>
    private const int TURN_TCP_MAX_MEDIA_BYTES = 256 * 1024;

    // Tracks one SslStream per TURNS/STUNS server URI so subsequent sends reuse the TLS session.
    private readonly ConcurrentDictionary<STUNUri, SslStream> _tlsStreams = new ConcurrentDictionary<STUNUri, SslStream>();

    // Per-URI write gate. SslStream.Write is NOT thread-safe and throws
    // "another write operation is pending" if two threads (e.g. ICE
    // connectivity checks + TURN permission refreshes + framed SCTP data)
    // race. We also use this to make the lazy handshake atomic.
    private readonly ConcurrentDictionary<STUNUri, SemaphoreSlim> _tlsWriteLocks = new ConcurrentDictionary<STUNUri, SemaphoreSlim>();

    // The application's check of a TURNS/STUNS server's certificate, or null for the default one,
    // IsIceServerCertificateValid.
    private readonly RemoteCertificateValidationCallback _certificateValidation;

    // Given each message received. A message from a TLS connection has no receiver.
    private readonly PacketReceivedDelegate _onPacketReceived;

    // Whether the channel has closed.
    private readonly Func<bool> _isClosed;

    private bool _receiversStarted;

    /// <summary>
    /// The send side of each TCP or TLS connection to a TURN or STUN server, made on the first send.
    /// Guarded by itself.
    /// </summary>
    private readonly Dictionary<STUNUri, TurnTcpSendQueue> _tcpSendQueues = new Dictionary<STUNUri, TurnTcpSendQueue>();

    /// <summary>
    /// The socket for each server reached over TCP or TLS.
    /// </summary>
    public Dictionary<STUNUri, Socket> Sockets { get; } = new Dictionary<STUNUri, Socket>();

    /// <summary>
    /// The receiver for each server reached over TCP, once <see cref="StartReceivers"/> has been called. A
    /// server reached over TLS has none.
    /// </summary>
    public Dictionary<STUNUri, IceTcpReceiver> Receivers { get; } = new Dictionary<STUNUri, IceTcpReceiver>();

    /// <summary>
    /// The RTP packets dropped because a connection couldn't send them in time.
    /// </summary>
    public long MediaPacketsDropped => SumSendQueues(x => x.MediaPacketsDropped);

    /// <summary>
    /// The bytes of the RTP packets dropped, as framed for the TURN server.
    /// </summary>
    public long MediaBytesDropped => SumSendQueues(x => x.MediaBytesDropped);

    /// <summary>
    /// Makes a socket for each of the servers reached over TCP or TLS. None is connected yet.
    /// </summary>
    /// <param name="iceServers">The channel's STUN and TURN servers, or null for none. Those reached over
    /// UDP are left out.</param>
    /// <param name="bindAddress">The address to bind the sockets to, or null for any.</param>
    /// <param name="bindPort">The port to bind to, or 0 for any.</param>
    /// <param name="portRange">Optional. The range of ports to bind to.</param>
    /// <param name="certificateValidation">The application's check of a TLS server's certificate, or null
    /// for the default one.</param>
    /// <param name="onPacketReceived">Given each message received.</param>
    /// <param name="isClosed">Whether the channel has closed, after which nothing is sent.</param>
    public IceServerConnections(
        List<RTCIceServer> iceServers,
        IPAddress bindAddress,
        int bindPort,
        PortRange portRange,
        RemoteCertificateValidationCallback certificateValidation,
        PacketReceivedDelegate onPacketReceived,
        Func<bool> isClosed)
    {
        _certificateValidation = certificateValidation;
        _onPacketReceived = onPacketReceived;
        _isClosed = isClosed;

        if (iceServers == null)
        {
            return;
        }

        // For TURN servers reached over TCP/TLS (turn:...?transport=tcp or turns:), open a TCP socket.
        // The whole client<->TURN-server leg rides this single connection: Allocate/Refresh,
        // CreatePermission, the ICE connectivity-check Binding requests, AND the relayed media itself
        // (carried as Send/Data indications or ChannelData) - it's not just signalling.
        // The relay candidate produced is still a UDP candidate, because the allocation requests UDP
        // transport (REQUESTED-TRANSPORT=UDP), so the TURN-server<->peer leg is always UDP regardless
        // of how we reached the server.
        //
        // Classify TCP ICE servers by the parsed transport protocol, not by string-matching the raw
        // URL. This correctly includes secure schemes that imply TCP without an explicit
        // "?transport=" parameter (e.g. "turns:host:443", which defaults to TLS over TCP per
        // RFC 7064/7065). String-matching for "transport=tcp"/"transport=tls" would miss those.
        foreach (var iceServer in iceServers)
        {
            if (iceServer?.urls == null ||
                !STUNUri.TryParse(iceServer.urls, out var uri) ||
                uri.Protocol != ProtocolType.Tcp ||
                Sockets.ContainsKey(uri))
            {
                continue;
            }

            // One socket per server, as a TCP socket has to be connected to be used.
            NetServices.CreateRtpSocket(false, ProtocolType.Tcp, bindAddress, bindPort, portRange, true, true, out var socket, out _);

            if (socket == null)
            {
                throw new ApplicationException("The RTP channel was not able to create an RTP socket.");
            }

            ConfigureTurnTcpSocket(socket, uri);

            Sockets.Add(uri, socket);
        }
    }

    /// <summary>
    /// Sets up a socket for a TCP or TLS connection to a TURN or STUN server, which carries the
    /// relayed media as well as the TURN requests. Nagle's algorithm is turned off, as it holds a small
    /// packet back while an earlier one is unacknowledged. The operating system is kept from holding
    /// more than a little unsent data, so what can't be sent at once waits in the connection's own queue,
    /// where stale RTP can be dropped: see <see cref="TurnTcpSendQueue"/>.
    /// </summary>
    /// <param name="socket">The socket, not yet connected.</param>
    /// <param name="uri">The server's URI, for the log.</param>
    internal static void ConfigureTurnTcpSocket(Socket socket, STUNUri uri)
    {
        try
        {
            socket.NoDelay = true;
        }
        catch (SocketException sockExcp)
        {
            logger.LogDebug("RTP ICE channel couldn't turn Nagle's algorithm off for {Uri}. {ErrorMessage}", uri, sockExcp.Message);
        }

        if (TrySetNotSentLowWaterMark(socket, RtpIceChannel.TURN_TCP_NOTSENT_LOWAT))
        {
            logger.LogDebug("RTP ICE channel TCP socket for {Uri} holds at most {LowWaterMark} bytes unsent.", uri, RtpIceChannel.TURN_TCP_NOTSENT_LOWAT);
        }
        else
        {
            // Without TCP_NOTSENT_LOWAT the send buffer is the only limit there is. It's otherwise
            // the size set for an RTP socket, which is a megabyte: over a minute of a voice call.
            try
            {
                socket.SendBufferSize = RtpIceChannel.TURN_TCP_SEND_BUFFER_SIZE;
                logger.LogDebug("RTP ICE channel TCP socket for {Uri} has a {SendBufferSize} byte send buffer.", uri, RtpIceChannel.TURN_TCP_SEND_BUFFER_SIZE);
            }
            catch (SocketException sockExcp)
            {
                logger.LogWarning("RTP ICE channel couldn't set the send buffer size for {Uri}. {ErrorMessage}", uri, sockExcp.Message);
            }
        }
    }

    /// <summary>
    /// Sets TCP_NOTSENT_LOWAT: the system then reports a socket writable only while it holds less
    /// than this much unsent data, however much more its send buffer could take, which it needs for
    /// data in flight. Linux and Android have it, as do Apple's platforms, with different option
    /// numbers; Windows has nothing like it. Setting a raw option needs .NET 5 or later.
    /// </summary>
    /// <returns>True if it was set.</returns>
    private static bool TrySetNotSentLowWaterMark(Socket socket, int bytes)
    {
#if NET5_0_OR_GREATER
        const int IPPROTO_TCP = 6;
        const int LINUX_TCP_NOTSENT_LOWAT = 25;
        const int APPLE_TCP_NOTSENT_LOWAT = 0x201;

        int optionName;
        if (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
        {
            optionName = LINUX_TCP_NOTSENT_LOWAT;
        }
        else if (OperatingSystem.IsIOS() || OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst() || OperatingSystem.IsTvOS())
        {
            optionName = APPLE_TCP_NOTSENT_LOWAT;
        }
        else
        {
            return false;
        }

        try
        {
            socket.SetRawSocketOption(IPPROTO_TCP, optionName, BitConverter.GetBytes(bytes));
            return true;
        }
        catch (Exception excp) when (excp is SocketException || excp is PlatformNotSupportedException)
        {
            logger.LogDebug("RTP ICE channel couldn't set TCP_NOTSENT_LOWAT. {ErrorMessage}", excp.Message);
            return false;
        }
#else
        return false;
#endif
    }

    /// <summary>
    /// Starts receiving from the servers reached over TCP. Each receiver is idle until its socket is
    /// connected. Does nothing if they've been started already.
    /// </summary>
    /// <returns>True if there are servers reached over TCP or TLS and this was the first call.</returns>
    public bool StartReceivers()
    {
        if (_receiversStarted || Sockets.Count == 0)
        {
            return false;
        }

        _receiversStarted = true;

        foreach (var pair in Sockets)
        {
            // TURNS/STUNS use an SslStream owned by Send/StartTlsReadLoop, so the plain TCP receiver
            // loop must not also try to read from the raw socket.
            if (IsTls(pair.Key))
            {
                continue;
            }

            var receiver = new IceTcpReceiver(pair.Value);
            receiver.OnPacketReceived += _onPacketReceived;
            receiver.OnClosed += reason => CloseReceiver(receiver, reason);
            receiver.BeginReceiveFrom();

            Receivers.Add(pair.Key, receiver);
        }

        return true;
    }

    /// <summary>
    /// Closes the connections and stops their send queues.
    /// </summary>
    public void Close(string reason)
    {
        foreach (var receiver in Receivers.Values)
        {
            CloseReceiver(receiver, reason);
        }

        // A receiver closes its socket, but a TLS server's socket has none, nor does any before gathering starts.
        foreach (var socket in Sockets.Values)
        {
            socket.Close();
        }

        CloseSendQueues();
    }

    /// <summary>
    /// Closes a receiver, and its socket, if it isn't closed already.
    /// </summary>
    internal static void CloseReceiver(IceTcpReceiver receiver, string reason)
    {
        try
        {
            if (receiver != null && !receiver.IsClosed)
            {
                receiver.Close(null);
            }
        }
        catch (Exception excp)
        {
            logger.LogError(excp, "Exception closing an ICE server's TCP receiver. {ErrorMessage}", excp.Message);
        }
    }

    /// <summary>
    /// Stops the TCP and TLS send queues, dropping anything they still hold. Their drop counts are kept.
    /// </summary>
    private void CloseSendQueues()
    {
        lock (_tcpSendQueues)
        {
            foreach (var queue in _tcpSendQueues.Values)
            {
                queue.Dispose();
            }
        }
    }

    /// <summary>
    /// The URI of the server a TCP receiver is connected to, or null if it's none of them.
    /// </summary>
    public STUNUri GetServerUri(UdpReceiver receiver) => Receivers.FirstOrDefault(x => x.Value == receiver).Key;

    /// <summary>
    /// Whether a receiver is the one for the TCP connection to a server.
    /// </summary>
    public bool IsReceiverFor(STUNUri uri, UdpReceiver receiver) =>
        Receivers.TryGetValue(uri, out var serverReceiver) && serverReceiver == receiver;

    private static bool IsTls(STUNUri uri) => uri.Scheme == STUNSchemesEnum.turns || uri.Scheme == STUNSchemesEnum.stuns;

    private long SumSendQueues(Func<TurnTcpSendQueue, long> count)
    {
        lock (_tcpSendQueues)
        {
            return _tcpSendQueues.Values.Sum(count);
        }
    }

    /// <summary>
    /// Sends a message to a TURN or STUN server over the TCP or TLS connection to it, connecting first
    /// if need be.
    /// </summary>
    /// <param name="iceServer">The server.</param>
    /// <param name="buffer">The message, framed for the server.</param>
    /// <param name="isMedia">True for a message carrying RTP for the peer, which is dropped if the
    /// connection can't send it within <see cref="RtpIceChannel.TURN_TCP_MAX_MEDIA_DELAY"/>, as it would be lost
    /// over UDP. Anything else is sent however long it waits.</param>
    /// <returns>The result of connecting and queueing the message. RTP the queue had no room for
    /// still reports success, as a datagram the network drops would.</returns>
    public SocketError Send(IceServer iceServer, byte[] buffer, bool isMedia)
    {
        IPEndPoint dstEndPoint = iceServer?.ServerEndPoint;
        if (_isClosed())
        {
            return SocketError.Disconnecting;
        }
        else if (dstEndPoint == null)
        {
            throw new ArgumentException("dstEndPoint", "An empty destination was specified to Send in RTPChannel.");
        }
        else if (buffer == null || buffer.Length == 0)
        {
            throw new ArgumentException("buffer", "The buffer must be set and non empty for Send in RTPChannel.");
        }
        else if (IPAddress.Any.Equals(dstEndPoint.Address) || IPAddress.IPv6Any.Equals(dstEndPoint.Address))
        {
            logger.LogWarning("The destination address for Send in RTPChannel cannot be {Address}.", dstEndPoint.Address);
            return SocketError.DestinationAddressRequired;
        }
        else
        {
            try
            {
                //Connect to destination
                Sockets.TryGetValue(iceServer?._uri, out Socket sendSocket);
                //LastRtpDestination = dstEndPoint;

                if (sendSocket == null)
                {
                    return SocketError.Fault;
                }

                // The server's end point as the rest of the channel knows it, for the TLS read loop's
                // packets. The connection itself goes through the NAT64 gateway on an IPv6-only network.
                IPEndPoint serverEndPoint = dstEndPoint;
                if (sendSocket.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    dstEndPoint = Nat64.ToNetwork(dstEndPoint);
                }

                //Prevent Send to IPV4 while socket is IPV6 (Mono Error)
                if (dstEndPoint.AddressFamily == AddressFamily.InterNetwork && sendSocket.AddressFamily != dstEndPoint.AddressFamily)
                {
                    dstEndPoint = new IPEndPoint(dstEndPoint.Address.MapToIPv6(), dstEndPoint.Port);
                }

                Func<IPEndPoint, IPEndPoint, bool> equals = (IPEndPoint e1, IPEndPoint e2) =>
                {
                    return e1.Port == e2.Port && e1.Address.Equals(e2.Address);
                };

                if (IsTls(iceServer._uri))
                {
                    // --- TLS PATH (TURNS / STUNS) ---
                    // SslStream.Write is not thread-safe, and the lazy handshake/connect
                    // must also be atomic so two threads don't both create a stream.
                    var writeLock = _tlsWriteLocks.GetOrAdd(iceServer._uri, _ => new SemaphoreSlim(1, 1));
                    writeLock.Wait();
                    try
                    {
                        if (!_tlsStreams.TryGetValue(iceServer._uri, out SslStream sslStream))
                        {
                            // Connect the raw socket if needed
                            if (!sendSocket.Connected)
                            {
                                sendSocket.Connect(dstEndPoint);
                            }

                            // The server has to prove it's the one in the URI: a client of STUN or TURN over
                            // TLS must verify the server's identity (RFC 8489 Section 6.2.2). Unless the
                            // application checks the certificate itself, it has to be valid for the URI's host
                            // name, which AuthenticateAsClient is given, and chain to a trusted root.
                            var uri = iceServer._uri;
                            var certificateValidation = _certificateValidation ??
                                ((sender, certificate, chain, errors) => IsIceServerCertificateValid(uri, certificate, errors));

                            sslStream = new SslStream(new NetworkStream(sendSocket, false), false, certificateValidation, null);

                            try
                            {
                                // Perform TLS handshake using the hostname from the URI for SNI/cert match.
                                sslStream.AuthenticateAsClient(iceServer._uri.Host);

                                _tlsStreams.TryAdd(iceServer._uri, sslStream);
                                logger.LogDebug("TLS handshake successful for {Uri}", iceServer._uri);

                                // Start a dedicated read loop for this SSL stream
                                _ = StartTlsReadLoop(iceServer._uri, sslStream, serverEndPoint);
                            }
                            catch (Exception tlsEx)
                            {
                                logger.LogError(tlsEx, "TLS handshake failed for {Uri}: {Message}", iceServer._uri, tlsEx.Message);
                                sslStream.Dispose();
                                return SocketError.SocketError;
                            }
                        }
                    }
                    finally
                    {
                        writeLock.Release();
                    }

                    // The queue's writer writes to the SSL stream, serialised by the same lock. Writing
                    // here instead would block the caller, an audio or video sender, for as long as the
                    // connection is stalled.
                    var tlsQueue = GetTcpSendQueue(iceServer._uri, () => new TlsStreamTarget(this, iceServer._uri, sendSocket));
                    if (!tlsQueue.Enqueue(buffer, isMedia) && tlsQueue.IsDisposed)
                    {
                        return SocketError.Disconnecting;
                    }
                    return SocketError.Success;
                }
                else
                {
                    Receivers.TryGetValue(iceServer?._uri, out IceTcpReceiver rtpTcpReceiver);

                    // Socket.Connected reports the state as of the last I/O operation and stays true
                    // after the remote end closes the connection gracefully, so it cannot detect a half
                    // closed connection on its own. The receiver can: a zero byte receive on a stream
                    // socket is the end of stream.
                    //
                    // The connection cannot be recovered in place. A connected socket cannot be reused
                    // once disconnected (Socket.Connect throws InvalidOperationException after
                    // Socket.Disconnect regardless of the endpoint), and for a TURN server a new
                    // connection is a new 5-tuple, so the allocation is gone with the old one and would
                    // have to be re-established from scratch anyway. Reporting the failure is therefore
                    // the correct outcome: the caller records it against the ICE server, which takes that
                    // server out of the running and lets the checklist move to the next one. Without this
                    // the send below is issued into a dead connection and the failure is only noticed
                    // indirectly, once the retry and timeout heuristics happen to give up.
                    if (rtpTcpReceiver != null && rtpTcpReceiver.IsEndOfStream)
                    {
                        logger.LogWarning("SendOverTCP the connection to ICE server {Uri} was closed by the remote party.", iceServer?._uri);
                        return SocketError.NotConnected;
                    }

                    if (!sendSocket.Connected || !(sendSocket.RemoteEndPoint is IPEndPoint) || !equals(sendSocket.RemoteEndPoint as IPEndPoint, dstEndPoint))
                    {
                        if (sendSocket.Connected)
                        {
                            logger.LogDebug("SendOverTCP request disconnect.");
                            sendSocket.Disconnect(true);
                        }
                        sendSocket.Connect(dstEndPoint);

                        logger.LogDebug("SendOverTCP status: {Status} endpoint: {EndPoint}", sendSocket.Connected, dstEndPoint);
                    }

                    //Fix ReceiveFrom logic if any previous exception happens
                    if (rtpTcpReceiver != null && !rtpTcpReceiver.IsRunningReceive && !rtpTcpReceiver.IsClosed)
                    {
                        rtpTcpReceiver.BeginReceiveFrom();
                    }

                    // Not a BeginSendTo per message: nothing bounded those, so when the path stalled
                    // seconds of RTP built up in pending sends and the kernel's buffer, and arrived in a
                    // burst once it cleared.
                    var queue = GetTcpSendQueue(iceServer._uri, () => new TurnTcpSocketTarget(sendSocket));
                    if (!queue.Enqueue(buffer, isMedia) && queue.IsDisposed)
                    {
                        return SocketError.Disconnecting;
                    }
                    return SocketError.Success;
                }
            }
            catch (ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
            {
                return SocketError.Disconnecting;
            }
            catch (SocketException sockExcp)
            {
                return sockExcp.SocketErrorCode;
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception RTPIceChannel.SendOverTCP. {ErrorMessage}", excp.Message);
                return SocketError.Fault;
            }
        }
    }

    /// <summary>
    /// Gets the send queue for the connection to a TURN or STUN server, making it on the first send.
    /// </summary>
    /// <param name="uri">The server's URI.</param>
    /// <param name="createTarget">Makes what the queue writes to, if the queue is new.</param>
    private TurnTcpSendQueue GetTcpSendQueue(STUNUri uri, Func<TurnTcpSendQueue.ITarget> createTarget)
    {
        lock (_tcpSendQueues)
        {
            if (!_tcpSendQueues.TryGetValue(uri, out var queue))
            {
                queue = new TurnTcpSendQueue(uri.ToString(), createTarget(), RtpIceChannel.TURN_TCP_MAX_MEDIA_DELAY, TURN_TCP_MAX_MEDIA_BYTES);
                _tcpSendQueues.Add(uri, queue);
            }

            return queue;
        }
    }

    /// <summary>
    /// A TLS connection to a TURN or STUN server, written to through its SSL stream. The stream is
    /// looked up on each write, as a new one is made if the connection is made again.
    /// </summary>
    private sealed class TlsStreamTarget : TurnTcpSendQueue.ITarget
    {
        private readonly IceServerConnections _connections;
        private readonly STUNUri _uri;
        private readonly Socket _socket;

        public TlsStreamTarget(IceServerConnections connections, STUNUri uri, Socket socket)
        {
            _connections = connections;
            _uri = uri;
            _socket = socket;
        }

        public bool WaitWritable(int timeoutMilliseconds) => TurnTcpSocketTarget.WaitWritable(_socket, timeoutMilliseconds);

        public void Write(byte[] frame)
        {
            if (!_connections._tlsStreams.TryGetValue(_uri, out var sslStream))
            {
                throw new SocketException((int)SocketError.NotConnected);
            }

            // SslStream.Write isn't thread safe, and a new connection's handshake is made under the
            // same lock.
            var writeLock = _connections._tlsWriteLocks.GetOrAdd(_uri, _ => new SemaphoreSlim(1, 1));
            writeLock.Wait();
            try
            {
                sslStream.Write(frame, 0, frame.Length);
            }
            finally
            {
                writeLock.Release();
            }
        }
    }

    /// <summary>
    /// The default check of the certificate a STUN or TURN server presents over TLS: it has to be
    /// valid for the host name in the server's URI and chain to a root this machine trusts. Anything
    /// less is refused, as RFC 8489 Section 6.2.2 requires of a client of STUN over TLS, and the
    /// connection isn't used.
    /// </summary>
    /// <param name="uri">The server's URI, for the log.</param>
    /// <param name="certificate">The certificate the server presented, for the log.</param>
    /// <param name="errors">What the TLS stack found wrong with the certificate.</param>
    /// <returns>True if the certificate has no errors.</returns>
    internal static bool IsIceServerCertificateValid(STUNUri uri, X509Certificate certificate, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        logger.LogWarning("The certificate {Subject} presented by ICE server {Uri} was refused: {SslPolicyErrors}. " +
            "An application that trusts it can accept it with RTCConfiguration.X_IceServerCertificateValidation.",
            certificate?.Subject, uri, errors);

        return false;
    }

    /// <summary>
    /// Reads framed STUN / TURN traffic off a TLS stream (TURNS / STUNS). STUN and TURN
    /// allocation messages share a 20-byte header where bytes 2-3 are the body length in
    /// big-endian; TURN channel-data messages instead use a 4-byte header in the
    /// 0x4000-0x7FFF channel-number range. We accumulate bytes until we have a full
    /// message and then pass it on to the channel.
    /// </summary>
    /// <remarks>
    /// Takes a Stream rather than the SslStream it is called with, and is internal rather than
    /// private, so the loop's drop-and-continue behaviour can be tested over a plain stream.
    /// Nothing in here needs TLS: the caller owns the handshake.
    /// </remarks>
    internal async Task StartTlsReadLoop(STUNUri uri, Stream sslStream, IPEndPoint remoteEndPoint)
    {
        byte[] receiveBuffer = new byte[4096];
        List<byte> streamBuffer = new List<byte>();

        logger.LogDebug("Starting TLS read loop for {Uri}", uri);

        try
        {
            while (!_isClosed() && sslStream.CanRead)
            {
                int bytesRead = await sslStream.ReadAsync(receiveBuffer, 0, receiveBuffer.Length).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    logger.LogWarning("TLS stream closed remotely for {Uri}", uri);
                    break;
                }

                streamBuffer.AddRange(new ArraySegment<byte>(receiveBuffer, 0, bytesRead));

                // Process complete packets from the stream buffer
                while (streamBuffer.Count >= 4) // Minimum header size
                {
                    int bodyLength = (streamBuffer[2] << 8) | streamBuffer[3];
                    int totalPacketLength = 20 + bodyLength; // STUN/TURN header (20) + body
                    int packetLength = totalPacketLength;

                    // TURN Channel Data has a 4-byte header; channel range is 0x4000 -> 0x7FFF.
                    // Over TLS it's padded to a multiple of four bytes (RFC 8656 Section 12.5),
                    // and the padding isn't part of the message.
                    if (TurnChannelData.IsChannelData(streamBuffer[0]))
                    {
                        packetLength = TurnChannelData.HEADER_LENGTH + bodyLength;
                        totalPacketLength = packetLength + TurnChannelData.GetPadding(bodyLength);
                    }

                    if (streamBuffer.Count >= totalPacketLength)
                    {
                        byte[] packetBytes = streamBuffer.GetRange(0, packetLength).ToArray();
                        streamBuffer.RemoveRange(0, totalPacketLength);

                        // The framing above has already consumed exactly this packet's bytes, so one
                        // that can't be processed can be dropped without losing the stream position.
                        // Letting it unwind instead ended this loop for good: the catch below is the
                        // only handler, the finally drops the TLS stream, and nothing restarts a loop
                        // that was started fire and forget, so every relayed packet after it was lost
                        // and the media session went with it. Drop and continue, the way the other ICE
                        // receive loops do. See GHSA-6848-qmp4-652w.
                        try
                        {
                            _onPacketReceived(null, 0, remoteEndPoint, packetBytes);
                        }
                        catch (Exception packetExcp)
                        {
                            logger.LogWarning(packetExcp, "RTPIceChannel dropped a packet received over TLS from {Uri} that could not be processed. {ErrorMessage}", uri, packetExcp.Message);
                        }
                    }
                    else
                    {
                        // Not enough data yet, wait for the next ReadAsync.
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            if (!_isClosed())
            {
                logger.LogError(ex, "TLS read loop exception for {Uri}: {Message}", uri, ex.Message);
            }
        }
        finally
        {
            _tlsStreams.TryRemove(uri, out _);
            _tlsWriteLocks.TryRemove(uri, out _);
        }
    }
}
