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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
/// <para>
/// The first socket for each server is made with the channel, and connected by the first send to the
/// server. The connect and the TLS handshake can take seconds, and a send can come from a thread that
/// holds a lock or paces media, so they're done on the connection's own thread, the one that then writes
/// to it. What's sent meanwhile waits in its queue. An attempt that fails is reported by the next send, or
/// by <see cref="TryTakeFailure"/>, and the send after that tries again.
/// </para>
/// <para>
/// A socket is only good for one attempt: one that has been connected can't be connected again, whatever
/// ended the connection, and except on Windows .NET won't try one again after a failed attempt. So each
/// attempt after the first has a new socket, and a new receiver.
/// </para>
/// <para>
/// A connection that has been made and is lost isn't made again by a send, as a TURN allocation belongs
/// to the 5-tuple it was made from (RFC 8656 Section 3.2), and another connection has another. It's
/// reported as <see cref="SocketError.NotConnected"/> until an ICE restart, see <see cref="Restart"/>.
/// </para>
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

    /// <summary>
    /// How long, in seconds, a server is waited for to accept a connection and complete the TLS handshake.
    /// </summary>
    internal const int CONNECT_TIMEOUT_SECONDS = 10;

    // The application's check of a TURNS/STUNS server's certificate, or null for the default one,
    // IsIceServerCertificateValid.
    private readonly RemoteCertificateValidationCallback _certificateValidation;

    // Given each message received. A message from a TLS connection has no receiver.
    private readonly PacketReceivedDelegate _onPacketReceived;

    // Whether the channel has closed.
    private readonly Func<bool> _isClosed;

    // The channel's clock.
    private readonly Func<DateTime> _clock;

    // What the sockets after the first for each server are bound to.
    private readonly IPAddress _bindAddress;
    private readonly int _bindPort;
    private readonly PortRange _portRange;

    // The rest is guarded by _connections.
    private bool _receiversStarted;
    private bool _closed;

    // The servers whose first socket has been used.
    private readonly HashSet<STUNUri> _firstSocketUsed = new HashSet<STUNUri>();

    // What the queues of the connections finished with dropped.
    private long _pastMediaPacketsDropped;
    private long _pastMediaBytesDropped;

    /// <summary>
    /// The connection made, being made, or that couldn't be made to each server, from the first send to
    /// it. Guarded by itself, as are each connection's state, <see cref="Sockets"/> and
    /// <see cref="Receivers"/>. The lock is never held while connecting, sending, closing a socket or
    /// calling the channel.
    /// </summary>
    private readonly Dictionary<STUNUri, Connection> _connections = new Dictionary<STUNUri, Connection>();

    /// <summary>
    /// The socket for each server reached over TCP or TLS: the latest, as a new connection has a new one.
    /// </summary>
    public Dictionary<STUNUri, Socket> Sockets { get; } = new Dictionary<STUNUri, Socket>();

    /// <summary>
    /// The receiver for each server reached over TCP, once <see cref="StartReceivers"/> has been called: the
    /// latest, as a new connection has a new one. A server reached over TLS has none.
    /// </summary>
    public Dictionary<STUNUri, IceTcpReceiver> Receivers { get; } = new Dictionary<STUNUri, IceTcpReceiver>();

    /// <summary>
    /// The RTP packets dropped because a connection couldn't send them in time.
    /// </summary>
    public long MediaPacketsDropped => SumSendQueues(x => x.MediaPacketsDropped, ref _pastMediaPacketsDropped);

    /// <summary>
    /// The bytes of the RTP packets dropped, as framed for the TURN server.
    /// </summary>
    public long MediaBytesDropped => SumSendQueues(x => x.MediaBytesDropped, ref _pastMediaBytesDropped);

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
    /// <param name="clock">The channel's clock, UTC.</param>
    public IceServerConnections(
        List<RTCIceServer> iceServers,
        IPAddress bindAddress,
        int bindPort,
        PortRange portRange,
        RemoteCertificateValidationCallback certificateValidation,
        PacketReceivedDelegate onPacketReceived,
        Func<bool> isClosed,
        Func<DateTime> clock)
    {
        _certificateValidation = certificateValidation;
        _onPacketReceived = onPacketReceived;
        _isClosed = isClosed;
        _clock = clock;
        _bindAddress = bindAddress;
        _bindPort = bindPort;
        _portRange = portRange;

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
            Sockets.Add(uri, CreateSocket(uri));
        }
    }

    /// <summary>
    /// Makes a socket to connect to a server with.
    /// </summary>
    private Socket CreateSocket(STUNUri uri)
    {
        NetServices.CreateRtpSocket(false, ProtocolType.Tcp, _bindAddress, _bindPort, _portRange, true, true, out var socket, out _);

        if (socket == null)
        {
            throw new ApplicationException("The RTP channel was not able to create an RTP socket.");
        }

        ConfigureTurnTcpSocket(socket, uri);

        return socket;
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
        List<IceTcpReceiver> receivers;

        lock (_connections)
        {
            if (_receiversStarted || Sockets.Count == 0)
            {
                return false;
            }

            _receiversStarted = true;

            foreach (var pair in Sockets)
            {
                AddReceiver(pair.Key, pair.Value);
            }

            receivers = Receivers.Values.ToList();
        }

        foreach (var receiver in receivers)
        {
            receiver.BeginReceiveFrom();
        }

        return true;
    }

    /// <summary>
    /// Makes the receiver for a server's socket, if it's reached over TCP. Called with the lock held.
    /// </summary>
    private void AddReceiver(STUNUri uri, Socket socket)
    {
        // TURNS/STUNS use an SslStream read by StartTlsReadLoop, so the plain TCP receiver
        // loop must not also try to read from the raw socket.
        if (IsTls(uri))
        {
            return;
        }

        var receiver = new IceTcpReceiver(socket);
        receiver.OnPacketReceived += _onPacketReceived;
        receiver.OnClosed += reason => CloseReceiver(receiver, reason);

        Receivers[uri] = receiver;
    }

    /// <summary>
    /// Closes the connections and stops their send queues.
    /// </summary>
    public void Close(string reason)
    {
        List<IceTcpReceiver> receivers;
        List<Socket> sockets;

        lock (_connections)
        {
            // A new socket being made is closed by the thread making it.
            _closed = true;
            receivers = Receivers.Values.ToList();
            sockets = Sockets.Values.ToList();
        }

        foreach (var receiver in receivers)
        {
            CloseReceiver(receiver, reason);
        }

        // A receiver closes its socket, but a TLS server's socket has none, nor does any before gathering starts.
        foreach (var socket in sockets)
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
        lock (_connections)
        {
            foreach (var connection in _connections.Values)
            {
                connection.Queue.Dispose();
            }
        }
    }

    /// <summary>
    /// The URI of the server a TCP receiver is connected to, or null if it's none of them.
    /// </summary>
    public STUNUri GetServerUri(UdpReceiver receiver)
    {
        lock (_connections)
        {
            return Receivers.FirstOrDefault(x => x.Value == receiver).Key;
        }
    }

    /// <summary>
    /// Whether a receiver is the one for the TCP connection to a server.
    /// </summary>
    public bool IsReceiverFor(STUNUri uri, UdpReceiver receiver) => receiver != null && GetReceiver(uri) == receiver;

    private IceTcpReceiver GetReceiver(STUNUri uri)
    {
        lock (_connections)
        {
            return Receivers.TryGetValue(uri, out var receiver) ? receiver : null;
        }
    }

    private static bool IsTls(STUNUri uri) => uri.Scheme == STUNSchemesEnum.turns || uri.Scheme == STUNSchemesEnum.stuns;

    private long SumSendQueues(Func<TurnTcpSendQueue, long> count, ref long past)
    {
        lock (_connections)
        {
            return past + _connections.Values.Sum(x => count(x.Queue));
        }
    }

    /// <summary>
    /// Whether the connection to a server is still being made.
    /// </summary>
    /// <param name="uri">The server's URI.</param>
    /// <param name="timedOut">True if it has been for longer than <see cref="CONNECT_TIMEOUT_SECONDS"/>.
    /// The attempt goes on until an ICE restart, but isn't worth waiting for.</param>
    public bool IsConnecting(STUNUri uri, out bool timedOut)
    {
        lock (_connections)
        {
            bool isConnecting = _connections.TryGetValue(uri, out var connection) && connection.State == ConnectionState.Connecting;
            timedOut = isConnecting && (_clock() - connection.StartedAt).TotalSeconds > CONNECT_TIMEOUT_SECONDS;
            return isConnecting;
        }
    }

    /// <summary>
    /// Takes the reason the connection to a server couldn't be made, if it couldn't. It's given once: the
    /// next send tries again.
    /// </summary>
    /// <param name="uri">The server's URI.</param>
    /// <param name="error">Why it couldn't be made.</param>
    /// <returns>True if it couldn't be made.</returns>
    public bool TryTakeFailure(STUNUri uri, out SocketError error)
    {
        Connection connection;

        lock (_connections)
        {
            if (!_connections.TryGetValue(uri, out connection) || connection.State != ConnectionState.Failed)
            {
                error = SocketError.Success;
                return false;
            }

            error = connection.Error;
            Remove(connection);
        }

        Discard(connection);
        return true;
    }

    /// <summary>
    /// Whether an ICE restart can go on using the connection to a server, and so a TURN allocation made on
    /// it: it's there, or still being made, or nothing has been sent yet.
    /// </summary>
    /// <param name="uri">The server's URI.</param>
    public bool IsUsable(STUNUri uri)
    {
        Connection connection;

        lock (_connections)
        {
            if (!_connections.TryGetValue(uri, out connection) || connection.State == ConnectionState.Connecting)
            {
                return true;
            }

            if (connection.State != ConnectionState.Open)
            {
                return false;
            }
        }

        return IsTls(uri) || CheckOpen(connection);
    }

    /// <summary>
    /// Takes a connection out of those in use: the next send to the server makes a new one. Called with the
    /// lock held, and followed by <see cref="Discard"/> without it.
    /// </summary>
    private void Remove(Connection connection)
    {
        connection.IsDiscarded = true;
        _connections.Remove(connection.Uri);

        connection.Queue.Dispose();
        _pastMediaPacketsDropped += connection.Queue.MediaPacketsDropped;
        _pastMediaBytesDropped += connection.Queue.MediaBytesDropped;
    }

    /// <summary>
    /// Closes the socket of a connection that's finished with, which ends its connect or TLS handshake if
    /// it's still at it.
    /// </summary>
    private void Discard(Connection connection)
    {
        IceTcpReceiver receiver;
        Socket socket;

        lock (_connections)
        {
            // Null if the socket is still being made, in which case the thread making it closes it.
            socket = connection.Socket;
            receiver = socket != null && Sockets.TryGetValue(connection.Uri, out var latest) && latest == socket &&
                Receivers.TryGetValue(connection.Uri, out var serverReceiver) ? serverReceiver : null;
        }

        // The socket first, as the receiver would disconnect it, which waits for the far end.
        socket?.Close();
        CloseReceiver(receiver, null);
    }

    /// <summary>
    /// Readies the connections for an ICE restart, which tries every server again. A server it keeps, with
    /// the TURN allocation or request that is tied to the connection, keeps its connection, and has its
    /// time to connect again if that's still going on. Any other gets a new one.
    /// </summary>
    /// <param name="kept">The servers the restart keeps.</param>
    public void Restart(ICollection<IceServer> kept)
    {
        var discarded = new List<Connection>();

        lock (_connections)
        {
            foreach (var connection in _connections.Values.ToList())
            {
                if (kept.Any(x => x._uri.Equals(connection.Uri)))
                {
                    connection.StartedAt = _clock();
                }
                else
                {
                    Remove(connection);
                    discarded.Add(connection);
                }
            }
        }

        foreach (var connection in discarded)
        {
            Discard(connection);
        }
    }

    /// <summary>
    /// Sends a message to a TURN or STUN server over the TCP or TLS connection to it. Never waits for the
    /// connection: the first message starts it being made, and messages are queued until it is.
    /// </summary>
    /// <param name="iceServer">The server.</param>
    /// <param name="buffer">The message, framed for the server.</param>
    /// <param name="isMedia">True for a message carrying RTP for the peer, which is dropped if the
    /// connection can't send it within <see cref="RtpIceChannel.TURN_TCP_MAX_MEDIA_DELAY"/>, as it would be lost
    /// over UDP. Anything else is sent however long it waits.</param>
    /// <returns>The result of queueing the message, or why the connection couldn't be made or has been lost.
    /// RTP the queue had no room for still reports success, as a datagram the network drops would.</returns>
    public SocketError Send(IceServer iceServer, byte[] buffer, bool isMedia)
        => Send(iceServer, buffer.AsMemory(), null, isMedia);

    /// <summary>
    /// Sends a message to a TURN or STUN server over the TCP or TLS connection to it, taking ownership of the
    /// message's buffer. Never waits for the connection: the first message starts it being made, and messages are
    /// queued until it is.
    /// </summary>
    /// <param name="iceServer">The server.</param>
    /// <param name="buffer">The message, framed for the server.</param>
    /// <param name="memoryOwner">The optional owner of the buffer. Its ownership is transferred to this method, which
    /// disposes of it once the message has been written, or straight away if it won't be, even when it throws.</param>
    /// <param name="isMedia">True for a message carrying RTP for the peer, which is dropped if the
    /// connection can't send it within <see cref="RtpIceChannel.TURN_TCP_MAX_MEDIA_DELAY"/>, as it would be lost
    /// over UDP. Anything else is sent however long it waits.</param>
    /// <returns>The result of queueing the message, or why the connection couldn't be made or has been lost.
    /// RTP the queue had no room for still reports success, as a datagram the network drops would.</returns>
    public SocketError Send(IceServer iceServer, ReadOnlyMemory<byte> buffer, IDisposable memoryOwner, bool isMedia)
    {
        try
        {
            return SendCore(iceServer, buffer, ref memoryOwner, isMedia);
        }
        finally
        {
            memoryOwner?.Dispose();
        }
    }

    /// <summary>
    /// Sends a message, as <see cref="Send(IceServer, ReadOnlyMemory{byte}, IDisposable, bool)"/> does. The owner is
    /// set to null once the queue has taken it, so the caller disposes of it only if it hasn't.
    /// </summary>
    private SocketError SendCore(IceServer iceServer, ReadOnlyMemory<byte> buffer, ref IDisposable memoryOwner, bool isMedia)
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
        else if (buffer.IsEmpty)
        {
            throw new ArgumentException("buffer", "The buffer must be set and non empty for Send in RTPChannel.");
        }
        else if (IPAddress.Any.Equals(dstEndPoint.Address) || IPAddress.IPv6Any.Equals(dstEndPoint.Address))
        {
            logger.LogWarning("The destination address for Send in RTPChannel cannot be {Address}.", dstEndPoint.Address);
            return SocketError.DestinationAddressRequired;
        }

        var uri = iceServer._uri;

        lock (_connections)
        {
            if (!Sockets.ContainsKey(uri))
            {
                return SocketError.Fault;
            }
        }

        if (TryTakeFailure(uri, out var error))
        {
            return error;
        }

        Connection connection;
        bool isOpen;

        lock (_connections)
        {
            // Its connection went with the restart that replaced it. One made since is the new server's.
            if (iceServer.IsReplaced)
            {
                return SocketError.NotConnected;
            }

            if (!_connections.TryGetValue(uri, out connection))
            {
                connection = new Connection(uri, dstEndPoint, _clock());

                if (_firstSocketUsed.Add(uri))
                {
                    connection.SetSocket(Sockets[uri]);
                }

                var connecting = connection;
                connection.Queue = new TurnTcpSendQueue(uri.ToString(), connection, RtpIceChannel.TURN_TCP_MAX_MEDIA_DELAY, TURN_TCP_MAX_MEDIA_BYTES,
                    connect: () => Connect(connecting));
                _connections.Add(uri, connection);
            }

            if (connection.State == ConnectionState.Lost)
            {
                return SocketError.NotConnected;
            }

            isOpen = connection.State == ConnectionState.Open;
        }

        if (!IsTls(uri))
        {
            // A server that has moved, as one that answers with an ALTERNATE-SERVER does, needs a
            // connection of its own.
            if (!connection.ServerEndPoint.Equals(dstEndPoint))
            {
                logger.LogWarning("The connection to ICE server {Uri} is to {ConnectedEndPoint} and can't be used for {ServerEndPoint}.", uri, connection.ServerEndPoint, dstEndPoint);
                return SocketError.Fault;
            }

            if (isOpen && !CheckOpen(connection))
            {
                return SocketError.NotConnected;
            }
        }

        // The queue takes the owner, and disposes of it, whether or not it queues the message.
        var owner = memoryOwner;
        memoryOwner = null;
        if (!connection.Queue.Enqueue(buffer, owner, isMedia) && connection.Queue.IsDisposed)
        {
            return TryTakeFailure(uri, out error) ? error : SocketError.Disconnecting;
        }

        return SocketError.Success;
    }

    /// <summary>
    /// Checks a TCP connection that has been made is still there, and receiving.
    /// </summary>
    /// <returns>False if it has been lost.</returns>
    private bool CheckOpen(Connection connection)
    {
        var receiver = GetReceiver(connection.Uri);

        // Socket.Connected reports the state as of the last I/O operation and stays true after the
        // remote end closes the connection gracefully, so it cannot detect a half closed connection on
        // its own. The receiver can: a zero byte receive on a stream socket is the end of stream.
        //
        // A send doesn't make the connection again, see the class remarks, so the caller records the
        // failure against the ICE server, which takes that server out of the running and lets the
        // checklist move to the next one. Without this the message would go into a dead connection and
        // the failure only be noticed indirectly, once the retry and timeout heuristics gave up.
        if ((receiver != null && receiver.IsEndOfStream) || !connection.Socket.Connected)
        {
            if (!_isClosed())
            {
                logger.LogWarning("The connection to ICE server {Uri} was closed by the remote party.", connection.Uri);
            }

            Lost(connection);
            return false;
        }

        // Receiving stops after a socket error, which needn't be the end of the connection.
        if (receiver != null && !receiver.IsRunningReceive && !receiver.IsClosed)
        {
            receiver.BeginReceiveFrom();
        }

        return true;
    }

    /// <summary>
    /// Records that a connection that was made has gone. Its queue stops.
    /// </summary>
    private void Lost(Connection connection)
    {
        lock (_connections)
        {
            connection.State = ConnectionState.Lost;
        }

        connection.Queue.Dispose();
    }

    /// <summary>
    /// Connects to a server, with the TLS handshake if it's reached that way, and starts receiving. Run by
    /// the connection's own thread before it writes anything. Closing the channel, or an ICE restart that
    /// makes a new connection, closes the socket, which ends it.
    /// </summary>
    /// <returns>True if the connection was made.</returns>
    private bool Connect(Connection connection)
    {
        var uri = connection.Uri;
        var error = SocketError.Fault;

        try
        {
            if (connection.Socket == null)
            {
                RenewSocket(connection);
            }

            connection.Socket.Connect(GetConnectEndPoint(connection.Socket, connection.ServerEndPoint));

            logger.LogDebug("Connected to ICE server {Uri} at {EndPoint}.", uri, connection.ServerEndPoint);

            if (IsTls(uri))
            {
                error = SocketError.SocketError;
                connection.Stream = Authenticate(uri, connection.Socket);
            }
            else
            {
                GetReceiver(uri)?.BeginReceiveFrom();
            }

            lock (_connections)
            {
                connection.State = ConnectionState.Open;
            }

            if (connection.Stream != null)
            {
                // On a thread of its own, as this one goes on to write what's queued.
                _ = Task.Run(async () =>
                {
                    await StartTlsReadLoop(uri, connection.Stream, connection.ServerEndPoint, () => connection.IsDiscarded).ConfigureAwait(false);
                    Lost(connection);
                });
            }

            return true;
        }
        catch (ObjectDisposedException) // The channel has closed, or the connection was discarded.
        {
            error = SocketError.Disconnecting;
        }
        catch (SocketException sockExcp)
        {
            error = sockExcp.SocketErrorCode;
            LogConnectFailure(connection, sockExcp);
        }
        catch (Exception excp)
        {
            LogConnectFailure(connection, excp);
        }

        lock (_connections)
        {
            connection.Error = error;
            connection.State = ConnectionState.Failed;
        }

        return false;
    }

    /// <summary>
    /// Gives a connection a new socket, and receiver, in place of the last one's, which is closed. Making
    /// the socket can take a while if the port range is busy, so it's done on the connection's own thread.
    /// </summary>
    private void RenewSocket(Connection connection)
    {
        var uri = connection.Uri;
        var socket = CreateSocket(uri);

        lock (_connections)
        {
            if (!_closed && !connection.IsDiscarded)
            {
                connection.SetSocket(socket);
                Sockets[uri] = socket;

                // Otherwise it's made by StartReceivers.
                if (_receiversStarted)
                {
                    AddReceiver(uri, socket);
                }

                return;
            }
        }

        socket.Close();
        throw new ObjectDisposedException(nameof(Socket));
    }

    private void LogConnectFailure(Connection connection, Exception excp)
    {
        if (!_isClosed() && !connection.IsDiscarded)
        {
            logger.LogWarning("Connecting to ICE server {Uri} failed. {ErrorMessage}", connection.Uri, excp.Message);
        }
    }

    /// <summary>
    /// The end point to connect a socket to for a server's: through the NAT64 gateway on an IPv6-only
    /// network, and mapped to IPv6 for a dual mode socket, which Mono needs.
    /// </summary>
    private static IPEndPoint GetConnectEndPoint(Socket socket, IPEndPoint serverEndPoint)
    {
        if (socket.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return serverEndPoint;
        }

        var endPoint = Nat64.ToNetwork(serverEndPoint);

        return endPoint.AddressFamily == AddressFamily.InterNetwork ?
            new IPEndPoint(endPoint.Address.MapToIPv6(), endPoint.Port) :
            endPoint;
    }

    /// <summary>
    /// Does the TLS handshake with a server.
    /// </summary>
    private SslStream Authenticate(STUNUri uri, Socket socket)
    {
        // The server has to prove it's the one in the URI: a client of STUN or TURN over TLS must verify
        // the server's identity (RFC 8489 Section 6.2.2). Unless the application checks the certificate
        // itself, it has to be valid for the URI's host name, which AuthenticateAsClient is given, and
        // chain to a trusted root.
        var certificateValidation = _certificateValidation ??
            ((sender, certificate, chain, errors) => IsIceServerCertificateValid(uri, certificate, errors));

        var sslStream = new SslStream(new NetworkStream(socket, false), false, certificateValidation, null);

        try
        {
            // The host name from the URI is the one for SNI and to match the certificate to.
            sslStream.AuthenticateAsClient(uri.Host);
            logger.LogDebug("TLS handshake successful for {Uri}", uri);
            return sslStream;
        }
        catch
        {
            sslStream.Dispose();
            throw;
        }
    }

    private enum ConnectionState
    {
        /// <summary>Being made. What's sent waits in the queue.</summary>
        Connecting,

        /// <summary>Made, and in use.</summary>
        Open,

        /// <summary>It couldn't be made. It can be tried again.</summary>
        Failed,

        /// <summary>It was made and has gone. An ICE restart makes a new one.</summary>
        Lost
    }

    /// <summary>
    /// The connection to one server, and what its queue writes to.
    /// </summary>
    private sealed class Connection : TurnTcpSendQueue.ITarget
    {
        public readonly STUNUri Uri;

        /// <summary>
        /// The socket, or null until the connection's own thread has made one. The server's first
        /// connection has the one made with the channel.
        /// </summary>
        public Socket Socket { get; private set; }

        /// <summary>
        /// True once it's finished with, and the next send to the server makes a new one.
        /// </summary>
        public volatile bool IsDiscarded;

        /// <summary>
        /// The server's end point as the rest of the channel knows it, whatever the socket is connected to.
        /// </summary>
        public readonly IPEndPoint ServerEndPoint;

        /// <summary>When the attempt to connect started.</summary>
        public DateTime StartedAt;

        public ConnectionState State;

        /// <summary>Why it couldn't be made, if it couldn't.</summary>
        public SocketError Error;

        public TurnTcpSendQueue Queue;

        /// <summary>
        /// The TLS stream, or null for TCP. Set by the queue's thread before it writes. That thread is the
        /// only one that writes, which SslStream needs.
        /// </summary>
        public SslStream Stream;

        private TurnTcpSocketTarget _tcp;

        public Connection(STUNUri uri, IPEndPoint serverEndPoint, DateTime startedAt)
        {
            Uri = uri;
            ServerEndPoint = serverEndPoint;
            StartedAt = startedAt;
        }

        /// <summary>Called once, before the queue's thread connects the socket.</summary>
        public void SetSocket(Socket socket)
        {
            Socket = socket;
            _tcp = new TurnTcpSocketTarget(socket);
        }

        public bool WaitWritable(int timeoutMilliseconds) => _tcp.WaitWritable(timeoutMilliseconds);

        public void Write(ReadOnlyMemory<byte> frame)
        {
            if (Stream != null)
            {
                // Written from its array when it has one, as frames from pooled buffers do, because on the older
                // frameworks writing a span copies it to a rented array first.
                if (MemoryMarshal.TryGetArray(frame, out var segment))
                {
                    Stream.Write(segment.Array, segment.Offset, segment.Count);
                }
                else
                {
                    Stream.Write(frame.Span);
                }
            }
            else
            {
                _tcp.Write(frame);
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
    /// <param name="uri">The server's URI, for the log.</param>
    /// <param name="sslStream">The stream to read.</param>
    /// <param name="remoteEndPoint">The server's end point, given with each message.</param>
    /// <param name="isDiscarded">Optional. Whether this end has finished with the connection, so that its
    /// end is no error.</param>
    internal async Task StartTlsReadLoop(STUNUri uri, Stream sslStream, IPEndPoint remoteEndPoint, Func<bool> isDiscarded = null)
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
                        // only handler, and the connection is lost when the loop ends, so every relayed
                        // packet after it was lost and the media session went with it. Drop and continue, the way the other ICE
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
            if (!_isClosed() && isDiscarded?.Invoke() != true)
            {
                logger.LogError(ex, "TLS read loop exception for {Uri}: {Message}", uri, ex.Message);
            }
        }
    }
}
