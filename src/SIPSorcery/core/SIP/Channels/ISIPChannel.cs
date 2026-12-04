//-----------------------------------------------------------------------------
// Filename: ISIPChannel.cs
//
// Description: Generic items for SIP channels.
//
// Author(s):
// Jean-Christophe Grondin
// 
// History:
// 30 Nov 2026	Jean-Christophe Grondin	Created interface on top of existing channel to allow improved monitoring and ease network stubbing for tests
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace SIPSorcery.SIP
{
    public interface ISIPChannel : IDisposable
    {
        /// <summary>
        /// A unique ID for the channel. Useful for ensuring a transmission can occur
        /// on a specific channel without having to match listening addresses.
        /// </summary>
        string ID { get; }

        /// <summary>
        /// The port that this SIP channel is listening on.
        /// </summary>
        int Port { get; }

        /// <summary>
        /// The type of SIP protocol (udp, tcp, tls or web socket) for this channel.
        /// </summary>
        SIPProtocolsEnum SIPProtocol { get; }

        /// <summary>
        /// If the underlying transport channel is using transport layer security (e.g. TLS or WSS) this will be set to true.
        /// </summary>
        bool IsSecure { get; }

        /// <summary>
        /// If the underlying transport channel is reliable, such as TCP, this will be set to true.
        /// </summary>
        bool IsReliable { get; }

        /// <summary>
        /// The IP end point this channel is listening on. Note it can contain
        /// IPAddress.Any which means it can match multiple IP addresses.
        /// </summary>
        SIPEndPoint ListeningSIPEndPoint { get; }

        /// <summary>
        /// The SIP end point this channel is listening on. Note it can contain
        /// IPAddress.Any which means it can match multiple IP addresses.
        /// </summary>
        IPEndPoint ListeningEndPoint { get; }

        /// <summary>
        /// The IP address the channel is listening on. Can be IPAddress.Any so cannot
        /// be used directly in SIP Headers, SIP URIs etc. Instead call GetContactURI and
        /// provide the destination address.
        /// </summary>
        IPAddress ListeningIPAddress { get; }

        /// <summary>
        /// Checks whether the host string corresponds to a socket address that this SIP channel is listening on.
        /// </summary>
        /// <param name="host">The host string to check.</param>
        /// <returns>True if the host is a socket this channel is listening on. False if not.</returns>
        bool IsChannelSocket(string host);

        /// <summary>
        /// Checks whether a web socket based SIP channel has an existing connection to a server URI.
        /// </summary>
        /// <param name="serverUri">The remote server URI to check for an existing connection.</param>
        /// <returns>True if a match is found or false if not.</returns>
        bool HasConnection(Uri serverUri);

        /// <summary>
        /// Checks whether the SIP channel has an existing connection for a remote end point.
        /// Existing connections include connections that have been accepted by this channel's listener
        /// and connections that have been initiated due to sends from this channel.
        /// </summary>
        /// <param name="remoteEndPoint">The remote end point to check for an existing connection.</param>
        /// <returns>True if a match is found or false if not.</returns>
        bool HasConnection(SIPEndPoint remoteEndPoint);

        /// <summary>
        /// Checks whether the SIP channel has a connection matching a unique connection ID.
        /// </summary>
        /// <param name="connectionID">The connection ID to check for a match on.</param>
        /// <returns>True if a match is found or false if not.</returns>
        bool HasConnection(string connectionID);

        /// <summary>
        /// The contact SIP URI to be used for contacting this SIP channel WHEN sending to the destination IP address.
        /// The contact URI can change based on the destination. For example if the SIP channel is listening on IPAddress.Any
        /// a destination address of 127.0.0.1 will result in a contact of sip:127.0.0.1:X. Using the same channel to
        /// send to a destination address on the Internet will result in a different URI.
        /// </summary>
        /// <param name="scheme">The SIP scheme to use for the Contact URI.</param>
        /// <param name="dstEndPoint">The destination SIP end point the Contact URI is for. For a SIPChannel using
        /// IPAddress.Any the destination needs to be known so it can select the correct local address.</param>
        SIPURI GetContactURI(SIPSchemesEnum scheme, SIPEndPoint dstEndPoint);

        /// <summary>
        /// Get the local SIPEndPoint this channel will use for communicating with the destination SIP end point.
        /// </summary>
        /// <param name="dstEndPoint">The destination SIP end point.</param>
        /// <returns>The local SIP end points this channel selects to use for connecting to the destination.</returns>
        SIPEndPoint GetLocalSIPEndPointForDestination(SIPEndPoint dstEndPoint);

        /// <summary>
        /// Returns true if the channel supports the requested transport layer protocol.
        /// </summary>
        bool IsProtocolSupported(SIPProtocolsEnum protocol);

        /// <summary>
        /// Returns true if the channel supports the requested address family.
        /// </summary>
        bool IsAddressFamilySupported(AddressFamily addresFamily);

        /// <summary>
        /// Asynchronous SIP message send over a secure TLS connection to a remote end point.
        /// </summary>
        /// <param name="dstEndPoint">The remote end point to send the message to.</param>
        /// <param name="buffer">The data to send.</param>
        /// <param name="serverCertificateName">If the send is over SSL the required common name of the server's X509 certificate.</param>
        /// <param name="canInitiateConnection">Indicates whether this send should initiate a connection if needed.
        /// The typical case is SIP requests can initiate new connections but responses should not. Responses should
        /// only be sent on the same TCP or TLS connection that the original request was received on.</param>
        /// <param name="connectionIDHint">Optional ID of the specific client connection that the message should be sent on. It's only
        /// a hint so if the connection has been closed a new one will be attempted.</param>
        /// <returns>If no errors SocketError.Success otherwise an error value.</returns>
        Task<SocketError> SendSecureAsync(SIPEndPoint dstEndPoint, byte[] buffer, string serverCertificateName, bool canInitiateConnection, string connectionIDHint = null);

        /// <summary>
        /// Asynchronous SIP message send to a remote end point.
        /// </summary>
        /// <param name="dstEndPoint">The remote end point to send the message to.</param>
        /// <param name="buffer">The data to send.</param>
        /// <param name="canInitiateConnection">Indicates whether this send should initiate a connection if needed.
        /// The typical case is SIP requests can initiate new connections but responses should not. Responses should
        /// only be sent on the same TCP or TLS connection that the original request was received on.</param>
        /// <param name="connectionIDHint">Optional ID of the specific client connection that the message should be sent on. It's only
        /// a hint so if the connection has been closed a new one will be attempted.</param>
        /// <returns>If no errors SocketError.Success otherwise an error value.</returns>
        Task<SocketError> SendAsync(SIPEndPoint dstEndPoint, byte[] buffer, bool canInitiateConnection, string connectionIDHint = null);

        /// <summary>
        /// The function delegate that will be called whenever a new SIP message is received on the SIP channel.
        /// </summary>
        SIPMessageReceivedAsyncDelegate SIPMessageReceived { get; set; }

        /// <summary>
        /// Indicates whether close has been called on the SIP channel. Once closed a SIP channel can no longer be used
        /// to send or receive messages. It should generally only be called at the same time the SIP transport class using it
        /// is shutdown.
        /// </summary>
        void Close();
    }
}
