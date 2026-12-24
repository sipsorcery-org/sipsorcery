//-----------------------------------------------------------------------------
// Filename: UdpReceiver.cs
//
// Description: A UDP socket manager that encapsulates the common logic for managing UDP sockets.
// Original use case for managing RTP communications.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 14 Sep 2025	Aaron Clauson	Refactored from RTPChannel class.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

public delegate void PacketReceivedDelegate(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet);

/// <summary>
/// A basic UDP socket manager. The RTP channel may need both an RTP and Control socket. This class encapsulates
/// the common logic for UDP socket management.
/// </summary>
/// <remarks>
/// .NET Framework Socket source:
/// https://referencesource.microsoft.com/#system/net/system/net/Sockets/Socket.cs
/// .NET Core Socket source:
/// https://github.com/dotnet/runtime/blob/master/src/libraries/System.Net.Sockets/src/System/Net/Sockets/Socket.cs
/// Mono Socket source:
/// https://github.com/mono/mono/blob/master/mcs/class/System/System.Net.Sockets/Socket.cs
/// </remarks>
public class UdpReceiver
{
    /// <summary>
    /// MTU is 1452 bytes so this should be heaps [AC 03 Nov 2024: turns out it's not when considering UDP fragmentation can
    /// result in a max UDP payload of 65535 - 8 (header) = 65527 bytes].
    /// An issue was reported with a real World WeBRTC implementation producing UDP packet sizes of 2144 byes #1045. Consequently
    /// updated from 2048 to 3000.
    /// </summary>
    protected internal const int RECEIVE_BUFFER_SIZE = 3000;

    protected static readonly ILogger logger = LogFactory.CreateLogger<UdpReceiver>();

    private static readonly IPEndPoint s_anyIPv4 = new IPEndPoint(IPAddress.Any, 0);
    private static readonly IPEndPoint s_anyIPv6 = new IPEndPoint(IPAddress.IPv6Any, 0);

    protected readonly Socket m_socket;
    protected byte[] m_recvBuffer;
    protected bool m_isClosed;
    protected volatile bool m_isRunningReceive;
    protected IPEndPoint m_localEndPoint;

    /// <summary>
    /// Guards the check and set of <see cref="m_isRunningReceive"/>. Senders call <see cref="BeginReceiveFrom"/>
    /// from their own threads to restart a stopped receive, and two receives outstanding at once share
    /// <see cref="m_recvBuffer"/>: each overwrites the other's datagrams, for good, as each re-arms on completion.
    /// </summary>
    private readonly object m_receiveLock = new object();
    protected AddressFamily m_addressFamily;

    private readonly AsyncCallback m_endReceiveFrom;

#if NET6_0_OR_GREATER
    /// <summary>
    /// The receive operation, re-used for every datagram as there is only ever one receive in progress.
    /// </summary>
    private ReceiveOperation m_receiveOperation;
#endif

#if NET8_0_OR_GREATER
    /// <summary>
    /// The thread that receives for this receiver, null for the thread pool to do it.
    /// </summary>
    private readonly LinuxReceiveLoop m_receiveLoop;

    /// <summary>
    /// What the receive loop knows this receiver by. Only the loop uses it.
    /// </summary>
    internal long ReceiveLoopID { get; set; }

    // The address of the datagram just received, and that of the last one with the end point it was turned into.
    private SocketAddress m_receivedAddress;
    private SocketAddress m_lastAddress;
    private IPEndPoint m_lastRemoteEndPoint;
#endif

    /// <summary>
    /// The end point that tells the socket which kind of address to report. The socket replaces it, never modifies it.
    /// </summary>
    private EndPoint AnyEndPoint => m_addressFamily == AddressFamily.InterNetwork ? s_anyIPv4 : s_anyIPv6;

    /// <summary>
    /// How many receives in a row have failed, not counting errors about a single datagram. Only the receive in
    /// progress uses it, and there is only ever one.
    /// </summary>
    private int m_receiveFailures;

    public virtual bool IsClosed
    {
        get
        {
            return m_isClosed;
        }
        protected set
        {
            if (m_isClosed == value)
            {
                return;
            }
            m_isClosed = value;
        }
    }

