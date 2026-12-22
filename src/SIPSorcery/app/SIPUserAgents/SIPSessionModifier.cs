//-----------------------------------------------------------------------------
// Filename: SIPSessionModifier.cs
//
// Description: The offer/answer exchanges that change the session of an established
// call for SIPUserAgent: re-INVITEs, with an offer or without one (RFC 3261
// section 14), and UPDATEs (RFC 3311), sent and received.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026	Claude Code - Opus 5.6	Created, with the re-INVITE handling from SIPUserAgent.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP.App
{
    /// <summary>
    /// Changes the session of a <see cref="SIPUserAgent"/>'s established call. There are three ways to do it, each
    /// of which either end can start:
    ///  - a re-INVITE with an offer, answered in its 2xx,
    ///  - a re-INVITE without one: the offer comes in the 2xx and the answer goes in the ACK (RFC 3261 sections
    ///    13.2.1 and 14),
    ///  - an UPDATE with an offer, answered in its 2xx (RFC 3311).
    ///
    /// They go one at a time (RFC 3261 section 14.1, RFC 3264 section 4), so the request in progress from each end
    /// is kept. One from the far end that crosses ours is turned down with a 491, and ours is sent once more if that's
    /// what it gets. That one waits if there's a change in progress when it's due, as does a re-INVITE with an offer
    /// that the application asks for. The others aren't sent.
    /// </summary>
    internal sealed class SIPSessionModifier
    {
        /// <summary>
        /// The Allow header for a user agent that takes an UPDATE on an established call (RFC 3311 section 4). The
        /// INVITE for a new call doesn't have it: that would say an UPDATE is taken before the call is answered
        /// too, and it isn't.
        /// </summary>
        internal const string ALLOWED_METHODS = SIPConstants.ALLOWED_SIP_METHODS + ", " + nameof(SIPMethodsEnum.UPDATE);

        /// <summary>
        /// The longest Retry-After, in seconds, for a request that has to wait for the one before it (RFC 3311
        /// section 5.2).
        /// </summary>
        private const int MAX_RETRY_AFTER_SECONDS = 10;

        // The same category as the user agent, whose log this is part of.
        private static readonly ILogger logger = LogFactory.CreateLogger<SIPUserAgent>();

        private readonly SIPUserAgent _userAgent;
        private readonly SIPTransport _transport;
        private readonly SIPEndPoint _outboundProxy;

        /// <summary>
        /// Held to look at the fields below and change them, so that finding nothing in the way and taking the turn
        /// are one step: our requests come from the application and the transport's threads, the far end's from the
        /// transport's. Never held while a message is sent, or the media session or the application is called.
        /// </summary>
        private readonly object _turnLock = new object();

        /// <summary>
        /// The re-INVITE or UPDATE we've sent, until its response has been dealt with or it has failed.
        /// </summary>
        private SIPTransaction _ourRequest;

        /// <summary>
        /// The last re-INVITE or UPDATE from the far end that we took.
        /// </summary>
        private SIPTransaction _theirRequest;

        /// <summary>
        /// True while a request of ours is being made and isn't in <see cref="_ourRequest"/> yet.
        /// </summary>
        private bool _isSending;

        /// <summary>
        /// The re-INVITE with an offer to send once the change in progress is done, or null. Its offer is made when
        /// it's sent, so it has every change made to the media session by then.
        /// </summary>
        private Change _waitingReInvite;

        /// <summary>
        /// The request to send again after it crossed one from the far end, until it's sent, or null.
        /// </summary>
        private Change _glareRetry;

        /// <summary>
        /// The dialogue's SDP before our outstanding offer, to put back if the offer comes to nothing. Null once
        /// it's answered.
        /// </summary>
        private string _sdpBeforeOffer;

        internal SIPSessionModifier(SIPUserAgent userAgent, SIPTransport transport, SIPEndPoint outboundProxy)
        {
            _userAgent = userAgent;
            _transport = transport;
            _outboundProxy = outboundProxy;
        }

        #region State of the exchanges.

        /// <summary>
        /// Our request that's in progress in the current call, or null. One from a call that has ended, maybe never
        /// answered, has no bearing on this one.
        /// </summary>
        private SIPTransaction OurRequest => InCurrentCall(_ourRequest);

        /// <summary>
        /// The far end's last request in the current call, or null.
        /// </summary>
        private SIPTransaction TheirRequest => InCurrentCall(_theirRequest);

        private SIPTransaction InCurrentCall(SIPTransaction transaction) =>
            transaction != null && transaction.TransactionRequest.Header.CallId == _userAgent.Dialogue?.CallId ? transaction : null;

        private static bool HasSdp(SIPMessageBase message) => !string.IsNullOrWhiteSpace(message.Body);

        /// <summary>
        /// Whether a transaction hasn't had its final response yet.
        /// </summary>
        private static bool IsPending(SIPTransaction transaction) =>
            transaction != null &&
            transaction.TransactionState is SIPTransactionStatesEnum.Calling
                or SIPTransactionStatesEnum.Trying
                or SIPTransactionStatesEnum.Proceeding;

        /// <summary>
        /// Whether our offer went in the 2xx to a re-INVITE without one, and the ACK with the answer hasn't come.
        /// </summary>
        private bool IsAnswerInAckPending =>
            TheirRequest is UASInviteTransaction { TransactionState: SIPTransactionStatesEnum.Completed } theirs &&
            theirs.TransactionFinalResponse.StatusCode <= 299 &&
            !HasSdp(theirs.TransactionRequest);

        /// <summary>
        /// Whether a re-INVITE or UPDATE of ours has to wait for the exchange in progress. A re-INVITE does for the
        /// ACK to the far end's too (RFC 3261 section 14.1), an UPDATE only if our answer is to come in it (RFC 3311
        /// section 5.1). A re-INVITE of ours without an offer is in the way as well: the far end's is on its way.
        /// </summary>
        private bool IsBlocked(SIPMethodsEnum method) =>
            _isSending ||
            OurRequest != null ||
            IsPending(TheirRequest) ||
            (method == SIPMethodsEnum.UPDATE ? IsAnswerInAckPending : TheirRequest is UASInviteTransaction { TransactionState: SIPTransactionStatesEnum.Completed });

        /// <summary>
        /// Whether a change can still be made: its call is the user agent's current one.
        /// </summary>
        private bool IsForCurrentCall(Change change) =>
            _userAgent.MediaSession != null &&
            _userAgent.Dialogue == change.Dialogue &&
            change.Dialogue.DialogueState != SIPDialogueStateEnum.Terminated;

        /// <summary>
        /// Whether a request is in the user agent's current call, and not one that has ended or one being
        /// replaced by a transfer.
        /// </summary>
        private bool IsForCurrentCall(SIPMessageBase message) =>
            _userAgent.MediaSession != null &&
            _userAgent.Dialogue?.CallId == message.Header.CallId &&
            _userAgent.TransferringCallID != message.Header.CallId;

        #endregion

        #region Requests we send.

        /// <summary>
        /// A re-INVITE or UPDATE of ours that's to be sent.
        /// </summary>
        private sealed class Change
        {
            public Change(SIPDialogue dialogue, SIPMethodsEnum method, bool hasOffer, bool isGlareRetry = false)
            {
                Dialogue = dialogue;
                Method = method;
                HasOffer = hasOffer;
                IsGlareRetry = isGlareRetry;
            }

            /// <summary>The call it's for.</summary>
            public SIPDialogue Dialogue { get; }

            public SIPMethodsEnum Method { get; }

            /// <summary>False for a re-INVITE that asks the far end for an offer.</summary>
            public bool HasOffer { get; }

            /// <summary>True for the second attempt, after the first crossed a request from the far end.</summary>
            public bool IsGlareRetry { get; }

            /// <summary>For a second attempt, false until it has waited as long as it has to.</summary>
            public bool IsDue { get; set; }
        }

        /// <summary>
        /// Sends a re-INVITE that offers the media session as it is now, or once the change in progress is done. See
        /// <see cref="SIPUserAgent.SendReInvite"/>.
        /// </summary>
        internal bool SendReInvite()
        {
            var dialogue = _userAgent.Dialogue;

            if (dialogue == null || _userAgent.MediaSession == null)
            {
                logger.LogWarning("No call is up, so a re-INVITE can't be sent.");
                return false;
            }

            Change change;

            lock (_turnLock)
            {
                _waitingReInvite = new Change(dialogue, SIPMethodsEnum.INVITE, hasOffer: true);
                change = TakeWaiting();
            }

            if (change == null)
            {
                logger.LogDebug("A change to the session is already in progress, the re-INVITE will be sent once it's done.");
                return true;
            }

            return SendInTurn(change);
        }

        /// <summary>
        /// Sends a re-INVITE without an offer, which asks the far end for one. See
        /// <see cref="SIPUserAgent.SendReInviteWithoutOffer"/>.
        /// </summary>
        internal bool SendReInviteWithoutOffer()
        {
            var dialogue = _userAgent.Dialogue;

            if (dialogue == null || _userAgent.MediaSession == null)
            {
                logger.LogWarning("No call is up, so a re-INVITE can't be sent.");
                return false;
            }
            else if (!TryTakeTurn(SIPMethodsEnum.INVITE))
            {
                logger.LogWarning("A change to the session is already in progress, so a re-INVITE without an offer isn't sent.");
                return false;
            }

            return SendInTurn(new Change(dialogue, SIPMethodsEnum.INVITE, hasOffer: false));
        }

        /// <summary>
        /// Sends an UPDATE that offers the media session as it is now. See <see cref="SIPUserAgent.SendUpdate"/>.
        /// </summary>
        internal bool SendUpdate()
        {
            var dialogue = _userAgent.Dialogue;

            if (dialogue == null || _userAgent.MediaSession == null)
            {
                logger.LogWarning("No call is up, so an UPDATE can't be sent.");
                return false;
            }
            else if (IsUpdateAllowedByFarEnd() == false)
            {
                logger.LogWarning("The far end's Allow header doesn't list UPDATE, so one isn't sent. A re-INVITE can be.");
                return false;
            }
            else if (!TryTakeTurn(SIPMethodsEnum.UPDATE))
            {
                logger.LogWarning("A change to the session is already in progress, so an UPDATE isn't sent.");
                return false;
            }

            return SendInTurn(new Change(dialogue, SIPMethodsEnum.UPDATE, hasOffer: true));
        }

        /// <summary>
        /// Takes the turn for a request that's sent now or not at all. One waiting to be tried again goes before it.
        /// </summary>
        private bool TryTakeTurn(SIPMethodsEnum method)
        {
            lock (_turnLock)
            {
                if (IsBlocked(method) || (_glareRetry != null && IsForCurrentCall(_glareRetry)))
                {
                    return false;
                }

                _isSending = true;
                return true;
            }
        }

        /// <summary>
        /// Takes the turn for the next request that's waiting for one. The lock must be held.
        /// </summary>
        /// <returns>The request to send, or null if there's none or it still has to wait.</returns>
        private Change TakeWaiting()
        {
            // What's left from a call that has ended isn't sent.
            _glareRetry = _glareRetry != null && IsForCurrentCall(_glareRetry) ? _glareRetry : null;
            _waitingReInvite = _waitingReInvite != null && IsForCurrentCall(_waitingReInvite) ? _waitingReInvite : null;

            var next = _glareRetry ?? _waitingReInvite;

            if (next == null || (next.IsGlareRetry && !next.IsDue) || IsBlocked(next.Method))
            {
                return null;
            }

            if (next.IsGlareRetry)
            {
                _glareRetry = null;
            }

            if (next.Method == SIPMethodsEnum.INVITE && next.HasOffer && _waitingReInvite != null)
            {
                // One that has come to wait since the first attempt has the same changes and more. It's a new one,
                // which can be tried again too.
                next = _waitingReInvite;
                _waitingReInvite = null;
            }

            _isSending = true;
            return next;
        }

        /// <summary>
        /// Sends what's waiting for its turn, if it has come. Called when an exchange, ours or the far end's, is over.
        /// </summary>
        private void SendWaiting()
        {
            Change change;

            lock (_turnLock)
            {
                if (_userAgent.TransferringCallID != null && _userAgent.TransferringCallID == _userAgent.Dialogue?.CallId)
                {
                    // A transfer is replacing the call. If it fails the call is taken off hold, with a re-INVITE that
                    // has whatever these would have had.
                    _waitingReInvite = null;
                    _glareRetry = null;
                }

                change = TakeWaiting();
            }

            if (change != null)
            {
                try
                {
                    SendInTurn(change);
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception sending the {Method} that was waiting. {ErrorMessage}", change.Method, excp.Message);
                    _userAgent.RaiseSessionChangeException(change.Dialogue, excp);
                }
            }
        }

        /// <summary>
        /// Sends a request that has the turn, and then any that came to wait for it.
        /// </summary>
        /// <returns>False if its offer couldn't be made or set.</returns>
        private bool SendInTurn(Change change)
        {
            try
            {
                if (change.HasOffer)
                {
                    return SendOffer(change.Dialogue, change.Method, change.IsGlareRetry);
                }

                Send(CreateRequest(change.Dialogue, change.Method, null), change.IsGlareRetry);
                return true;
            }
            finally
            {
                lock (_turnLock)
                {
                    _isSending = false;
                }

                SendWaiting();
            }
        }

        /// <summary>
        /// Whether the far end listed UPDATE in the Allow header of its INVITE, or of its answer to ours.
        /// </summary>
        /// <returns>Null if it sent no Allow header, which says nothing either way (RFC 3261 section 20.5).</returns>
        private bool? IsUpdateAllowedByFarEnd() =>
            _userAgent.RemoteAllowHeader?.Split(',').Any(x => x.Trim().Equals(nameof(SIPMethodsEnum.UPDATE), StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Offers the media session as it is now in a re-INVITE or an UPDATE.
        /// </summary>
        private bool SendOffer(SIPDialogue dialogue, SIPMethodsEnum method, bool isGlareRetry)
        {
            var offer = _userAgent.MediaSession.CreateOffer(null);

            if (offer == null)
            {
                logger.LogWarning("No offer could be created, the {Method} request cannot be sent.", method);
                return false;
            }

            var setLocalResult = _userAgent.MediaSession.SetLocalDescription(SdpType.offer, offer);
            if (setLocalResult != SetDescriptionResultEnum.OK)
            {
                logger.LogWarning("The {Method} request's offer couldn't be set, {SetLocalResult}, so it isn't sent.", method, setLocalResult);
                return false;
            }

            SetDialogueOffer(dialogue, offer);
            Send(CreateRequest(dialogue, method, dialogue.SDP), isGlareRetry);
            return true;
        }

        private SIPRequest CreateRequest(SIPDialogue dialogue, SIPMethodsEnum method, string offer)
        {
            var request = dialogue.GetInDialogRequest(method);
            request.Header.UserAgent = SIPConstants.SipUserAgentVersionString;
            request.Header.Supported = $"{SIPExtensionHeaders.REPLACES}, {SIPExtensionHeaders.NO_REFER_SUB}, {SIPExtensionHeaders.PRACK}";
            request.Header.Allow = ALLOWED_METHODS;
            request.Header.Contact = GetContact(request.URI.Scheme);

            if (offer != null)
            {
                request.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                request.Body = offer;
            }

            if (_userAgent.LocalDialogMessage is { } dialogMessage)
            {
                request.SetSendFromHints(dialogMessage.LocalSIPEndPoint);
            }

            return request;
        }

        /// <summary>
        /// The Contact for a re-INVITE or UPDATE: ours from the dialog's INVITE or its answer. The transport put
        /// the address that was sent from in place of the placeholder that one had
        /// (<see cref="SIPContactHeader.GetDefaultSIPContactHeader"/>). This one has the placeholder again, so the
        /// transport puts in the address it's sent from now: after a change of network a new one, which makes the
        /// request a target refresh (RFC 3261 section 12.2) and the far end sends the call's requests there. A
        /// host name stays as it is, as do the user and parameters.
        /// </summary>
        /// <param name="scheme">The request's scheme, for a Contact if there was none.</param>
        private List<SIPContactHeader> GetContact(SIPSchemesEnum scheme)
        {
            var original = _userAgent.LocalDialogMessage?.Header.Contact?.FirstOrDefault();
            if (original == null)
            {
                return new List<SIPContactHeader> { SIPContactHeader.GetDefaultSIPContactHeader(scheme) };
            }

            var contact = original.CopyOf();
            if (contact.ContactURI != null && IPSocket.TryParseIPEndPoint(contact.ContactURI.Host, out _))
            {
                contact.ContactURI.Host = SIPContactHeader.GetDefaultSIPContactHeader(contact.ContactURI.Scheme).ContactURI.Host;
            }

            return new List<SIPContactHeader> { contact };
        }

        private void Send(SIPRequest request, bool isGlareRetry)
        {
            var destination = UdpRequestSizeLimit.GetDestination(_transport, request, _outboundProxy, _userAgent.MaxUdpRequestSize, out var udpRetry);
            Send(request, destination, udpRetry, isGlareRetry);
        }

        /// <summary>
        /// Sends a re-INVITE or UPDATE in a transaction of its own.
        /// </summary>
        /// <param name="request">The request to send.</param>
        /// <param name="destination">Where to send it, or null for its next hop.</param>
        /// <param name="udpRetry">For a request sent over TCP because of its size, the unsent copy to send over UDP
        /// if the far end doesn't take the connection (RFC 3261 section 18.1.1). Null otherwise.</param>
        /// <param name="isGlareRetry">True if this is the second attempt, after the first crossed a request from
        /// the far end.</param>
        private void Send(SIPRequest request, SIPEndPoint destination, SIPRequest udpRetry, bool isGlareRetry)
        {
            if (request.Method == SIPMethodsEnum.INVITE)
            {
                // Without an offer in the re-INVITE our answer goes in the ACK, so it's sent once there is one.
                var transaction = new UACInviteTransaction(_transport, request, destination, sendOkAckManually: !HasSdp(request));
                transaction.UACInviteTransactionFinalResponseReceived += (localEP, remoteEP, tx, response) => FinalResponseReceived(tx, response, isGlareRetry);
                transaction.UACInviteTransactionFailed += (tx, reason) => RequestFailed(tx, reason, udpRetry, isGlareRetry);
                _ourRequest = transaction;
                transaction.SendInviteRequest();
            }
            else
            {
                var transaction = new SIPNonInviteTransaction(_transport, request, destination);
                transaction.NonInviteTransactionFinalResponseReceived += (localEP, remoteEP, tx, response) => FinalResponseReceived(tx, response, isGlareRetry);
                transaction.NonInviteTransactionFailed += (tx, reason) => RequestFailed(tx, reason, udpRetry, isGlareRetry);
                _ourRequest = transaction;
                transaction.SendRequest();
            }
        }

        #endregion

        #region Responses to the requests we send.

        /// <summary>
        /// Handles the final response to our re-INVITE or UPDATE.
        /// </summary>
        private async Task<SocketError> FinalResponseReceived(SIPTransaction transaction, SIPResponse response, bool isGlareRetry)
        {
            var dialogue = _userAgent.Dialogue;

            try
            {
                var request = transaction.TransactionRequest;

                if (response.StatusCode >= 200 && response.StatusCode <= 299)
                {
                    if (request.Method == SIPMethodsEnum.INVITE && !HasSdp(request))
                    {
                        await AnswerOfferInOkAsync((UACInviteTransaction)transaction, response).ConfigureAwait(false);
                    }
                    else if (IsForCurrentCall(request))
                    {
                        await SetAnswerInOkAsync(request, response).ConfigureAwait(false);
                    }
                    else
                    {
                        // Either the call ended while the request was out, or a transfer is in progress and it
                        // belongs to the original call, most likely to put it on hold. The media session is, or is
                        // about to be, the new call's, so it isn't updated with this response.
                        logger.LogDebug("{Method} response received for a call that has ended or is being transferred, disregarding.", request.Method);
                    }
                }
                else if (!TryAuthenticate(request, response, isGlareRetry))
                {
                    RequestRejected(request, response, isGlareRetry);
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception handling the response to our {Method} request. {ErrorMessage}", transaction.TransactionRequest.Method, excp.Message);

                if (HasSdp(transaction.TransactionRequest) && IsForCurrentCall(transaction.TransactionRequest))
                {
                    RollbackLocalOffer(dialogue);
                }

                _userAgent.RaiseSessionChangeException(dialogue, excp);
            }
            finally
            {
                OurRequestDone(transaction);
                SendWaiting();
            }

            return SocketError.Success;
        }

        /// <summary>
        /// A request of ours isn't in progress any more, unless it was sent again: with credentials, or over UDP.
        /// </summary>
        private void OurRequestDone(SIPTransaction transaction)
        {
            lock (_turnLock)
            {
                if (_ourRequest == transaction)
                {
                    _ourRequest = null;
                }
            }
        }

        /// <summary>
        /// Sets the far end's answer to the offer in our re-INVITE or UPDATE.
        /// </summary>
        private async Task SetAnswerInOkAsync(SIPRequest request, SIPResponse response)
        {
            var mediaSession = _userAgent.MediaSession;
            var dialogue = _userAgent.Dialogue;

            RefreshRemoteTarget(dialogue, response);

            var setDescriptionResult = _userAgent.SetRemoteSdp(SdpType.answer, response.Body);

            if (setDescriptionResult == SetDescriptionResultEnum.OK)
            {
                // Update the remote party's SDP.
                dialogue.RemoteSDP = response.Body;
                _sdpBeforeOffer = null;

                // Starts the media streams that aren't yet, one for video we've added and the far end accepted say.
                await mediaSession.Start().ConfigureAwait(false);
            }
            else
            {
                // The session carries on as it was before the request: a failed description changes nothing, and
                // our offer is withdrawn. It's up to the application whether to try again or hang up.
                logger.LogWarning("The answer to our {Method} could not be used, {SetDescriptionResult}. The session is unchanged.", request.Method, setDescriptionResult);
                RollbackLocalOffer(dialogue);
            }
        }

        /// <summary>
        /// Answers, in the ACK, the offer in the 2xx to our re-INVITE without one. The 2xx always gets an ACK. If
        /// there's no offer in it, or not one we can take, the ACK's answer turns down all of the offer's media and
        /// a BYE follows (RFC 3261 section 13.2.2.4).
        /// </summary>
        private async Task AnswerOfferInOkAsync(UACInviteTransaction transaction, SIPResponse okResponse)
        {
            SDP offer = null;

            try
            {
                offer = HasSdp(okResponse) ? SDP.ParseSDPDescription(okResponse.Body) : null;
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "The offer in the response to our re-INVITE could not be parsed. {ErrorMessage}", excp.Message);
            }

            if (!IsForCurrentCall(transaction.TransactionRequest))
            {
                // As for an answer, the media session isn't updated.
                logger.LogDebug("The offer in the response to our re-INVITE is for a call that has ended or is being transferred, turning it down.");
                await SendAckAsync(transaction, okResponse, CreateRejectingAnswer(offer)).ConfigureAwait(false);
                return;
            }

            var dialogue = _userAgent.Dialogue;
            var mediaSession = _userAgent.MediaSession;
            OfferResult result = default;
            Exception offerException = null;

            RefreshRemoteTarget(dialogue, okResponse);

            if (offer != null)
            {
                try
                {
                    result = AnswerOffer(offer);
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "MediaSession can't process the offer in the response to our re-INVITE. {ErrorMessage}", excp.Message);
                    offerException = excp;
                }
            }

            if (result.Answer != null)
            {
                SetDialogueSdp(dialogue, result.Answer, okResponse.Body);
                await SendAckAsync(transaction, okResponse, result.Answer).ConfigureAwait(false);
                await mediaSession.Start().ConfigureAwait(false);
            }
            else
            {
                logger.LogWarning("The response to our re-INVITE had no offer that could be used, hanging up.");
                await SendAckAsync(transaction, okResponse, CreateRejectingAnswer(offer)).ConfigureAwait(false);
                _userAgent.Hangup();

                if (offerException != null)
                {
                    _userAgent.RaiseSessionChangeException(dialogue, offerException);
                }
            }
        }

        private static Task<SocketError> SendAckAsync(UACInviteTransaction transaction, SIPResponse okResponse, SDP answer) =>
            transaction.AckAnswerAsync(okResponse, answer?.ToString(), SDP.SDP_MIME_CONTENTTYPE);

        /// <summary>
        /// An answer that's valid but turns down all of an offer's media (RFC 3264 section 6).
        /// </summary>
        /// <returns>The answer, or null if there was no offer.</returns>
        private static SDP CreateRejectingAnswer(SDP offer)
        {
            if (offer == null)
            {
                return null;
            }

            var answer = new SDP(IPAddress.Any)
            {
                SessionId = Crypto.GetRandomInt(5).ToString(),
                Connection = new SDPConnectionInformation(IPAddress.Any)
            };

            answer.Media.AddRange(offer.Media.Select(SDPMediaAnnouncement.CreateRejected));

            return answer;
        }

        /// <summary>
        /// Sends our re-INVITE or UPDATE again with credentials if the response was a challenge for them, and we
        /// have some that haven't just been turned down.
        /// </summary>
        /// <returns>True if it was sent again.</returns>
        private bool TryAuthenticate(SIPRequest request, SIPResponse response, bool isGlareRetry)
        {
            var dialogue = _userAgent.Dialogue;

            if (response.Status != SIPResponseStatusCodesEnum.ProxyAuthenticationRequired && response.Status != SIPResponseStatusCodesEnum.Unauthorised ||
                request.Header.HasAuthenticationHeader ||
                dialogue?.CallId != request.Header.CallId)
            {
                return false;
            }

            var (username, password) = _userAgent.GetUsernameAndPassword();
            if (username == null)
            {
                return false;
            }

            var authRequest = request.DuplicateAndAuthenticate(response.Header.AuthenticationHeaders, username, password);

            // The authenticated request has the next CSeq, so the dialog's next request needs the one after.
            dialogue.CSeq = Math.Max(dialogue.CSeq, authRequest.Header.CSeq);

            // It goes the same way as the one that was challenged: via the outbound proxy if there is one.
            Send(authRequest, isGlareRetry);
            return true;
        }

        /// <summary>
        /// Handles a final response that turns our re-INVITE or UPDATE down. The session goes on as it was before
        /// (RFC 3261 section 14.1, RFC 3311 section 5.3).
        /// </summary>
        private void RequestRejected(SIPRequest request, SIPResponse response, bool isGlareRetry)
        {
            logger.LogWarning("{Method} request failed with response {ShortDescription}.", request.Method, response.ShortDescription);

            if (!IsForCurrentCall(request))
            {
                // The media session is, or is about to be, another call's.
                return;
            }

            var dialogue = _userAgent.Dialogue;

            if (HasSdp(request))
            {
                RollbackLocalOffer(dialogue);
            }

            if (response.Status == SIPResponseStatusCodesEnum.RequestPending && !isGlareRetry)
            {
                _ = RetryAfterGlareAsync(dialogue, request);
            }
            else if (response.Status == SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist)
            {
                logger.LogWarning("The far end doesn't have the call any more, hanging up.");
                _userAgent.Hangup();
            }
            else if (response.Status == SIPResponseStatusCodesEnum.RequestTimeout)
            {
                HangupUnanswered(request);
            }
        }

        /// <summary>
        /// Handles our re-INVITE or UPDATE failing without a final response.
        /// </summary>
        /// <param name="transaction">The transaction that failed.</param>
        /// <param name="failureReason">Why it failed.</param>
        /// <param name="udpRetry">The unsent copy of the request to send over UDP, if it went over TCP because of its size.</param>
        /// <param name="isGlareRetry">True if this was the second attempt, after the first crossed a request from the far end.</param>
        private void RequestFailed(SIPTransaction transaction, SocketError failureReason, SIPRequest udpRetry, bool isGlareRetry)
        {
            var request = transaction.TransactionRequest;
            var dialogue = _userAgent.Dialogue;

            if (dialogue != null && dialogue.CallId == request.Header.CallId &&
                udpRetry != null && UdpRequestSizeLimit.IsRefusedConnection(transaction, failureReason))
            {
                logger.LogWarning("The TCP connection for the {Method} to {Uri} failed with {FailureReason}, retrying it over UDP.", request.Method, request.URI, failureReason);
                Send(UdpRequestSizeLimit.GetUdpRetry(udpRetry), _outboundProxy, null, isGlareRetry);
            }
            else if (IsForCurrentCall(request))
            {
                logger.LogWarning("{Method} request failed with {FailureReason}.", request.Method, failureReason);

                if (HasSdp(request))
                {
                    RollbackLocalOffer(dialogue);
                }

                // An INVITE that got a provisional response hasn't timed out as RFC 3261 section 17.1.1.2 has it: the
                // far end is there, and its user may still be deciding.
                if (transaction.HasTimedOut && (request.Method != SIPMethodsEnum.INVITE || transaction.TransactionState == SIPTransactionStatesEnum.Calling))
                {
                    HangupUnanswered(request);
                }
            }

            OurRequestDone(transaction);
            SendWaiting();
        }

        /// <summary>
        /// Ends the call when a request in it got no response, or a 408 (RFC 3261 section 12.2.1.2, RFC 3311 section
        /// 5.3). Not for an UPDATE to a far end that never said it takes them: it may just have ignored it.
        /// </summary>
        private void HangupUnanswered(SIPRequest request)
        {
            if (request.Method == SIPMethodsEnum.UPDATE && IsUpdateAllowedByFarEnd() != true)
            {
                logger.LogWarning("The far end didn't respond to an UPDATE, and hasn't said it takes them. The call carries on.");
            }
            else
            {
                logger.LogWarning("The far end didn't respond to our {Method}, hanging up.", request.Method);
                _userAgent.Hangup();
            }
        }

        /// <summary>
        /// Tries a request once more after it crossed one from the far end and got a 491. The end that made the
        /// dialog's Call-ID waits longer than the other, so the two don't cross again (RFC 3261 section 14.1, RFC
        /// 3311 section 5.3).
        /// </summary>
        /// <param name="dialogue">The call the request is in.</param>
        /// <param name="request">The request that got the 491. One with an offer is sent again with a new one.</param>
        private async Task RetryAfterGlareAsync(SIPDialogue dialogue, SIPRequest request)
        {
            var retry = new Change(dialogue, request.Method, HasSdp(request), isGlareRetry: true);

            lock (_turnLock)
            {
                _glareRetry = retry;
            }

            // In units of 10ms: 2.1 to 4 seconds for the end that made the Call-ID, 0 to 2 for the other.
            int delay = 10 * (dialogue.Direction == SIPCallDirection.Out ? Crypto.GetRandomInt(210, 400) : Crypto.GetRandomInt(0, 200));

            logger.LogDebug("Our {Method} crossed a request from the far end, trying again in {Delay}ms.", retry.Method, delay);
            await Task.Delay(delay).ConfigureAwait(false);

            lock (_turnLock)
            {
                retry.IsDue = true;
            }

            SendWaiting();
        }

        /// <summary>
        /// Withdraws our outstanding offer: the session goes on as it was before (RFC 3261 section 14.1). Does
        /// nothing if the offer has been answered.
        /// </summary>
        private void RollbackLocalOffer(SIPDialogue dialogue)
        {
            (_userAgent.MediaSession as RTPSession)?.RollbackLocalOffer();

            if (_sdpBeforeOffer != null)
            {
                dialogue.SDP = _sdpBeforeOffer;
                _sdpBeforeOffer = null;
            }
        }

        #endregion

        #region Requests from the far end.

        /// <summary>
        /// Responds to a re-INVITE on the established call: an offer is answered in the 2xx, and without one ours
        /// goes in the 2xx, for the ACK to answer (RFC 3261 section 14.2).
        /// </summary>
        /// <remarks>
        /// An exception, from the media session or an application's event handler, goes to the caller, which hands
        /// the transaction to the application if it's prepared to take it.
        /// </remarks>
        internal async Task ReInviteReceivedAsync(UASInviteTransaction transaction)
        {
            var request = transaction.TransactionRequest;
            bool isForTransferringCall = request.Header.CallId == _userAgent.TransferringCallID;

            if (isForTransferringCall)
            {
                lock (_turnLock)
                {
                    _theirRequest = transaction;
                }
            }
            else if (TakeTheirRequest(transaction) is { } rejection)
            {
                transaction.SendFinalResponse(rejection);
                return;
            }

            bool isOfferInOk = false;

            transaction.OnAckReceived += async (localEP, remoteEP, tx, ack) =>
            {
                if (isOfferInOk)
                {
                    await AnswerInAckReceived(ack).ConfigureAwait(false);
                }

                SendWaiting();
                return SocketError.Success;
            };

            transaction.UASInviteTransactionFailed += (tx, reason) =>
            {
                if (isOfferInOk && IsForCurrentCall(request))
                {
                    RollbackLocalOffer(_userAgent.Dialogue);

                    if (tx.HasTimedOut)
                    {
                        // RFC 3261 section 13.3.1.4.
                        logger.LogWarning("The ACK with the answer to our offer didn't arrive, hanging up.");
                        _userAgent.Hangup();
                    }
                    else
                    {
                        // Not a sign that the far end has gone: our network may just have changed.
                        logger.LogWarning("The response with our offer couldn't be sent, {FailureReason}. The session is unchanged.", reason);
                    }
                }

                lock (_turnLock)
                {
                    // Its state isn't final until after this.
                    if (_theirRequest == transaction)
                    {
                        _theirRequest = null;
                    }
                }

                SendWaiting();
            };

            SDP offer = HasSdp(request) ? SDP.ParseSDPDescription(request.Body) : null;

            if (isForTransferringCall)
            {
                var answer = CreateAnswerForTransferringCall();
                transaction.SendFinalResponse(answer != null ? CreateOkResponse(transaction, answer) : CreateRejection(request, OfferResult.Rejected(SetDescriptionResultEnum.Error)));
            }
            else if (!HasSdp(request))
            {
                var ourOffer = CreateOfferForOk(request);
                isOfferInOk = ourOffer != null;
                transaction.SendFinalResponse(isOfferInOk ? CreateOkResponse(transaction, ourOffer) : SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.InternalServerError, null));
            }
            else
            {
                var result = AnswerOffer(offer);

                if (result.Answer == null)
                {
                    transaction.SendFinalResponse(CreateRejection(request, result));
                }
                else
                {
                    var mediaSession = _userAgent.MediaSession;
                    var dialogue = _userAgent.Dialogue;

                    SetDialogueSdp(dialogue, result.Answer, request.Body);
                    dialogue.RemoteCSeq = request.Header.CSeq;
                    RefreshRemoteTarget(dialogue, request);

                    transaction.SendFinalResponse(CreateOkResponse(transaction, result.Answer));

                    if (result.IsStreamAdded)
                    {
                        // Starts only a stream that has not been already started.
                        await mediaSession.Start().ConfigureAwait(false);
                    }
                }
            }
        }

        /// <summary>
        /// Makes and sets our offer for the 2xx to a re-INVITE without one. The ACK has the answer.
        /// </summary>
        /// <returns>The offer, or null if it couldn't be made or set.</returns>
        private SDP CreateOfferForOk(SIPRequest request)
        {
            var mediaSession = _userAgent.MediaSession;
            var dialogue = _userAgent.Dialogue;

            // As for a new call: the direction and all the formats we want, not only what the last exchange agreed
            // (RFC 3261 section 14.2).
            SetDirectionForHoldState();

            var offer = mediaSession.CreateOffer(null);
            var setLocalResult = offer != null ? mediaSession.SetLocalDescription(SdpType.offer, offer) : SetDescriptionResultEnum.Error;

            if (setLocalResult != SetDescriptionResultEnum.OK)
            {
                logger.LogWarning("Our offer for the re-INVITE request couldn't be set, {SetLocalResult}.", setLocalResult);
                return null;
            }

            SetDialogueOffer(dialogue, offer);
            dialogue.RemoteCSeq = request.Header.CSeq;
            RefreshRemoteTarget(dialogue, request);

            return offer;
        }

        /// <summary>
        /// Sets the answer in the ACK for our 2xx, which had the offer.
        /// </summary>
        private async Task AnswerInAckReceived(SIPRequest ack)
        {
            var dialogue = _userAgent.Dialogue;

            try
            {
                if (!IsForCurrentCall(ack))
                {
                    logger.LogDebug("ACK received for a call that has ended or is being transferred, disregarding.");
                    return;
                }

                var mediaSession = _userAgent.MediaSession;
                var setRemoteResult = _userAgent.SetRemoteSdp(SdpType.answer, ack.Body);

                if (setRemoteResult == SetDescriptionResultEnum.OK)
                {
                    dialogue.RemoteSDP = ack.Body;
                    _sdpBeforeOffer = null;

                    // The far end asked for this exchange, so its answer can be what puts us on or off hold.
                    _userAgent.CheckRemotePartyHoldCondition(mediaSession.RemoteDescription);

                    await mediaSession.Start().ConfigureAwait(false);
                }
                else
                {
                    logger.LogWarning("The answer in the ACK could not be used, {SetRemoteResult}. The session is unchanged.", setRemoteResult);
                    RollbackLocalOffer(dialogue);
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "MediaSession can't process the answer in the ACK. {ErrorMessage}", excp.Message);
                RollbackLocalOffer(dialogue);
                _userAgent.RaiseSessionChangeException(dialogue, excp);
            }
        }

        /// <summary>
        /// Responds to an UPDATE on the established call. It's answered at once, so it's never left to the
        /// application the way a re-INVITE can be (RFC 3311 section 5.2).
        /// </summary>
        internal async Task UpdateReceivedAsync(SIPRequest request)
        {
            var transaction = new SIPNonInviteTransaction(_transport, request, _outboundProxy);
            var dialogue = _userAgent.Dialogue;

            try
            {
                bool hasOffer = HasSdp(request);
                bool isForTransferringCall = request.Header.CallId == _userAgent.TransferringCallID;
                var mediaSession = _userAgent.MediaSession;

                if (!hasOffer)
                {
                    // Nothing to change but the target. A session timer's refresh is one (RFC 4028 section 7.4).
                    RefreshRemoteTarget(dialogue, request);
                    dialogue.RemoteCSeq = request.Header.CSeq;
                    transaction.SendResponse(CreateUpdateResponse(request, SIPResponseStatusCodesEnum.Ok));
                    return;
                }

                OfferResult result;

                if (isForTransferringCall)
                {
                    result = OfferResult.Rejected(SetDescriptionResultEnum.Error);
                    result.Answer = CreateAnswerForTransferringCall();
                }
                else if (TakeTheirRequest(transaction) is { } rejection)
                {
                    transaction.SendResponse(rejection);
                    return;
                }
                else
                {
                    var offer = ParseOffer(request.Body);
                    result = offer != null ? AnswerOffer(offer) : OfferResult.Rejected(SetDescriptionResultEnum.Error);
                }

                if (result.Answer == null)
                {
                    transaction.SendResponse(CreateRejection(request, result));
                    return;
                }

                RefreshRemoteTarget(dialogue, request);
                dialogue.RemoteCSeq = request.Header.CSeq;

                if (!isForTransferringCall)
                {
                    SetDialogueSdp(dialogue, result.Answer, request.Body);
                }

                var okResponse = CreateUpdateResponse(request, SIPResponseStatusCodesEnum.Ok);
                okResponse.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                okResponse.Body = result.Answer.ToString();
                transaction.SendResponse(okResponse);

                if (result.IsStreamAdded)
                {
                    await mediaSession.Start().ConfigureAwait(false);
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "MediaSession can't process the UPDATE request. {ErrorMessage}", excp.Message);

                if (transaction.TransactionFinalResponse == null)
                {
                    transaction.SendResponse(CreateUpdateResponse(request, SIPResponseStatusCodesEnum.InternalServerError));
                }

                _userAgent.RaiseSessionChangeException(dialogue, excp);
            }
            finally
            {
                SendWaiting();
            }
        }

        /// <summary>
        /// Takes the turn for a re-INVITE from the far end, or an UPDATE with an offer, unless it has to be turned
        /// down (RFC 3261 section 14.2, RFC 3311 section 5.2).
        /// </summary>
        /// <returns>Null if it's taken, or the response that turns it down: a 491 if it crossed a request of ours,
        /// being made or sent, or our offer in the 2xx to its last one. A 500 if the last hasn't been answered, one
        /// the application is handling, as the others are answered when they arrive.</returns>
        private SIPResponse TakeTheirRequest(SIPTransaction transaction)
        {
            var request = transaction.TransactionRequest;
            bool isCrossing;
            SIPTransaction unanswered;

            lock (_turnLock)
            {
                // An UPDATE's offer crosses ours. A re-INVITE of ours without one has none to cross.
                isCrossing = _isSending || IsAnswerInAckPending ||
                    (OurRequest is { } ours && (request.Method == SIPMethodsEnum.INVITE || HasSdp(ours.TransactionRequest)));
                unanswered = IsPending(TheirRequest) ? TheirRequest : null;

                if (!isCrossing && unanswered == null)
                {
                    _theirRequest = transaction;
                    return null;
                }
            }

            if (isCrossing)
            {
                logger.LogDebug("{Method} request crossed ours, rejecting it.", request.Method);
                return request.Method == SIPMethodsEnum.UPDATE ?
                    CreateUpdateResponse(request, SIPResponseStatusCodesEnum.RequestPending) :
                    SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.RequestPending, null);
            }

            logger.LogDebug("{Method} request received before the last {LastMethod} was answered, rejecting it.", request.Method, unanswered.TransactionRequest.Method);
            var response = SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.InternalServerError, null);
            response.Header.Allow = ALLOWED_METHODS;
            response.Header.RetryAfter = Crypto.GetRandomInt(0, MAX_RETRY_AFTER_SECONDS).ToString();
            return response;
        }

        private static SDP ParseOffer(string body)
        {
            try
            {
                return SDP.ParseSDPDescription(body);
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "The offer from the remote party could not be parsed. {ErrorMessage}", excp.Message);
                return null;
            }
        }

        #endregion

        #region Shared by the exchanges.

        /// <summary>
        /// What became of an offer from the far end.
        /// </summary>
        private struct OfferResult
        {
            /// <summary>Our answer, or null if the offer couldn't be taken.</summary>
            public SDP Answer;

            /// <summary>Without an answer, why.</summary>
            public SetDescriptionResultEnum Reason;

            /// <summary>Without an answer, whether it was the offer we couldn't take, or our answer we couldn't make.</summary>
            public bool IsOfferRejected;

            /// <summary>True if the application added a media stream for the offer, which has to be started.</summary>
            public bool IsStreamAdded;

            public static OfferResult Rejected(SetDescriptionResultEnum reason) => new OfferResult { Reason = reason, IsOfferRejected = true };
        }

        /// <summary>
        /// Sets an offer from the far end on the media session, and our answer to it. One that's turned down
        /// changes nothing: the session carries on as it was (RFC 3261 section 14.2).
        /// </summary>
        private OfferResult AnswerOffer(SDP offer)
        {
            var mediaSession = _userAgent.MediaSession;
            bool isStreamAdded = false;

            _userAgent.HandleStreamChange(SDPMediaTypesEnum.video, offer, ref isStreamAdded);
            _userAgent.HandleStreamChange(SDPMediaTypesEnum.text, offer, ref isStreamAdded);

            var setRemoteResult = mediaSession.SetRemoteDescription(SdpType.offer, offer);
            if (setRemoteResult != SetDescriptionResultEnum.OK)
            {
                logger.LogWarning("Unable to set the remote party's offer, {SetRemoteResult}.", setRemoteResult);
                return OfferResult.Rejected(setRemoteResult);
            }

            _userAgent.CheckRemotePartyHoldCondition(mediaSession.RemoteDescription);

            // The answer allows no more than the offer does (RFC 3264 section 6.1): the media session narrows the
            // direction we want, a recvonly offer answered sendonly at most, an inactive one inactive, and keeps
            // what we want for our next offer (RFC 6337 section 5.3).
            SetDirectionForHoldState();

            var answer = mediaSession.CreateAnswer(null);
            var setLocalResult = answer != null ? mediaSession.SetLocalDescription(SdpType.answer, answer) : SetDescriptionResultEnum.Error;
            if (setLocalResult != SetDescriptionResultEnum.OK)
            {
                logger.LogWarning("The answer to the remote party's offer couldn't be set, {SetLocalResult}.", setLocalResult);
                return new OfferResult { Reason = setLocalResult };
            }

            return new OfferResult { Answer = answer, IsStreamAdded = isStreamAdded };
        }

        /// <summary>
        /// The answer for a request on the original call while a transfer is in progress. More than likely it puts
        /// us on hold. It's answered but no local state is updated: creating the answer changes nothing, and it
        /// isn't set.
        /// </summary>
        private SDP CreateAnswerForTransferringCall()
        {
            var answer = _userAgent.MediaSession.CreateAnswer(null);

            if (answer == null)
            {
                logger.LogWarning("Unable to create an answer for the request on the call being transferred.");
            }

            return answer;
        }

        /// <summary>
        /// Gives each media stream the direction the hold state says we'd send and receive.
        /// </summary>
        private void SetDirectionForHoldState()
        {
            var mediaSession = _userAgent.MediaSession;
            var holdStatus = _userAgent.GetStreamStatusForOnHoldState();

            if (mediaSession.HasAudio)
            {
                mediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, holdStatus);
            }

            if (mediaSession.HasVideo)
            {
                mediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.video, holdStatus);
            }

            if (mediaSession.HasText)
            {
                mediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.text, holdStatus);
            }
        }

        private void SetDialogueOffer(SIPDialogue dialogue, SDP offer)
        {
            _sdpBeforeOffer = dialogue.SDP;
            dialogue.SDP = offer.ToString();
        }

        private static void SetDialogueSdp(SIPDialogue dialogue, SDP ours, string theirs)
        {
            dialogue.SDP = ours.ToString();
            dialogue.RemoteSDP = theirs;
        }

        /// <summary>
        /// Takes the Contact in a target refresh request, or the 2xx to ours, as where the dialog's requests go
        /// from now on (RFC 3261 section 12.2, RFC 3311 section 5.1).
        /// </summary>
        private static void RefreshRemoteTarget(SIPDialogue dialogue, SIPMessageBase message)
        {
            if (message.Header.Contact?.FirstOrDefault()?.ContactURI is { } contactUri)
            {
                dialogue.RemoteTarget = contactUri.CopyOf();
            }
        }

        private static SIPResponse CreateOkResponse(UASInviteTransaction transaction, SDP sdp)
        {
            var okResponse = transaction.GetOkResponse(SDP.SDP_MIME_CONTENTTYPE, sdp.ToString());
            okResponse.Header.Allow = ALLOWED_METHODS;
            return okResponse;
        }

        private SIPResponse CreateUpdateResponse(SIPRequest request, SIPResponseStatusCodesEnum status)
        {
            var response = SIPResponse.GetResponse(request, status, null);
            response.Header.Allow = ALLOWED_METHODS;
            response.Header.Server = SIPConstants.SipUserAgentVersionString;

            if (response.StatusCode <= 299)
            {
                // Mandatory in the 2xx to an UPDATE, which is a target refresh (RFC 3311 section 6).
                response.Header.Contact = GetContact(request.URI.Scheme);
            }

            return response;
        }

        /// <summary>
        /// The response to an offer that wasn't answered: a 488 that says why if we couldn't take it, or a 500 if
        /// we could but couldn't answer it.
        /// </summary>
        private static SIPResponse CreateRejection(SIPRequest request, OfferResult result)
        {
            if (!result.IsOfferRejected)
            {
                return SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.InternalServerError, null);
            }

            var notAcceptableResponse = SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.NotAcceptableHere, null);
            notAcceptableResponse.Header.Warning = SIPUserAgent.GetOfferWarning(request, result.Reason);
            return notAcceptableResponse;
        }

        #endregion
    }
}
