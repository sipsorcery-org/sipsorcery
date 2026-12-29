//-----------------------------------------------------------------------------
// Filename: RTPChannel.cs
//
// Description: Communications channel to send and receive RTP and RTCP packets
// and whatever else happens to be multiplexed.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 27 Feb 2012	Aaron Clauson	Created, Hobart, Australia.
// 06 Dec 2019  Aaron Clauson   Simplify by removing all frame logic and reduce responsibility
//                              to only managing sending and receiving of packets.
// 28 Dec 2019  Aaron Clauson   Added RTCP reporting as per RFC3550.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.HighPerformance.Buffers;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

public enum RTPChannelSocketsEnum
{
    RTP = 0,
    Control = 1
}

/// <summary>
/// A communications channel for transmitting and receiving Real-time Protocol (RTP) and
/// Real-time Control Protocol (RTCP) packets. This class performs the socket management
/// functions.
/// </summary>
public class RTPChannel : IDisposable
{
    private static readonly ILogger logger = LogFactory.CreateLogger<RTPChannel>();
    protected UdpReceiver m_rtpReceiver;
    private Socket m_controlSocket;
    private readonly PortRange m_portRange;
    protected UdpReceiver m_controlReceiver;
    private bool m_rtpReceiverStarted = false;
    private bool m_controlReceiverStarted = false;
    private bool m_isClosed;
    private readonly IPEndPointMap<IPEndPoint> m_mapToIPv6 = IPEndPointMap.ToIPv6();

#if NET8_0_OR_GREATER
    // For the non-blocking sends of a channel with a receive loop: one for each socket, as each sends to an end point
    // of its own.
    private readonly IPEndPointMap<SocketAddress> m_rtpSocketAddress = IPEndPointMap.ToSocketAddress();
    private readonly IPEndPointMap<SocketAddress> m_controlSocketAddress = IPEndPointMap.ToSocketAddress();

    /// <summary>
    /// The thread that receives on both sockets, null for the thread pool to do it.
    /// </summary>
    private readonly LinuxReceiveLoop m_receiveLoop = LinuxReceiveLoop.Next(ReceiveThreads);

    // The async sends queued in the runtime, as the send buffer was full. While there are any, a packet is queued after
    // them rather than sent at once, so that it doesn't overtake them.
    private int m_queuedSends;
#endif

    /// <summary>
    /// How many threads to receive on for all the channels created from now on. With the default of zero the thread
    /// pool does it. Threads of their own take much less CPU time and don't have to wait when the rest of the
    /// application keeps the pool busy, but the handlers of the packets received must not block: each thread serves
    /// many channels. One thread is enough for over a thousand calls. Only used on Linux with .NET 8 or later.
    /// </summary>
    public static int ReceiveThreads { get; set; }

    /// <summary>
    /// Whether this is a channel with no <see cref="Send(RTPChannelSocketsEnum, IPEndPoint, ReadOnlyMemory{byte}, IDisposable)"/> of its own. A derived class may keep the arrays it is
    /// asked to send, so it never gets a rented one.
    /// </summary>
    private bool CanSendRented => GetType() == typeof(RTPChannel);

    public Socket RtpSocket { get; private set; }

    /// <summary>
    /// The last remote end point an RTP packet was sent to or received from. Used for 
    /// reporting purposes only.
    /// </summary>
    protected IPEndPoint LastRtpDestination { get; set; }

    /// <summary>
    /// The last remote end point an RTCP packet was sent to or received from. Used for
    /// reporting purposes only.
    /// </summary>
    internal IPEndPoint LastControlDestination { get; private set; }

    /// <summary>
    /// The local port we are listening for RTP (and whatever else is multiplexed) packets on.
    /// </summary>
    public int RTPPort { get; private set; }

    /// <summary>
    /// The local end point the RTP socket is listening on.
    /// </summary>
    public IPEndPoint RTPLocalEndPoint { get; private set; }

    [Obsolete("This property has been renamed to RTPSrflxEndPoint, it will be removed in a future release.", false)]
    public IPEndPoint RTPDynamicNATEndPoint
    {
        get => RTPSrflxEndPoint;
        set => RTPSrflxEndPoint = value;
    }

