//-----------------------------------------------------------------------------
// Filename: SIPUDPChannel.cs
//
// Description: SIP transport for UDP.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 17 Oct 2005	Aaron Clauson	Created, Dublin, Ireland.
// 14 Oct 2019  Aaron Clauson   Added IPv6 support.
// 17 Nov 2019  Aaron Clauson   Added IPAddress.Any support, see https://github.com/sipsorcery/sipsorcery/issues/97.
//
// Notes:
// This class is using the "Asynchronous Programming Model" (APM*) BeginReceiveMessageFrom/EndReceiveMessageFrom approach. 
// The motivation for the decision is that it's the only one of the UDP socket receive methods that provides access to 
// the received on IP address when listening on IPAddress.Any.
//
// * https://docs.microsoft.com/en-us/dotnet/standard/asynchronous-programming-patterns/
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP
{
    public class SIPUDPChannel : SIPChannel
    {
        private const string UDP_EXPIRE_THREAD_NAME = "sip-udpexpire";
        private const int FAILED_DESTINATION_PERIOD_SECONDS = 30;       // How long a failed send should prevent subsequent sends for.
        private const int EXPIRED_FAILED_PERIOD_SECONDS = 5;            // Period at which to check the failed send list and remove expired items.

        private readonly Socket m_udpSocket;
        private byte[] m_recvBuffer;
        private CancellationTokenSource m_cts;
        private bool m_isDualMode;

        /// <summary>
        /// How many receives in a row have failed, not counting errors about a single datagram. Only the receive in
        /// progress uses it, and there is only ever one.
        /// </summary>
        private int m_receiveFailures;

        /// <summary>
        /// Raised, on the thread that ran the receive, each time a receive on the channel's socket fails.
        /// The parameters are the channel, the exception and how many receives in a row have now failed.
        /// The channel keeps receiving. It retries a single failure at once. After each further failure in a row it
        /// waits longer, doubling up to a second. A successful receive starts the count again. A socket that keeps
        /// failing may never recover on its own, for example once iOS has reclaimed the sockets of a suspended app:
        /// close the channel and create a new one.
        /// Errors that are about one datagram rather than the socket are not raised here and don't slow receiving:
        /// an ICMP port unreachable or time exceeded for an earlier send, which Windows reports as
        /// <see cref="SocketError.ConnectionReset"/> or <see cref="SocketError.NetworkReset"/>, and a datagram too big
        /// for the receive buffer (<see cref="SocketError.MessageSize"/>).
        /// </summary>
        public event Action<SIPUDPChannel, Exception, int> ReceiveFailed;

        /// <summary>
        /// Keep a list of transient send failures to remote end points. With UDP a failure is detected if an ICMP packet is received 
        /// on a receive.
        /// </summary>
        private static ConcurrentDictionary<IPEndPoint, DateTime> m_sendFailures = new ConcurrentDictionary<IPEndPoint, DateTime>();

        public SIPUDPChannel(
            IPEndPoint endPoint,
            bool useDualMode = false) : this(endPoint, SIPConstants.DEFAULT_ENCODING, SIPConstants.DEFAULT_ENCODING, useDualMode)
        {

        }
        /// <summary>
        /// Creates a SIP channel to listen for and send SIP messages over UDP.
        /// </summary>
        /// <param name="endPoint">The IP end point to listen on and send from.</param>
        /// <param name="sipBodyEncoding"></param>
        /// <param name="useDualMode">If true then IPv6 sockets will be created as dual mode IPv4/IPv6 on supporting systems.</param>
        /// <param name="sipEncoding"></param>
        public SIPUDPChannel(
            IPEndPoint endPoint,
            Encoding sipEncoding,
            Encoding sipBodyEncoding,
            bool useDualMode=false) : base(sipEncoding, sipBodyEncoding)
        {
            if (endPoint == null)
            {
                throw new ArgumentNullException(nameof(endPoint), "The end point must be specified when creating a SIPUDPChannel.");
            }

            ListeningIPAddress = endPoint.Address;
            Port = endPoint.Port;
            SIPProtocol = SIPProtocolsEnum.udp;
            IsReliable = false;
            m_cts = new CancellationTokenSource();

            m_udpSocket = NetServices.CreateBoundUdpSocket(endPoint.Port, endPoint.Address, false, useDualMode);
            if (m_udpSocket.ReceiveBufferSize < NetServices.UDP_RECEIVE_BUFFER_SIZE)
            {
                // Never made smaller: the system's default may have been raised for a busy server.
                m_udpSocket.ReceiveBufferSize = NetServices.UDP_RECEIVE_BUFFER_SIZE;
            }
            if (endPoint.Port == 0)
            {
                Port = (m_udpSocket.LocalEndPoint as IPEndPoint).Port;
            }

            if (ListeningIPAddress.AddressFamily == AddressFamily.InterNetworkV6)
            {
                m_isDualMode = m_udpSocket.DualMode;
            }

            m_recvBuffer = new byte[SIPConstants.SIP_MAXIMUM_RECEIVE_LENGTH];

            logger.LogInformation("SIP UDP Channel created for {ListeningSIPEndPoint}.", ListeningSIPEndPoint);

            Receive();

            Task.Factory.StartNew(ExpireFailedSends, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public SIPUDPChannel(IPAddress listenAddress, int listenPort) : this(new IPEndPoint(listenAddress, listenPort))
        { }

        /// <summary>
        /// Starts a receive on the channel's socket. There is only ever one receive in progress: the constructor starts
        /// the first and each one, once it completes, starts the next through <see cref="ContinueReceive"/>.
        /// </summary>
        private void Receive()
        {
            if (Closed)
            {
                return;
            }

            try
            {
                EndPoint recvEndPoint = (ListeningIPAddress.AddressFamily == AddressFamily.InterNetwork) ? new IPEndPoint(IPAddress.Any, 0) : new IPEndPoint(IPAddress.IPv6Any, 0);
                BeginSocketReceive(ref recvEndPoint, EndReceiveFrom);
            }
            catch (ObjectDisposedException)
            {
                // Thrown when socket is closed. Can be safely ignored: there's nothing left to receive on.
            }
            catch (SocketException sockExcp)
            {
                // .NET Framework and .NET Core up to 5 throw a receive that fails straight away from BeginReceiveFrom,
                // .NET 6 and later complete it and throw from EndReceiveFrom. Either way it's one failed receive.
                ContinueReceive(OnReceiveFailed(sockExcp, null), true);
            }
            catch (Exception excp)
            {
                // From https://github.com/dotnet/corefx/blob/e99ec129cfd594d53f4390bf97d1d736cff6f860/src/System.Net.Sockets/src/System/Net/Sockets/Socket.cs#L3056
                // other than a SocketException the BeginReceiveFrom will only throw if there is a problem with the arguments or the socket has been
                // disposed of. In that case the socket can be considered to be unusable and there's no point trying another receive.
                logger.LogError(excp, "Exception SIPUDPChannel.Receive. {ErrorMessage}", excp.Message);
                logger.LogDebug("SIPUDPChannel socket on {ListeningEndPoint} listening halted.", ListeningEndPoint);
                Closed = true;
            }
        }

        /// <summary>
        /// Starts a receive on the channel's socket. Unit tests override it to stand in for a socket that fails.
        /// </summary>
        internal virtual IAsyncResult BeginSocketReceive(ref EndPoint remoteEP, AsyncCallback callback)
        {
            return m_udpSocket.BeginReceiveFrom(m_recvBuffer, 0, m_recvBuffer.Length, SocketFlags.None, ref remoteEP, callback, null);
        }

        /// <summary>
        /// Completes a receive started by <see cref="BeginSocketReceive"/>.
        /// </summary>
        internal virtual int EndSocketReceive(IAsyncResult ar, ref EndPoint remoteEP)
        {
            return m_udpSocket.EndReceiveFrom(ar, ref remoteEP);
        }

        /// <summary>
        /// Starts the next receive once the last one has completed.
        /// </summary>
        /// <param name="retryDelay">How long to wait first, in milliseconds, after a run of failed receives.</param>
        /// <param name="completedSynchronously">Whether the last receive completed, or failed, before the call that
        /// started it returned.</param>
        private void ContinueReceive(int retryDelay, bool completedSynchronously)
        {
            if (Closed)
            {
                return;
            }

            if (retryDelay > 0)
            {
                // Close() cancels the token, which ends the wait early.
                Task.Delay(retryDelay, m_cts.Token).ContinueWith(_ => Receive(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
            else if (completedSynchronously)
            {
                // On .NET 6 and later a receive whose datagram or error is already waiting completes inside
                // BeginReceiveFrom, which calls EndReceiveFrom on the same stack. Starting the next receive from
                // there nests one level deeper per receive: a socket that failed every receive at once, or a
                // backlog of a few thousand datagrams, overflowed the stack and ended the process. So the next
                // receive starts from the thread pool instead.
                ThreadPool.UnsafeQueueUserWorkItem(_ => Receive(), null);
            }
            else
            {
                Receive();
            }
        }

        /// <summary>
        /// Deals with a receive that failed and says how long to wait before the next one. An error about one
        /// datagram is logged and the next receive goes ahead at once. Any other failure is counted, logged at the
        /// start of a run and again once the retries have slowed to their longest wait, and handed to the
        /// application through <see cref="ReceiveFailed"/>.
        /// </summary>
        /// <param name="excp">The exception from the receive.</param>
        /// <param name="remoteEP">The end point the receive reported, if any.</param>
        /// <returns>The wait in milliseconds before the next receive.</returns>
        private int OnReceiveFailed(Exception excp, EndPoint remoteEP)
        {
            if (excp is SocketException sockExcp && sockExcp.SocketErrorCode.IsDatagramError())
            {
                // New observation on Windows 11 on 11 Nov 2024. The remoteEP has a port of 0 on a User Agent Server. On a User Agent Client
                // the port is set correctly. TODO: track down why the port is not available on the UAS. To replicate start a UAS, call from a UAC,
                // kill the UAC process with ctrl-c beofre the SIP transaction completes.

                if (remoteEP != null && remoteEP is IPEndPoint && (remoteEP as IPEndPoint).Port != 0)
                {
                    // Note the SIPEndPoint is being used to take care of any IPv4 mapped to IPv6 addresses.
                    SIPEndPoint remSIPEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, Nat64.FromNetwork(remoteEP as IPEndPoint));

                    // This exception can occur as the result of a Send operation. It's caused by an ICMP packet from a remote host
                    // rejecting an incoming UDP packet. If that happens we want to stop further sends to the socket for a short period.
                    logger.LogWarning("SocketException SIPUDPChannel EndReceiveFrom from {RemoteEndPoint} ({ErrorCode}). {Message}", remSIPEndPoint, sockExcp.ErrorCode, sockExcp.Message);
                    m_sendFailures.TryAdd(remSIPEndPoint.GetIPEndPoint(), DateTime.Now);
                }
                else
                {
                    logger.LogWarning("SocketException SIPUDPChannel EndReceiveFrom ({ErrorCode}). {ErrorMessage}", sockExcp.ErrorCode, sockExcp.Message);
                }

                return 0;
            }

            // A socket that has died, for example one whose resources iOS reclaimed while the app was suspended, fails
            // every receive at once. The receives back off the same way as the TCP channel's accepts do.
            m_receiveFailures = AcceptRetryBackoff.AddFailure(m_receiveFailures);
            int retryDelay = AcceptRetryBackoff.GetDelayMilliseconds(m_receiveFailures);

            if (m_receiveFailures == 1)
            {
                logger.LogWarning(excp, "Exception SIPUDPChannel receiving on {ListeningSIPEndPoint} ({ExcpType}), retrying. {ErrorMessage}", ListeningSIPEndPoint, excp.GetType(), excp.Message);
            }
            else if (AcceptRetryBackoff.IsFirstAtMaxDelay(m_receiveFailures))
            {
                logger.LogError(excp, "SIPUDPChannel on {ListeningSIPEndPoint} has failed {ReceiveFailures} receives in a row ({ExcpType}), retrying every {RetryDelayMilliseconds} ms until one succeeds or the channel is closed. {ErrorMessage}", ListeningSIPEndPoint, m_receiveFailures, excp.GetType(), retryDelay, excp.Message);
            }

            try
            {
                ReceiveFailed?.Invoke(this, excp, m_receiveFailures);
            }
            catch (Exception handlerExcp)
            {
                logger.LogError(handlerExcp, "Exception SIPUDPChannel ReceiveFailed handler. {ErrorMessage}", handlerExcp.Message);
            }

            return retryDelay;
        }

        private void EndReceiveFrom(IAsyncResult ar)
        {
            EndPoint remoteEP = (ListeningIPAddress.AddressFamily == AddressFamily.InterNetwork) ? new IPEndPoint(IPAddress.Any, 0) : new IPEndPoint(IPAddress.IPv6Any, 0);
            int retryDelay = 0;

            try
            {
                // Always completed, even once the channel is closed: an IAsyncResult that's never ended surfaces as an
                // UnobservedTaskException, see https://github.com/sipsorcery-org/sipsorcery/issues/1494.
                int bytesRead = EndSocketReceive(ar, ref remoteEP);

                if (!Closed)
                {
                    if (m_receiveFailures > 0)
                    {
                        logger.LogInformation("SIPUDPChannel on {ListeningSIPEndPoint} received after {ReceiveFailures} failed receives in a row.", ListeningSIPEndPoint, m_receiveFailures);
                        m_receiveFailures = 0;
                    }

                    if (bytesRead > 0)
                    {
                        // In addition to the note in the RTPChannel class about IPPacketInformation some versions of the mono runtime
                        // on Android are unable to use Begin/EndReceiveMessageFrom. 
                        // See https://github.com/sipsorcery/sipsorcery/issues/302.
                        // Those specific Begin/End calls were being used to get the packet information and identify which local
                        // IP address a receive occurred on. Upon investigation it does not seem that the local IP address is 
                        // required on incoming SIP packets. The outgoing socket was previously chosen based on this address but
                        // subsequent to https://github.com/sipsorcery/sipsorcery/issues/97 the mechanism has changed.
                        // The calls have been changed to Begin/EndReceiveFrom in order to support Android. The consequence is the localEndPoint
                        // parameter for the SIPMessageReceived will have an IP address of 0.0.0.0 or [::0] if wildcard addresses are in use.

                        // A message that came through a NAT64 gateway is from the IPv4 end point it was sent from.
                        SIPEndPoint remoteEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, Nat64.FromNetwork(remoteEP as IPEndPoint), ID, null);
                        //SIPEndPoint localEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(packetInfo.Address, Port), ID, null);
                        SIPEndPoint localEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(ListeningIPAddress, Port), ID, null);
                        byte[] sipMsgBuffer = new byte[bytesRead];
                        Buffer.BlockCopy(m_recvBuffer, 0, sipMsgBuffer, 0, bytesRead);

                        try
                        {
                            SIPMessageReceived?.Invoke(this, localEndPoint, remoteEndPoint, sipMsgBuffer);
                        }
                        catch (Exception excp)
                        {
                            // The message's handler failed, not the receive.
                            logger.LogError(excp, "Exception SIPUDPChannel EndReceiveFrom. {ErrorMesssage}", excp.Message);
                        }
                    }
                }
            }
            catch (Exception) when (Closed)
            {
                // Closing the channel closes the socket under the receive in progress, which then fails.
            }
            catch (ObjectDisposedException)
            {
                // Thrown when socket is closed. The next receive fails the same way and stops receiving.
            }
            catch (Exception excp)
            {
                retryDelay = OnReceiveFailed(excp, remoteEP);
            }
            finally
            {
                ContinueReceive(retryDelay, ar.CompletedSynchronously);
            }
        }

        public override Task<SocketError> SendAsync(SIPEndPoint dstEndPoint, byte[] buffer, bool canInitiateConnection, string connectionIDHint)
        {
            if (dstEndPoint == null)
            {
                throw new ArgumentException(nameof(dstEndPoint), "An empty destination was specified to Send in SIPUDPChannel.");
            }
            else if (buffer == null || buffer.Length == 0)
            {
                throw new ArgumentException(nameof(buffer), "The buffer must be set and non empty for Send in SIPUDPChannel.");
            }

            try
            {
                // On an IPv6-only network an IPv4 destination is reached through its NAT64 gateway.
                IPEndPoint dstIPEndPoint = m_udpSocket.AddressFamily == AddressFamily.InterNetworkV6 ?
                    Nat64.ToNetwork(dstEndPoint.GetIPEndPoint(m_isDualMode)) : dstEndPoint.GetIPEndPoint(m_isDualMode);

                if (m_sendFailures.ContainsKey(dstEndPoint.GetIPEndPoint()))
                {
                    return Task.FromResult(SocketError.ConnectionRefused);
                }
                else
                {
                    m_udpSocket.BeginSendTo(buffer, 0, buffer.Length, SocketFlags.None, dstIPEndPoint, EndSendTo, dstEndPoint);
                    return Task.FromResult(SocketError.Success);
                }
            }
            catch (ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
            {
                return Task.FromResult(SocketError.Disconnecting);
            }
            catch (SocketException sockExcp)
            {
                return Task.FromResult(sockExcp.SocketErrorCode);
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception SIPUDPChannel.SendAsync. {ErrorMessage}", excp);
                return Task.FromResult(SocketError.Fault);
            }
        }

        private void EndSendTo(IAsyncResult ar)
        {
            try
            {
                int bytesSent = m_udpSocket.EndSendTo(ar);
            }
            catch (SocketException sockExcp)
            {
                // ToDo. Pretty sure these exceptions get thrown when an ICMP message comes back indicating there is no listening
                // socket on the other end. It would be nice to be able to relate that back to the socket that the data was sent to
                // so that we know to stop sending.
                logger.LogWarning(sockExcp, "SocketException SIPUDPChannel EndSendTo ({ErrorCode}). {ErrorMessage}", sockExcp.ErrorCode, sockExcp.Message);
            }
            catch (ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
            { }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception SIPUDPChannel EndSendTo. {ErrorMessage}", excp.Message);
            }
        }

        /// <summary>
        /// This method is not implemented for the SIP UDP channel.
        /// </summary>
        public override Task<SocketError> SendSecureAsync(SIPEndPoint dstEndPoint,
            byte[] buffer,
            string serverCertificateName,
            bool canInitiateConnection,
            string connectionIDHint)
        {
            throw new NotImplementedException("This Send method is not available in the SIP UDP channel, please use an alternative overload.");
        }

        /// <summary>
        /// The UDP channel does not support connections. Always returns false.
        /// </summary>
        public override bool HasConnection(string connectionID)
        {
            return false;
        }

        /// <summary>
        /// The UDP channel does not support connections. Always returns false.
        /// </summary>
        public override bool HasConnection(SIPEndPoint remoteEndPoint)
        {
            return false;
        }

        /// <summary>
        /// The UDP channel does not support connections. Always returns false.
        /// </summary>
        public override bool HasConnection(Uri serverUri)
        {
            return false;
        }

        /// <summary>
        /// Checks whether the specified address family is supported.
        /// </summary>
        /// <param name="addresFamily">The address family to check.</param>
        /// <returns>True if supported, false if not.</returns>
        public override bool IsAddressFamilySupported(AddressFamily addresFamily)
        {
            if (m_udpSocket.AddressFamily == AddressFamily.InterNetworkV6 && m_isDualMode)
            {
                return true;
            }
            else
            {
                return addresFamily == ListeningIPAddress.AddressFamily;
            }
        }

        /// <summary>
        /// Checks whether the specified protocol is supported.
        /// </summary>
        /// <param name="protocol">The protocol to check.</param>
        /// <returns>True if supported, false if not.</returns>
        public override bool IsProtocolSupported(SIPProtocolsEnum protocol)
        {
            return protocol == SIPProtocolsEnum.udp;
        }

        /// <summary>
        /// Closes the channel's UDP socket.
        /// </summary>
        public override void Close()
        {
            try
            {
                logger.LogDebug("Closing SIP UDP Channel {ListeningSIPEndPoint}.", ListeningSIPEndPoint);

                Closed = true;
                m_cts.Cancel();
                m_udpSocket.Close();
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "Exception SIPUDPChannel Close. {Message}", excp.Message);
            }
        }

        public override void Dispose()
        {
            this.Close();
        }

        /// <summary>
        /// Removed end points from the send failures list after the timeout period.
        /// </summary>
        private void ExpireFailedSends()
        {
            Thread.CurrentThread.Name = UDP_EXPIRE_THREAD_NAME;

            try
            {
                while (!Closed)
                {
                    var expireds = m_sendFailures.Where(x => DateTime.Now.Subtract(x.Value).TotalSeconds > FAILED_DESTINATION_PERIOD_SECONDS).Select(x => x.Key).ToList();

                    foreach (var expired in expireds)
                    {
                        m_sendFailures.TryRemove(expired, out _);
                    }

                    Task.Delay(EXPIRED_FAILED_PERIOD_SECONDS * 1000, m_cts.Token).Wait();
                }
            }
            catch (OperationCanceledException) { }
            catch (AggregateException) { } // This gets thrown if task is cancelled.
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception SIPUDPChannel.ExpireFailedSends. {ErrorMessage}", excp.Message);
            }
        }
    }
}
