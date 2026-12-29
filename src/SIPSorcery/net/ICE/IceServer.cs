//-----------------------------------------------------------------------------
// Filename: IceServer.cs
//
// Description: Encapsulates the connection details for a TURN/STUN server.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 22 Jun 2020	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Digests;
using SIPSorcery.Sys;
using System.Buffers.Binary;

[assembly: InternalsVisibleToAttribute("SIPSorcery.UnitTests")]

namespace SIPSorcery.Net
{
    /// <summary>
    /// If ICE servers (STUN or TURN) are being used with the session this class is used to track
    /// the connection state for each server that gets used.
    /// </summary>
    public class IceServer
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<IceServer>();

        /// <summary>
        /// A magic cookie to use as the prefix for STUN requests generated for ICE servers.
        /// Allows quick matching of responses for ICE servers compared to responses for
        /// ICE candidate connectivity checks;
        /// </summary>
        internal const string ICE_SERVER_TXID_PREFIX = "91245";

        /// <summary>
        /// The length of the magic cookie of server ID that are used as the prefix for
        /// each ICE server transaction ID.
        /// </summary>
        internal const int ICE_SERVER_TXID_PREFIX_LENGTH = 6;

        /// <summary>
        /// The minimum ICE server ID that can be set.
        /// </summary>
        internal const int MINIMUM_ICE_SERVER_ID = 0;

        /// <summary>
        /// The maximum ICE server ID that can be set. Means the number of ICE servers per
        /// session is limited to 10. Checking 10 ICE servers when attempting to establish
        /// a peer connection seems very, very high. It would generally be expected that only
        /// 1 or 2 ICE servers would ever be used.
        /// </summary>
        internal const int MAXIMUM_ICE_SERVER_ID = 9;

        /// <summary>
        /// The maximum number of requests to send to an ICE server without getting
        /// a response, counted from its last response if it has answered.
        /// </summary>
        internal const int MAX_REQUESTS = 25;

        /// <summary>
        /// The maximum number of error responses before failing the ICE server checks.
        /// A success response will reset the count.
        /// </summary>
        internal const int MAX_ERRORS = 3;

        /// <summary>
        /// Time to wait for a DNS lookup of an ICE server to complete.
        /// </summary>
        internal const int DNS_LOOKUP_TIMEOUT_SECONDS = 3;

        /// <summary>
        /// The period at which to refresh a successful STUN binding. If the ICE
        /// server did not get used as the nominated candidate the ICE server 
        /// checks timer will be stopped.
        /// </summary>
        internal const int STUN_BINDING_REQUEST_REFRESH_SECONDS = 180;

        /// <summary>
        /// The STUN error code response indicating an authenticated request is required.
        /// </summary>
        internal const int STUN_UNAUTHORISED_ERROR_CODE = 401;

        /// <summary>
        /// The STUN error code response indicating a stale nonce
        /// </summary>
        internal const int STUN_STALE_NONCE_ERROR_CODE = 438;

        /// <summary>
        /// The TURN error code saying the request's 5-tuple has no allocation, or for an Allocate that
        /// it already has one (RFC 8656 Sections 7.2 and 8.3).
        /// </summary>
        internal const int TURN_ALLOCATION_MISMATCH_ERROR_CODE = 437;

        internal STUNUri _uri;
        internal string _username;
        internal string _password;

        /// <summary>
        /// An incrementing number that needs to be unique for each server in the session.
        /// </summary>
        internal int _id;

        /// <summary>
        /// The end point for this STUN or TURN server. Will be set asynchronously once
        /// any required DNS lookup completes.
        /// </summary>
        public IPEndPoint ServerEndPoint { get; set; }

        /// <summary>
        /// The transaction ID to use in STUN requests. It is used to match responses
        /// with connection checks for this ICE serve entry.
        /// </summary>
        internal string TransactionID { get; private set; }

        /// <summary>
        /// The clock the server's times are taken from, UTC: its channel's, which a test can set.
        /// </summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// The timestamp that the DNS lookup for this ICE server was sent at.
        /// </summary>
        internal DateTime DnsLookupSentAt { get; set; } = DateTime.MinValue;