    /// <summary>
    /// tl;dr Allows the setting of the RTP channel's public endpoint for SDP offers and answers. By itself it's
    /// typically not enough to deal with NAT
    /// 
    /// This end point can be set by the application if it is able to determine the external endpoint of the RTP socket
    /// in a NAT environment. This end point will be used when sending SDP offers and answers to indicate the RTP socket's
    /// public end point. This end point will be used when setting the connection information in the SDP for VoIP scenarios,
    /// it's not used for WebRTC scenarios since the ICE negotiation does a much better job of determining the public end point.
    /// If the RTP channel is behind anything any type of NAT, except a full cone NAT, then setting this property is not guaranteed 
    /// to be enough by itself. The remote party will also need some way to take advantage of knowing the public IP address such
    /// as by using it with a TURN relay allocation to set the permissions for this endpoint address.
    /// </summary>
    public IPEndPoint RTPSrflxEndPoint { get; set; }

    /// <summary>
    /// The transport-wide congestion control state of this channel, shared by the streams on it: one sequence
    /// number counter for the packets they send, and the arrivals of the ones they receive, for the feedback.
    /// </summary>
    internal TransportWideCC TransportWideCC { get; } = new TransportWideCC();

    /// <summary>
    /// The local port we are listening for RTCP packets on.
    /// </summary>
    public int ControlPort { get; private set; }

    /// <summary>
    /// The local end point the control socket is listening on.
    /// </summary>
    public IPEndPoint ControlLocalEndPoint { get; private set; }

    /// <summary>
    /// Returns true if the RTP socket supports dual mode IPv4 and IPv6. If the control
    /// socket exists it will be the same.
    /// </summary>
    public bool IsDualMode
    {
        get
        {
            if (RtpSocket != null && RtpSocket.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return RtpSocket.DualMode;
            }
            else
            {
                return false;
            }
        }
    }

    public bool IsClosed
    {
        get { return m_isClosed; }
    }

    /// <summary>
    /// int localPort, IPEndPoint remoteEndPoint, byte[] packet.
    /// </summary>
    public event Action<int, IPEndPoint, byte[]> OnRTPDataReceived;
    public event Action<int, IPEndPoint, byte[]> OnControlDataReceived;
    public event Action<string> OnClosed;

    /// <summary>
    /// This event gets fired when a STUN message is received by this channel.
    /// The event is for diagnostic purposes only.
    /// Parameters:
    ///  - STUNMessage: The received STUN message.
    ///  - IPEndPoint: The remote end point the STUN message was received from.
    ///  - bool: True if the message was received via a TURN server relay.
    /// </summary>
    public event Action<STUNMessage, IPEndPoint, bool> OnStunMessageReceived;

    /// <summary>
    /// Creates a new RTP channel. The RTP and optionally RTCP sockets will be bound in the constructor.
    /// They do not start receiving until the Start method is called.
    /// </summary>
    /// <param name="createControlSocket">Set to true if a separate RTCP control socket should be created. If RTP and
    /// RTCP are being multiplexed (as they are for WebRTC) there's no need to a separate control socket.</param>
    /// <param name="bindAddress">Optional. An IP address belonging to a local interface that will be used to bind
    /// the RTP and control sockets to. If left empty then the IPv6 any address will be used if IPv6 is supported
    /// and fallback to the IPv4 any address.</param>
    /// <param name="bindPort">Optional. The specific port to attempt to bind the RTP port on.</param>
    public RTPChannel(bool createControlSocket, IPAddress bindAddress, int bindPort = 0, PortRange rtpPortRange = null)
    {
        NetServices.CreateRtpSocket(createControlSocket, bindAddress, bindPort, rtpPortRange, out var rtpSocket, out m_controlSocket);

        if (rtpSocket == null)
        {
            throw new ApplicationException("The RTP channel was not able to create an RTP socket.");
        }
        else if (createControlSocket && m_controlSocket == null)
        {
            throw new ApplicationException("The RTP channel was not able to create a Control socket.");
        }

        RtpSocket = rtpSocket;
        RTPLocalEndPoint = RtpSocket.LocalEndPoint as IPEndPoint;
        RTPPort = RTPLocalEndPoint.Port;
        ControlLocalEndPoint = (m_controlSocket != null) ? m_controlSocket.LocalEndPoint as IPEndPoint : null;
        ControlPort = (m_controlSocket != null) ? ControlLocalEndPoint.Port : 0;

        m_portRange = rtpPortRange;
        m_portRange?.Hold(RtpSocket);

#if NET8_0_OR_GREATER
        if (m_receiveLoop != null)
        {
            RtpSocket.Blocking = false;
            m_controlSocket?.Blocking = false;
        }
#endif
    }