    public virtual bool IsRunningReceive
    {
        get
        {
            return m_isRunningReceive;
        }
        protected set
        {
            if (m_isRunningReceive == value)
            {
                return;
            }
            m_isRunningReceive = value;
        }
    }

    /// <summary>
    /// Fires when a new packet has been received on the UDP socket.
    /// </summary>
    public event PacketReceivedDelegate OnPacketReceived;

    /// <summary>
    /// Fires when there is an error attempting to receive on the UDP socket.
    /// </summary>
    public event Action<string> OnClosed;

    /// <summary>
    /// Fires, on the thread that ran the receive, each time a receive on the UDP socket fails. The parameters are
    /// the receiver, the exception and how many receives in a row have now failed.
    /// The receiver keeps receiving. It retries a single failure at once. After each further failure in a row it
    /// waits longer, doubling up to a second. A successful receive starts the count again. A socket that keeps
    /// failing may never recover on its own, for example once iOS has reclaimed the sockets of a suspended app.
    /// Errors that are about one datagram rather than the socket don't fire this and don't slow receiving:
    /// an ICMP port unreachable or time exceeded for an earlier send, which Windows reports as
    /// <see cref="SocketError.ConnectionReset"/> or <see cref="SocketError.NetworkReset"/>, and a datagram too big
    /// for the receive buffer (<see cref="SocketError.MessageSize"/>).
    /// </summary>
    public event Action<UdpReceiver, Exception, int> OnReceiveFailed;