        /// <summary>
        /// The number of requests that have been sent to the server since its
        /// last response, or since the first if it hasn't answered.
        /// </summary>
        internal int OutstandingRequestsSent { get; set; }

        /// <summary>
        /// The timestamp the most recent binding request was sent at.
        /// </summary>
        internal DateTime LastRequestSentAt { get; set; }

        /// <summary>
        /// The timestamp of the most recent response received from the ICE server.
        /// </summary>
        internal DateTime LastResponseReceivedAt { get; set; } = DateTime.MinValue;

        /// <summary>
        /// This field records the time when allocation expires, in UTC.
        /// </summary>
        public DateTime TurnTimeToExpiry { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Records the failure message if there was an error configuring or contacting
        /// the STUN or TURN server.
        /// </summary>
        internal SocketError Error { get; set; } = SocketError.Success;

        /// <summary>
        /// If the initial Binding (for STUN) or Allocate (for TURN) connection check is successful 
        /// this will hold the resultant server reflexive transport address.
        /// </summary>
        public IPEndPoint ServerReflexiveEndPoint { get; set; }

        /// <summary>
        /// If the ICE server being checked is a TURN one and the Allocate request is successful this
        /// will hold the relay transport address.
        /// </summary>
        internal IPEndPoint RelayEndPoint { get; set; }

        /// <summary>
        /// Set by <see cref="StartConfirmingAllocation"/> for an ICE restart that keeps this server's
        /// TURN allocation, until a Refresh confirms the server still has it or a 437 says it hasn't.
        /// </summary>
        internal bool ConfirmingAllocation { get; private set; }

        /// <summary>
        /// Set when an ICE restart starts afresh with another instance for this server, which has the
        /// connection to it, over TCP or TLS, from then on. The pair in use before the restart can still
        /// be relayed by this one, whose allocation, if the connection was lost, went with it.
        /// </summary>
        internal bool IsReplaced { get; set; }

        /// <summary>
        /// True once the server's candidates have been added (its server reflexive one and, for a TURN
        /// server, its relay one), so that it's done with until an ICE restart. Every ICE server is used at
        /// once, and gathering completes when each one has given its candidates or failed.
        /// </summary>
        internal bool Gathered { get; set; }

        /// <summary>True for a TURN server, over UDP, TCP or TLS.</summary>
        internal bool IsTurn => _uri.Scheme == STUNSchemesEnum.turn || _uri.Scheme == STUNSchemesEnum.turns;

        /// <summary>
        /// True if the server is reached over UDP. A server reflexive address learnt over TCP or TLS is the
        /// NAT's mapping for that connection, of no use to UDP media.
        /// </summary>
        internal bool IsUdp => _uri.Scheme != STUNSchemesEnum.turns && _uri.Scheme != STUNSchemesEnum.stuns && Protocol == ProtocolType.Udp;

        /// <summary>
        /// If requests to the server need to be authenticated this is the nonce to set. 
        /// Normally the nonce will come from the server in a 401 Unauthorized response.
        /// </summary>
        internal byte[] Nonce { get; set; }

        /// <summary>
        /// If requests to the server need to be authenticated this is the realm to set. 
        /// The realm may be known in advance or can come from the server in a 401 
        /// Unauthorized response.
        /// </summary>
        internal byte[] Realm { get; set; }

        /// <summary>
        /// Count of the number of error responses received without a success response.
        /// </summary>
        internal int ErrorResponseCount = 0;

        public ProtocolType Protocol { get { return _uri.Protocol; } }

        public STUNUri Uri { get { return _uri; } }

        /// <summary>
        /// Task that completes when this server is done (resolved or timed out).
        /// </summary>
        internal Task DnsResolutionTask { get; set; }

        /// <summary>
        /// Default constructor.
        /// </summary>
        /// <param name="uri">The STUN or TURN server URI the connection is being attempted to.</param>
        /// <param name="id">Needs to be set uniquely for each ICE server used in this session. Gets added to the
        /// transaction ID to facilitate quick matching of STUN requests and responses. Needs to be between
        /// 0 and 9.</param>
        /// <param name="username">Optional. If authentication is required the username to use.</param>
        /// <param name="password">Optional. If authentication is required the password to use.</param>
        internal IceServer(STUNUri uri, int id, string username, string password)
        {
            _uri = uri;
            _id = id;
            _username = username;
            _password = password;
            GenerateNewTransactionID();
        }

        /// <summary>
        /// Parses a semicolon-delimited ICE server string into an RTCIceServer instance.
        /// Expected format:
        /// urls[;username[;credential]]
        /// Examples:
        /// "stun:stun.example.com:3478"
        /// "turn:turn.example.com?transport=tcp;user1;pass1"
        /// "stun:stun1.example.com,stun:stun2.example.com"
        /// Notes:
        /// - Whitespace is trimmed.
        /// - Surrounding quotes are removed from fields.
        /// - If multiple URLs are provided in the first field (comma or whitespace separated),
        ///   the first non-empty URL is used.
        /// - If the URL lacks a scheme (e.g. "example.com:3478"), a stun: scheme will be assumed.
        /// </summary>
        /// <param name="iceServer">The ICE server string to parse. Format: "urls[;username[;credential]]".</param>
        /// <returns>An IceServer configured with the parsed values.</returns>
        /// <exception cref="ArgumentNullException">Thrown if iceServer is null.</exception>
        /// <exception cref="ArgumentException">Thrown if iceServer is empty or the URL is invalid.</exception>
        public static IceServer ParseIceServer(string iceServer)
        {
            if (iceServer == null)
            {
                throw new ArgumentNullException(nameof(iceServer));
            }

            iceServer = iceServer.Trim();
            if (iceServer.Length == 0)
            {
                throw new ArgumentException("ICE server string cannot be empty.", nameof(iceServer));
            }

            var fields = iceServer.Split([';'], StringSplitOptions.None);

            string Unquote(string s)
            {
                if (string.IsNullOrEmpty(s))
                {
                    return s;
                }

                s = s.Trim();
                if (s.Length >= 2)
                {
                    if ((s[0] == '"' && s[s.Length - 1] == '"') ||
                        (s[0] == '\'' && s[s.Length - 1] == '\''))
                    {
                        return s.Substring(1, s.Length - 2);
                    }
                }
                return s;
            }

            // urls (required)
            string urlsFieldRaw = fields.Length > 0 ? Unquote(fields[0]) : null;
            if (string.IsNullOrWhiteSpace(urlsFieldRaw))
            {
                throw new ArgumentException("ICE server value must include a STUN/TURN URL in the first field.", nameof(iceServer));
            }

            // If multiple URLs are provided, take the first non-empty candidate.
            // Split on comma or whitespace.
            var urlCandidates = urlsFieldRaw.Split([ ',', ' '], StringSplitOptions.RemoveEmptyEntries)
                                            .Select(u => u.Trim())
                                            .ToArray();

            string selectedUrl = urlCandidates.Length > 0 ? urlCandidates[0] : urlsFieldRaw.Trim();

            // Try validate; if it fails, try auto-prefixing stun:
            bool isValid = STUNUri.TryParse(selectedUrl, out var stunUri);
            if (!isValid)
            {
                var withScheme = $"stun:{selectedUrl}";
                if (STUNUri.TryParse(withScheme, out var _))
                {
                    selectedUrl = withScheme;
                    isValid = true;
                }
            }

            if (!isValid)
            {
                throw new ArgumentException(
                    $"Invalid ICE server URL: '{selectedUrl}'. Expected a STUN/TURN URI such as 'stun:example.org:3478' or 'turn:example.org?transport=tcp'.",
                    nameof(iceServer));
            }

            // username (optional)
            string username = fields.Length > 1 ? Unquote(fields[1]) : null;
            if (string.IsNullOrWhiteSpace(username))
            {
                username = null;
            }

            // credential (optional)
            string credential = fields.Length > 2 ? Unquote(fields[2]) : null;
            if (string.IsNullOrWhiteSpace(credential))
            {
                credential = null;
            }

            return new IceServer
            (
                stunUri,
                0,
                username,
                credential
            );
        }

        /// <summary>
        /// Gets an ICE candidate for this ICE server once the required server responses have been received.
        /// Note the related address and port are deliberately not set to avoid leaking information about
        /// internal network configuration.
        /// </summary>
        /// <param name="init">The initialisation parameters for the ICE candidate (mainly local username).</param>
        /// <param name="type">The type of ICE candidate to get, must be srflx or relay.</param>
        /// <returns>An ICE candidate that can be sent to the remote peer.</returns>
        internal RTCIceCandidate GetCandidate(RTCIceCandidateInit init, RTCIceCandidateType type)
        {
            RTCIceCandidate candidate = new RTCIceCandidate(init);

            if (type == RTCIceCandidateType.srflx && ServerReflexiveEndPoint != null)
            {
                // TODO: Currently implementation always use UDP candidates as we will only support TURN TCP Transport.
                //var srflxProtocol = _uri.Protocol == ProtocolType.Tcp ? RTCIceProtocol.tcp : RTCIceProtocol.udp;
                var srflxProtocol = RTCIceProtocol.udp;
                // Set first: the foundation and priority depend on how the server is reached.
                candidate.IceServer = this;
                candidate.SetAddressProperties(srflxProtocol, ServerReflexiveEndPoint.Address, (ushort)ServerReflexiveEndPoint.Port,
                                type, null, 0);

                return candidate;
            }
            else if (type == RTCIceCandidateType.relay && RelayEndPoint != null)
            {
                // TODO: Currently implementation always use UDP candidates as we will only support TURN TCP Transport.
                //var relayProtocol = _uri.Protocol == ProtocolType.Tcp ? RTCIceProtocol.tcp : RTCIceProtocol.udp;
                var relayProtocol = RTCIceProtocol.udp;

                // Set first: the foundation and priority depend on how the server is reached, so that a
                // relay reached over UDP outranks one reached over TCP or TLS.
                candidate.IceServer = this;
                candidate.SetAddressProperties(relayProtocol, RelayEndPoint.Address, (ushort)RelayEndPoint.Port,
                    type, null, 0);

                return candidate;
            }
            else
            {
                logger.LogWarning("Could not get ICE server candidate for {Uri} and type {Type}.", _uri, type);
                return null;
            }
        }

        /// <summary>
        /// A new transaction ID is needed for each request.
        /// </summary>
        internal void GenerateNewTransactionID()
        {
            TransactionID = ICE_SERVER_TXID_PREFIX + _id.ToString()
                + Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH - ICE_SERVER_TXID_PREFIX_LENGTH);
        }