    /// <summary>
    /// Starts listening on the RTP and control ports.
    /// </summary>
    public void Start()
    {
        StartRtpReceiver();
        StartControlReceiver();
    }

    /// <summary>
    /// Starts the UDP receiver that listens for RTP packets.
    /// </summary>
    public void StartRtpReceiver()
    {
        if (!m_rtpReceiverStarted)
        {
            m_rtpReceiverStarted = true;

            logger.LogDebug("RTPChannel for {LocalEndPoint} started.", RtpSocket.LocalEndPoint);

            m_rtpReceiver = CreateReceiver(RtpSocket);
            m_rtpReceiver.OnPacketReceived += OnRTPPacketReceived;
            m_rtpReceiver.OnClosed += Close;
            m_rtpReceiver.BeginReceiveFrom();
        }
    }

    /// <summary>
    /// Starts the UDP receiver that listens for RTCP (control) packets.
    /// </summary>
    public void StartControlReceiver()
    {
        if (!m_controlReceiverStarted && m_controlSocket != null)
        {
            m_controlReceiverStarted = true;

            m_controlReceiver = CreateReceiver(m_controlSocket);
            m_controlReceiver.OnPacketReceived += OnControlPacketReceived;
            m_controlReceiver.OnClosed += Close;
            m_controlReceiver.BeginReceiveFrom();
        }
    }

    private UdpReceiver CreateReceiver(Socket socket)
    {
#if NET8_0_OR_GREATER
        if (m_receiveLoop != null)
        {
            return new UdpReceiver(socket, m_receiveLoop);
        }
#endif
        return new UdpReceiver(socket);
    }

    /// <summary>
    /// Closes the session's RTP and control ports.
    /// </summary>
    public void Close(string reason)
    {
        if (!m_isClosed)
        {
            try
            {
                string closeReason = reason ?? "normal";

                if (m_controlReceiver == null)
                {
                    logger.LogDebug("RTPChannel closing, RTP receiver on port {RTPPort}. Reason: {closeReason}.", RTPPort, closeReason);
                }
                else
                {
                    logger.LogDebug("RTPChannel closing, RTP receiver on port {RTPPort}, Control receiver on port {ControlPort}. Reason: {closeReason}.", RTPPort, ControlPort, closeReason);
                }

                m_isClosed = true;
                m_rtpReceiver?.Close(null);
                m_controlReceiver?.Close(null);

                // A receiver closes its socket, but a channel that was never started has none.
                RtpSocket.Close();
                m_controlSocket?.Close();
                m_portRange?.Release(RTPLocalEndPoint);

                OnClosed?.Invoke(closeReason);
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception RTPChannel.Close. {ErrorMessage}", excp);
            }
        }
    }

    /// <summary>
    /// Whether a layer under RTP, such as ICE, has authenticated a remote end point as one of the
    /// remote peer's addresses. A media stream accepts RTP from such an end point even though it's
    /// not the one it sends to. A plain RTP channel has no such layer, so it authenticates none and
    /// leaves the stream's own rules to decide.
    /// </summary>
    /// <param name="remoteEndPoint">The end point an RTP packet was received from.</param>
    /// <returns>True if the end point has been authenticated as the remote peer's.</returns>
    internal virtual bool IsAuthenticatedRemoteEndPoint(IPEndPoint remoteEndPoint) => false;

    /// <summary>
    /// The send method for the RTP channel.
    /// </summary>
    /// <param name="sendOn">The socket to send on. Can be the RTP or Control socket.</param>
    /// <param name="dstEndPoint">The destination end point to send to.</param>
    /// <param name="buffer">The data to send.</param>
    /// <returns>The result of initiating the send. This result does not reflect anything about
    /// whether the remote party received the packet or not.</returns>
    public virtual SocketError Send(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, byte[] buffer)
        => Send(sendOn, dstEndPoint, buffer.AsMemory(), null);