    public UdpReceiver(Socket socket, int mtu = RECEIVE_BUFFER_SIZE)
        : this(socket)
    {
        m_recvBuffer = new byte[mtu];
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Creates a receiver with a thread to receive on, which has the buffer to do it. The socket must be a
    /// non-blocking one.
    /// </summary>
    internal UdpReceiver(Socket socket, LinuxReceiveLoop receiveLoop)
        : this(socket)
    {
        m_receiveLoop = receiveLoop;
        m_receivedAddress = new SocketAddress(m_addressFamily);
        m_lastAddress = new SocketAddress(m_addressFamily);
    }
#endif

    private UdpReceiver(Socket socket)
    {
        m_socket = socket;
        m_localEndPoint = m_socket.LocalEndPoint as IPEndPoint;
        m_addressFamily = m_socket.LocalEndPoint.AddressFamily;
        m_endReceiveFrom = EndReceiveFrom;
    }

    /// <summary>
    /// Starts the receive. This method returns immediately. An event will be fired in the corresponding "End" event to
    /// return any data received.
    /// </summary>
    public virtual void BeginReceiveFrom()
    {
        // Only one receive may be outstanding: the caller that sets the flag posts it.
        lock (m_receiveLock)
        {
            if (m_isClosed)
            {
                m_isRunningReceive = false;
                return;
            }
            if (m_isRunningReceive)
            {
                return;
            }
            m_isRunningReceive = true;
        }

        PostReceive();
    }

    /// <summary>
    /// Posts the next receive. Called only while holding the receive, that is with <see cref="m_isRunningReceive"/>
    /// set by this caller (<see cref="BeginReceiveFrom"/>) or still set by the receive that just completed.
    /// </summary>
    private void PostReceive()
    {
        if (m_isClosed)
        {
            m_isRunningReceive = false;
            return;
        }

        try
        {
#if NET8_0_OR_GREATER
            if (m_receiveLoop != null)
            {
                m_receiveLoop.Add(m_socket, this);
                if (m_isClosed)
                {
                    // Closed meanwhile, maybe before there was anything to remove.
                    m_receiveLoop.Remove(this, m_socket);
                }
                return;
            }
#endif

            EndPoint recvEndPoint = AnyEndPoint;
            BeginSocketReceive(ref recvEndPoint, m_endReceiveFrom);
        }
        catch (ObjectDisposedException)
        {
            // Thrown when socket is closed. Can be safely ignored.
            m_isRunningReceive = false;
        }
        catch (SocketException sockExcp)
        {
            // .NET Framework and .NET Core up to 5 throw a receive that fails straight away from BeginReceiveFrom,
            // including a ConnectionReset for an ICMP port unreachable that arrived between receives. .NET 6 and
            // later complete it and throw from EndReceiveFrom. Either way it's one failed receive: the receive is
            // kept, and the next one starts as it would after EndReceiveFrom.
            ContinueReceive(HandleReceiveException(sockExcp), true);
        }
        catch (Exception excp)
        {
            m_isRunningReceive = false;
            // From https://github.com/dotnet/corefx/blob/e99ec129cfd594d53f4390bf97d1d736cff6f860/src/System.Net.Sockets/src/System/Net/Sockets/Socket.cs#L3262
            // the BeginReceiveFrom will only throw if there is an problem with the arguments or the socket has been disposed of. In that
            // case the socket can be considered to be unusable and there's no point trying another receive.
            logger.LogError(excp, "Exception UdpReceiver.BeginReceiveFrom. {ErrorMessage}", excp.Message);
            Close(excp.Message);
        }
    }

    /// <summary>
    /// Handler for end of the begin receive call.
    /// </summary>
    /// <param name="ar">Contains the results of the receive.</param>
    /// <remarks>An override has to call this method to complete the receive, unless it also overrides
    /// <see cref="BeginReceiveFrom"/> to start its own: the result isn't one the socket's EndReceiveFrom takes.</remarks>
    protected virtual void EndReceiveFrom(IAsyncResult ar)
    {
        int retryDelay = 0;
        bool completedSynchronously = ar.CompletedSynchronously;

        // Set once the next receive is in progress. It may complete on another thread at once, so from then on this
        // call must not touch the receive.
        bool isNextPosted = false;

        try
        {
            EndPoint remoteEP = AnyEndPoint;

            // Always completed, even once the receiver is closed: an IAsyncResult that's never ended surfaces as an
            // UnobservedTaskException, see https://github.com/sipsorcery-org/sipsorcery/issues/1494.
            int bytesRead = EndSocketReceive(ar, ref remoteEP);

            if (!m_isClosed)
            {
                ResetReceiveFailures();

                if (bytesRead > 0)
                {
                    // During experiments IPPacketInformation wasn't getting set on Linux. Without it the local IP address
                    // cannot be determined when a listener was bound to IPAddress.Any (or IPv6 equivalent). If the caller
                    // is relying on getting the local IP address on Linux then something may fail.
                    //if (packetInfo != null && packetInfo.Address != null)
                    //{
                    //    localEndPoint = new IPEndPoint(packetInfo.Address, localEndPoint.Port);
                    //}

                    DeliverPacket(remoteEP as IPEndPoint, bytesRead);
                }
            }

#if NET6_0_OR_GREATER
            if (ReferenceEquals(ar, m_receiveOperation))
            {
                // A receive reads a datagram that is already waiting straight away. Starting the next one here works
                // through those in this loop, with neither a separate call to ask the socket whether there are any nor
                // a level of stack for each.
                while (!m_isClosed && !isNextPosted)
                {
                    isNextPosted = m_receiveOperation.Start(m_socket);

                    if (!isNextPosted)
                    {
                        bytesRead = m_receiveOperation.End(out remoteEP);
                        if (bytesRead > 0)
                        {
                            DeliverPacket(remoteEP as IPEndPoint, bytesRead);
                        }
                    }
                }
                return;
            }
#endif

            // If there is still data available it should be read now. This is more efficient than calling
            // BeginReceiveFrom which will incur the overhead of creating the callback and then immediately firing it.
            // It also avoids the situation where if the application cannot keep up with the network then BeginReceiveFrom
            // will be called synchronously (if data is available it calls the callback method immediately) which can
            // create a very nasty stack.
            if (!m_isClosed && m_socket.Available > 0)
            {
                while (!m_isClosed && m_socket.Available > 0)
                {
                    remoteEP = AnyEndPoint;
                    int bytesReadSync = m_socket.ReceiveFrom(m_recvBuffer, 0, m_recvBuffer.Length, SocketFlags.None, ref remoteEP);

                    if (bytesReadSync > 0)
                    {
                        DeliverPacket(remoteEP as IPEndPoint, bytesReadSync);
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception) when (m_isClosed)
        {
            // Closing the receiver closes the socket under the receive in progress, which then fails.
        }
        catch (ObjectDisposedException)
        {
            // The socket was closed without closing the receiver. The next receive fails the same way and lets
            // the receive go, as BeginReceiveFrom does for a closed socket.
        }
        catch (Exception excp)
        {
            retryDelay = HandleReceiveException(excp);
        }
        finally
        {
            // Hand the receive straight on rather than clearing the flag and calling BeginReceiveFrom: between
            // the two a sender's BeginReceiveFrom would see no receive running and post a second one.
            if (!isNextPosted)
            {
                ContinueReceive(retryDelay, completedSynchronously);
            }
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// Receives the datagram that is waiting. Called only by the receive loop.
    /// </summary>
    internal void ReceiveWaiting(byte[] buffer)
    {
        try
        {
            int bytesRead = m_socket.ReceiveFrom(buffer, SocketFlags.None, m_receivedAddress);
            ResetReceiveFailures();

            if (m_lastRemoteEndPoint == null || !m_receivedAddress.Equals(m_lastAddress))
            {
                m_lastRemoteEndPoint = (IPEndPoint)AnyEndPoint.Create(m_receivedAddress);
                (m_lastAddress, m_receivedAddress) = (m_receivedAddress, m_lastAddress);
            }

            if (bytesRead > 0 && !m_isClosed)
            {
                DeliverPacket(m_lastRemoteEndPoint, buffer.AsSpan(0, bytesRead));
            }
        }
        catch (Exception) when (m_isClosed)
        {
            // Closing the receiver closes the socket under the receive in progress, which then fails.
        }
        catch (SocketException sockExcp) when (sockExcp.SocketErrorCode == SocketError.WouldBlock)
        {
            // The kernel found the datagram damaged and dropped it after it had said there was one.
        }
        catch (ObjectDisposedException)
        {
            // The socket was closed without closing the receiver.
            m_receiveLoop.Remove(this, m_socket);
            m_isRunningReceive = false;
        }
        catch (Exception excp)
        {
            int retryDelay = HandleReceiveException(excp);
            if (retryDelay > 0)
            {
                m_receiveLoop.Remove(this, m_socket);
                ContinueReceive(retryDelay, false);
            }
        }
    }
#endif

    /// <summary>
    /// Ends a run of failed receives, if there is one, as a receive has succeeded.
    /// </summary>
    private void ResetReceiveFailures()
    {
        if (m_receiveFailures > 0)
        {
            logger.LogInformation("UdpReceiver on {LocalEndPoint} received after {ReceiveFailures} failed receives in a row.", m_localEndPoint, m_receiveFailures);
            m_receiveFailures = 0;
        }
    }

    /// <summary>
    /// Starts a receive on the socket. Unit tests override it to stand in for a socket that fails.
    /// </summary>
    internal virtual IAsyncResult BeginSocketReceive(ref EndPoint remoteEP, AsyncCallback callback)
    {
#if NET6_0_OR_GREATER
        m_receiveOperation ??= new ReceiveOperation(m_recvBuffer, remoteEP, callback);
        if (!m_receiveOperation.Start(m_socket))
        {
            callback(m_receiveOperation);
        }
        return m_receiveOperation;
#else
        return m_socket.BeginReceiveFrom(m_recvBuffer, 0, m_recvBuffer.Length, SocketFlags.None, ref remoteEP, callback, null);
#endif
    }

    /// <summary>
    /// Completes a receive started by <see cref="BeginSocketReceive"/>.
    /// </summary>
    internal virtual int EndSocketReceive(IAsyncResult ar, ref EndPoint remoteEP)
    {
#if NET6_0_OR_GREATER
        return ((ReceiveOperation)ar).End(out remoteEP);
#else
        return m_socket.EndReceiveFrom(ar, ref remoteEP);
#endif
    }

#if NET6_0_OR_GREATER
    /// <summary>
    /// A receive that can be started again once it has completed. The socket's own BeginReceiveFrom creates a task, a
    /// continuation, an end point and the objects that tie them together for every datagram. This creates nothing for a
    /// datagram from the same end point as the last: that end point is passed on again, so it must not be modified.
    /// </summary>
    private sealed class ReceiveOperation : SocketAsyncEventArgs, IAsyncResult
    {
        private readonly AsyncCallback _callback;

        public ReceiveOperation(byte[] buffer, EndPoint anyEndPoint, AsyncCallback callback)
        {
            _callback = callback;
            RemoteEndPoint = anyEndPoint;
            SetBuffer(buffer, 0, buffer.Length);
        }

        /// <summary>
        /// Starts the receive.
        /// </summary>
        /// <returns>True if it's in progress, and the callback will be called. False if it has already completed, and
        /// the callback won't be.</returns>
        public bool Start(Socket socket)
        {
            CompletedSynchronously = false;
            bool isPending = socket.ReceiveFromAsync(this);
            if (!isPending)
            {
                CompletedSynchronously = true;
            }
            return isPending;
        }

        /// <summary>
        /// Gets the result of a completed receive, throwing if it failed.
        /// </summary>
        public int End(out EndPoint remoteEndPoint)
        {
            if (SocketError != SocketError.Success)
            {
                throw new SocketException((int)SocketError);
            }
            remoteEndPoint = RemoteEndPoint;
            return BytesTransferred;
        }

        protected override void OnCompleted(SocketAsyncEventArgs e) => _callback(this);

        public bool CompletedSynchronously { get; private set; }
        public bool IsCompleted => true; // Only ever seen by the callback.
        public object AsyncState => null;
        public WaitHandle AsyncWaitHandle => throw new NotSupportedException();
    }
#endif

    /// <summary>
    /// Starts the next receive once the last one has completed. Called only while holding the receive, that is
    /// with <see cref="m_isRunningReceive"/> still set by the receive that just completed, which keeps it set
    /// through any wait.
    /// </summary>
    /// <param name="retryDelay">How long to wait first, in milliseconds, after a run of failed receives.</param>
    /// <param name="completedSynchronously">Whether the last receive completed, or failed, before the call that
    /// started it returned.</param>
    private void ContinueReceive(int retryDelay, bool completedSynchronously)
    {
        if (m_isClosed)
        {
            m_isRunningReceive = false;
        }
        else if (retryDelay > 0)
        {
            // If the receiver is closed during the wait, PostReceive lets the receive go.
            Task.Delay(retryDelay).ContinueWith(_ => PostReceive(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        else if (completedSynchronously)
        {
            // On .NET 6 and later a receive whose datagram or error is already waiting completes inside
            // BeginReceiveFrom, which calls EndReceiveFrom on the same stack. Starting the next receive from
            // there nests one level deeper per receive: a socket that failed every receive at once overflowed
            // the stack and ended the process. So the next receive starts from the thread pool instead.
            ThreadPool.UnsafeQueueUserWorkItem(_ => PostReceive(), null);
        }
        else
        {
            PostReceive();
        }
    }

    /// <summary>
    /// Deals with an exception from a receive and says how long to wait before the next one. An error about one
    /// datagram is logged and the next receive goes ahead at once. Any other failure is counted, logged at the
    /// start of a run and again once the retries have slowed to their longest wait, and passed on through
    /// <see cref="OnReceiveFailed"/>.
    /// </summary>
    /// <param name="excp">The exception from the receive.</param>
    /// <returns>The wait in milliseconds before the next receive.</returns>
    private int HandleReceiveException(Exception excp)
    {
        if (excp is SocketException sockExcp && sockExcp.SocketErrorCode.IsDatagramError())
        {
            // ConnectionReset is raised when the OS receives an ICMP "port unreachable" message.
            // On a UDP socket this commonly occurs when:
            //  - The remote party has not yet opened its RTP socket (e.g. during call setup),
            //  - The remote endpoint changed (hold, transfer) and the old port is no longer listening,
            //  - The remote process terminated and the OS rejected a subsequent outgoing packet.
            // In all cases the local socket is still perfectly usable — the error relates to a
            // single outbound send, not to the health of the receive path. The receive loop must
            // continue so that packets arriving from the (possibly new) remote endpoint are not lost.
            logger.LogWarning("SocketException UdpReceiver.EndReceiveFrom ({SocketErrorCode}). {ErrorMessage}", sockExcp.SocketErrorCode, sockExcp.Message);
            return 0;
        }

        // Other errors are non-fatal for a UDP receive path too: the receive carries on. But a socket that has
        // died, for example one whose resources iOS reclaimed while the app was suspended, fails every receive
        // at once, so each further failure in a row waits longer before the next try, the same way as the SIP TCP
        // channel's accepts do.
        m_receiveFailures = AcceptRetryBackoff.AddFailure(m_receiveFailures);
        int retryDelay = AcceptRetryBackoff.GetDelayMilliseconds(m_receiveFailures);

        if (m_receiveFailures == 1)
        {
            logger.LogWarning(excp, "Exception UdpReceiver receiving on {LocalEndPoint} ({ExcpType}), retrying. {ErrorMessage}", m_localEndPoint, excp.GetType(), excp.Message);
        }
        else if (AcceptRetryBackoff.IsFirstAtMaxDelay(m_receiveFailures))
        {
            logger.LogError(excp, "UdpReceiver on {LocalEndPoint} has failed {ReceiveFailures} receives in a row ({ExcpType}), retrying every {RetryDelayMilliseconds} ms until one succeeds or it is closed. {ErrorMessage}", m_localEndPoint, m_receiveFailures, excp.GetType(), retryDelay, excp.Message);
        }

        try
        {
            OnReceiveFailed?.Invoke(this, excp, m_receiveFailures);
        }
        catch (Exception handlerExcp)
        {
            logger.LogError(handlerExcp, "Exception UdpReceiver OnReceiveFailed handler. {ErrorMessage}", handlerExcp.Message);
        }

        return retryDelay;
    }

    /// <summary>
    /// Hands a packet just received to <see cref="CallOnPacketReceivedCallback"/>, in an array of its own: the
    /// receive buffer is about to be used for the next one.
    /// </summary>
    private void DeliverPacket(IPEndPoint remoteEndPoint, int length) => DeliverPacket(remoteEndPoint, m_recvBuffer.AsSpan(0, length));

    private void DeliverPacket(IPEndPoint remoteEndPoint, ReadOnlySpan<byte> datagram)
    {
        try
        {
            CallOnPacketReceivedCallback(m_localEndPoint.Port, remoteEndPoint, datagram.ToArray());
        }
        catch (Exception excp)
        {
            // An exception here almost always originates from processing a single inbound
            // packet (e.g. a malformed STUN/RTP/TURN packet throwing in the packet-received handler).
            // A bad packet from any remote party - including an unauthenticated one during ICE
            // connectivity checks - must not be allowed to tear down the media session, nor count as
            // a failure of the socket. We log and drop the offending packet and carry on receiving.
            // This mirrors the drop-and-continue behaviour of SIPUDPChannel.EndReceiveFrom.
            logger.LogError(excp, "Exception UdpReceiver.EndReceiveFrom. {ErrorMessage}", excp.Message);
        }
    }

    /// <summary>
    /// Closes the socket and stops any new receives from being initiated.
    /// </summary>
    public virtual void Close(string reason)
    {
        if (!m_isClosed)
        {
            m_isClosed = true;
#if NET8_0_OR_GREATER
            m_receiveLoop?.Remove(this, m_socket);
#endif
            m_socket?.Close();
#if NET6_0_OR_GREATER
            // With a receive in progress this takes effect once that completes, which closing the socket makes it do.
            m_receiveOperation?.Dispose();
#endif

            OnClosed?.Invoke(reason);
        }
    }

    /// <summary>
    /// Raises <see cref="OnPacketReceived"/>. A packet that came through a NAT64 gateway is reported
    /// as from the IPv4 end point it was sent from (<see cref="Nat64"/>).
    /// </summary>
    protected virtual void CallOnPacketReceivedCallback(int localPort, IPEndPoint remoteEndPoint, byte[] packet)
    {
        OnPacketReceived?.Invoke(this, localPort, Nat64.FromNetwork(remoteEndPoint), packet);
    }
}