        /// <summary>
        /// Checks whether a STUN response transaction ID belongs to a request that was sent for
        /// this ICE server entry.
        /// </summary>
        /// <param name="responseTxID">The transaction ID from the STUN response.</param>
        /// <returns>True if it dos match. False if not.</returns>
        internal bool IsTransactionIDMatch(string responseTxID)
        {
            return responseTxID.StartsWith(ICE_SERVER_TXID_PREFIX + _id.ToString());
        }

        /// <summary>
        /// Handler for a STUN response received in response to an ICE server connectivity check.
        /// Note that no STUN requests are expected to be received from an ICE server during the initial
        /// connection to an ICE server. Requests will only arrive if a TURN relay is used and data
        /// indications arrive but this will be at a later stage.
        /// </summary>
        /// <param name="stunResponse">The STUN response received.</param>
        /// <param name="remoteEndPoint">The remote end point the STUN response was received from.</param>
        /// <returns>True if the STUN response resulted in new ICE candidates being available (which
        /// will be either a "server reflexive" or "relay" candidate.</returns>
        internal bool GotStunResponse(STUNMessage stunResponse, IPEndPoint remoteEndPoint)
        {
            bool candidatesAvailable = false;

            string txID = Encoding.ASCII.GetString(stunResponse.Header.TransactionId);

            // Ignore responses to old requests on the assumption they are retransmits.
            if (TransactionID == txID)
            {
                // The STUN response is for a check sent to an ICE server.
                LastResponseReceivedAt = Clock();
                OutstandingRequestsSent = 0;

                if (stunResponse.Header.MessageType == STUNMessageTypesEnum.AllocateSuccessResponse)
                {
                    ErrorResponseCount = 0;

                    // If the relay end point is set then this connection check has already been completed.
                    if (RelayEndPoint == null)
                    {
                        logger.LogDebug("TURN allocate success response received for ICE server check to {Uri}.", _uri);

                        var mappedAddrAttr = stunResponse.Attributes.Where(x => x.AttributeType == STUNAttributeTypesEnum.XORMappedAddress).FirstOrDefault();

                        if (mappedAddrAttr != null)
                        {
                            ServerReflexiveEndPoint = (mappedAddrAttr as STUNXORAddressAttribute).GetIPEndPoint();
                        }

                        var mappedRelayAddrAttr = stunResponse.Attributes.Where(x => x.AttributeType == STUNAttributeTypesEnum.XORRelayedAddress).FirstOrDefault();

                        if (mappedRelayAddrAttr != null)
                        {
                            RelayEndPoint = (mappedRelayAddrAttr as STUNXORAddressAttribute).GetIPEndPoint();
                        }

                        var lifetime = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Lifetime);

                        if (lifetime != null)
                        {
                            TurnTimeToExpiry = Clock() +
                                               TimeSpan.FromSeconds(BinaryPrimitives.ReadUInt32BigEndian(lifetime.Value));
                        }
                        else
                        {
                            TurnTimeToExpiry = Clock() +
                                               TimeSpan.FromSeconds(3600);
                        }

                        candidatesAvailable = true;
                    }
                }
                else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.AllocateErrorResponse)
                {
                    ErrorResponseCount++;

                    if (stunResponse.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode))
                    {
                        STUNErrorCodeAttribute errCodeAttribute = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;
                        STUNAddressAttribute alternateServerAttribute = alternateServerAttribute = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.AlternateServer) as STUNAddressAttribute;