    /// <summary>
    /// Initiates a send and disposes <paramref name="memoryOwner"/> when the buffer is no longer in use.
    /// Ownership transfers to the channel even when the send fails.
    /// </summary>
    /// <param name="sendOn">The RTP or control socket to use.</param>
    /// <param name="dstEndPoint">The destination endpoint.</param>
    /// <param name="buffer">The data to send.</param>
    /// <param name="memoryOwner">The optional owner of the buffer, transferred to this method.</param>
    /// <returns>The result of initiating the send.</returns>
    public virtual SocketError Send(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, ReadOnlyMemory<byte> buffer, IDisposable memoryOwner)
        => SendDatagram(sendOn, dstEndPoint, buffer, null, memoryOwner);

    /// <summary>
    /// Copies and sends data from the specified RTP channel socket.
    /// </summary>
    /// <param name="sendOn">The RTP or control socket to use.</param>
    /// <param name="dstEndPoint">The destination endpoint.</param>
    /// <param name="buffer">The data to copy and send.</param>
    /// <returns>The result of initiating the send.</returns>
    public SocketError Send(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, ReadOnlySpan<byte> buffer)
    {
        var (memory, owner) = BufferUtils.RentCopy(buffer);
        return Send(sendOn, dstEndPoint, memory, owner);
    }

    /// <summary>
    /// Sends the start of an array rented from the shared <see cref="ArrayPool{T}"/> on the RTP socket. The array belongs
    /// to this method from the call on: it goes back to the pool once the socket is done with it.
    /// </summary>
    /// <param name="dstEndPoint">The destination end point to send to.</param>
    /// <param name="rented">The rented array, with the data to send at its start.</param>
    /// <param name="length">The number of bytes to send.</param>
    /// <returns>As for <see cref="Send(RTPChannelSocketsEnum, IPEndPoint, ReadOnlyMemory{byte}, IDisposable)"/>.</returns>
    internal SocketError SendRented(IPEndPoint dstEndPoint, byte[] rented, int length)
    {
        if (!CanSendRented)
        {
            byte[] buffer = rented.AsSpan(0, length).ToArray();
            ArrayPool<byte>.Shared.Return(rented);
            return Send(RTPChannelSocketsEnum.RTP, dstEndPoint, buffer);
        }

        return SendDatagram(RTPChannelSocketsEnum.RTP, dstEndPoint, rented.AsMemory(0, length), rented, null);
    }

