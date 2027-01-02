//-----------------------------------------------------------------------------
// Filename: TurnClientAllocation.cs
//
// Description: The client's end of an allocation on a TURN server (RFC 8656): the
// allocation, the permissions and channels made on it for peers, and the framing
// of the data relayed through it.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 29 Dec 2026  Claude          Created, from RtpIceChannel, IceServer and ChecklistEntry.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    /// <summary>
    /// What a <see cref="TurnClientAllocation"/> needs from the ICE channel, or the <see cref="TurnClient"/>,
    /// it's used by. None of these is
    /// called with the allocation's lock held.
    /// </summary>
    internal interface ITurnAllocationHost
    {
        /// <summary>Sends a request to the server, with credentials if it has asked for them.</summary>
        SocketError SendToServer(IceServer server, STUNMessage request);

        /// <summary>
        /// Sends data, framed for a peer, to the server.
        /// </summary>
        /// <param name="server">The TURN server.</param>
        /// <param name="message">The Send indication or ChannelData.</param>
        /// <param name="isMedia">True for RTP, which can be dropped if it can't be sent in time.</param>
        /// <param name="indication">The Send indication, or null for ChannelData.</param>
        SocketError SendRelayed(IceServer server, byte[] message, bool isMedia, STUNMessage indication);

        /// <summary>
        /// Takes a channel number that hasn't been used, for ChannelData on it to be passed to the
        /// allocation. False if none are left.
        /// </summary>
        bool TryTakeChannelNumber(TurnClientAllocation allocation, out ushort channelNumber);

        /// <summary>The server has granted or refused a permission for a peer's address.</summary>
        void RelayPeerStateChanged(TurnClientAllocation allocation, IPAddress peer, RelayPeerStatus status);
    }

    /// <summary>
    /// An allocation on a TURN server, one for each server: made, refreshed, and confirmed after an ICE
    /// restart; a permission for each peer address, which every candidate pair to the address shares (RFC
    /// 8656 Section 9); and a channel for the peer in use, so that its data goes in ChannelData, with a 4
    /// byte header, instead of Send and Data indications, with 36 bytes (Section 12).
    /// </summary>
    /// <remarks>
    /// The Allocate and Refresh requests use the server's own transaction ID, and are sent again by the
    /// timer of the ICE channel or the <see cref="TurnClient"/>. The CreatePermission and ChannelBind requests have transactions of their own.
    /// The state is guarded by <see cref="_lock"/>, which isn't held while sending or calling the host.
    /// </remarks>
    internal sealed class TurnClientAllocation : IIceRelay
    {
        /// <summary>How long a permission lasts after it's made or refreshed (RFC 8656 Section 9).</summary>
        private const int PERMISSION_LIFETIME_SECONDS = 300;

        /// <summary>
        /// How long to wait for a response to a CreatePermission before sending it again over UDP. It
        /// doubles each time (RFC 8489 Section 6.2.1).
        /// </summary>
        internal const int INITIAL_RTO_MILLISECONDS = IceServer.INITIAL_RTO_MILLISECONDS;

        /// <summary>The times a CreatePermission is sent over UDP in all: Rc in RFC 8489 Section 6.2.1.</summary>
        internal const int MAX_PERMISSION_REQUESTS = 7;

        /// <summary>
        /// How long after the last CreatePermission of a transaction to go on waiting: Rm, 16, times the
        /// initial RTO (RFC 8489 Section 6.2.1).
        /// </summary>
        private const int LAST_REQUEST_WAIT_MILLISECONDS = 16 * INITIAL_RTO_MILLISECONDS;

        /// <summary>
        /// How long to wait for a response over TCP or TLS, where a request is sent once: Ti in RFC 8489
        /// Section 6.2.2.
        /// </summary>
        private const int RELIABLE_TIMEOUT_MILLISECONDS = IceServer.REQUEST_TIMEOUT_MILLISECONDS;

        /// <summary>
        /// How long after a channel is bound or refreshed it's refreshed again. A binding lasts 10 minutes
        /// (RFC 8656 Section 12).
        /// </summary>
        private const int CHANNEL_REFRESH_SECONDS = 300;

        /// <summary>
        /// How long a channel is used for after it was last bound or refreshed: its 10 minutes, less a
        /// margin for a refresh's response to arrive.
        /// </summary>
        private const int CHANNEL_USE_SECONDS = 570;

        /// <summary>How long to wait for a response to a ChannelBind request before sending it again.</summary>
        private const int CHANNEL_RETRY_SECONDS = 2;

        /// <summary>
        /// How many ChannelBind requests are sent without a response before the channel is given up on and
        /// relayed data goes on in Send indications.
        /// </summary>
        private const int CHANNEL_MAX_REQUESTS = 5;

        private static readonly ILogger logger = LogFactory.CreateLogger<TurnClientAllocation>();

        private readonly object _lock = new object();

        /// <summary>The permissions, by the peer's address. Guarded by <see cref="_lock"/>.</summary>
        private readonly Dictionary<IPAddress, Permission> _permissions = new Dictionary<IPAddress, Permission>();

        /// <summary>The channels, by number. Read for every packet received in ChannelData.</summary>
        private readonly ConcurrentDictionary<ushort, Channel> _channels = new ConcurrentDictionary<ushort, Channel>();

        /// <summary>
        /// The channel for the peer in use, once there is one. Checked on every relayed send, so kept to hand.
        /// </summary>
        private volatile Channel _mediaChannel;

        public TurnClientAllocation(IceServer server)
        {
            Server = server;
        }

        /// <summary>The TURN server the allocation is on.</summary>
        public IceServer Server { get; }

        /// <summary>
        /// What sends for the allocation: the ICE channel, or the <see cref="TurnClient"/>.
        /// </summary>
        public ITurnAllocationHost Host { get; set; }

        /// <summary>The relay address, or null if there's no allocation.</summary>
        public IPEndPoint RelayEndPoint { get; set; }

        /// <summary>When the allocation expires, UTC.</summary>
        public DateTime TimeToExpiry { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Set by <see cref="StartConfirming"/> for an ICE restart that keeps the allocation, until a
        /// Refresh confirms the server still has it or a 437 says it hasn't.
        /// </summary>
        public bool Confirming { get; private set; }

        /// <summary>The channel data to the peer in use goes in, or null while it goes in Send indications.</summary>
        public ushort? MediaChannelNumber
        {
            get
            {
                var channel = _mediaChannel;
                return channel != null && channel.IsUsable(UtcNow) ? channel.Number : null;
            }
        }

        private DateTime UtcNow => Server.Clock();

        private bool IsReliable => Server.IsReliable;

        #region The allocation.

        /// <summary>
        /// Sends the request for an allocation.
        /// </summary>
        /// <returns>The result of the send, not the server's response.</returns>
        public SocketError SendAllocate()
        {
            var request = NewAllocationRequest(STUNMessageTypesEnum.Allocate);
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.RequestedTransport, STUNAttributeConstants.UdpTransportType));
            AddRequestedAddressFamily(request);
            return Host.SendToServer(Server, request);
        }

        /// <summary>
        /// Sends the request for an allocation if it's due: for the first time, again, or changed by the
        /// server's answer.
        /// </summary>
        public void AllocateIfDue()
        {
            StartAgainIfUnanswered("an Allocate");

            // The relay address is set before a response makes the next request due, so is read after.
            if (Server.IsRequestDue() && RelayEndPoint == null)
            {
                Server.Error = SendAllocate();
            }
        }

        /// <summary>
        /// Sends the request to refresh the allocation if it's due: in the last minute of its lifetime.
        /// </summary>
        public void RefreshIfDue()
        {
            if (TimeToExpiry.Subtract(UtcNow) > TimeSpan.FromMinutes(1))
            {
                return;
            }

            StartAgainIfUnanswered("a Refresh");

            if (Server.IsRequestDue())
            {
                logger.LogDebug("Sending TURN refresh request to ICE server {Uri}.", Server._uri);
                Server.Error = SendRefresh();
            }
        }

        private void StartAgainIfUnanswered(string request)
        {
            if (Server.HasRequestTimedOut(IceServer.REQUEST_TIMEOUT_MILLISECONDS))
            {
                logger.LogWarning("TURN server {Uri} didn't answer {Request} request, sent {Requests} times.", Server._uri, request, Server.OutstandingRequestsSent);

                // The next is another request, with an ID of its own.
                Server.GenerateNewTransactionID();
                Server.OutstandingRequestsSent = 0;
            }
        }

        /// <summary>
        /// Sends the request to refresh the allocation.
        /// </summary>
        /// <returns>The result of the send, not the server's response.</returns>
        public SocketError SendRefresh()
        {
            var request = NewAllocationRequest(STUNMessageTypesEnum.Refresh);
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, RtpIceChannel.ALLOCATION_TIME_TO_EXPIRY_VALUE));
            AddRequestedAddressFamily(request);
            return Host.SendToServer(Server, request);
        }

        private STUNMessage NewAllocationRequest(STUNMessageTypesEnum type)
        {
            Server.RequestSent();

            var request = new STUNMessage(type);
            request.Header.TransactionId = Encoding.ASCII.GetBytes(Server.TransactionID);
            return request;
        }

        private void AddRequestedAddressFamily(STUNMessage request) =>
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.RequestedAddressFamily,
                Server.ServerEndPoint.AddressFamily == AddressFamily.InterNetwork ?
                    STUNAttributeConstants.IPv4AddressFamily : STUNAttributeConstants.IPv6AddressFamily));

        /// <summary>
        /// Acts on a response to the Allocate or Refresh request the server's transaction ID is for.
        /// </summary>
        /// <returns>True if the allocation's addresses are ready to be gathered as candidates.</returns>
        public bool GotAllocationResponse(STUNMessage response, IPEndPoint remoteEndPoint)
        {
            switch (response.Header.MessageType)
            {
                case STUNMessageTypesEnum.AllocateSuccessResponse:
                    return GotAllocateSuccess(response);
                case STUNMessageTypesEnum.AllocateErrorResponse:
                    GotAllocateError(response, remoteEndPoint);
                    return false;
                case STUNMessageTypesEnum.RefreshSuccessResponse:
                    return GotRefreshSuccess(response);
                default:
                    GotRefreshError(response);
                    return false;
            }
        }

        private bool GotAllocateSuccess(STUNMessage response)
        {
            Server.ErrorResponseCount = 0;

            // If the relay end point is set then the allocation has already been made.
            if (RelayEndPoint != null)
            {
                return false;
            }

            logger.LogDebug("TURN allocate success response received for ICE server check to {Uri}.", Server._uri);

            if (response.GetFirstAttribute(STUNAttributeTypesEnum.XORMappedAddress) is STUNXORAddressAttribute mapped)
            {
                Server.ServerReflexiveEndPoint = mapped.GetIPEndPoint();
            }

            if (response.GetFirstAttribute(STUNAttributeTypesEnum.XORRelayedAddress) is STUNXORAddressAttribute relayed)
            {
                RelayEndPoint = relayed.GetIPEndPoint();
            }

            TimeToExpiry = UtcNow + (GetLifetime(response) ?? TimeSpan.FromSeconds(3600));

            return true;
        }

        private void GotAllocateError(STUNMessage response, IPEndPoint remoteEndPoint)
        {
            Server.ErrorResponseCount++;

            var error = response.GetFirstAttribute(STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

            if (error == null)
            {
                logger.LogWarning("TURN client received an error response for an Allocate request to {Uri}.", Server._uri);
            }
            else if (IsChallenge(error))
            {
                Server.HandleAuthenticationChallenge(response);

                if (Server.ErrorResponseCount > 1)
                {
                    // The first challenge is expected, as it's what asks for the credentials.
                    logger.LogWarning("TURN client received an error response for an Allocate request to {Uri} from {remoteEP}.", Server._uri, remoteEndPoint);
                }
            }
            else if (response.GetFirstAttribute(STUNAttributeTypesEnum.AlternateServer) is STUNAddressAttribute alternate)
            {
                Server.ServerEndPoint = new IPEndPoint(alternate.Address, alternate.Port);

                logger.LogWarning("TURN client received an alternate respose for an Allocate request to {Uri}, changed server url to {ServerEndPoint}.", Server._uri, Server.ServerEndPoint);

                Server.GenerateNewTransactionID();
                Server.ErrorResponseCount = 1;
            }
            else
            {
                logger.LogWarning("TURN client received an error response for an Allocate request to {Uri}, error {ErrorCode} {ReasonPhrase}.", Server._uri, error.ErrorCode, error.ReasonPhrase);
            }
        }

        private bool GotRefreshSuccess(STUNMessage response)
        {
            Server.ErrorResponseCount = 0;

            logger.LogDebug("TURN refresh success response received from {Uri}.", Server._uri);

            var lifetime = GetLifetime(response);
            if (lifetime != null)
            {
                TimeToExpiry = UtcNow + lifetime.Value;
            }

            if (!Confirming)
            {
                return false;
            }

            // The server still has the allocation an ICE restart keeps, so its relay and server reflexive
            // addresses are the restart's candidates too.
            logger.LogDebug("TURN refresh success response confirmed the allocation on {Uri} for an ICE restart.", Server._uri);
            Confirming = false;
            return true;
        }

        private void GotRefreshError(STUNMessage response)
        {
            Server.ErrorResponseCount++;

            var error = response.GetFirstAttribute(STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

            if (error == null)
            {
                logger.LogWarning("TURN refresh error response without an error code received from {Uri}.", Server._uri);
                Server.Error = SocketError.ConnectionRefused;
            }
            else if (IsChallenge(error))
            {
                Server.HandleAuthenticationChallenge(response);
            }
            else if (Confirming && error.ErrorCode == IceServer.TURN_ALLOCATION_MISMATCH_ERROR_CODE)
            {
                // RFC 8656 Section 8.3: the server no longer has the allocation, as when it has expired, the
                // server has restarted, or this end's address has changed.
                logger.LogDebug("TURN refresh to {Uri} for an ICE restart was answered with a 437, the allocation is gone, allocating again.", Server._uri);
                Forget();
            }
            else
            {
                logger.LogWarning("TURN client received an error response for a Refresh request to {Uri}, error {ErrorCode} {ReasonPhrase}.", Server._uri, error.ErrorCode, error.ReasonPhrase);
            }
        }

        /// <summary>
        /// Readies the allocation, which an ICE restart keeps, to be confirmed with a Refresh before the
        /// restart's candidates are taken from it. It can't be replaced by another: the server refuses an
        /// Allocate from the 5-tuple of an allocation it has with a 437 (RFC 8656 Section 7.2). A peer the
        /// server refused is asked for again if the restart's pairs need it.
        /// </summary>
        public void StartConfirming()
        {
            lock (_lock)
            {
                foreach (var refused in _permissions.Where(x => x.Value.Error != null).Select(x => x.Key).ToList())
                {
                    _permissions.Remove(refused);
                }
            }

            Confirming = true;
            StartServerAfresh();
        }

        /// <summary>
        /// Forgets an allocation the server no longer has (RFC 8656 Section 8.3), so that an Allocate is
        /// sent for a new one. The permissions and channels made on it went with it.
        /// </summary>
        public void Forget()
        {
            lock (_lock)
            {
                _permissions.Clear();
                _channels.Clear();
                _mediaChannel = null;
            }

            RelayEndPoint = null;
            Server.ServerReflexiveEndPoint = null;
            TimeToExpiry = DateTime.MinValue;
            Confirming = false;
            StartServerAfresh();
        }

        private void StartServerAfresh()
        {
            Server.ErrorResponseCount = 0;
            Server.OutstandingRequestsSent = 0;
            Server.LastResponseReceivedAt = DateTime.MinValue;
            Server.GenerateNewTransactionID();
        }

        #endregion

        #region Peers.

        /// <inheritdoc/>
        public RelayPeerStatus Reach(IPEndPoint peer) => Reach(peer, false);

        /// <summary>
        /// Asks for a permission for a peer's address now, whether or not one is held or was refused, unless
        /// a request for it is already awaiting an answer.
        /// </summary>
        /// <returns>The result of the send, not the server's response.</returns>
        public SocketError RequestPermission(IPEndPoint peer)
        {
            STUNMessage request = null;
            Permission permission;

            lock (_lock)
            {
                permission = GetPermission(peer);

                if (permission.TransactionID == null)
                {
                    request = StartPermissionRequest(permission, UtcNow);
                }
            }

            return Send(permission, request);
        }

        /// <summary>
        /// The permission for a peer's address, added if there isn't one. Must be called with the lock held.
        /// </summary>
        private Permission GetPermission(IPEndPoint peer)
        {
            var address = Normalise(peer.Address);

            if (!_permissions.TryGetValue(address, out var permission))
            {
                permission = new Permission(new IPEndPoint(address, peer.Port));
                _permissions.Add(address, permission);
            }

            return permission;
        }

        private RelayPeerStatus Reach(IPEndPoint peer, bool askAgainIfRefused)
        {
            STUNMessage request = null;
            Permission permission;
            RelayPeerStatus status;

            lock (_lock)
            {
                var now = UtcNow;
                permission = GetPermission(peer);

                bool isDue = permission.AnsweredAt == DateTime.MinValue ||
                    now.Subtract(permission.AnsweredAt).TotalSeconds > RtpIceChannel.REFRESH_PERMISSION_PERIOD;

                if (permission.TransactionID == null && isDue && (permission.Error == null || askAgainIfRefused))
                {
                    request = StartPermissionRequest(permission, now);
                }

                status = permission.GetStatus(now);
            }

            Send(permission, request);
            return status;
        }

        /// <inheritdoc/>
        public RelayPeerStatus GotDataFrom(IPEndPoint peer)
        {
            RelayPeerStatus status;
            bool wasReady;

            lock (_lock)
            {
                var now = UtcNow;
                var permission = GetPermission(peer);

                wasReady = permission.GetStatus(now).State == RelayPeerState.Ready;

                if (!wasReady)
                {
                    // The answer to a request of ours is late or lost, and one still outstanding goes on.
                    permission.Granted(now);
                }

                status = permission.GetStatus(now);
            }

            if (!wasReady)
            {
                Host.RelayPeerStateChanged(this, Normalise(peer.Address), status);
            }

            return status;
        }

        /// <inheritdoc/>
        public RelayPeerStatus KeepAlive(IPEndPoint peer)
        {
            RefreshIfDue();
            SendDueRequests();
            return KeepPeer(peer);
        }

        /// <summary>
        /// Refreshes the permission and the channel for the peer in use, and makes them if need be.
        /// </summary>
        public RelayPeerStatus KeepPeer(IPEndPoint peer)
        {
            // A server that refused the peer is asked again when a permission would have been refreshed.
            var status = Reach(peer, true);

            // The channel also installs a permission for the peer, but the permission is made first, as it is
            // for the connectivity checks, so a server that refuses the peer is known about.
            if (status.State == RelayPeerState.Ready)
            {
                MaintainChannel(peer);
            }

            return status;
        }

        /// <summary>
        /// Sends the CreatePermission requests that haven't been answered again when they're due to be: over
        /// UDP with the same transaction ID and a wait that doubles each time (RFC 8489 Section 6.2.1), and
        /// not over TCP or TLS, which deliver them (Section 6.2.2), unless one couldn't be sent. A
        /// transaction that's never answered is given up on, and <see cref="Reach(IPEndPoint)"/> starts
        /// another if the peer is still wanted.
        /// </summary>
        public void SendDueRequests()
        {
            List<(Permission, STUNMessage)> due = null;

            lock (_lock)
            {
                var now = UtcNow;

                foreach (var permission in _permissions.Values)
                {
                    if (permission.TransactionID == null)
                    {
                        continue;
                    }

                    double sinceLast = now.Subtract(permission.LastRequestAt).TotalMilliseconds;

                    bool isOver = IsReliable && !permission.SendFailed ?
                        sinceLast >= RELIABLE_TIMEOUT_MILLISECONDS :
                        permission.TransactionRequests >= MAX_PERMISSION_REQUESTS && sinceLast >= LAST_REQUEST_WAIT_MILLISECONDS;

                    if (isOver)
                    {
                        logger.LogWarning("TURN server {Uri} didn't answer a CreatePermission request for peer {Peer}, sent {Requests} times.",
                            Server._uri, permission.Peer.Address, permission.TransactionRequests);
                        permission.TransactionID = null;
                        continue;
                    }

                    bool isDue = permission.TransactionRequests < MAX_PERMISSION_REQUESTS &&
                        (permission.SendFailed ? sinceLast >= INITIAL_RTO_MILLISECONDS :
                            !IsReliable && sinceLast >= INITIAL_RTO_MILLISECONDS << (permission.TransactionRequests - 1));

                    if (isDue)
                    {
                        due ??= new List<(Permission, STUNMessage)>();
                        due.Add((permission, NextPermissionRequest(permission, now)));
                    }
                }
            }

            if (due != null)
            {
                foreach (var (permission, request) in due)
                {
                    Send(permission, request);
                }
            }
        }

        /// <summary>Must be called with the lock held.</summary>
        private STUNMessage StartPermissionRequest(Permission permission, DateTime now)
        {
            permission.TransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);
            permission.TransactionRequests = 0;
            return NextPermissionRequest(permission, now);
        }

        /// <summary>
        /// Builds a permission's request, to send for the first time or again. Must be called with the lock held.
        /// </summary>
        private STUNMessage NextPermissionRequest(Permission permission, DateTime now)
        {
            permission.TransactionRequests++;
            permission.RequestsSent++;
            permission.LastRequestAt = now;
            permission.SendFailed = false;

            logger.LogDebug("Sending TURN CreatePermission request {Requests} to {Uri} for peer {Peer} (TxID: {TransactionID}).",
                permission.TransactionRequests, Server._uri, permission.Peer.Address, permission.TransactionID);

            var request = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
            request.Header.TransactionId = Encoding.ASCII.GetBytes(permission.TransactionID);
            request.AddXORPeerAddressAttribute(permission.Peer.Address, permission.Peer.Port);
            return request;
        }

        private SocketError Send(Permission permission, STUNMessage request)
        {
            var result = request == null ? SocketError.Success : Host.SendToServer(Server, request);

            if (result != SocketError.Success)
            {
                lock (_lock)
                {
                    permission.SendFailed = true;
                }
            }

            return result;
        }

        /// <summary>
        /// Acts on a response to a CreatePermission or ChannelBind request.
        /// </summary>
        /// <returns>True if it answers a request of this allocation's.</returns>
        public bool GotPeerResponse(STUNMessage response, IPEndPoint remoteEndPoint)
        {
            string transactionID = Encoding.ASCII.GetString(response.Header.TransactionId);

            switch (response.Header.MessageType)
            {
                case STUNMessageTypesEnum.CreatePermissionSuccessResponse:
                case STUNMessageTypesEnum.CreatePermissionErrorResponse:
                    return GotPermissionResponse(response, transactionID, remoteEndPoint);
                case STUNMessageTypesEnum.ChannelBindSuccessResponse:
                case STUNMessageTypesEnum.ChannelBindErrorResponse:
                    return GotChannelResponse(response, transactionID);
                default:
                    return false;
            }
        }

        private bool GotPermissionResponse(STUNMessage response, string transactionID, IPEndPoint remoteEndPoint)
        {
            Permission permission;
            STUNMessage retry = null;
            RelayPeerStatus status;

            lock (_lock)
            {
                permission = _permissions.Values.FirstOrDefault(x => x.TransactionID == transactionID);

                if (permission == null)
                {
                    return false;
                }

                var now = UtcNow;
                permission.TransactionID = null;

                if (response.Header.MessageType == STUNMessageTypesEnum.CreatePermissionSuccessResponse)
                {
                    permission.Granted(now);
                    logger.LogDebug("TURN server {Uri} granted a permission for peer {Peer} (TxID: {TransactionID}).", Server._uri, permission.Peer.Address, transactionID);
                }
                else
                {
                    var error = response.GetFirstAttribute(STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

                    if (IsChallenge(error) && ++permission.Challenges < IceServer.MAX_ERRORS)
                    {
                        // A nonce that has gone stale, or a challenge: asked again with the new one.
                        logger.LogDebug("TURN server {Uri} challenged a CreatePermission request for peer {Peer} with a {ErrorCode}, sending it again.",
                            Server._uri, permission.Peer.Address, error.ErrorCode);
                        Server.SetAuthenticationFields(response);
                        retry = StartPermissionRequest(permission, now);
                    }
                    else
                    {
                        permission.Refused(now, error != null ?
                            $"{error.ErrorCode} {error.ReasonPhrase}" :
                            $"with no ERROR-CODE (attributes: {DescribeAttributes(response)})");
                        LogRefusal(remoteEndPoint, permission);
                    }
                }

                status = permission.GetStatus(now);
            }

            if (retry != null)
            {
                Send(permission, retry);
            }
            else
            {
                Host.RelayPeerStateChanged(this, permission.Peer.Address, status);
            }

            return true;
        }

        /// <summary>
        /// Logs a refused permission. When a TURN server at a public address refuses a peer at a private,
        /// loopback or link-local address, that's expected: a public relay can't reach such a peer (Cloudflare
        /// refuses them), so its pairs could never have worked, and ICE goes on with the others. Every ICE
        /// agent that pairs its relay candidate with the other end's host candidates gets this, so it's only
        /// noted at debug. Any other refusal is a warning.
        /// </summary>
        private static void LogRefusal(IPEndPoint server, Permission permission)
        {
            if (IsPrivatePeerOfPublicRelay(server?.Address, permission.Peer.Address))
            {
                logger.LogDebug("TURN server {RemoteEndPoint} refused a permission for private peer {Peer} ({Error}): a public relay can't reach it, so its candidate pairs are failed.",
                    server, permission.Peer.Address, permission.Error);
            }
            else
            {
                logger.LogWarning("TURN Create Permission error response {Error} was received from {RemoteEndPoint} for peer {Peer}.",
                    permission.Error, server, permission.Peer.Address);
            }
        }

        #endregion

        #region Channels.

        /// <summary>
        /// Binds a channel to the peer in use, and refreshes it before it expires, so that its data goes in
        /// ChannelData (RFC 8656 Section 12). Until it's bound, or if the server refuses it, data goes in Send
        /// indications.
        /// </summary>
        private void MaintainChannel(IPEndPoint peer)
        {
            STUNMessage request = null;
            var channel = _mediaChannel;

            if (channel == null || !channel.Peer.Equals(peer))
            {
                channel = _channels.Values.FirstOrDefault(x => x.Peer.Equals(peer));

                if (channel == null)
                {
                    // A channel can't be bound to another peer, or rebound, within its lifetime (RFC 8656
                    // Section 12), so a channel number is never reused. 4096 of them won't run out.
                    if (!Host.TryTakeChannelNumber(this, out var number))
                    {
                        return;
                    }

                    channel = new Channel(peer, number);
                }
            }

            lock (_lock)
            {
                // The timer's callbacks can overlap, if a send is slow.
                channel = _channels.Values.FirstOrDefault(x => x.Peer.Equals(peer)) ?? channel;
                _channels.TryAdd(channel.Number, channel);
                _mediaChannel = channel;

                if (channel.Failed)
                {
                    return;
                }

                var now = UtcNow;

                if (channel.RequestsSent > 0)
                {
                    double sinceLast = now.Subtract(channel.RequestSentAt).TotalSeconds;
                    bool sendAgain = !IsReliable || channel.SendFailed;

                    if (sinceLast < (sendAgain ? CHANNEL_RETRY_SECONDS : CHANNEL_RETRY_SECONDS * CHANNEL_MAX_REQUESTS))
                    {
                        return;
                    }
                    else if (!sendAgain || channel.RequestsSent >= CHANNEL_MAX_REQUESTS)
                    {
                        channel.Failed = true;
                        logger.LogWarning("TURN server {Uri} didn't answer {Requests} ChannelBind requests for channel 0x{ChannelNumber:X4} to peer {Peer}: relayed data goes on in Send indications.",
                            Server._uri, channel.RequestsSent, (int)channel.Number, peer);
                        return;
                    }

                    // A retransmission, with the same transaction ID (RFC 8489 Section 6.2.1).
                    request = NextChannelRequest(channel, false, now);
                }
                else if (channel.BoundAt == DateTime.MinValue || now.Subtract(channel.BoundAt).TotalSeconds >= CHANNEL_REFRESH_SECONDS)
                {
                    request = NextChannelRequest(channel, true, now);
                }
            }

            Send(channel, request);
        }

        /// <summary>
        /// Builds a ChannelBind request, to bind a channel or refresh it. Must be called with the lock held.
        /// </summary>
        /// <param name="channel">The channel.</param>
        /// <param name="newTransaction">True for a new request, false to send the last one again.</param>
        /// <param name="now">The time now, UTC.</param>
        private STUNMessage NextChannelRequest(Channel channel, bool newTransaction, DateTime now)
        {
            if (newTransaction || channel.TransactionID == null)
            {
                channel.TransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);
            }

            channel.RequestsSent++;
            channel.RequestSentAt = now;
            channel.SendFailed = false;

            logger.LogDebug("Sending TURN ChannelBind request {Requests} for channel 0x{ChannelNumber:X4} to peer {Peer} to server {Uri}.",
                channel.RequestsSent, (int)channel.Number, channel.Peer, Server._uri);

            var request = new STUNMessage(STUNMessageTypesEnum.ChannelBind);
            request.Header.TransactionId = Encoding.ASCII.GetBytes(channel.TransactionID);
            // The channel number, then two bytes reserved for future use (RFC 8656 Section 18.1).
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.ChannelNumber, (uint)channel.Number << 16));
            request.AddXORPeerAddressAttribute(channel.Peer.Address, channel.Peer.Port);
            return request;
        }

        private void Send(Channel channel, STUNMessage request)
        {
            if (request != null && Host.SendToServer(Server, request) != SocketError.Success)
            {
                lock (_lock)
                {
                    channel.SendFailed = true;
                }
            }
        }

        /// <summary>
        /// Acts on a response to a ChannelBind request: the channel is bound, or refreshed, or the request is
        /// made again with the server's new nonce, or, if the server refuses it, relayed data goes on in Send
        /// indications.
        /// </summary>
        private bool GotChannelResponse(STUNMessage response, string transactionID)
        {
            Channel channel;
            STUNMessage retry = null;

            lock (_lock)
            {
                channel = _channels.Values.FirstOrDefault(x => x.TransactionID == transactionID);

                if (channel == null)
                {
                    return false;
                }

                var now = UtcNow;
                channel.TransactionID = null;

                if (response.Header.MessageType == STUNMessageTypesEnum.ChannelBindSuccessResponse)
                {
                    logger.LogDebug("TURN channel 0x{ChannelNumber:X4} to peer {Peer} on {Uri} {Outcome}.",
                        (int)channel.Number, channel.Peer, Server._uri,
                        channel.BoundAt == DateTime.MinValue ? "bound: relayed data now goes in ChannelData" : "refreshed");
                    channel.BoundAt = now;
                    channel.RequestsSent = 0;
                }
                else
                {
                    var error = response.GetFirstAttribute(STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

                    if (IsChallenge(error) && channel.RequestsSent < CHANNEL_MAX_REQUESTS)
                    {
                        // A challenge, or a nonce that has gone stale: the request is made again with the new one.
                        Server.SetAuthenticationFields(response);
                        retry = NextChannelRequest(channel, true, now);
                    }
                    else
                    {
                        channel.Failed = true;
                        logger.LogWarning("TURN server {Uri} refused channel 0x{ChannelNumber:X4} for peer {Peer} ({ErrorCode} {Reason}): relayed data goes on in Send indications.",
                            Server._uri, (int)channel.Number, channel.Peer, error?.ErrorCode, error?.ReasonPhrase);
                    }
                }
            }

            Send(channel, retry);
            return true;
        }

        #endregion

        #region Relayed data.

        /// <summary>
        /// Sends data to a peer: in ChannelData once a channel is bound to it, which adds 4 bytes, otherwise in
        /// a Send indication, which adds 36 (RFC 8656 Sections 11 and 12).
        /// </summary>
        public SocketError SendTo(IPEndPoint peer, byte[] data, bool isMedia)
        {
            var channel = _mediaChannel;

            if (channel != null && channel.Peer.Equals(peer) && channel.IsUsable(UtcNow))
            {
                // Padded over TCP and TLS, which needs it to frame the next message; UDP doesn't (RFC 8656
                // Section 12.5).
                return Host.SendRelayed(Server, TurnChannelData.Build(channel.Number, data, IsReliable), isMedia, null);
            }

            var indication = new STUNMessage(STUNMessageTypesEnum.SendIndication);
            indication.AddXORPeerAddressAttribute(peer.Address, peer.Port);
            indication.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, data));
            return Host.SendRelayed(Server, indication.ToByteBuffer(null, false), isMedia, indication);
        }

        /// <summary>
        /// The peer a channel is bound to, or being bound to, which ChannelData on it is from. Null if there's
        /// no such channel, and the data is to be discarded (RFC 8656 Section 12.6).
        /// </summary>
        public IPEndPoint GetChannelPeer(ushort channelNumber) =>
            _channels.TryGetValue(channelNumber, out var channel) ? channel.Peer : null;

        #endregion

        /// <summary>
        /// Whether a TURN server is at a public address and the peer it's asked to relay to is at an address it
        /// can't reach: private (RFC 1918), shared (RFC 6598), loopback, link-local, or IPv6 unique-local or
        /// site-local. A public relay refusing a permission for such a peer is expected.
        /// </summary>
        internal static bool IsPrivatePeerOfPublicRelay(IPAddress relay, IPAddress peer) =>
            relay != null && peer != null && !IsNonPublicAddress(relay) && IsNonPublicAddress(peer);

        private static bool IsNonPublicAddress(IPAddress address)
        {
            address = Normalise(address);

            if (IPAddress.IsLoopback(address))
            {
                return true;
            }

            var b = address.GetAddressBytes();

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                return b[0] == 10 ||
                    (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                    (b[0] == 192 && b[1] == 168) ||
                    (b[0] == 169 && b[1] == 254) ||
                    (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
            }

            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || (b[0] & 0xFE) == 0xFC;
        }

        internal static IPAddress Normalise(IPAddress address) =>
            address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        /// <summary>
        /// Whether an error asks for credentials, or for a new nonce.
        /// </summary>
        private static bool IsChallenge(STUNErrorCodeAttribute error) =>
            error != null &&
            (error.ErrorCode == IceServer.STUN_UNAUTHORISED_ERROR_CODE || error.ErrorCode == IceServer.STUN_STALE_NONCE_ERROR_CODE);

        private static TimeSpan? GetLifetime(STUNMessage response)
        {
            var lifetime = response.GetFirstAttribute(STUNAttributeTypesEnum.Lifetime);
            return lifetime == null ? null : TimeSpan.FromSeconds(BinaryPrimitives.ReadUInt32BigEndian(lifetime.Value));
        }

        /// <summary>The attributes a STUN message carried, with their value lengths, or "none".</summary>
        private static string DescribeAttributes(STUNMessage message) =>
            message.Attributes == null || message.Attributes.Count == 0
                ? "none"
                : string.Join(", ", message.Attributes.Select(x => $"{x.AttributeType} {x.Value?.Length ?? 0} bytes"));

        /// <summary>
        /// A permission for a peer's address, asked for, granted or refused. Guarded by the allocation's lock.
        /// </summary>
        private sealed class Permission
        {
            public Permission(IPEndPoint peer)
            {
                Peer = peer;
            }

            /// <summary>The peer it was first asked for. Only its address matters to the server.</summary>
            public IPEndPoint Peer { get; }

            /// <summary>The transaction ID of the request awaiting an answer, if any.</summary>
            public string TransactionID { get; set; }

            /// <summary>The times the request awaiting an answer has been sent.</summary>
            public int TransactionRequests { get; set; }

            /// <summary>When it was last sent, UTC.</summary>
            public DateTime LastRequestAt { get; set; }

            /// <summary>Set if it couldn't be sent, so is to be sent again even over TCP or TLS.</summary>
            public bool SendFailed { get; set; }

            /// <summary>The requests sent since the last answer, for the diagnostics.</summary>
            public int RequestsSent { get; set; }

            /// <summary>The 401 and 438 answers since the last other answer.</summary>
            public int Challenges { get; set; }

            /// <summary>When the server last granted or refused it, UTC, or MinValue if it hasn't.</summary>
            public DateTime AnsweredAt { get; private set; } = DateTime.MinValue;

            /// <summary>Why the server refused it, or null.</summary>
            public string Error { get; private set; }

            public void Granted(DateTime now)
            {
                AnsweredAt = now;
                Error = null;
                RequestsSent = 1;
                Challenges = 0;
            }

            public void Refused(DateTime now, string error)
            {
                AnsweredAt = now;
                Error = error;
                Challenges = 0;
            }

            public RelayPeerStatus GetStatus(DateTime now)
            {
                if (Error != null)
                {
                    return new RelayPeerStatus(RelayPeerState.Refused, RequestsSent, AnsweredAt, Error);
                }

                // Until the refresh is answered a permission granted before is still good.
                return AnsweredAt != DateTime.MinValue && now.Subtract(AnsweredAt).TotalSeconds < PERMISSION_LIFETIME_SECONDS ?
                    new RelayPeerStatus(RelayPeerState.Ready, 1, AnsweredAt, null) :
                    new RelayPeerStatus(RelayPeerState.Pending, RequestsSent, DateTime.MinValue, null);
            }
        }

        /// <summary>
        /// A channel bound, or being bound, to a peer (RFC 8656 Section 12). Guarded by the allocation's lock,
        /// except that a send reads whether it's usable without it.
        /// </summary>
        private sealed class Channel
        {
            public Channel(IPEndPoint peer, ushort number)
            {
                Peer = peer;
                Number = number;
            }

            public IPEndPoint Peer { get; }

            /// <summary>The channel number, 0x4000 to 0x4FFF.</summary>
            public ushort Number { get; }

            /// <summary>The transaction ID of the ChannelBind request awaiting a response, if any.</summary>
            public string TransactionID { get; set; }

            /// <summary>The ChannelBind requests sent since the last success.</summary>
            public int RequestsSent { get; set; }

            /// <summary>When the last ChannelBind request was sent, UTC.</summary>
            public DateTime RequestSentAt { get; set; } = DateTime.MinValue;

            /// <summary>Set if it couldn't be sent, so is to be sent again even over TCP or TLS.</summary>
            public bool SendFailed { get; set; }

            /// <summary>When the channel was last bound or refreshed, UTC, or MinValue if it never was.</summary>
            public DateTime BoundAt { get; set; } = DateTime.MinValue;

            /// <summary>Set if the server refused the channel or never answered: data to the peer goes on in
            /// Send indications.</summary>
            public bool Failed { get; set; }

            /// <summary>
            /// Whether data to the peer can go in ChannelData now: the channel was bound and hasn't expired.
            /// </summary>
            public bool IsUsable(DateTime now) =>
                !Failed && BoundAt != DateTime.MinValue && now.Subtract(BoundAt).TotalSeconds < CHANNEL_USE_SECONDS;
        }
    }
}