                        if (errCodeAttribute.ErrorCode == STUN_UNAUTHORISED_ERROR_CODE || errCodeAttribute.ErrorCode == STUN_STALE_NONCE_ERROR_CODE)
                        {
                            HandleAuthenticationChallenge(stunResponse);

                            if(ErrorResponseCount > 1)
                            {
                                // Only log a warning if this is not the first challenge response, as the first one is expected to trigger authentication and may be discounted from the error budget.
                                logger.LogWarning("ICE session received an error response for an Allocate request to {Uri} from {remoteEP}.", _uri, remoteEndPoint);
                            }
                        }
                        else if (alternateServerAttribute != null)
                        {
                            ServerEndPoint = new IPEndPoint(alternateServerAttribute.Address, alternateServerAttribute.Port);

                            logger.LogWarning("ICE session received an alternate respose for an Allocate request to {Uri}, changed server url to {ServerEndPoint}.", _uri, ServerEndPoint);

                            // Set a new transaction ID.
                            GenerateNewTransactionID();

                            ErrorResponseCount = 1;
                        }
                        else
                        {
                            logger.LogWarning("ICE session received an error response for an Allocate request to {Uri}, error {ErrorCode} {ReasonPhrase}.", _uri, errCodeAttribute.ErrorCode, errCodeAttribute.ReasonPhrase);
                        }
                    }
                    else
                    {
                        logger.LogWarning("ICE session received an error response for an Allocate request to {Uri}.", _uri);
                    }
                }
                else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.BindingSuccessResponse)
                {
                    ErrorResponseCount = 0;

                    // If the server reflexive end point is set then this connection check has already been completed.
                    if (ServerReflexiveEndPoint == null)
                    {
                        logger.LogDebug("STUN binding success response received for ICE server check to {Uri}.", _uri);
                        var mappedAddrAttr = stunResponse.Attributes.Where(x => x.AttributeType == STUNAttributeTypesEnum.XORMappedAddress).FirstOrDefault();

                        if (mappedAddrAttr != null)
                        {
                            ServerReflexiveEndPoint = (mappedAddrAttr as STUNXORAddressAttribute).GetIPEndPoint();
                            candidatesAvailable = true;
                        }
                    }
                }
                else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.BindingErrorResponse)
                {
                    ErrorResponseCount++;

                    if (stunResponse.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode))
                    {
                        var errCodeAttribute = stunResponse.Attributes.First(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

                        if (errCodeAttribute.ErrorCode == STUN_UNAUTHORISED_ERROR_CODE || errCodeAttribute.ErrorCode == STUN_STALE_NONCE_ERROR_CODE)
                        {
                            HandleAuthenticationChallenge(stunResponse);
                        }
                        else
                        {
                            logger.LogWarning("ICE session received an error response for a Binding request to {Uri}, error {ErrorCode} {ReasonPhrase}.", _uri, errCodeAttribute.ErrorCode, errCodeAttribute.ReasonPhrase);
                        }
                    }
                    else
                    {
                        logger.LogWarning("STUN binding error response received for ICE server check to {Uri}.", _uri);
                        // The STUN response is for a check sent to an ICE server.
                        Error = SocketError.ConnectionRefused;
                    }
                }
                else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.RefreshSuccessResponse)
                {
                    ErrorResponseCount = 0;

                    logger.LogDebug("STUN binding success response received for ICE server check to {Uri}.", _uri);

                    var lifetime = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Lifetime);

                    if (lifetime != null)
                    {
                        TurnTimeToExpiry = Clock() +
                                           TimeSpan.FromSeconds(BinaryPrimitives.ReadUInt32BigEndian(lifetime.Value));
                    }

                    if (ConfirmingAllocation)
                    {
                        // The server still has the allocation an ICE restart keeps, so its relay and server
                        // reflexive addresses are the restart's candidates too.
                        logger.LogDebug("TURN refresh success response confirmed the allocation on {Uri} for an ICE restart.", _uri);
                        ConfirmingAllocation = false;
                        candidatesAvailable = true;
                    }
                }
                else if (stunResponse.Header.MessageType == STUNMessageTypesEnum.RefreshErrorResponse)
                {
                    ErrorResponseCount++;

                    if (stunResponse.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode))
                    {
                        var errCodeAttribute = stunResponse.Attributes.First(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode) as STUNErrorCodeAttribute;

                        if (errCodeAttribute.ErrorCode == STUN_UNAUTHORISED_ERROR_CODE || errCodeAttribute.ErrorCode == STUN_STALE_NONCE_ERROR_CODE)
                        {
                            HandleAuthenticationChallenge(stunResponse);
                        }
                        else if (ConfirmingAllocation && errCodeAttribute.ErrorCode == TURN_ALLOCATION_MISMATCH_ERROR_CODE)
                        {
                            // RFC 8656 Section 8.3: the server no longer has the allocation, as when it has
                            // expired, the server has restarted, or this end's address has changed.
                            logger.LogDebug("TURN refresh to {Uri} for an ICE restart was answered with a 437, the allocation is gone, allocating again.", _uri);
                            ForgetAllocation();
                        }
                        else
                        {
                            logger.LogWarning("ICE session received an error response for a Refresh request to {Uri}, error {ErrorCode} {ReasonPhrase}.", _uri, errCodeAttribute.ErrorCode, errCodeAttribute.ReasonPhrase);
                        }
                    }
                    else
                    {
                        logger.LogWarning("STUN binding error response received for ICE server check to {Uri}.", _uri);
                        // The STUN response is for a check sent to an ICE server.
                        Error = SocketError.ConnectionRefused;
                    }
                }
                else
                {
                    logger.LogWarning("An unrecognised STUN {MessageType} response for an ICE server check was received from {RemoteEndPoint}.", stunResponse.Header.MessageType, remoteEndPoint);
                    ErrorResponseCount++;
                }

                // A success ends the transaction, and the next request to the server, such as the Refresh of
                // the allocation, is another request, so it gets an ID of its own (RFC 8489 Section 5). A
                // request sent again before its response keeps its ID, as does one sent again unchanged after
                // an error; the handling of an error that changes the request, such as a 401, renews it.
                if (stunResponse.Header.MessageClass == STUNClassTypesEnum.SuccessResponse)
                {
                    GenerateNewTransactionID();
                }
            }

            return candidatesAvailable;
        }

        /// <summary>
        /// Readies the TURN allocation an ICE restart keeps to be confirmed with a Refresh before the
        /// restart's candidates are taken from it. It can't be replaced by another: the server refuses an
        /// Allocate from the 5-tuple of an allocation it has with a 437 (RFC 8656 Section 7.2).
        /// </summary>
        internal void StartConfirmingAllocation()
        {
            ConfirmingAllocation = true;
            ErrorResponseCount = 0;
            OutstandingRequestsSent = 0;
            LastResponseReceivedAt = DateTime.MinValue;
            GenerateNewTransactionID();
        }

        /// <summary>
        /// Forgets a TURN allocation the server no longer has (RFC 8656 Section 8.3), so that an Allocate
        /// is sent for a new one.
        /// </summary>
        private void ForgetAllocation()
        {
            RelayEndPoint = null;
            ServerReflexiveEndPoint = null;
            TurnTimeToExpiry = DateTime.MinValue;
            ConfirmingAllocation = false;
            ErrorResponseCount = 0;
            OutstandingRequestsSent = 0;
            LastResponseReceivedAt = DateTime.MinValue;
            GenerateNewTransactionID();
        }

        /// <summary>
        /// Handles a 401 Unauthorized / 438 Stale Nonce challenge to an authenticated request
        /// (Allocate, Binding or Refresh): captures the nonce and realm and rotates the transaction
        /// ID so the request can be retried with credentials. The first, unauthenticated challenge
        /// is the expected trigger for authentication and is discounted from the error budget; a
        /// challenge that comes back AFTER credentials were already sent (indicated by a non-null
        /// Nonce) keeps counting towards MAX_ERRORS so the request cannot be retried forever.
        /// </summary>
        /// <param name="stunResponse">The STUN authentication required error response.</param>
        internal void HandleAuthenticationChallenge(STUNMessage stunResponse)
        {
            // A request only carries credentials once a Nonce has been obtained (see
            // GetAuthenticatedStunRequest), so a non-null Nonce here means this error came back despite
            // credentials being sent.
            bool credentialsAlreadySent = Nonce != null;

            SetAuthenticationFields(stunResponse);
            GenerateNewTransactionID();

            if (!credentialsAlreadySent)
            {
                ErrorResponseCount = 1;
            }
        }

        /// <summary>
        /// Serialises a request to this server, adding the long-term credentials (RFC 8489 Section 9.2) if
        /// the server has asked for them, which gives the realm and nonce, and there are any.
        /// </summary>
        /// <param name="request">The request. The credentials' attributes are added to it.</param>
        /// <returns>The request's bytes.</returns>
        internal byte[] GetAuthenticatedStunRequest(STUNMessage request)
        {
            if (Nonce == null || Realm == null || _username == null || _password == null)
            {
                return request.ToByteBuffer(null, false);
            }

            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Nonce));
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm, Realm));
            request.AddUsernameAttribute(_username);

            // The long-term credential's key, RFC 8489 Section 9.2.2.
            var key = Encoding.UTF8.GetBytes($"{_username}:{Encoding.UTF8.GetString(Realm)}:{_password}");
            var md5Digest = new MD5Digest();
            var hash = new byte[md5Digest.GetDigestSize()];

            md5Digest.BlockUpdate(key, 0, key.Length);
            md5Digest.DoFinal(hash, 0);

            return request.ToByteBuffer(hash, true);
        }

        /// <summary>
        /// Extracts the fields required for authentication from a STUN error response. A response
        /// without a NONCE or REALM keeps the ones already held: clearing the nonce would make the
        /// next request go out without credentials, its challenge would look like the first one,
        /// and HandleAuthenticationChallenge would reset the error count, so a server that sends
        /// a bare 401 for a failed integrity check would be retried forever.
        /// </summary>
        /// <param name="stunResponse">The STUN authentication required error response.</param>
        internal void SetAuthenticationFields(STUNMessage stunResponse)
        {
            // Set the authentication properties authenticate.
            var nonceAttribute = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Nonce);
            if (nonceAttribute != null)
            {
                Nonce = nonceAttribute.Value;
            }

            var realmAttribute = stunResponse.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Realm);
            if (realmAttribute != null)
            {
                Realm = realmAttribute.Value;
            }
        }
    }
}