    /// <summary>
    /// Sends a datagram, releasing its buffer once the socket no longer needs it. Ownership of
    /// <paramref name="rented"/> and <paramref name="memoryOwner"/> transfers to this method even when the send fails.
    /// </summary>
    /// <param name="rented">An array rented from the shared <see cref="ArrayPool{T}"/> to return when done, or null.</param>
    /// <param name="memoryOwner">The owner of the buffer to dispose of when done, or null.</param>
    private SocketError SendDatagram(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, ReadOnlyMemory<byte> buffer, byte[] rented, IDisposable memoryOwner)
    {
        // Set once a pending send has taken over releasing the buffer.
        bool isPending = false;

        try
        {
            if (m_isClosed)
            {
                return SocketError.Disconnecting;
            }

            if (dstEndPoint is null)
            {
                throw new ArgumentException(nameof(dstEndPoint), "An empty destination was specified to Send in RTPChannel.");
            }
            if (buffer.IsEmpty)
            {
                throw new ArgumentException(nameof(buffer), "The buffer must be set and non empty for Send in RTPChannel.");
            }
            if (IPAddress.Any.Equals(dstEndPoint.Address) || IPAddress.IPv6Any.Equals(dstEndPoint.Address))
            {
                logger.LogWarning("The destination address for Send in RTPChannel cannot be {Address}.", dstEndPoint.Address);
                return SocketError.DestinationAddressRequired;
            }

            try
            {
                var sendSocket = RtpSocket;
                if (sendOn is RTPChannelSocketsEnum.Control)
                {
                    LastControlDestination = dstEndPoint;
                    if (m_controlSocket is null)
                    {
                        throw new ApplicationException("RTPChannel was asked to send on the control socket but none exists.");
                    }
                    else
                    {
                        sendSocket = m_controlSocket;
                    }
                }
                else
                {
                    LastRtpDestination = dstEndPoint;
                }

                // On an IPv6-only network an IPv4 destination is reached through its NAT64 gateway.
                var networkEndPoint = sendSocket.AddressFamily == AddressFamily.InterNetworkV6 ? Nat64.ToNetwork(dstEndPoint) : dstEndPoint;

                //Prevent Send to IPV4 while socket is IPV6 (Mono Error)
                if (networkEndPoint.AddressFamily is AddressFamily.InterNetwork && sendSocket.AddressFamily != networkEndPoint.AddressFamily)
                {
                    networkEndPoint = m_mapToIPv6.Map(networkEndPoint);
                }

                //Fix ReceiveFrom logic if any previous exception happens
                if (m_rtpReceiver.IsRunningReceive is false && m_rtpReceiver.IsClosed is false)
                {
                    m_rtpReceiver.BeginReceiveFrom();
                }

#if NET8_0_OR_GREATER
                // An async send makes the runtime watch the socket too, and wake up for every datagram sent on it
                // from then on. So with a receive loop it's only for when the send buffer is full, and for the
                // packets after that until those queued have gone.
                if (m_receiveLoop != null && Volatile.Read(ref m_queuedSends) == 0 &&
                    TrySendNow(sendSocket, buffer.Span, (sendOn == RTPChannelSocketsEnum.Control ? m_controlSocketAddress : m_rtpSocketAddress).Map(networkEndPoint)))
                {
                    return SocketError.Success;
                }
#endif
#if NET6_0_OR_GREATER
                // A datagram nearly always goes straight into the socket's send buffer. Then the send has completed
                // here, and only the socket address the runtime makes of the end point was allocated for it. The
                // overload that takes a SocketAddress would spare that, but from .NET 8.0.7 on it can clear the address
                // of another send on the same socket at the same time, which then fails (dotnet/runtime#138334).
                var send = sendSocket.SendToAsync(buffer, SocketFlags.None, networkEndPoint);
                if (send.IsCompletedSuccessfully)
                {
                    send.GetAwaiter().GetResult();
                }
                else
                {
                    isPending = true;
#if NET8_0_OR_GREATER
                    bool isQueued = m_receiveLoop != null;
                    if (isQueued)
                    {
                        Interlocked.Increment(ref m_queuedSends);
                    }
#else
                    const bool isQueued = false;
#endif
                    _ = EndSendToAsync(send, sendOn, networkEndPoint, rented, memoryOwner, isQueued);
                }
#else
                // The extension disposes of the owner itself once the send ends or fails to start.
                var sendState = new SendState(sendSocket, sendOn, networkEndPoint, rented);
                sendSocket.BeginSendTo(buffer, Interlocked.Exchange(ref memoryOwner, null), SocketFlags.None, networkEndPoint, EndSendTo, sendState);
                isPending = true;
#endif
                return SocketError.Success;
            }
            catch (ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
            {
                return SocketError.Disconnecting;
            }
            catch (SocketException sockExcp)
            {
                LogSendFailure(sockExcp, sendOn, dstEndPoint);
                return sockExcp.SocketErrorCode;
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception RTPChannel.Send. {ErrorMesssage}", excp.Message);
                return SocketError.Fault;
            }
        }
        finally
        {
            if (!isPending)
            {
                Release(rented, memoryOwner);
            }
        }
    }

    /// <summary>
    /// Sends a packet via a TURN relay server.
    /// </summary>
    /// <param name="dstEndPoint">The peer destination end point.</param>
    /// <param name="buffer">The data to send to the peer.</param>
    /// <param name="relayEndPoint">The TURN server end point to send the relayed request to.</param>
    public SocketError SendRelay(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, byte[] buffer, IPEndPoint relayEndPoint)
        => SendRelay(sendOn, dstEndPoint, buffer.AsMemory(), relayEndPoint, null);

    /// <summary>
    /// Sends data via a TURN relay and disposes its owner after the data has been copied.
    /// Ownership transfers to the channel even when the send fails.
    /// </summary>
    /// <param name="sendOn">The RTP or control socket to use.</param>
    /// <param name="dstEndPoint">The peer destination endpoint.</param>
    /// <param name="buffer">The data to send.</param>
    /// <param name="relayEndPoint">The TURN server endpoint.</param>
    /// <param name="memoryOwner">The optional owner of the buffer, transferred to this method.</param>
    /// <returns>The result of initiating the relay send.</returns>
    public SocketError SendRelay(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, ReadOnlyMemory<byte> buffer, IPEndPoint relayEndPoint, IDisposable memoryOwner)
    {
        using var owner = memoryOwner;
        var sendReq = new STUNMessage(STUNMessageTypesEnum.SendIndication);
        sendReq.AddXORPeerAddressAttribute(dstEndPoint.Address, dstEndPoint.Port);
        sendReq.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, buffer));

