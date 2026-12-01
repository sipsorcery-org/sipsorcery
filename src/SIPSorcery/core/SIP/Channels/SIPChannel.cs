//-----------------------------------------------------------------------------
// Filename: SIPChannel.cs
//
// Description: Generic items for SIP channels.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 19 Apr 2008	Aaron Clauson	Created (split from original SIPUDPChannel), Hobart, Australia.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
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
    /// <summary>
    /// Represents a message received on a SIP channel prior to any attempt to identify
    /// whether it represents a SIP request, response or something else.
    /// </summary>
    internal class IncomingMessage
    {
        /// <summary>
        /// The SIP channel we received the message on.
        /// </summary>
        public ISIPChannel LocalSIPChannel;

        /// <summary>
        /// The local end point that the message was received on. If a SIP channel
        /// is listening on IPAddress.Any then this property will hold the actual 
        /// IP address that was used for the receive.
        /// </summary>
        public SIPEndPoint LocalEndPoint;

        /// <summary>
        /// The next hop remote SIP end point the message came from.
        /// </summary>
        public SIPEndPoint RemoteEndPoint;

        /// <summary>
        /// The message data.
        /// </summary>
        public byte[] Buffer;

        /// <summary>
        /// The time at which the message was received.
        /// </summary>
        public DateTime ReceivedAt;

        public IncomingMessage(ISIPChannel sipChannel, SIPEndPoint localEndPoint, SIPEndPoint remoteEndPoint, byte[] buffer)
        {
            LocalSIPChannel = sipChannel;
            LocalEndPoint = localEndPoint;
            RemoteEndPoint = remoteEndPoint;
            Buffer = buffer;
            ReceivedAt = DateTime.Now;
        }
    }

    /// <summary>
    /// The SIPChannel abstract class encapsulates the common properties and methods required of a SIP channel.
    /// A SIP channel's primary responsibility is sending and receiving messages from the network.
    /// </summary>
    public abstract class SIPChannel : ISIPChannel
    {
        private static int _lastUsedChannelID = 0;

        protected ILogger logger = LogFactory.CreateLogger<SIPChannel>();

        /// <inheritdoc/>
        public string ID { get; protected set; }

        /// <summary>
        /// The list of IP addresses that this SIP channel is listening on. The only mechanism
        /// for a channel to have multiple addresses is if it's socket address is set to 
        /// IPAddress.Any.
        /// </summary>
        public static List<IPAddress> LocalIPAddresses { get; private set; }

        /// <summary>
        /// The local IP address this machine uses to communicate with the Internet.
        /// </summary>
        public static IPAddress InternetDefaultAddress { get; private set; }

        /// <inheritdoc/>
        public IPAddress ListeningIPAddress { get; protected set; }

        /// <inheritdoc/>
        public int Port { get; protected set; }

        /// <inheritdoc/>
        public IPEndPoint ListeningEndPoint
        {
            get { return new IPEndPoint(ListeningIPAddress, Port); }
        }

        /// <inheritdoc/>
        public SIPEndPoint ListeningSIPEndPoint
        {
            get { return new SIPEndPoint(SIPProtocol, ListeningIPAddress, Port, ID, null); }
        }

        /// <inheritdoc/>
        public bool IsReliable { get; protected set; } = false;

        /// <inheritdoc/>
        public bool IsSecure { get; protected set; } = false;

        /// <inheritdoc/>
        public SIPProtocolsEnum SIPProtocol { get; protected set; }

        /// <inheritdoc/>
        protected bool Closed;

        /// <inheritdoc/>
        public SIPMessageReceivedAsyncDelegate SIPMessageReceived { get; set; }

        static SIPChannel()
        {
            LocalIPAddresses = NetServices.LocalIPAddresses;

            // When using IPAddress.Any a default end point is still needed for placing in SIP headers and payloads.
            // Using 0.0.0.0 in SIP headers causes issues for some SIP software stacks.
            InternetDefaultAddress = NetServices.InternetDefaultAddress;
        }

        protected SIPChannel() : this(SIPConstants.DEFAULT_ENCODING, SIPConstants.DEFAULT_ENCODING)
        {
            int id = Interlocked.Increment(ref _lastUsedChannelID);
            ID = id.ToString();
        }

        protected SIPChannel(Encoding sipEncoding, Encoding sipBodyEncoding)
        {
            int id = Interlocked.Increment(ref _lastUsedChannelID);
            ID = id.ToString();
            SIPEncoding = sipEncoding;
            SIPBodyEncoding = sipBodyEncoding;
        }

        public Encoding SIPEncoding { get; private set; }
        public Encoding SIPBodyEncoding { get; private set; }

        /// <inheritdoc/>
        public bool IsChannelSocket(string host)
        {
            if (IPSocket.TryParseIPEndPoint(host, out var ep))
            {
                if (ListeningIPAddress != IPAddress.Any)
                {
                    return ep.Address.Equals(ListeningIPAddress) && ep.Port == ListeningEndPoint.Port;
                }
                else
                {
                    return ep.Port == ListeningEndPoint.Port && LocalIPAddresses.Any(x => x.Equals(ep.Address));
                }
            }

            return false;
        }

        /// <inheritdoc/>
        public abstract Task<SocketError> SendAsync(SIPEndPoint dstEndPoint, byte[] buffer, bool canInitiateConnection, string connectionIDHint = null);

        /// <inheritdoc/>
        public abstract Task<SocketError> SendSecureAsync(SIPEndPoint dstEndPoint, byte[] buffer, string serverCertificateName, bool canInitiateConnection, string connectionIDHint = null);

        /// <inheritdoc/>
        public abstract bool HasConnection(string connectionID);

        /// <inheritdoc/>
        public abstract bool HasConnection(SIPEndPoint remoteEndPoint);

        /// <inheritdoc/>
        public abstract bool HasConnection(Uri serverUri);

        /// <inheritdoc/>
        public abstract bool IsAddressFamilySupported(AddressFamily addresFamily);

        /// <inheritdoc/>
        public abstract bool IsProtocolSupported(SIPProtocolsEnum protocol);

        /// <summary>
        /// Gets the local IP address this SIP channel will use for communicating with the destination
        /// IP address.
        /// </summary>
        /// <param name="dst">The destination IP address.</param>
        /// <returns>The local IP address this channel selects to use for connecting to the destination.</returns>
        protected virtual IPAddress GetLocalIPAddressForDestination(IPAddress dst)
        {
            IPAddress localAddress = ListeningIPAddress;

            if (IPAddress.Any.Equals(ListeningIPAddress) || IPAddress.IPv6Any.Equals(ListeningIPAddress))
            {
                // This channel is listening on IPAddress.Any.
                localAddress = NetServices.GetLocalAddressForRemote(dst);
            }

            return localAddress;
        }

        /// <inheritdoc/>
        public virtual SIPEndPoint GetLocalSIPEndPointForDestination(SIPEndPoint dstEndPoint)
        {
            IPAddress dstAddress = dstEndPoint.GetIPEndPoint().Address;
            IPAddress localAddress = GetLocalIPAddressForDestination(dstAddress);
            return new SIPEndPoint(SIPProtocol, localAddress, Port, ID, null);
        }

        /// <inheritdoc/>
        public SIPURI GetContactURI(SIPSchemesEnum scheme, SIPEndPoint dstEndPoint)
        {
            return new SIPURI(scheme, GetLocalSIPEndPointForDestination(dstEndPoint));
        }

        /// <inheritdoc/>
        public abstract void Close();

        /// <inheritdoc/>
        public abstract void Dispose();
    }
}
