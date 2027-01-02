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
        /// How long to wait for a response to a request before sending it again over UDP. It doubles each
        /// time (RFC 8489 Section 6.2.1).
        /// </summary>
        internal const int INITIAL_RTO_MILLISECONDS = 500;

        /// <summary>
        /// How long after it was first sent a request fails if it isn't answered. Over UDP it has been sent
        /// 7 times by then, and the last waited for (Rc and Rm in RFC 8489 Section 6.2.1); over TCP and TLS
        /// it's Ti (Section 6.2.2).
        /// </summary>
        internal const int REQUEST_TIMEOUT_MILLISECONDS = 39500;

        /// <summary>
        /// How long gathering waits for the response to a request, as it can't complete before every server
        /// has given its candidates or been given up on. Shorter than the request's own limit, so that a
        /// server that's down doesn't hold up an application that waits for gathering to complete. Over UDP
        /// the request has been sent 4 times by then: at 0, 0.5, 1.5 and 3.5 s.
        /// </summary>
        internal const int GATHERING_TIMEOUT_MILLISECONDS = 5000;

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

        private string _previousTransactionID;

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
        /// When the request awaiting a response was first sent, or, over TCP or TLS, when the connection it
        /// waited for was made.
        /// </summary>
        internal DateTime RequestStartedAt { get; set; }

        /// <summary>
        /// The timestamp of the most recent response received from the ICE server.
        /// </summary>
        internal DateTime LastResponseReceivedAt { get; set; } = DateTime.MinValue;

        /// <summary>
        /// This field records the time when allocation expires, in UTC.
        /// </summary>
        public DateTime TurnTimeToExpiry
        {
            get => Allocation.TimeToExpiry;
            set => Allocation.TimeToExpiry = value;
        }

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
        internal IPEndPoint RelayEndPoint
        {
            get => Allocation.RelayEndPoint;
            set => Allocation.RelayEndPoint = value;
        }

        /// <summary>
        /// The allocation on the server, if it's a TURN one: whether it has been made, the permissions and
        /// channels on it, and the data relayed through it.
        /// </summary>
        internal TurnClientAllocation Allocation { get; }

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
        /// Set by a <see cref="TurnClient"/>, which sends to every server over UDP, whatever its URI says.
        /// </summary>
        internal bool UseUdp { get; set; }

        /// <summary>
        /// True if the server is reached over TCP or TLS, which deliver a request without it being sent again.
        /// </summary>
        internal bool IsReliable => Protocol == ProtocolType.Tcp && !UseUdp;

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
            Allocation = new TurnClientAllocation(this);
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
            _previousTransactionID = TransactionID;
            TransactionID = Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH);
        }

        /// <summary>
        /// Records that a request with the current transaction ID is being sent, for the first time or again.
        /// </summary>
        internal void RequestSent()
        {
            LastRequestSentAt = Clock();

            if (OutstandingRequestsSent == 0)
            {
                RequestStartedAt = LastRequestSentAt;
            }

            OutstandingRequestsSent += 1;
        }

        /// <summary>
        /// Gives the request awaiting a response, if there is one, its time over again, for an ICE restart
        /// that goes on with it. It keeps its transaction ID, as the answer may still come. Over UDP it's due
        /// to be sent again; over TCP and TLS the connection still has it.
        /// </summary>
        internal void RestartRequest()
        {
            RequestStartedAt = Clock();

            if (!IsReliable)
            {
                OutstandingRequestsSent = 0;
            }
        }

        /// <summary>
        /// Whether a request is due to be sent: none is awaiting a response, or the one that is should be sent
        /// again. Over UDP that's after 500 ms, and then twice as long each time (RFC 8489 Section 6.2.1).
        /// Over TCP and TLS, which deliver it, it's sent once (Section 6.2.2).
        /// </summary>
        internal bool IsRequestDue()
        {
            // Read once, as a response clears it on another thread.
            int sent = OutstandingRequestsSent;

            return sent == 0 ||
                (!IsReliable &&
                Clock().Subtract(LastRequestSentAt).TotalMilliseconds >= (double)INITIAL_RTO_MILLISECONDS * (1L << Math.Min(sent - 1, 30)));
        }

        /// <summary>
        /// Whether the request awaiting a response, if there is one, has waited for as long as it's given.
        /// </summary>
        /// <param name="timeoutMilliseconds">How long it's given from when it was first sent.</param>
        internal bool HasRequestTimedOut(int timeoutMilliseconds) =>
            OutstandingRequestsSent > 0 && Clock().Subtract(RequestStartedAt).TotalMilliseconds >= timeoutMilliseconds;

        /// <summary>
        /// Checks whether a STUN response transaction ID belongs to a request that was sent for
        /// this ICE server entry: the current one, or the one before it, a second answer to which, as
        /// when it was sent again just before the first arrived, is recognised so as to be ignored.
        /// </summary>
        /// <param name="responseTxID">The transaction ID from the STUN response.</param>
        /// <returns>True if it dos match. False if not.</returns>
        internal bool IsTransactionIDMatch(string responseTxID)
        {
            return responseTxID == TransactionID || responseTxID == _previousTransactionID;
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

                if (stunResponse.Header.MessageType == STUNMessageTypesEnum.AllocateSuccessResponse ||
                    stunResponse.Header.MessageType == STUNMessageTypesEnum.AllocateErrorResponse ||
                    stunResponse.Header.MessageType == STUNMessageTypesEnum.RefreshSuccessResponse ||
                    stunResponse.Header.MessageType == STUNMessageTypesEnum.RefreshErrorResponse)
                {
                    candidatesAvailable = Allocation.GotAllocationResponse(stunResponse, remoteEndPoint);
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

                // Last, as it makes the next request due, and the timer that sends it runs on another thread.
                OutstandingRequestsSent = 0;
            }

            return candidatesAvailable;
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