        // The request is written to a pooled buffer, whose ownership is transferred to the send.
        var requestWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
        sendReq.WriteTo(requestWriter, null, false);
        var sendResult = Send(sendOn, relayEndPoint, requestWriter.WrittenMemory, requestWriter);

        if (sendResult is not SocketError.Success)
        {
            logger.LogWarning("{caller} error sending TURN relay request to TURN server at {RelayEndPoint}. {SendResult}.", nameof(RTPChannel), relayEndPoint, sendResult);
        }

        return sendResult;
    }

    /// <summary>
    /// Copies and sends data through a TURN relay.
    /// </summary>
    /// <param name="sendOn">The RTP or control socket to use.</param>
    /// <param name="dstEndPoint">The peer destination endpoint.</param>
    /// <param name="buffer">The data to copy and send.</param>
    /// <param name="relayEndPoint">The TURN server endpoint.</param>
    /// <returns>The result of initiating the relay send.</returns>
    public SocketError SendRelay(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, ReadOnlySpan<byte> buffer, IPEndPoint relayEndPoint)
    {
        var (memory, owner) = BufferUtils.RentCopy(buffer);
        return SendRelay(sendOn, dstEndPoint, memory, relayEndPoint, owner);
    }

    /// <summary>
    /// Releases the buffer of a send once the socket no longer needs it.
    /// </summary>
    /// <param name="rented">An array rented from the shared <see cref="ArrayPool{T}"/> to return, or null.</param>
    /// <param name="memoryOwner">The owner of the buffer to dispose of, or null.</param>
    private static void Release(byte[] rented, IDisposable memoryOwner)
    {
        try
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
        finally
        {
            memoryOwner?.Dispose();
        }
    }

#if NET6_0_OR_GREATER
#if NET8_0_OR_GREATER
    /// <summary>
    /// Sends a datagram on a non-blocking socket at once, if its send buffer has room for it.
    /// </summary>
    /// <returns>False if the buffer is full, which the socket reports as WouldBlock: the caller queues it instead.</returns>
    private static bool TrySendNow(Socket socket, ReadOnlySpan<byte> buffer, SocketAddress socketAddress)
    {
        try
        {
            socket.SendTo(buffer, SocketFlags.None, socketAddress);
            return true;
        }
        catch (SocketException sockExcp) when (sockExcp.SocketErrorCode == SocketError.WouldBlock)
        {
            return false;
        }
    }
#endif

    /// <summary>
    /// Ends a send on one of the channel's sockets that failed or could not complete at once.
    /// </summary>
    /// <param name="rented">An array rented from the shared <see cref="ArrayPool{T}"/> to return when done, or null.</param>
    /// <param name="memoryOwner">The owner of the buffer to dispose of when done, or null.</param>
    /// <param name="isQueued">Whether it was counted among the sends queued by a channel with a receive loop.</param>
    private async Task EndSendToAsync(ValueTask<int> send, RTPChannelSocketsEnum sendOn, IPEndPoint destinationEndPoint, byte[] rented, IDisposable memoryOwner, bool isQueued)
    {
        try
        {
            await send.ConfigureAwait(false);
        }
        catch (Exception excp)
        {
            LogSendFailure(excp, sendOn, destinationEndPoint);
        }
        finally
        {
#if NET8_0_OR_GREATER
            if (isQueued)
            {
                Interlocked.Decrement(ref m_queuedSends);
            }
#endif
            Release(rented, memoryOwner);
        }
    }
#else
    /// <summary>
    /// Ends an async send on one of the channel's sockets.
    /// </summary>
    /// <param name="ar">The async result to complete the send with.</param>
    private void EndSendTo(IAsyncResult ar)
    {
        var sendState = (SendState)ar.AsyncState;
        try
        {
            sendState.Socket.EndSendToFromMemory(ar);
        }
        catch (Exception excp)
        {
            LogSendFailure(excp, sendState.SendOn, sendState.DestinationEndPoint);
        }
        finally
        {
            Release(sendState.Rented, null);
        }
    }

    /// <summary>
    /// The state for an async send, kept so a send that fails can be reported with where it was going.
    /// </summary>
    private sealed class SendState
    {
        public Socket Socket { get; }
        public RTPChannelSocketsEnum SendOn { get; }
        public IPEndPoint DestinationEndPoint { get; }
        public byte[] Rented { get; }

        /// <summary>
        /// Creates the state for a pending send.
        /// </summary>
        /// <param name="socket">The sending socket.</param>
        /// <param name="sendOn">The channel socket used for the send.</param>
        /// <param name="destinationEndPoint">The destination endpoint.</param>
        /// <param name="rented">An array rented from the shared <see cref="ArrayPool{T}"/> to return when done, or null.</param>
        public SendState(Socket socket, RTPChannelSocketsEnum sendOn, IPEndPoint destinationEndPoint, byte[] rented)
        {
            Socket = socket;
            SendOn = sendOn;
            DestinationEndPoint = destinationEndPoint;
            Rented = rented;
        }
    }
#endif

    private static void LogSendFailure(Exception excp, RTPChannelSocketsEnum sendOn, IPEndPoint destinationEndPoint)
    {
        if (excp is SocketException sockExcp)
        {
            // Socket errors do not trigger a close. The reason being that there are genuine situations that can cause them during
            // normal RTP operation. For example:
            // - the RTP connection may start sending before the remote socket starts listening,
            // - an on hold, transfer, etc. operation can change the RTP end point which could result in socket errors from the old
            //   or new socket during the transition.
            logger.LogWarning(sockExcp, "SocketException RTPChannel EndSendTo ({SocketErrorCode}) on {SendOn} socket to {DestinationEndPoint}. {Message}",
                sockExcp.ErrorCode, sendOn, destinationEndPoint, sockExcp.Message);
        }
        else if (excp is not ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
        {
            logger.LogError(excp, "Exception RTPChannel EndSendTo on {SendOn} socket to {DestinationEndPoint}. {Message}",
                sendOn, destinationEndPoint, excp.Message);
        }
    }

    /// <summary>
    /// Event handler for packets received on the RTP UDP socket. This channel will detect STUN messages
    /// and extract STUN messages to deal with ICE connectivity checks and TURN relays.
    /// </summary>
    /// <param name="receiver">The UDP receiver the packet was received on.</param>
    /// <param name="localPort">The local port it was received on.</param>
    /// <param name="remoteEndPoint">The remote end point of the sender.</param>
    /// <param name="packet">The raw packet received (note this may not be RTP if other protocols are being multiplexed).</param>
    protected virtual void OnRTPPacketReceived(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
    {
        // Every protocol multiplexed on the RTP/ICE socket has a minimum size of at least an RTP header:
        // STUN is >= 20 bytes (STUNHeader.STUN_HEADER_LENGTH), a DTLS record is >= 13 bytes, RTP is >= 12
        // bytes (RTPHeader.MIN_HEADER_LEN) and secured RTCP (SRTCP, i.e. all WebRTC RTCP) is larger still.
        // The only smaller case is a bare unprotected RTCP report (8 bytes), which the RTP session layer
        // (RTPSession.OnReceive) already discards as it also requires more than RTPHeader.MIN_HEADER_LEN
        // bytes. Dropping anything shorter therefore discards only data that cannot be processed as a valid
        // packet of any multiplexed type and, crucially, guarantees the discriminator byte reads below
        // cannot index past the end of the buffer.
        if (packet != null && packet.Length >= RTPHeader.MIN_HEADER_LEN)
        {
            //logger.LogDebug("RTPChannel received {Length} bytes from {RemoteEndPoint}.", packet.Length, remoteEndPoint);

            bool wasRelayed = false;

            if (packet[0] == 0x00 && packet[1] == 0x17)
            {
                wasRelayed = true;

                // TURN data indication. Extract the data payload and adjust the end point.
                var dataIndication = STUNMessage.ParseSTUNMessage(packet, packet.Length);

                // The guard above admits anything from RTPHeader.MIN_HEADER_LEN bytes, which is short of
                // the 20 a STUN header needs, so the indication itself may not be parseable.
                if (dataIndication == null)
                {
                    logger.LogWarning("RTPChannel dropped a TURN data indication from {RemoteEndPoint} that was too short to parse.", remoteEndPoint);
                    return;
                }

                var dataAttribute = dataIndication.Attributes.Where(x => x.AttributeType == STUNAttributeTypesEnum.Data).FirstOrDefault();
                packet = dataAttribute is null ? null : BufferUtils.GetArrayForLegacyApi(dataAttribute.Value);

                var peerAddrAttribute = dataIndication.Attributes.Where(x => x.AttributeType == STUNAttributeTypesEnum.XORPeerAddress).FirstOrDefault();
                remoteEndPoint = (peerAddrAttribute as STUNXORAddressAttribute)?.GetIPEndPoint();

                // The length guard above was applied to the original data indication, not to the relayed
                // payload extracted from it, so it is re-applied here. The payload is multiplexed exactly
                // like a packet arriving directly, so the same reasoning bounds it: anything shorter cannot
                // be a valid packet of any of the types below. A data indication with no DATA attribute, or
                // with a zero length one (STUNAttribute.ParseMessageAttributes leaves Value as default
                // memory in that case), leaves the payload null and the discriminator byte reads below would throw.
                //
                // Checking only for null or empty let a 1 to 19 byte payload through to a STUN re-parse it
                // was too short for, which threw on the null header that came back. A relayed payload is
                // something a peer sending to the client's allocation controls, and on the TURN over TLS
                // read loop that throw ended the loop for good. See GHSA-6848-qmp4-652w.
                if (packet == null || packet.Length < RTPHeader.MIN_HEADER_LEN)
                {
                    logger.LogWarning("RTPChannel dropped a TURN data indication from {RemoteEndPoint} with a missing, empty or too short DATA attribute.", remoteEndPoint);
                    return;
                }
            }

            DispatchReceivedPacket(localPort, remoteEndPoint, packet, wasRelayed);
        }
    }

    /// <summary>
    /// Passes on a packet received on the RTP socket, or relayed from a peer by a TURN server: a STUN
    /// message to the STUN handler, anything else to the RTP data handler.
    /// </summary>
    /// <param name="localPort">The local port it was received on.</param>
    /// <param name="remoteEndPoint">Where it came from: the peer, for a relayed packet.</param>
    /// <param name="packet">The packet, at least <see cref="RTPHeader.MIN_HEADER_LEN"/> bytes.</param>
    /// <param name="wasRelayed">True if a TURN server relayed it.</param>
    internal void DispatchReceivedPacket(int localPort, IPEndPoint remoteEndPoint, byte[] packet, bool wasRelayed)
    {
        LastRtpDestination = remoteEndPoint;

        if (packet[0] == 0x00 || packet[0] == 0x01)
        {
            // STUN packet.
            var stunMessage = STUNMessage.ParseSTUNMessage(packet, packet.Length);

            // A packet between RTPHeader.MIN_HEADER_LEN and the 20 bytes a STUN header needs parses to
            // null. Handlers read the header, so dispatching one would move the null reference rather
            // than remove it.
            if (stunMessage == null)
            {
                logger.LogWarning("RTPChannel dropped a packet from {RemoteEndPoint} that was too short to parse as a STUN message.", remoteEndPoint);
                return;
            }

            OnStunMessageReceived?.Invoke(stunMessage, remoteEndPoint, wasRelayed);
        }
        else
        {
            OnRTPDataReceived?.Invoke(localPort, remoteEndPoint, packet);
        }
    }

    /// <summary>
    /// Event handler for packets received on the control UDP socket.
    /// </summary>
    /// <param name="receiver">The UDP receiver the packet was received on.</param>
    /// <param name="localPort">The local port it was received on.</param>
    /// <param name="remoteEndPoint">The remote end point of the sender.</param>
    /// <param name="packet">The raw packet received which should always be an RTCP packet.</param>
    private void OnControlPacketReceived(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
    {
        LastControlDestination = remoteEndPoint;
        OnControlDataReceived?.Invoke(localPort, remoteEndPoint, packet);
    }

    protected void InvokeOnStunMessageReceived(STUNMessage stunMessage, IPEndPoint remoteEndPoint, bool wasRelayed)
    {
        OnStunMessageReceived?.Invoke(stunMessage, remoteEndPoint, wasRelayed);
    }

    protected virtual void Dispose(bool disposing)
    {
        Close(null);
    }

    public void Dispose()
    {
        Close(null);
    }
}
