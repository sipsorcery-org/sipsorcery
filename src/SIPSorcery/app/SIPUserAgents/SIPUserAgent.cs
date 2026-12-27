//-----------------------------------------------------------------------------
// Filename: SIPUserAgent.cs
//
// Description: A "full" SIP user agent that encompasses both client and server 
// user agents. It is also able to manage in dialog operations after the call 
// is established (the individual client and server user agent classes don't handle
// in dialog operations).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 26 Nov 2019	Aaron Clauson   Created, Dublin, Ireland.
// rj2: added overload for Answer with customHeader
// 10 May 2020  Aaron Clauson   Added handling for REFER requests as per 
//                              https://tools.ietf.org/html/rfc3515
//                              and https://tools.ietf.org/html/rfc5589.
// 17 May 2020  Aaron Clauson   Added exclusive transport option to simplify
//                              incoming call handling.
// 21 Dec 2026  Claude Code - Opus 5.6  Moved re-INVITEs to SIPSessionModifier, with
//                              re-INVITEs without an offer and UPDATEs added there.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP.App
{
    /// <summary>
    /// A "full" SIP user agent that encompasses both client and server user agents.
    /// It is also able to manage in dialog operations after the call is established 
    /// (the individual client and server user agent classes don't handle in dialog operations).
    /// 
    /// Unlike other user agents this one also manages its own RTP session object
    /// which means it can handle things like call on and off hold, RTP end point
    /// changes and sending DTMF events.
    ///
    /// Usage: The SIP user agent is designed to only handle a SINGLE outgoing OR incoming
    /// call. It should NOT be used to place a call and receive a call at the same time. There
    /// is only a single SIP dialog instance and once that's established the user agent should
    /// be considered unavailable for placing or receiving any new calls. Up until that point
    /// it's up to the application as to whether a placed call should be cancelled, new incoming
    /// call rejected etc. Once a call is established the SIP user agent still has multiple
    /// functions available including:
    ///  - placing on and off hold,
    ///  - initiate a blind transfer for the remote party,
    ///  - receive a blind transfer request (these can be dangerous in that the remote party could
    ///    request a transfer to a high cost destination and this user agent will call it),
    ///  - receiving an attended transfer, and,
    ///  - hanging up.
    ///
    /// Server applications should generally use the SIPClientUserAgent and SIPServerUserAgent
    /// classes for processing calls. This class combines the two as a convenience mechanism
    /// for client applications.
    /// </summary>
    public class SIPUserAgent : IDisposable
    {
        private static readonly string m_sdpContentType = SDP.SDP_MIME_CONTENTTYPE;
        private static readonly string m_sipReferContentType = SIPMIMETypes.REFER_CONTENT_TYPE;
        private static int WAIT_ONHOLD_TIMEOUT = SIPTimings.T1;
        private static int WAIT_DIALOG_TIMEOUT = SIPTimings.T6;

        /// <summary>
        /// The reason phrase used when a new call is refused because this user agent already
        /// has a call in place.
        /// </summary>
        private const string BUSY_REASON_PHRASE = "Already on a call";

        private readonly SemaphoreSlim m_semaphoreSlim = new SemaphoreSlim(1, 1);

        private static ILogger logger = LogFactory.CreateLogger<SIPUserAgent>();

        private CancellationTokenSource m_cts = new CancellationTokenSource();

        /// <summary>
        /// Client user agent for placing calls.
        /// </summary>
        private SIPClientUserAgent m_uac;

        /// <summary>
        /// Server user agent for receiving calls.
        /// </summary>
        private SIPServerUserAgent m_uas;

        /// <summary>
        /// The SIP transport layer for sending requests and responses.
        /// </summary>
        private SIPTransport m_transport;

        /// <summary>
        /// If true indicates the SIP transport instance is specific to this user agent and
        /// is not being shared.
        /// </summary>
        private readonly bool m_isTransportExclusive;

        /// <summary>
        /// The SIP account used by the server user agent and this user agent 
        /// for authentication challenges
        /// </summary>
        private readonly ISIPAccount m_answerSipAccount;

        /// <summary>
        /// If set all communications are sent to this address irrespective of what the 
        /// request and response headers indicate.
        /// </summary>
        private SIPEndPoint m_outboundProxy;

        /// <summary>
        /// If a call is successfully answered this property will be set with the
        /// resultant dialogue.
        /// </summary>
        private SIPDialogue m_sipDialogue;

        /// <summary>
        /// Holds the call descriptor for an in progress client (outbound) call.
        /// </summary>
        private SIPCallDescriptor m_callDescriptor;

        /// <summary>
        /// Handles the re-INVITEs and UPDATEs that change the established call's session.
        /// </summary>
        private readonly SIPSessionModifier _sessionModifier;

        /// <summary>
        /// Used to keep track of received RTP events. An RTP event will typically span
        /// multiple packets but the application only needs to get informed once per event.
        /// </summary>
        private readonly DtmfToneDetector _dtmfToneDetector = new DtmfToneDetector();

        /// <summary>
        /// When a blind and attended transfer is in progress the original call will be placed
        /// on hold (if not already). To prevent the response from the on hold re-INVITE 
        /// being applied to the media session while the new transfer call is being made or
        /// accepted we don't apply session descriptions on requests or responses with the 
        /// old (original) call ID.
        /// </summary>
        private string _oldCallID;

        /// <summary>
        /// The Call-ID of the original call while it's being transferred, see <see cref="_oldCallID"/>.
        /// </summary>
        internal string TransferringCallID => _oldCallID;

        /// <summary>
        /// Our message that set the dialog up: the INVITE of a call we placed or our answer to one we received. It
        /// has our Contact.
        /// </summary>
        internal SIPMessageBase LocalDialogMessage =>
            m_uac is { } uac ? uac.ServerTransaction?.TransactionRequest : (SIPMessageBase)m_uas?.ClientTransaction.TransactionFinalResponse;

        /// <summary>
        /// The Allow header of the far end's message that set the dialog up: its answer to a call we placed or the
        /// INVITE of one we received. Null if it had none.
        /// </summary>
        internal string RemoteAllowHeader =>
            m_uac is { } uac ? uac.ServerTransaction?.TransactionFinalResponse?.Header.Allow : m_uas?.ClientTransaction.TransactionRequest.Header.Allow;

        /// <summary>
        /// A transfer this user agent has accepted as the transferee, and the call being transferred.
        /// </summary>
        private sealed class PendingTransfer
        {
            public PendingTransfer(SIPDialogue dialogue, IMediaSession mediaSession, SIPClientUserAgent uac, SIPCallDescriptor callDescriptor)
            {
                Dialogue = dialogue;
                MediaSession = mediaSession;
                Uac = uac;
                CallDescriptor = callDescriptor;
            }

            public SIPDialogue Dialogue { get; }

            public IMediaSession MediaSession { get; }

            /// <summary>
            /// The client user agent and call descriptor of the call being transferred, if it was one we placed.
            /// The call to the target takes their place, and if it fails they're put back.
            /// </summary>
            public SIPClientUserAgent Uac { get; }
            public SIPCallDescriptor CallDescriptor { get; }

            /// <summary>
            /// True once the transferor has hungup. It can as soon as it has our 202, so the transfer goes on. The
            /// call only ends then if the one to the target fails.
            /// </summary>
            public volatile bool IsTransferorGone;
        }

        /// <summary>
        /// The transfer in progress, from accepting it until the call to the target is answered or fails. Null
        /// when there isn't one. Only changed with the semaphore.
        /// </summary>
        private volatile PendingTransfer _pendingTransfer;

        /// <summary>
        /// The client user agent of the last call we placed that has ended, a cancelled one say. Its
        /// CANCEL or BYE can still be on the way (see <see cref="IsHangingUp"/>).
        /// </summary>
        private SIPClientUserAgent _endedUac;

        /// <summary>
        /// Gets set to true if the SIP user agent has been explicitly closed and is no longer
        /// required.
        /// </summary>
        private bool _isClosed;

        /// <summary>
        /// This timer is used when an outgoing call is made with a ring timeout specified.
        /// If the call is not answered within the timeout it will be cancelled by this agent.
        /// </summary>
        private Timer _ringTimeout;

        /// <summary>
        /// The media (RTP) session in use for the current call.
        /// </summary>
        public IMediaSession MediaSession { get; private set; }

        /// <summary>
        /// Indicates whether there is an active call or not.
        /// </summary>
        public bool IsCallActive
        {
            get
            {
                return m_sipDialogue?.DialogueState == SIPDialogueStateEnum.Confirmed;
            }
        }

        /// <summary>
        /// Indicates whether a call initiated by this user agent is in progress but is yet
        /// to get a ring or progress response.
        /// </summary>
        public bool IsCalling
        {
            get
            {
                var state = CallAttemptState;
                return state == SIPTransactionStatesEnum.Calling || state == SIPTransactionStatesEnum.Trying;
            }
        }

        /// <summary>
        /// Indicates whether a call initiated by this user agent has received a ringing or progress response.
        /// </summary>
        public bool IsRinging
        {
            get
            {
                return CallAttemptState == SIPTransactionStatesEnum.Proceeding;
            }
        }

        /// <summary>
        /// The state of the INVITE transaction of a call this user agent is placing, null when there is none. The
        /// client user agent is read once: the call can end on another thread, which clears it.
        /// </summary>
        private SIPTransactionStatesEnum? CallAttemptState => IsCallActive ? null : m_uac?.ServerTransaction?.TransactionState;

        /// <summary>
        /// Indicates whether the user agent is in the process of hanging up or cancelling a call.
        /// </summary>
        public bool IsHangingUp
        {
            get
            {
                return IsUacHangingUp(m_uac) || IsUacHangingUp(_endedUac) || m_uas?.IsHangingUp == true;
            }
        }

        private static bool IsUacHangingUp(SIPClientUserAgent uac)
        {
            return uac != null && ((uac.m_cancelTransaction != null && uac.m_cancelTransaction.DeliveryPending) || uac.IsHangingUp);
        }

        /// <summary>
        /// True if we've put the remote party on hold.
        /// </summary>
        public bool IsOnLocalHold
        {
            get;
            private set
            {
                RestartNoActivityTimeout(wasOnHold: field && !value);
                field = value;
            }
        }

        /// <summary>
        /// True if the remote party has put us on hold.
        /// </summary>
        public bool IsOnRemoteHold
        {
            get;
            private set
            {
                RestartNoActivityTimeout(wasOnHold: field && !value);
                field = value;
            }
        }

        /// <summary>
        /// A party on hold may send nothing, and <see cref="MediaSessionTimedOut"/> ignores that. Once the hold ends it
        /// counts again, from then on.
        /// </summary>
        private void RestartNoActivityTimeout(bool wasOnHold)
        {
            if (wasOnHold && MediaSession is RTPSession rtpSession)
            {
                rtpSession.AudioStream?.RtcpSession?.RestartNoActivityTimeout();
                rtpSession.VideoStream?.RtcpSession?.RestartNoActivityTimeout();
            }
        }

        /// <summary>
        /// Once either the client or server call is answered this will hold the SIP
        /// dialogue that was created by the call.
        /// </summary>
        public SIPDialogue Dialogue
        {
            get { return m_sipDialogue; }
        }

        /// <summary>
        /// For a call initiated by us this is the call descriptor that was used.
        /// </summary>
        public SIPCallDescriptor CallDescriptor
        {
            get { return m_callDescriptor; }
        }

        /// <summary>
        /// The default SIP URI that this URI can be contacted on. Depending on the SIP transport
        /// being used by the agent there may be multiple ways of contacting it. In that case the
        /// first URI found is used.
        /// </summary>
        public SIPURI ContactURI
        {
            get
            {
                if (m_transport.GetSIPChannels().Count > 0)
                {
                    var firstChannel = m_transport.GetSIPChannels()[0];
                    return firstChannel.GetContactURI(SIPSchemesEnum.sip,
                        new SIPEndPoint(firstChannel.SIPProtocol, SIPChannel.InternetDefaultAddress, 0));
                }
                else
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// The remote party has received our call request and is working on it.
        /// </summary>
        public event SIPCallResponseDelegate ClientCallTrying;

        /// <summary>
        /// The remote party has progressed our call request to ringing/in progress.
        /// </summary>
        public event SIPCallResponseDelegate ClientCallRinging;

        /// <summary>
        /// The in progress call attempt was answered.
        /// </summary>
        public event SIPCallResponseDelegate ClientCallAnswered;

        /// <summary>
        /// The in progress call attempt failed.
        /// </summary>
        public event SIPCallFailedDelegate ClientCallFailed;

        /// <summary>
        /// Handling a response to the in progress call attempt threw: the media session did, or an application
        /// handler for <see cref="ClientCallRinging"/>, <see cref="ClientCallAnswered"/> or
        /// <see cref="ClientCallFailed"/>. The attempt is ended, cancelled before an answer and hungup after one,
        /// and <see cref="ClientCallFailed"/> follows. A call placed with Call() also throws the exception from
        /// its task, once all that is done. An SDP from the remote party that can't be parsed is not an exception
        /// here: it fails the call attempt like any other description that can't be used.
        /// </summary>
        public event Action<ISIPClientUserAgent, Exception> ClientCallException;

        /// <summary>
        /// For calls accepted by this user agent this event will be fired if the call
        /// is cancelled before it gets answered.
        /// </summary>
        public event SIPUASCancelDelegate ServerCallCancelled;

        /// <summary>
        /// For calls accepted by this user agent this event will be fired if the call
        /// is answered but the answer response is never confirmed. This can occur if
        /// the client does not send the ACK or the ACK does not get through.
        /// </summary>
        public event SIPUASDelegate ServerCallRingTimeout;

        /// <summary>
        /// The remote call party has sent us a new re-INVITE request that this
        /// class couldn't handle: the media session, or a handler of one of this class's
        /// events, threw an exception for it (see <see cref="SessionChangeException"/>). The
        /// application has to send the final response. Not raised for a re-INVITE this class
        /// answers, with an offer or without, or one it rejects because the offer can't be used or
        /// it crossed a request of ours. Nor for an UPDATE, which has to be answered at once.
        /// </summary>
        public event Action<UASInviteTransaction> OnReinviteRequest;

        /// <summary>
        /// The remote call party has sent us a new offer, in a re-INVITE request, an UPDATE request
        /// or its response to our re-INVITE without one, that
        /// contains a new media stream type that was not in the original call.
        /// Media session can be setup to support the request before answer sdp is sent.
        /// </summary>
        public event Func<SDPMediaTypesEnum, bool> OnRemoteMediaStreamAdded;

        /// <summary>
        /// The remote call party has sent us a new offer, as for <see cref="OnRemoteMediaStreamAdded"/>, that
        /// contains a media stream type that was in the original call but has
        /// been removed or set to inactive state.
        /// Media session can be configured accordingly before answer sdp is sent.
        /// </summary>
        public event Func<SDPMediaTypesEnum, bool> OnRemoteMediaStreamRemoved;

        /// <summary>
        /// Dealing with a change to the established call's session threw: the media session did, or an application
        /// handler for <see cref="OnRemoteMediaStreamAdded"/> or <see cref="OnRemoteMediaStreamRemoved"/> say. It's
        /// for an exception on a thread of the SIP transport's, with no call from the application to throw it from:
        /// a re-INVITE or UPDATE from the remote party, or its response to one of ours. The remote party's request
        /// has had its response by then, apart from a re-INVITE's when there's a handler for
        /// <see cref="OnReinviteRequest"/>, which is raised next. The call goes on, unless it was the remote party's
        /// offer in the response to a re-INVITE without one, which ends it. An SDP from the remote party that can't
        /// be used is not an exception here.
        /// </summary>
        public event Action<SIPDialogue, Exception> SessionChangeException;

        /// <summary>
        /// The call was hungup, by either end: the remote party's BYE, our <see cref="Hangup"/>, or this user agent
        /// ending it, when a transfer is accepted by the remote party say. Applies to calls initiated by us
        /// and calls received by us. It's raised for <see cref="Hangup"/> before that returns.
        ///
        /// The user agent has let go of the call by then, so a handler can place the next one:
        /// <see cref="Dialogue"/> is null, and the call's is the event's argument.
        ///
        /// It's also raised, after <see cref="ClientCallFailed"/> and with a null dialogue, for a call we placed that
        /// the remote party turned down. It isn't for one we cancelled or that wasn't answered in time.
        /// </summary>
        public event Action<SIPDialogue> OnCallHungup;

        /// <summary>
        /// Fires when a NOTIFY request is received that contains an update about the 
        /// status of a transfer. These events will be received by a user agent acting as the
        /// Transferor but only if the Transferee support the transfer subscription.
        /// </summary>
        public event Action<string> OnTransferNotify;

        /// <summary>
        /// Fires when a REFER request is received that requests us to place a call to a
        /// new destination. The REFER request can be a blind transfer or an attended transfer.
        /// The difference is whether the REFER request includes a Replaces parameter. If it does 
        /// it's used to inform the transfer target (the transfer destination requested) that 
        /// if they accept our call it should replace an existing one.
        ///
        /// CAUTION: The refer to destination is chosen by the remote call party. It could be a high
        /// cost destination and this user agent will call it. REFER requests (transfers)
        /// are rejected unless the original call descriptor allowed them OR this event handler
        /// returns true, the event handler takes precedence.
        /// </summary>
        /// <remarks>
        /// Handler signature: <c>bool Handler(SIPUserField referTo, string referredBy)</c>
        /// <list type="bullet">
        /// <item><term>referTo</term><description>The destination this user agent is being asked to
        /// place a call to, taken from the REFER request's Refer-To header. A Replaces parameter on it
        /// means an attended transfer, i.e. the call placed to this destination is intended to replace
        /// a call the destination already has in place.</description></item>
        /// <item><term>referredBy</term><description>The Referred-By header from the REFER request that
        /// requested we do the transfer. Can be null.</description></item>
        /// <item><term>result</term><description>True to accept the transfer. False to prevent it, in
        /// which case the REFER request is responded to with a 603 Decline.</description></item>
        /// </list>
        /// A handler takes precedence over <see cref="SIPDialogue.TransferMode"/>, it is the more specific
        /// of the two mechanisms and it can make the decision per REFER request. With no handler set the
        /// dialog's transfer mode decides and it must explicitly permit transfers, i.e. be set to
        /// <see cref="SIPDialogueTransferModesEnum.Allowed"/>. That is not the mode a dialog gets
        /// by default, so if no event handler is hooked up the transfer will be REJECTED.
        /// </remarks>
        public event Func<SIPUserField, string, bool> OnTransferRequested;

        /// <summary>
        /// Optional. Lets the application confirm a transfer it has accepted before the user agent acts on
        /// it, for example by asking the user. Once <see cref="OnTransferRequested"/> (or the dialog's
        /// transfer mode) has accepted a REFER request and it has been answered with 202 Accepted, the user
        /// agent waits for the returned task before putting the remote party on hold and calling the
        /// transfer destination. True goes ahead with the transfer. False drops it: the call carries on
        /// as it was, and since this user agent sends no NOTIFY requests itself, the application should
        /// tell the transferor how the REFER ended, i.e. a NOTIFY with a final sipfrag such as
        /// "SIP/2.0 603 Declined". The REFER is answered straight away rather than after the decision
        /// because proxies and transferors will not wait long for a final response to a non-INVITE
        /// request. If the call has ended by the time the task completes the transfer is dropped.
        /// </summary>
        /// <remarks>
        /// Parameters:
        /// <list type="bullet">
        /// <item><term>SIPUserField</term><description>The Refer-To header from the REFER request.</description></item>
        /// <item><term>string</term><description>The Referred-By header from the REFER request. Can be null.</description></item>
        /// <item><term>result</term><description>True to go ahead with the transfer, false to drop it.</description></item>
        /// </list>
        /// </remarks>
        public event Func<SIPUserField, string, Task<bool>> OnTransferConfirmAsync;

        /// <summary>
        /// Allows the call descriptor for the new call to be customised before a transfer.
        /// </summary>
        /// <remarks>
        /// SIPCallDescriptor: The call descriptor to be customised
        /// SIPRequest: The refer request that initialised the transfer
        /// </remarks>
        public event Action<SIPCallDescriptor, SIPRequest> OnTransferCallDescriptorCreated;

        /// <summary>
        /// Fires when the call placed as a result of a transfer request is successfully answered.
        /// The SIPUserField contains the destination that was called for the transfer.
        /// </summary>
        public event Action<SIPUserField> OnTransferToTargetSuccessful;

        /// <summary>
        /// Fires when the call placed as a result of a transfer request is rejected or fails.
        /// The SIPUserField contains the destination that was called for the transfer.
        /// </summary>
        public event Action<SIPUserField> OnTransferToTargetFailed;

        /// <summary>
        /// Optional. Decides whether an INVITE that asks to replace this agent's current call, the last
        /// step of an attended transfer, is allowed to. True lets the new caller take over the call. False
        /// answers the INVITE with 603 Decline and the current call carries on as it was.
        ///
        /// CAUTION: with no handler set every INVITE whose Replaces header matches the current call is
        /// accepted. The match shows the sender knows the call's Call-ID and tags, not who they are, and
        /// anyone who can read the call's signalling knows those. RFC 3891 section 3 requires the sender to
        /// be authorised, so an application whose signalling can be read by others should set a handler
        /// and check the request, its digest credentials or where it came from for example.
        /// </summary>
        /// <remarks>
        /// Handler signature: <c>bool Handler(SIPRequest inviteRequest)</c>. It's called before any response
        /// is sent and before <see cref="OnAttendedTransferRequested"/>, and only for an INVITE that matches
        /// the current call. The INVITE is not answered until it returns, so it should return promptly.
        /// </remarks>
        public event Func<SIPRequest, bool> OnReplaceCallRequested;

        /// <summary>
        /// An INVITE has arrived that replaces this agent's current call, and it is being taken
        /// over. This is the attended transfer seen from the party being transferred TO.
        /// </summary>
        /// <remarks>
        /// Informational, and raised before the current call is put on hold and the new one
        /// answered. There is no way to decline from here, <see cref="OnReplaceCallRequested"/> is
        /// where that's decided.
        ///
        /// Without this event the Transfer Target is the one role in an attended transfer that an
        /// application cannot observe at all, because the exchange is handled inside this class and
        /// <see cref="OnIncomingCall"/> is deliberately not raised for it.
        /// </remarks>
        public event Action<SIPRequest> OnAttendedTransferRequested;

        /// <summary>
        /// The call replacing this agent's current one has been answered. The dialog supplied is
        /// the one that has been replaced and is about to be hung up.
        /// </summary>
        /// <remarks>
        /// Raised after the new call is answered, so unlike
        /// <seealso cref="OnAttendedTransferRequested"/> this says the transfer actually
        /// happened. It does not fire when answering fails, in which case the original call is
        /// taken back off hold and carries on.
        /// </remarks>
        public event Action<SIPDialogue> OnAttendedTransferAccepted;

        public event Action RemotePutOnHold;

        /// <summary>	
        /// The remote call party has taken us off hold.	
        /// </summary>	
        public event Action RemoteTookOffHold;

        /// <summary>
        /// Gets fired when an RTP DTMF event is detected as completed on the remote party's RTP stream.
        /// </summary>
        public event Action<byte, int> OnDtmfTone;

        /// <summary>
        /// Gets fired for every RTP event packet received from the remote party. This event allows the
        /// application to decipher the vents as it wishes.
        /// </summary>
        public event Action<RTPEvent, RTPHeader> OnRtpEvent;

        /// <summary>
        /// Gets fired when a new INVITE request is detected on the SIP transport being used
        /// by this user agent.
        /// </summary>
        public event Action<SIPUserAgent, SIPRequest> OnIncomingCall;

        /// <summary>
        /// Diagnostic event to allow monitoring of the INVITE transaction state.
        /// </summary>
        public event SIPTransactionStateChangeDelegate OnTransactionStateChange;

        /// <summary>
        /// Diagnostic event to receive trace messages related to the INVITE transaction
        /// state machine processing.
        /// </summary>
        public event SIPTransactionTraceMessageDelegate OnTransactionTraceMessage;

        /// <summary>
        /// Determines whether the agent will operate with support for reliable provisional responses as per RFC3262.
        /// If support is not desired it should be set to false before the initial INVITE request is sent.
        /// </summary>
        public bool PrackSupported { get; set; } = true;

        /// <summary>
        /// The largest INVITE, in bytes, this user agent sends over UDP, for calls it places and for its re-INVITEs
        /// and UPDATEs.
        /// A larger one, typically an INVITE whose SDP offers video, goes over TCP to the same address and port instead,
        /// so it isn't split into IP fragments that some networks drop (RFC 3261 section 18.1.1). It's retried over UDP
        /// if the far end refuses the TCP connection. Defaults to <see cref="SIPConstants.MAX_UDP_REQUEST_SIZE"/>, set
        /// it to null to send every request over the transport its destination says. Set it before placing the call.
        /// </summary>
        public int? MaxUdpRequestSize { get; set; } = SIPConstants.MAX_UDP_REQUEST_SIZE;

        /// <summary>
        /// Gets fired when no RTP or RTCP packets have been received on one of the call's media
        /// streams for longer than the stream's RTCP session no activity timeout. The parameter is
        /// the media type of the stream that timed out. It is fired regardless of the
        /// <see cref="HangupOnRtpTimeout"/> setting, so an application that sets that to false can
        /// use this event to decide for itself what to do, e.g. hang up, re-INVITE or just notify
        /// the user.
        /// </summary>
        public event Action<SDPMediaTypesEnum> OnRtpTimeout;

        /// <summary>
        /// Determines whether the agent hangs up the call when an RTP timeout occurs, see
        /// <see cref="OnRtpTimeout"/>. Defaults to true so that calls whose remote party has gone
        /// away without sending a BYE get cleaned up. Even when true a timeout is ignored if the call
        /// is on hold, if the stream is text, or if the stream is not audio and the audio stream is
        /// still active. Set to false to leave the decision to the application.
        /// </summary>
        public bool HangupOnRtpTimeout { get; set; } = true;

        /// <summary>
        /// Creates a new instance where the user agent has exclusive control of the SIP transport.
        /// This is significant for incoming requests. WIth exclusive control the agent knows that
        /// any requests are for it and can handle accordingly. If the transport needs to be shared 
        /// amongst multiple user agents use the alternative constructor.
        ///
        /// Note that as this class is designed to only deal with a single call this constructor
        /// is creating an ephemeral SIP transport that will be closed once the instance is disposed.
        /// A new instance will create a new SIPTransport most likely on a different port.
        /// </summary>
        public SIPUserAgent()
        {
            m_transport = new SIPTransport();
            m_transport.SIPTransportRequestReceived += SIPTransportRequestReceived;
            m_isTransportExclusive = true;
            _sessionModifier = new SIPSessionModifier(this, m_transport, m_outboundProxy);
        }

        /// <summary>
        /// Creates a new SIP client and server combination user agent with a shared SIP transport instance.
        /// With a shared transport outgoing calls and registrations work the same but for incoming calls
        /// and requests the destination needs to be coordinated externally.
        /// </summary>
        /// <param name="transport">The transport layer to use for requests and responses.</param>
        /// <param name="outboundProxy">Optional. If set all requests and responses will be forwarded to this
        /// end point irrespective of their headers.</param>
        /// <param name="isTransportExclusive">True is the SIP transport instance is for the exclusive use of 
        /// this user agent or false if it's being shared amongst multiple agents.</param>
        /// <param name="answerSipAccount">Optional, will ensure that any request that require auth will be able to complete</param>
        public SIPUserAgent(SIPTransport transport, SIPEndPoint outboundProxy, bool isTransportExclusive = false, ISIPAccount answerSipAccount = null)
        {
            m_transport = transport;
            m_outboundProxy = outboundProxy;
            m_isTransportExclusive = isTransportExclusive;
            m_transport.SIPTransportRequestReceived += SIPTransportRequestReceived;
            m_answerSipAccount = answerSipAccount;
            _sessionModifier = new SIPSessionModifier(this, m_transport, m_outboundProxy);
        }

        /// <summary>
        /// Attempts to place a new outgoing call AND waits for the call to be answered or fail.
        /// Use <see cref="InitiateCallAsync(SIPCallDescriptor, IMediaSession, int)"/> to start a call without
        /// waiting for it to complete and monitor <see cref="ClientCallAnsweredHandler"/> and
        /// <see cref="ClientCallFailedHandler"/> to detect an answer or failure.
        /// </summary>
        /// <param name="dst">The destination SIP URI to call.</param>
        /// <param name="username">Optional Username if authentication is required.</param>
        /// <param name="password">Optional. Password if authentication is required.</param>
        /// <param name="mediaSession">The RTP session for the call.</param>
        /// <param name="ringTimeout">Optional. If non-zero will be treated as the number of seconds to let the call
        /// ring for before giving up and cancelling.</param>
        /// <returns>True if the call was answered. False if it failed, including the case where this user
        /// agent already has a call in place. The task completes once the response that settles the attempt has
        /// been handled: its events raised and, for an attempt that failed, the call ended.</returns>
        /// <exception cref="Exception">Whatever handling a response to the call threw, from the media session
        /// or an application's event handler. The call attempt has been ended; see <see cref="ClientCallException"/>.</exception>
        public Task<bool> Call(string dst, string username, string password, IMediaSession mediaSession, int ringTimeout = 0)
        {
            if (mediaSession == null)
            {
                throw new ArgumentNullException("mediaSession", "A media session must be supplied when placing a call.");
            }

            if (!SIPURI.TryParse(dst, out var dstUri))
            {
                throw new ApplicationException("The destination was not recognised as a valid SIP URI.");
            }

            string fromHeader = SIPConstants.SIP_DEFAULT_FROMURI;

            if (!string.IsNullOrWhiteSpace(username))
            {
                // If the call needs to be authenticated the From header needs to be set
                // with the username and domain to match the credentials.
                fromHeader = (new SIPURI(username, dstUri.Host, null, dstUri.Scheme, dstUri.Protocol)).ToParameterlessString();
            }

            SIPCallDescriptor callDescriptor = new SIPCallDescriptor(
               username ?? SIPConstants.SIP_DEFAULT_USERNAME,
               password,
               dstUri.ToString(),
               fromHeader,
               dstUri.CanonicalAddress,
               null, null, null,
               SIPCallDirection.Out,
               SDP.SDP_MIME_CONTENTTYPE,
               null,
               null);

            return Call(callDescriptor, mediaSession, ringTimeout);
        }

        /// <summary>
        /// Attempts to place a new outgoing call AND waits for the call to be answered or fail.
        /// Use <see cref="InitiateCallAsync(SIPCallDescriptor, IMediaSession, int)"/> to start a call without
        /// waiting for it to complete and monitor <see cref="ClientCallAnsweredHandler"/> and
        /// <see cref="ClientCallFailedHandler"/> to detect an answer or failure.
        /// </summary>
        /// <param name="callDescriptor">The full descriptor for the call destination. Allows customising
        /// of additional options above the standard username, password and destination URI.</param>
        /// <param name="mediaSession">The RTP session for the call.</param>
        /// <param name="ringTimeout">Optional. If non-zero will be treated as the number of seconds to let the call
        /// ring for before giving up and cancelling.</param>
        /// <returns>True if the call was answered. False if it failed, including the case where this user
        /// agent already has a call in place. The task completes once the response that settles the attempt has
        /// been handled: its events raised and, for an attempt that failed, the call ended.</returns>
        /// <exception cref="Exception">Whatever handling a response to the call threw, from the media session
        /// or an application's event handler. The call attempt has been ended; see <see cref="ClientCallException"/>.</exception>
        public Task<bool> Call(SIPCallDescriptor callDescriptor, IMediaSession mediaSession, int ringTimeout = 0)
        {
            return Call(callDescriptor, mediaSession, ringTimeout, false);
        }

        /// <summary>
        /// Attempts to place a new outgoing call AND waits for the call to be answered or fail.
        /// </summary>
        /// <param name="callDescriptor">The full descriptor for the call destination.</param>
        /// <param name="mediaSession">The RTP session for the call.</param>
        /// <param name="ringTimeout">Optional. If non-zero will be treated as the number of seconds to let the call
        /// ring for before giving up and cancelling.</param>
        /// <param name="isTransfer">If true the call is to the Refer-To destination of a
        /// transfer request (blind or attended) that this user agent has accepted. It is the only case where a
        /// new call is allowed to replace an established one and the caller is responsible for hanging up the
        /// call being replaced once this one is answered.</param>
        private async Task<bool> Call(SIPCallDescriptor callDescriptor, IMediaSession mediaSession, int ringTimeout, bool isTransfer)
        {
            var attempt = new CallAttempt();

            await InitiateCallAsync(callDescriptor, mediaSession, ringTimeout, isTransfer, attempt).ConfigureAwait(false);

            return await attempt.Result.ConfigureAwait(false);
        }

        /// <summary>
        /// The outcome of a call attempt placed with Call(). The handlers for the attempt's responses complete it
        /// once they have finished, the application's event handlers and the attempt's clean-up included. Taken
        /// from the events instead, Call()'s caller carried on while the attempt was still being ended: an
        /// answered call whose answer couldn't be handled was still active when Call() threw, and a call placed
        /// straight away raced the clean-up and could take the attempt's events as its own.
        /// </summary>
        private class CallAttempt
        {
            private readonly TaskCompletionSource<bool> m_result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private Exception m_exception;

            /// <summary>
            /// True if the call was answered, false if the attempt failed, or the first exception from handling
            /// the attempt's responses.
            /// </summary>
            public Task<bool> Result => m_result.Task;

            /// <summary>
            /// Records an exception from handling one of the attempt's responses, for Call() to throw once the
            /// attempt is over. The first one is kept.
            /// </summary>
            public void SetException(Exception excp) => Interlocked.CompareExchange(ref m_exception, excp, null);

            /// <summary>
            /// The attempt is over: completes the result with the recorded exception if there is one, otherwise
            /// with whether the call was answered. Only the first completion counts.
            /// </summary>
            public void Complete(bool answered)
            {
                var excp = Volatile.Read(ref m_exception);

                if (excp != null)
                {
                    m_result.TrySetException(excp);
                }
                else
                {
                    m_result.TrySetResult(answered);
                }
            }
        }

        /// <summary>
        /// Attempts to place a new outgoing call.
        ///
        /// This user agent can only handle a single call. If a call is already established the attempt
        /// will be rejected and the <see cref="ClientCallFailed"/> event fired.
        /// </summary>
        /// <param name="sipCallDescriptor">A call descriptor containing the information about how 
        /// and where to place the call.</param>
        /// <param name="mediaSession">The media session used for this call</param>
        /// <param name="ringTimeout">Optional. If non-zero will be treated as the number of seconds to let the call
        /// ring for before giving up and cancelling.</param>
        public Task InitiateCallAsync(SIPCallDescriptor sipCallDescriptor, IMediaSession mediaSession, int ringTimeout = 0)
        {
            return InitiateCallAsync(sipCallDescriptor, mediaSession, ringTimeout, false, null);
        }

        /// <summary>
        /// Attempts to place a new outgoing call.
        /// </summary>
        /// <param name="sipCallDescriptor">A call descriptor containing the information about how
        /// and where to place the call.</param>
        /// <param name="mediaSession">The media session used for this call</param>
        /// <param name="ringTimeout">Optional. If non-zero will be treated as the number of seconds to let the call
        /// ring for before giving up and cancelling.</param>
        /// <param name="isTransfer">If true the call is to the Refer-To destination of a transfer request that
        /// this user agent has accepted. It is the only case where a new call is allowed to replace an established
        /// one since the application has explicitly confirmed transfers are supported by this point.</param>
        /// <param name="attempt">For a call placed with Call(), its outcome, completed once the attempt is over.
        /// Null otherwise.</param>
        private async Task InitiateCallAsync(SIPCallDescriptor sipCallDescriptor, IMediaSession mediaSession, int ringTimeout, bool isTransfer, CallAttempt attempt)
        {
            if (m_sipDialogue != null && !isTransfer)
            {
                // This user agent can only handle a single call. A new SIPUserAgent instance should be used to place
                // any new calls.
                logger.LogWarning("The call could not be placed as this user agent already has a call in place on dialog {DialogCallID}.", m_sipDialogue.CallId);
                ClientCallFailed?.Invoke(m_uac, "The user agent already has a call in place.", null);
                attempt?.Complete(false);

                return;
            }

            m_cts = new CancellationTokenSource();

            m_callDescriptor = sipCallDescriptor;

            m_uac = new SIPClientUserAgent(m_transport, m_outboundProxy);
            m_uac.PrackSupported = PrackSupported;
            m_uac.MaxUdpRequestSize = MaxUdpRequestSize;
            m_uac.CallTrying += ClientCallTryingHandler;
            m_uac.CallRinging += (uac, resp) => ClientCallRingingHandler(uac, resp, attempt);
            m_uac.CallAnswered += (uac, resp) => ClientCallAnsweredHandler(uac, resp, attempt);
            m_uac.CallFailed += (uac, errorMessage, resp) => ClientCallFailedHandler(uac, errorMessage, resp, attempt);

            // There can be DNS lookups involved in getting the call destination so don't block the thread.
            SIPEndPoint serverEndPoint = await m_uac.GetCallDestination(sipCallDescriptor).ConfigureAwait(false);

            if (serverEndPoint != null)
            {
                MediaSession = mediaSession;
                MediaSession.OnRtpEvent += OnRemoteRtpEvent;
                MediaSession.OnTimeout += MediaSessionTimedOut;

                //var sdpAnnounceAddress = mediaSession.RtpBindAddress ?? NetServices.GetLocalAddressForRemote(serverEndPoint.Address);

                if (string.IsNullOrEmpty(sipCallDescriptor.Content))
                {
                    //var sdp = mediaSession.CreateOffer(sdpAnnounceAddress);
                    var sdp = mediaSession.CreateOffer();
                    var setLocalResult = sdp != null ? mediaSession.SetLocalDescription(SdpType.offer, sdp) : SetDescriptionResultEnum.Error;
                    if (setLocalResult != SetDescriptionResultEnum.OK)
                    {
                        ClientCallFailed?.Invoke(m_uac, sdp == null ? "Could not generate an offer." : $"Could not set the offer, {setLocalResult}.", null);
                        CallEnded(m_callDescriptor.CallId);
                        attempt?.Complete(false);
                        return;
                    }
                    sipCallDescriptor.Content = sdp.ToString();
                }

                if (ringTimeout > 0)
                {
                    logger.LogDebug("Setting ring timeout of {RingTimeout}s.", ringTimeout);
                    _ringTimeout = new Timer((state) => m_uac?.Cancel());
                    _ringTimeout.Change(ringTimeout * 1000, Timeout.Infinite);
                }

                // This initiates the call but does not wait for an answer.
                m_uac.Call(sipCallDescriptor, serverEndPoint);
            }
            else
            {
                ClientCallFailed?.Invoke(m_uac, $"Could not resolve destination when placing call to {sipCallDescriptor.Uri}.", null);
                CallEnded(sipCallDescriptor.CallId);
                attempt?.Complete(false);
            }
        }

        /// <summary>
        /// Cancel our call attempt prior to it being answered.
        /// </summary>
        public void Cancel()
        {
            // Before the client user agent's cancel, which ends the call attempt and with it its media.
            MediaSession?.Close("call cancelled");

            // Each read once: the far end can end the call on another thread, which clears them.
            var uac = m_uac;
            if (uac != null)
            {
                if (uac.IsUACAnswered == false)
                {
                    uac.Cancel();
                }
                else
                {
                    uac.Hangup();
                }
            }
        }

        /// <summary>
        /// Hangup established call
        /// </summary>
        public void Hangup()
        {
            if (IsCallActive)
            {
                m_cts.Cancel();

                // Each read once: the far end can end the call on another thread, which clears them.
                var mediaSession = MediaSession;
                if (mediaSession != null && !mediaSession.IsClosed)
                {
                    mediaSession.Close("call hungup");
                }

                string callID = null;
                var uac = m_uac;
                var uas = m_uas;

                if (uac != null)
                {
                    callID = uac.SIPDialogue?.CallId;
                    uac.Hangup();
                }
                else if (uas != null)
                {
                    callID = uas.SIPDialogue?.CallId;
                    uas.Hangup(false);
                }

                IsOnLocalHold = false;
                IsOnRemoteHold = false;

                CallEnded(callID);
            }
        }

        /// <summary>
        /// Checks whether an incoming INVITE request is an attended transfer that is attempting to
        /// replace this user agent's current dialog. Such requests are the only ones that are allowed
        /// to be accepted or answered while a call is already established, since answering them is what
        /// completes the transfer and the call being replaced gets hungup immediately afterwards.
        /// </summary>
        /// <param name="inviteRequest">The incoming INVITE request to check.</param>
        /// <returns>True if the request has a Replaces header that matches the current dialog's Call-ID
        /// and both of its tags.</returns>
        private bool IsReplacingCurrentDialog(SIPRequest inviteRequest)
        {
            if (m_sipDialogue == null || string.IsNullOrWhiteSpace(inviteRequest?.Header?.Replaces))
            {
                return false;
            }

            SIPReplacesParameter replaces = SIPReplacesParameter.Parse(inviteRequest.Header.Replaces);

            return replaces != null && replaces.IsMatch(m_sipDialogue);
        }

        /// <summary>
        /// This method can be used to start the processing of a new incoming call request.
        /// The user agent will is acting as a server for this operation and it can be considered
        /// the opposite of the Call method. This is only the first step in answering an incoming
        /// call. It can still be rejected or answered after this point.
        ///
        /// This user agent can only handle a single call. If a call is already established the
        /// incoming request will be rejected with a "Busy Here" response, the only exception being an
        /// attended transfer that is replacing the established call.
        /// </summary>
        /// <param name="inviteRequest">The invite request representing the incoming call.</param>
        /// <returns>The server user agent of the accepted or rejected call.</returns>
        public SIPServerUserAgent AcceptCall(SIPRequest inviteRequest)
        {
            UASInviteTransaction uasTransaction = new UASInviteTransaction(m_transport, inviteRequest, m_outboundProxy);
            SIPServerUserAgent uas = new SIPServerUserAgent(m_transport, m_outboundProxy, uasTransaction, m_answerSipAccount);
            uas.ClientTransaction.TransactionStateChanged += (tx) => OnTransactionStateChange?.Invoke(tx);
            uas.ClientTransaction.TransactionTraceMessage += (tx, msg) => OnTransactionTraceMessage?.Invoke(tx, msg);

            if (m_sipDialogue != null && !IsReplacingCurrentDialog(inviteRequest))
            {
                logger.LogWarning("The incoming call was rejected as this user agent already has a call in place on dialog {DialogCallID}.", m_sipDialogue.CallId);
                uas.Reject(SIPResponseStatusCodesEnum.BusyHere, BUSY_REASON_PHRASE);

                return uas;
            }

            uas.CallCancelled += (pendingUas, sipCancelRequest) =>
            {
                CallEnded(inviteRequest.Header.CallId);
                ServerCallCancelled?.Invoke(pendingUas, sipCancelRequest);
            };
            uas.NoRingTimeout += (pendingUas) =>
            {
                ServerCallRingTimeout?.Invoke(pendingUas);
            };

            uas.Progress(SIPResponseStatusCodesEnum.Trying, null, null, null, null);
            uas.Progress(SIPResponseStatusCodesEnum.Ringing, null, null, null, null);

            return uas;
        }

        /// <summary>
        /// Answers the call request contained in the user agent server parameter. Note the
        /// <see cref="AcceptCall(SIPRequest)"/> method should be used to create the user agent server.
        ///
        /// This user agent can only handle a single call. If a call is already established the pending
        /// call will be rejected with a Busy Here response and false returned, the only exception being
        /// an attended transfer that is replacing the established call.
        /// </summary>
        /// <param name="uas">The user agent server holding the pending call to answer.</param>
        /// <param name="mediaSession">The media session used for this call</param>
        /// <param name="publicIpAddress">The public IP address to use in SDP</param>
        public Task<bool> Answer(SIPServerUserAgent uas, IMediaSession mediaSession, IPAddress publicIpAddress = null)
        {
            return Answer(uas, mediaSession, null, publicIpAddress);
        }

        /// <summary>
        /// Answers the call request contained in the user agent server parameter. Note the
        /// <see cref="AcceptCall(SIPRequest)"/> method should be used to create the user agent server.
        ///
        /// This user agent can only handle a single call. If a call is already established the pending
        /// call will be rejected with a Busy Here response and false returned, the only exception being
        /// an attended transfer that is replacing the established call.
        /// </summary>
        /// <param name="uas">The user agent server holding the pending call to answer.</param>
        /// <param name="mediaSession">The media session used for this call</param>
        /// <param name="customHeaders">Custom SIP-Headers to use in Answer.</param>
        /// <param name="publicIpAddress">The public IP address to use in SDP</param>
        /// <returns>True if the call was successfully answered or false if there was a problem
        /// such as incompatible codecs.</returns>
        public async Task<bool> Answer(SIPServerUserAgent uas, IMediaSession mediaSession, string[] customHeaders, IPAddress publicIpAddress = null)
        {
            try
            {
                await m_semaphoreSlim.WaitAsync().ConfigureAwait(false);
                return await AnswerSynchronised(uas, mediaSession, customHeaders, publicIpAddress).ConfigureAwait(false);
            }
            finally
            {
                TryReleaseSemaphore();
            }
        }

        private async Task<bool> AnswerSynchronised(SIPServerUserAgent uas, IMediaSession mediaSession, string[] customHeaders, IPAddress publicIpAddress)
        {
            if (m_sipDialogue != null && !IsReplacingCurrentDialog(uas.ClientTransaction.TransactionRequest))
            {
                // Answering would replace the existing established call orphaning it.
                logger.LogWarning("The incoming call could not be answered as this user agent already has a call in place on dialog {DialogCallID}.", m_sipDialogue.CallId);

                if (!uas.IsUASAnswered)
                {
                    // The user agent server will already have been rejected if it was created by AcceptCall.
                    uas.Reject(SIPResponseStatusCodesEnum.BusyHere, BUSY_REASON_PHRASE);
                }

                return false;
            }
            else if (uas.IsCancelled)
            {
                logger.LogDebug("The incoming call has been cancelled.");
                mediaSession?.Close("call cancelled");
                return false;
            }
            else
            {
                m_cts = new CancellationTokenSource();
                var sipRequest = uas.ClientTransaction.TransactionRequest;

                MediaSession = mediaSession;
                MediaSession.OnRtpEvent += OnRemoteRtpEvent;
                MediaSession.OnTimeout += MediaSessionTimedOut;
                MediaSession.OnRtpClosed += (reason) =>
                {
                    if (MediaSession?.IsClosed == false)
                    {
                        logger.LogWarning("RTP channel was closed with reason {CloseReason}.", reason);
                    }
                };

                SDP localSdp = null;

                // Without an offer in the INVITE ours goes in the 2xx, and the ACK carries the answer
                // (RFC 3261 section 13.2.1).
                bool isOfferInOurResponse = string.IsNullOrEmpty(sipRequest.Body);

                if (!isOfferInOurResponse)
                {
                    // The SDP offer was included in the INVITE request.
                    var setRemoteResult = SetRemoteSdp(SdpType.offer, sipRequest.Body);

                    if (setRemoteResult != SetDescriptionResultEnum.OK)
                    {
                        logger.LogWarning("Error setting remote description from INVITE {SetRemoteResult}.", setRemoteResult);
                        uas.Reject(SIPResponseStatusCodesEnum.NotAcceptableHere, null,
                            new[] { $"{SIPHeaders.SIP_HEADER_WARNING}: {GetOfferWarning(sipRequest, setRemoteResult)}" });
                        MediaSession.Close("sdp offer not acceptable");
                        Hangup();

                        return false;
                    }
                    else
                    {
                        localSdp = MediaSession.CreateAnswer(publicIpAddress);
                    }
                }
                else
                {
                    // No SDP offer was included in the INVITE request need to wait for the ACK.
                    //var sdpAnnounceAddress = MediaSession.RtpBindAddress ?? NetServices.GetLocalAddressForRemote(sipRequest.RemoteSIPEndPoint.GetIPEndPoint().Address);
                    //var sdpOffer = MediaSession.CreateOffer(sdpAnnounceAddress);
                    localSdp = MediaSession.CreateOffer();
                }

                var localSdpType = isOfferInOurResponse ? SdpType.offer : SdpType.answer;
                var setLocalResult = localSdp != null ? MediaSession.SetLocalDescription(localSdpType, localSdp) : SetDescriptionResultEnum.Error;

                if (setLocalResult != SetDescriptionResultEnum.OK)
                {
                    logger.LogWarning("Our {SdpType} for the INVITE couldn't be set, {SetLocalResult}.", localSdpType, setLocalResult);
                    uas.Reject(SIPResponseStatusCodesEnum.InternalServerError, null);
                    MediaSession.Close("local sdp not set");
                    Hangup();

                    return false;
                }

                string sdp = localSdp.ToString();

                m_uas = uas;

                // In cases where the initial INVITE did not contain an SDP offer the action sequence is:
                // - INVITE with no SDP offer received,
                // - Reply with OK and an SDP offer,
                // - Wait for ACK with SDP answer.
                TaskCompletionSource<SIPDialogue> dialogueCreatedTcs = new TaskCompletionSource<SIPDialogue>(TaskCreationOptions.RunContinuationsAsynchronously);
                m_uas.OnDialogueCreated += (dialogue) => dialogueCreatedTcs.TrySetResult(dialogue);

                m_uas.AllowedMethods = SIPSessionModifier.ALLOWED_METHODS;
                m_uas.Answer(m_sdpContentType, sdp, null, SIPDialogueTransferModesEnum.Default, customHeaders);

                await Task.WhenAny(dialogueCreatedTcs.Task, Task.Delay(WAIT_DIALOG_TIMEOUT)).ConfigureAwait(false);

                if (m_uas?.SIPDialogue != null)
                {
                    m_sipDialogue = m_uas.SIPDialogue;

                    if (isOfferInOurResponse)
                    {
                        // The offer was in our 2xx, so the SDP in the ACK is the answer.
                        SetDescriptionResultEnum setRemoteResult;

                        try
                        {
                            setRemoteResult = SetRemoteSdp(SdpType.answer, m_sipDialogue.RemoteSDP);
                        }
                        catch
                        {
                            // The media session threw on the SDP from the ACK request. The exception goes to the
                            // application, from Answer, and the call is hungup as for an SDP that can't be used.
                            EndUnconfirmedCall("remote description could not be set");
                            throw;
                        }

                        if (setRemoteResult != SetDescriptionResultEnum.OK)
                        {
                            // Failed to set the remote SDP from the ACK request. Only option is to hangup.
                            logger.LogWarning("Error setting remote description from ACK {SetRemoteResult}.", setRemoteResult);
                            EndUnconfirmedCall(setRemoteResult.ToString());

                            return false;
                        }
                        else
                        {
                            // SDP from the ACK request was accepted. Start the RTP session.
                            m_sipDialogue.DialogueState = SIPDialogueStateEnum.Confirmed;
                            await MediaSession.Start().ConfigureAwait(false);

                            return true;
                        }
                    }
                    else
                    {
                        m_sipDialogue.DialogueState = SIPDialogueStateEnum.Confirmed;
                        await MediaSession.Start().ConfigureAwait(false);

                        return true;
                    }
                }
                else
                {
                    logger.LogWarning("The attempt to answer a call failed as the dialog was not created. The likely cause is the ACK not being received in time.");

                    MediaSession.Close("dialog creation failed");
                    Hangup();

                    return false;
                }
            }

            // Ends a call that was answered but whose dialog was never confirmed. Hangup() does nothing for one of
            // those, so it would send no BYE and leave the dialog as this user agent's call, turning away every call
            // after it as busy. Nor can it be called here: CallEnded waits on the semaphore Answer holds.
            void EndUnconfirmedCall(string reason)
            {
                try
                {
                    MediaSession.Close(reason);
                }
                catch (Exception closeExcp)
                {
                    logger.LogWarning(closeExcp, "Exception closing the media session of a call that couldn't be set up. {ErrorMessage}", closeExcp.Message);
                }

                m_uas.Hangup(false);
                m_uas = null;
                m_sipDialogue = null;
            }
        }

        /// <summary>
        /// Initiates a blind transfer by asking the remote call party to call the specified destination.
        /// If the transfer is accepted the current call will be hungup. From RFC5589's perspective this is
        /// this user agent acting as the Transferor and is straightforward and no risk.
        /// </summary>
        /// <param name="destination">The URI to transfer the call to.</param>
        /// <param name="timeout">Timeout for the transfer request to get accepted.</param>
        /// <param name="ct">Cancellation token. Can be set to cancel the transfer prior to it being
        /// accepted or timing out.</param>
        /// <param name="customHeaders">Optional. Custom SIP-Headers that will be set in the REFER request sent 
        /// to the remote party.</param>
        /// <param name="username">Optional. Used if proxy authentication required.</param>
        /// <param name="password">Optional. Used if proxy authentication required.</param>
        /// <returns>True if the transfer was accepted by the Transferee or false if not.</returns>
        public Task<bool> BlindTransfer(SIPURI destination, TimeSpan timeout, CancellationToken ct, string[] customHeaders = null, string username = null, string password = null)
        {
            if (m_sipDialogue == null)
            {
                logger.LogWarning("Blind transfer was called on the SIPUserAgent when no dialogue was available.");
                return Task.FromResult(false);
            }
            else
            {
                var referRequest = GetReferRequest(destination, customHeaders);
                return Transfer(referRequest, timeout, ct, username, password);
            }
        }

        /// <summary>
        /// Initiates an attended transfer by asking the remote call party to call the specified destination.
        /// If the transfer is accepted the current call will be hungup. From RFC5589's perspective this is this
        /// user agent acting as the Transferor. That role is simple and no risk and is essentially
        /// asking the Transferee to call a new destination.
        ///
        /// Note that this user agent only manages a single simultaneous call. If it wants to request an attended
        /// transfer the calling application is responsible for supplying a second dialogue (the consulted call).
        /// This user agent will put the details of that dialogue in the transfer (REFER) request but it is not
        /// responsible for establishing or managing that call leg. Typically a second user agent instance is used
        /// to establish the consulted call leg and then the application can use it with the first user agent to
        /// attempt the attended transfer.
        /// </summary>
        /// <param name="target">The dialog that will be replaced on the transfer target call party.</param>
        /// <param name="timeout">Timeout for the transfer request to get accepted.</param>
        /// <param name="ct">Cancellation token. Can be set to cancel the transfer prior to it being
        /// accepted or timing out.</param>
        /// <param name="customHeaders">Optional. Custom SIP-Headers that will be set in the REFER request sent 
        /// to the remote party.</param>
        /// <param name="username">Optional. Used if proxy authentication required.</param>
        /// <param name="password">Optional. Used if proxy authentication required.</param>
        /// <returns>True if the transfer was accepted by the Transferee or false if not.</returns>
        public Task<bool> AttendedTransfer(SIPDialogue target, TimeSpan timeout, CancellationToken ct, string[] customHeaders = null, string username = null, string password = null)
        {
            if (m_sipDialogue == null || target == null)
            {
                logger.LogWarning("Attended transfer was called on the SIPUserAgent when no dialogue was available.");
                return Task.FromResult(false);
            }
            else
            {
                var referRequest = GetReferRequest(target, customHeaders);
                return Transfer(referRequest, timeout, ct, username, password);
            }
        }

        /// <summary>
        /// Requests the RTP session to transmit a DTMF tone using an RTP event.
        /// </summary>
        /// <param name="tone">The DTMF tone to transmit.</param>
        public Task SendDtmf(byte tone)
        {
            return MediaSession.SendDtmf(tone, m_cts.Token);
        }

        /// <summary>
        /// Send a re-INVITE request to put the remote call party on hold. It's sent as <see cref="SendReInvite"/>'s is.
        /// </summary>
        public void PutOnHold()
        {
            IsOnLocalHold = true;

            // The action we take to put a call on hold is to switch the media status
            // to send only and change the audio input from a capture device to on hold
            // music.
            ApplyHoldAndReinvite();
        }

        /// <summary>
        /// Send a re-INVITE request to take the remote call party off hold. It's sent as <see cref="SendReInvite"/>'s is.
        /// </summary>
        public void TakeOffHold()
        {
            IsOnLocalHold = false;
            ApplyHoldAndReinvite();
        }

        /// <summary>
        /// Send a re-INVITE request to add video media stream. It's sent as <see cref="SendReInvite"/>'s is.
        /// </summary>
        public void AddVideo()
        {
            // Make sure video has been set-up before sending re-INVITE.
            if (MediaSession.HasVideo)
            {
                MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.video, GetStreamStatusForOnHoldState());
                _sessionModifier.SendReInvite();
            }
        }

        public void RemoveVideo()
        {
            MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.video, MediaStreamStatusEnum.RecvOnly);
            _sessionModifier.SendReInvite();
        }

        /// <summary>
        /// Send a re-INVITE request to add text media stream. It's sent as <see cref="SendReInvite"/>'s is.
        /// </summary>
        public void AddText()
        {
            // Make sure text has been set-up before sending re-INVITE.
            if (MediaSession.HasText)
            {
                MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.text, GetStreamStatusForOnHoldState());
                _sessionModifier.SendReInvite();
            }
        }

        public void RemoveText()
        {
            MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.text, MediaStreamStatusEnum.RecvOnly);
            _sessionModifier.SendReInvite();
        }

        /// <summary>
        /// Sends a re-INVITE that offers the media session as it is now, with nothing else changed: after
        /// <see cref="RTCPeerConnection.restartIce"/>, whose new ICE credentials and candidates the offer
        /// carries, or after a change of network (<see cref="SIPTransport.NetworkChanged"/>), so the far
        /// end learns the address the call's media now comes from. Its Contact is the address it's sent
        /// from, so the far end sends the call's requests there from then on (a target refresh, RFC 3261
        /// section 12.2). The answer is applied as any re-INVITE's is.
        ///
        /// While another change to the session is in progress, started by either end, the re-INVITE waits until
        /// that's done (section 14.1). Its offer is made when it's sent, so one re-INVITE has every change made
        /// to the media session in the meantime.
        ///
        /// If the far end turns it down the call goes on as it was, unless its response is that it doesn't have
        /// the call (481) or that the request timed out (408). Either of those ends the call, as does no response
        /// at all. One that crosses a request from the far end (491) is tried once more after a few seconds.
        /// </summary>
        /// <returns>True if the re-INVITE was sent, or will be when the change in progress is done. False if
        /// there's no call to send it on, or no offer could be made or set.</returns>
        public bool SendReInvite()
        {
            return _sessionModifier.SendReInvite();
        }

        /// <summary>
        /// Sends a re-INVITE without an offer, which asks the far end to make one: its 2xx has the offer and our
        /// answer goes in the ACK (RFC 3261 sections 13.2.1 and 14). The offer is handled as one in a re-INVITE from
        /// the far end is, <see cref="OnRemoteMediaStreamAdded"/> and the hold events included.
        ///
        /// The 2xx always gets an ACK. If it has no offer, or one we can't take, the call is hungup straight after
        /// it (section 13.2.2.4). If the far end turns the re-INVITE down the call goes on as it was, unless its
        /// response is that it doesn't have the call (481) or the request timed out, which end it (section 14.1).
        /// One that crosses a request from the far end (491) is tried once more after a few seconds.
        /// </summary>
        /// <returns>True if the re-INVITE was sent. False if there's no call to send it on, or another change to
        /// the session is still in progress.</returns>
        public bool SendReInviteWithoutOffer() => _sessionModifier.SendReInviteWithoutOffer();

        /// <summary>
        /// Sends an UPDATE that offers the media session as it is now (RFC 3311), for the same changes
        /// <see cref="SendReInvite"/> is for: set them on the media session first. The far end has to answer an
        /// UPDATE at once, without asking its user, so for a change its user may have to agree to a re-INVITE is
        /// the one to use (section 5.1). The answer is applied as a re-INVITE's is.
        ///
        /// If the far end turns it down the call goes on as it was, unless its response is that it doesn't have the
        /// call (481), which ends it, as does no response from a far end that said it takes UPDATEs (section 5.3).
        /// One that crosses an offer from the far end (491) is tried once more after a few seconds, with the media
        /// session's offer at that time.
        /// </summary>
        /// <returns>True if the UPDATE was sent. False if there's no call to send it on, the far end's Allow header
        /// says it doesn't take them, another change to the session is still in progress, or no offer could be made
        /// or set.</returns>
        public bool SendUpdate() => _sessionModifier.SendUpdate();

        /// <summary>
        /// Updates the stream status of the RTP session and sends the re-INVITE request.
        /// </summary>
        /// <remarks>
        /// Every stream with a local track gets the direction, including one both ends left inactive (each
        /// holding the call, or a hold the far end answered inactive): taking the hold off has to offer it
        /// again. The media session doesn't send on it before the far end's answer allows.
        /// </remarks>
        private void ApplyHoldAndReinvite()
        {
            var streamStatus = GetStreamStatusForOnHoldState();

            MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, streamStatus);
            MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.video, streamStatus);
            MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.text, streamStatus);

            _sessionModifier.SendReInvite();
        }

        /// <summary>
        /// Processes a transfer by sending to the remote party once the REFER request has been constructed.
        /// </summary>
        /// <param name="referRequest">The REFER request for the transfer.</param>
        /// <param name="timeout">Timeout for the transfer request to get accepted.</param>
        /// <param name="ct">Cancellation token. Can be set to cancel the transfer prior to it being
        /// accepted or timing out.</param>
        /// <param name="username">Optional. Used if proxy authentication required.</param>
        /// <param name="password">Optional. Used if proxy authentication required.</param>
        /// <returns>True if the transfer was accepted by the Transferee or false if not.</returns>
        private async Task<bool> Transfer(SIPRequest referRequest, TimeSpan timeout, CancellationToken ct, string username = null, string password = null)
        {
            if (m_sipDialogue == null)
            {
                logger.LogWarning("Transfer was called on the SIPUserAgent when no dialogue was available.");
                return false;
            }
            else
            {
                TaskCompletionSource<bool> transferAccepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                SIPNonInviteTransaction referTx = new SIPNonInviteTransaction(m_transport, referRequest, m_outboundProxy);

                SIPTransactionResponseReceivedDelegate referTxStatusHandler = (localSIPEndPoint, remoteEndPoint, sipTransaction, sipResponse) =>
                {
                    if (sipResponse.Header.CSeqMethod == SIPMethodsEnum.REFER && sipResponse.Status == SIPResponseStatusCodesEnum.Accepted)
                    {
                        logger.LogInformation("Call transfer was accepted by remote server.");
                        transferAccepted.TrySetResult(true);
                    }
                    else if (sipResponse.Header.CSeqMethod == SIPMethodsEnum.REFER && username != null && password != null &&
                        (sipResponse.Status == SIPResponseStatusCodesEnum.ProxyAuthenticationRequired ||
                        sipResponse.Status == SIPResponseStatusCodesEnum.Unauthorised))
                    {
                        var newRequest = referRequest.DuplicateAndAuthenticate(sipResponse.Header.AuthenticationHeaders, username, password);
                        referTx = new SIPNonInviteTransaction(m_transport, newRequest, m_outboundProxy);
                        SIPTransactionResponseReceivedDelegate referTxStatusHandlerAuthRequest = (localSIPEndPointAuthRequest, remoteEndPointAuthRequest, sipTransactionAuthRequest, sipResponseAuthRequest) =>
                        {
                            if (sipResponseAuthRequest.Header.CSeqMethod == SIPMethodsEnum.REFER && sipResponseAuthRequest.Status == SIPResponseStatusCodesEnum.Accepted)
                            {
                                logger.LogInformation("Call transfer was accepted by remote server.");
                                transferAccepted.TrySetResult(true);
                            }
                            else
                            {
                                transferAccepted.TrySetResult(false);
                            }

                            return Task.FromResult(SocketError.Success);
                        };
                        referTx.NonInviteTransactionFinalResponseReceived += referTxStatusHandlerAuthRequest;
                        referTx.SendRequest();
                    }
                    else
                    {
                        transferAccepted.TrySetResult(false);
                    }

                    return Task.FromResult(SocketError.Success);
                };

                referTx.NonInviteTransactionFinalResponseReceived += referTxStatusHandler;
                referTx.SendRequest();

                await Task.WhenAny(transferAccepted.Task, Task.Delay((int)timeout.TotalMilliseconds, ct)).ConfigureAwait(false);

                referTx.NonInviteTransactionFinalResponseReceived -= referTxStatusHandler;

                if (transferAccepted.Task.IsCompleted)
                {
                    return transferAccepted.Task.Result;
                }
                else
                {
                    logger.LogWarning("Call transfer request timed out after {TimeoutMilliseconds}ms.", timeout.TotalMilliseconds);
                    return false;
                }
            }
        }

        /// <summary>
        /// Handler for when an in dialog request is received on an established call.
        /// Typical types of request will be re-INVITES for things like putting a call on or
        /// off hold and REFER requests for transfers. Some in dialog request types, such 
        /// as re-INVITES have specific events so they can be bubbled up to the 
        /// application to deal with.
        /// </summary>
        /// <param name="sipRequest">The in dialog request received.</param>
        private async Task DialogRequestReceivedAsync(SIPRequest sipRequest)
        {
            if (sipRequest.Method == SIPMethodsEnum.BYE)
            {
                logger.LogInformation("Remote call party hungup {StatusLine}.", sipRequest.StatusLine);

                // Read once: a transfer's target answering replaces it on another thread.
                var dialogue = m_sipDialogue;
                if (dialogue != null && dialogue.CallId == sipRequest.Header.CallId)
                {
                    dialogue.DialogueState = SIPDialogueStateEnum.Terminated;
                }

                SIPNonInviteTransaction byeTx = new SIPNonInviteTransaction(m_transport, sipRequest, null);
                byeTx.SendResponse(SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ok, null));

                CallEnded(sipRequest.Header.CallId, isRemoteHangup: true);
            }
            else if (sipRequest.Method == SIPMethodsEnum.INVITE)
            {
                logger.LogDebug("Re-INVITE request received {StatusLine}.", sipRequest.StatusLine);

                UASInviteTransaction reInviteTransaction = new UASInviteTransaction(m_transport, sipRequest, m_outboundProxy);

                try
                {
                    await _sessionModifier.ReInviteReceivedAsync(reInviteTransaction).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "MediaSession can't process the re-INVITE request.");

                    if (OnReinviteRequest == null)
                    {
                        // The application isn't prepared to accept re-INVITE requests and we can't work out what it was for.
                        // A 500 fails the re-INVITE and nothing else: the call carries on (RFC 3261 section 14.1).
                        SIPResponse errorResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.InternalServerError, null);
                        reInviteTransaction.SendFinalResponse(errorResponse);
                        RaiseSessionChangeException(m_sipDialogue, ex);
                    }
                    else
                    {
                        // The application is going to handle the re-INVITE request. We'll send a Trying response as a precursor.
                        SIPResponse tryingResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Trying, null);
                        await reInviteTransaction.SendProvisionalResponse(tryingResponse).ConfigureAwait(false);
                        RaiseSessionChangeException(m_sipDialogue, ex);
                        OnReinviteRequest?.Invoke(reInviteTransaction);
                    }
                }
            }
            else if (sipRequest.Method == SIPMethodsEnum.UPDATE)
            {
                logger.LogDebug("UPDATE request received {StatusLine}.", sipRequest.StatusLine);
                await _sessionModifier.UpdateReceivedAsync(sipRequest).ConfigureAwait(false);
            }
            else if (sipRequest.Method == SIPMethodsEnum.OPTIONS)
            {
                //Log_External(new SIPMonitorConsoleEvent(SIPMonitorServerTypesEnum.AppServer, SIPMonitorEventTypesEnum.DialPlan, "OPTIONS request for established dialogue " + dialogue.DialogueName + ".", dialogue.Owner));
                SIPResponse okResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ok, null);
                okResponse.Body = m_sipDialogue.RemoteSDP;
                okResponse.Header.ContentLength = okResponse.Body.Length;
                okResponse.Header.ContentType = m_sdpContentType;
                okResponse.Header.Allow = SIPSessionModifier.ALLOWED_METHODS;
                await SendResponseAsync(okResponse).ConfigureAwait(false);
            }
            else if (sipRequest.Method == SIPMethodsEnum.MESSAGE)
            {
                //Log_External(new SIPMonitorConsoleEvent(SIPMonitorServerTypesEnum.AppServer, SIPMonitorEventTypesEnum.DialPlan, "MESSAGE for call " + sipRequest.URI.ToString() + ": " + sipRequest.Body + ".", dialogue.Owner));
                SIPResponse okResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ok, null);
                await m_transport.SendResponseAsync(okResponse).ConfigureAwait(false);
            }
            else if (sipRequest.Method == SIPMethodsEnum.REFER)
            {
                ProcessTransferRequest(sipRequest);
            }
            else if (sipRequest.Method == SIPMethodsEnum.NOTIFY)
            {
                SIPResponse okResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Ok, null);
                await SendResponseAsync(okResponse).ConfigureAwait(false);

                if (sipRequest.Body?.Length > 0 && sipRequest.Header.ContentType?.Contains(m_sipReferContentType) == true)
                {
                    OnTransferNotify?.Invoke(sipRequest.Body);
                }
            }
            else if (m_isTransportExclusive)
            {
                SIPResponse notSupportedResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.NotImplemented, null);
                await m_transport.SendResponseAsync(notSupportedResponse).ConfigureAwait(false);
            }
        }

        internal void RaiseSessionChangeException(SIPDialogue dialogue, Exception excp) => SessionChangeException?.Invoke(dialogue, excp);

        internal void HandleStreamChange(SDPMediaTypesEnum type, SDP offer, ref bool streamAdded)
        {
            static bool IsTwoWayStream(SDPMediaAnnouncement m, SDPMediaTypesEnum type) =>
                m.Media == type && m.MediaStreamStatus == MediaStreamStatusEnum.SendRecv && m.Port != 0;

            bool mediaSessionHasStream = MediaSession.RemoteDescription.Media.Any(m => IsTwoWayStream(m, type));
            bool offerHasStream = offer.Media.Any(m => IsTwoWayStream(m, type));

            if (offerHasStream && !mediaSessionHasStream)
            {
                logger.LogDebug("Re-INVITE remote party added {Type} stream.", type);
                if (OnRemoteMediaStreamAdded?.Invoke(type) ?? false)
                {
                    streamAdded = true;
                }
            }
            else if (!offerHasStream && mediaSessionHasStream)
            {
                logger.LogDebug("Re-INVITE remote party removed {Type} stream.", type);
                OnRemoteMediaStreamRemoved?.Invoke(type);
            }
        }

        /// <summary>
        /// Processes transfer (REFER) requests from the remote call party. From RFC5589's perspective this is
        /// this user agent acting as the Transferee. This is the most involved of the 3 roles and involves the
        /// most risk as this user agent is being requested to call a new destination.
        /// </summary>
        private void ProcessTransferRequest(SIPRequest referRequest)
        {
            // We use a reliable response to make sure that duplicate REFER requests are ignored.
            SIPNonInviteTransaction referResponseTx = new SIPNonInviteTransaction(m_transport, referRequest, m_outboundProxy);

            if (referRequest.Header.ReferTo.IsNullOrBlank())
            {
                // A REFER request must have a Refer-To header.
                logger.LogWarning("A REFER request was received from {RemoteSIPEndPoint} without a Refer-To header.", referRequest.RemoteSIPEndPoint);
                SIPResponse invalidResponse = SIPResponse.GetResponse(referRequest, SIPResponseStatusCodesEnum.BadRequest, "Missing mandatory Refer-To header");
                referResponseTx.SendResponse(invalidResponse);
            }
            else if (m_sipDialogue == null || m_sipDialogue.DialogueState != SIPDialogueStateEnum.Confirmed)
            {
                // Can't replace out existing dialog if we don't have a current one.
                logger.LogWarning("A REFER request was received from {RemoteSIPEndPoint} when there was no dialog or the dialog was not in a ready state.", referRequest.RemoteSIPEndPoint);
                SIPResponse noDialogResponse = SIPResponse.GetResponse(referRequest, SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist, null);
                referResponseTx.SendResponse(noDialogResponse);
            }
            else
            {
                // Check that the REFER destination is valid.
                var referToUserField = SIPUserField.ParseSIPUserField(referRequest.Header.ReferTo);
                string referredBy = referRequest.Header.ReferredBy;
                SIPReplacesParameter replaces = null;

                // Attended transfers will specify a dialog that is being replaced on the transfer Target. Blind transfers do not include a Replaces header.
                if (referToUserField.URI.Headers.Has(SIPHeaderAncillary.SIP_REFER_REPLACES))
                {
                    string replacesStr = referToUserField.URI.Headers.Get(SIPHeaderAncillary.SIP_REFER_REPLACES);
                    replaces = SIPReplacesParameter.Parse(replacesStr);
                }

                logger.LogDebug("{TransferType} transfer request received, referred by {ReferredBy}, refer to {ReferToUserField}.",
                    replaces != null ? "Attended" : "Blind", referredBy, referToUserField);

                // The calling application that owns this user agent MUST decide whether to accept a transfer request or not. The default is to REJECT.
                // An application handler takes precedence. Without a handler the dialog's transfer mode decides and it must explicitly permit transfers.
                bool acceptTransfer = false;

                if (OnTransferRequested != null)
                {
                    acceptTransfer = OnTransferRequested(referToUserField, referredBy);
                }
                else if(m_sipDialogue.TransferMode is SIPDialogueTransferModesEnum.Allowed)
                {
                    // Transfers were flagged as explicitly accepted when the initial call was placed.
                    acceptTransfer = true;
                }
#pragma warning disable CS0618 // Type or member is obsolete
                else if (replaces == null && m_sipDialogue.TransferMode is SIPDialogueTransferModesEnum.BlindPlaceCall)
                {
                    // This is a blind transfer and they were flagged as explicitly acceptable on the initial call. This
                    // is a legacy mode. Blind transfers should not be considered more or less secure than attended transfers.
                    // This condition is to support the legacy SIPDialogueTransferModesEnum.BlindPlaceCall option.
                    acceptTransfer = true;
                }
#pragma warning restore CS0618 // Type or member is obsolete

                if (!acceptTransfer)
                {
                    logger.LogDebug("Transfer request was rejected by the application, or no {EventName} handler was set and the dialog's transfer mode is {TransferMode}.",
                        nameof(OnTransferRequested), m_sipDialogue.TransferMode);

                    SIPResponse rejectXferResponse = SIPResponse.GetResponse(referRequest, SIPResponseStatusCodesEnum.Decline, null);
                    referResponseTx.SendResponse(rejectXferResponse);
                }
                else
                {
                    var dialogue = m_sipDialogue;
                    var confirm = OnTransferConfirmAsync;
                    PendingTransfer transfer = null;

                    if (confirm == null)
                    {
                        // Before the 202, as the transferor can hang up as soon as it has it.
                        transfer = BeginTransfer(dialogue);

                        if (transfer == null)
                        {
                            logger.LogWarning("The transfer to {ReferToUserField} could not be started, the call has ended or is already being transferred.", referToUserField);
                            var status = _pendingTransfer != null ? SIPResponseStatusCodesEnum.RequestPending : SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist;
                            referResponseTx.SendResponse(SIPResponse.GetResponse(referRequest, status, null));
                            return;
                        }
                    }

                    // All checks have passed so go ahead and accept the transfer.
                    SIPResponse acceptXferResponse = SIPResponse.GetResponse(referRequest, SIPResponseStatusCodesEnum.Accepted, null);
                    referResponseTx.SendResponse(acceptXferResponse);

                    if (confirm == null)
                    {
                        StartTransferCall(referRequest, referToUserField, replaces, transfer);
                    }
                    else
                    {
                        // The application confirms the transfer, in its own time, before anything is done.
                        _ = Task.Run(async () =>
                        {
                            bool goAhead = false;

                            try
                            {
                                goAhead = await confirm(referToUserField, referredBy).ConfigureAwait(false);
                            }
                            catch (Exception excp)
                            {
                                logger.LogError(excp, "Exception from the {EventName} handler, dropping the transfer. {ErrorMessage}", nameof(OnTransferConfirmAsync), excp.Message);
                            }

                            if (!goAhead)
                            {
                                logger.LogDebug("Transfer to {ReferToUserField} was not confirmed by the application, dropped.", referToUserField);
                            }
                            else if (BeginTransfer(dialogue) is { } confirmed)
                            {
                                StartTransferCall(referRequest, referToUserField, replaces, confirmed);
                            }
                            else
                            {
                                logger.LogWarning("The call ended, or another transfer of it started, before the transfer to {ReferToUserField} was confirmed, dropped.", referToUserField);
                            }
                        });
                    }
                }
            }
        }

        /// <summary>
        /// Starts a transfer of the current call. From here until the transfer is done a BYE from the transferor
        /// doesn't end the call, whose media the call to the target takes over.
        /// </summary>
        /// <param name="dialogue">The dialog the transfer request was received on.</param>
        /// <returns>The transfer, or null if the call has ended or is already being transferred.</returns>
        private PendingTransfer BeginTransfer(SIPDialogue dialogue)
        {
            try
            {
                m_semaphoreSlim.Wait();

                if (dialogue == null || m_sipDialogue != dialogue || dialogue.DialogueState != SIPDialogueStateEnum.Confirmed ||
                    MediaSession == null || _pendingTransfer != null)
                {
                    return null;
                }

                // While we process the transfer request we flag the original call so that any subsequent re-INVITE
                // requests or response (most likely relating to on/off hold) don't get applied to the media session.
                _oldCallID = dialogue.CallId;

                return _pendingTransfer = new PendingTransfer(dialogue, MediaSession, m_uac, m_callDescriptor);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            finally
            {
                TryReleaseSemaphore();
            }
        }

        /// <summary>
        /// Carries out an accepted transfer request: the remote party is put on hold and the transfer
        /// destination called. If that call is answered the original call is hung up, if not the remote
        /// party is taken off hold.
        /// </summary>
        private void StartTransferCall(SIPRequest referRequest, SIPUserField referToUserField, SIPReplacesParameter replaces, PendingTransfer transfer)
        {
            // To keep the remote party that requested the transfer up to date with the status and outcome of the REFER request
            // we need to create a subscription and send NOTIFY requests.

            // The norefersub supported header means am event subscription is not expected.
            // TODO: Add support for the event subscription for cases where norefersub is not applicable.
            // Need to create an implicit subscription to keep the remote party that requested the transfer up to date with the 
            // status and outcome of the REFER request
            _ = Task.Run(async () =>
            {
                bool answered = false;
                SIPRequest byeRequest = null;

                try
                {
                    if (!IsOnRemoteHold && !transfer.IsTransferorGone)
                    {
                        // Put the remote party (who has just requested we call a new destination) on hold while we
                        // attempt a call to the referred destination.
                        PutOnHold();
                    }

                    if (transfer.MediaSession.HasAudio)
                    {
                        transfer.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
                    }

                    if (transfer.MediaSession.HasVideo)
                    {
                        transfer.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.video, MediaStreamStatusEnum.SendRecv);
                    }

                    if (transfer.MediaSession.HasText)
                    {
                        transfer.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.text, MediaStreamStatusEnum.SendRecv);
                    }

                    SIPURI referToUri = referToUserField.URI;

                    logger.LogDebug("Calling transfer destination URI {ReferToUri}.", referToUri.ToParameterlessString());

                    // Get the BYE request for the original dialog so it can be sent if answering the transfer call succeeds.
                    byeRequest = transfer.Dialogue.GetInDialogRequest(SIPMethodsEnum.BYE);

                    List<string> customHeaders = null;

                    // Attended transfers will specify a dialog that is being replaced on the transfer Target.
                    // Blind transfers do not include a Replaces header.
                    if (replaces != null)
                    {
                        customHeaders = new List<string>
                        {
                            $"{SIPHeaders.SIP_HEADER_REPLACES}: {replaces.CallID};to-tag={replaces.ToTag};from-tag={replaces.FromTag}"
                        };
                    }

                    SIPCallDescriptor callDescriptor = new SIPCallDescriptor(
                       SIPConstants.SIP_DEFAULT_USERNAME,
                       null,
                       referToUri.ToParameterlessString(),
                       SIPConstants.SIP_DEFAULT_FROMURI,
                       referToUri.ToParameterlessString(),
                       null,
                       customHeaders,
                       null,
                       SIPCallDirection.Out,
                       SDP.SDP_MIME_CONTENTTYPE,
                       null,
                       null);

                    OnTransferCallDescriptorCreated?.Invoke(callDescriptor, referRequest);

                    // The call to the transfer destination is allowed to replace the established call. If it
                    // succeeds the call being replaced is hungup with the BYE request captured above. If it
                    // fails the established call goes on (see CallEndedSynchronised).
                    if (_pendingTransfer == transfer)
                    {
                        answered = await Call(callDescriptor, transfer.MediaSession, 0, true).ConfigureAwait(false);
                    }
                    else
                    {
                        logger.LogDebug("The call was hungup before the transfer destination was called.");
                    }

                    logger.LogDebug("Result of calling transfer destination {TransferResult}.", answered);
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception processing transfer request. {ErrorMessage}", excp.Message);
                }

                try
                {
                    if (answered)
                    {
                        TransferAnswered(transfer, referToUserField, byeRequest);
                    }
                    else
                    {
                        TransferFailed(transfer, referToUserField);
                    }
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception completing a transfer. {ErrorMessage}", excp.Message);
                }
            });
        }

        /// <summary>
        /// The transfer's target answered: its call has replaced the original one, which is hungup unless the
        /// transferor already has.
        /// </summary>
        private void TransferAnswered(PendingTransfer transfer, SIPUserField referToUserField, SIPRequest byeRequest)
        {
            EndTransfer(transfer);

            OnTransferToTargetSuccessful?.Invoke(referToUserField);

            if (!transfer.IsTransferorGone)
            {
                logger.LogDebug("Transfer succeeded, hanging up original call.");

                SIPNonInviteTransaction byeTransaction = new SIPNonInviteTransaction(m_transport, byeRequest, m_outboundProxy);
                byeTransaction.SendRequest();
            }
        }

        /// <summary>
        /// The transfer's target wasn't reached or didn't take the call. The original call goes on, unless the
        /// transferor has hungup in the meantime, in which case it ends now.
        /// </summary>
        private void TransferFailed(PendingTransfer transfer, SIPUserField referToUserField)
        {
            // False if we hungup the original call before the target was called.
            bool wasPending = EndTransfer(transfer);
            bool isOriginalCurrent = m_sipDialogue == transfer.Dialogue;

            try
            {
                OnTransferToTargetFailed?.Invoke(referToUserField);
            }
            finally
            {
                if (wasPending && transfer.IsTransferorGone)
                {
                    CallEnded(transfer.Dialogue.CallId);
                }
                else if (wasPending && isOriginalCurrent)
                {
                    // Unless the application has just hung it up.
                    if (m_sipDialogue == transfer.Dialogue)
                    {
                        TakeOffHold();
                    }
                }
                else if (wasPending)
                {
                    // The target answered, but then its call could not be set up and was ended, and the media
                    // with it: there's nothing for the original call to go on with.
                    transfer.Dialogue.Hangup(m_transport, m_outboundProxy);
                }
            }
        }

        /// <summary>
        /// Clears the transfer in progress. If the original call is still the current one it's given back its
        /// client user agent and call descriptor, in case the call to the target ended without doing so.
        /// </summary>
        /// <returns>True if the transfer was still in progress, false if hanging up the call had ended it.</returns>
        private bool EndTransfer(PendingTransfer transfer)
        {
            try
            {
                m_semaphoreSlim.Wait();

                if (_pendingTransfer != transfer)
                {
                    return false;
                }

                _pendingTransfer = null;

                if (m_sipDialogue == transfer.Dialogue)
                {
                    _oldCallID = null;

                    if (m_callDescriptor != transfer.CallDescriptor)
                    {
                        _endedUac = m_uac;
                        m_uac = transfer.Uac;
                        m_callDescriptor = transfer.CallDescriptor;
                    }
                }

                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            finally
            {
                TryReleaseSemaphore();
            }
        }

        /// <summary>
        /// This user agent will check incoming SIP requests for any that match its current dialog.
        /// </summary>
        /// <param name="localSIPEndPoint">The local end point the request was received on.</param>
        /// <param name="remoteEndPoint">The remote end point the request came from.</param>
        /// <param name="sipRequest">The SIP request.</param>
        private async Task SIPTransportRequestReceived(SIPEndPoint localSIPEndPoint, SIPEndPoint remoteEndPoint, SIPRequest sipRequest)
        {
            if (m_sipDialogue != null && IsForDialogue(m_sipDialogue, sipRequest))
            {
                try
                {
                    await DialogRequestReceivedAsync(sipRequest).ConfigureAwait(false);
                }
                catch (Exception excp)
                {
                    // There no point bubbling this exception up. The next class up is the transport layer and
                    // it doesn't know what to do if a request can't be dealt with.
                    logger.LogError(excp, "Exception SIPUserAgent.SIPTransportRequestReceived. {ErrorMessage}", excp.Message);
                }
            }
            else if (m_sipDialogue != null && sipRequest.Header.CallId == m_sipDialogue.CallId && sipRequest.Header.To?.ToTag != null)
            {
                // A request within a dialog, it has a To tag (RFC 3261 section 12.2), with the call's Call-ID but
                // other tags, so a different dialog: one a forking proxy set up with another phone that answered the
                // same INVITE, say, whose BYE must not end this call. A user agent that doesn't recreate the dialog
                // answers it with 481 (RFC 3261 section 12.2.2). With an exclusive transport this agent is the only
                // one that could have the dialog. When the transport is shared another agent may have it, two ends
                // of a call in one process for instance, so it's left for that one.
                if (m_isTransportExclusive && !_isClosed)
                {
                    RejectNoDialogueRequest(sipRequest);
                }
                else
                {
                    logger.LogDebug("{Method} request for Call-ID {CallID} ignored, its tags aren't this user agent's dialog's.", sipRequest.Method, sipRequest.Header.CallId);
                }
            }
            else if (m_sipDialogue != null)
            {
                if (sipRequest.Method == SIPMethodsEnum.INVITE && !string.IsNullOrWhiteSpace(sipRequest.Header.Replaces))
                {
                    // This is a special case of receiving an INVITE request that is part of an attended
                    // transfer. Check whether the Replaces header targets this dialog BEFORE creating a
                    // UAS transaction. When multiple SIPUserAgent instances share the same SIPTransport,
                    // each one receives the INVITE. Only the agent whose dialog matches should act on it;
                    // the others must silently ignore it. Rejecting with 400 would race against the
                    // correct agent's acceptance (see #1459). With an exclusive transport there are no
                    // others, so this agent is the one that has to send RFC 3891's 481.
                    if (!IsReplacingCurrentDialog(sipRequest))
                    {
                        if (m_isTransportExclusive && !_isClosed)
                        {
                            RejectUnmatchedReplaces(sipRequest);
                        }
                        else
                        {
                            logger.LogDebug("Attended transfer INVITE ignored, Replaces header {ReplacesHeader} does not match our dialog, Call-ID {DialogCallID}, local tag {LocalTag}, remote tag {RemoteTag}.", sipRequest.Header.Replaces, m_sipDialogue.CallId, m_sipDialogue.LocalTag, m_sipDialogue.RemoteTag);
                        }

                        return;
                    }
                    else if (OnReplaceCallRequested?.Invoke(sipRequest) == false)
                    {
                        logger.LogDebug("Attended transfer INVITE from {RemoteEndPoint} was declined by the application.", remoteEndPoint);

                        var declineTransaction = new UASInviteTransaction(m_transport, sipRequest, m_outboundProxy);
                        declineTransaction.SendFinalResponse(SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.Decline, null));
                    }
                    else
                    {
                        logger.LogDebug("INVITE for attended transfer received, Replaces header {ReplacesHeader} matches our dialog Call-ID {DialogCallID}.", sipRequest.Header.Replaces, m_sipDialogue.CallId);

                        var uas = AcceptCall(sipRequest);

                        logger.LogDebug("Proceeding with attended transfer INVITE received from {RemoteEndPoint}.", remoteEndPoint);

                        await AcceptAttendedTransfer(uas).ConfigureAwait(false);
                    }
                }
            }
            else if (!_isClosed && m_isTransportExclusive && sipRequest.Method == SIPMethodsEnum.INVITE && !string.IsNullOrWhiteSpace(sipRequest.Header.Replaces))
            {
                // An attended transfer INVITE but there's no call for it to replace.
                RejectUnmatchedReplaces(sipRequest);
            }
            else if (!_isClosed && sipRequest.Method == SIPMethodsEnum.INVITE)
            {
                logger.LogInformation("Incoming call request: {LocalSIPEndPoint}<-{RemoteEndPoint}, uri:{URI}.", localSIPEndPoint, remoteEndPoint, sipRequest.URI);

                if (!m_isTransportExclusive)
                {
                    // If there is no handler for an incoming call request it gets ignored. The SIP transport layer can have 
                    // multiple handlers for incoming requests and it's likely a different handler is processing incoming calls.
                    OnIncomingCall?.Invoke(this, sipRequest);
                }
                else
                {
                    if (OnIncomingCall != null)
                    {
                        OnIncomingCall(this, sipRequest);
                    }
                    else
                    {
                        // This user agent has exclusive control of the transport and no incoming call handler was provided.
                        var uas = new UASInviteTransaction(m_transport, sipRequest, m_outboundProxy);
                        var notFoundResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.NotFound, null);
                        uas.SendFinalResponse(notFoundResponse);
                    }
                }
            }
            else if (!_isClosed && m_isTransportExclusive)
            {
                // If the transport is exclusive this is the only user agent listening and if it's not handling the request
                // nothing is.
                var notSupportedResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.MethodNotAllowed, null);
                await m_transport.SendResponseAsync(notSupportedResponse).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Rejects an attended transfer INVITE whose Replaces header matches no dialog with the
        /// 481 Call/Transaction Does Not Exist that RFC 3891 section 3 requires. Only used when this
        /// user agent has exclusive use of the transport. When the transport is shared another agent
        /// may own the dialog, so it's the application, which knows all of its agents, that has to
        /// decide whether nothing matched.
        /// </summary>
        /// <param name="inviteRequest">The INVITE request with the unmatched Replaces header.</param>
        private void RejectUnmatchedReplaces(SIPRequest inviteRequest)
        {
            logger.LogDebug("Attended transfer INVITE rejected, Replaces header {ReplacesHeader} does not match a dialog.", inviteRequest.Header.Replaces);

            var uas = new UASInviteTransaction(m_transport, inviteRequest, m_outboundProxy);
            var noDialogResponse = SIPResponse.GetResponse(inviteRequest, SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist, null);
            uas.SendFinalResponse(noDialogResponse);
        }

        /// <summary>
        /// Checks whether a request is within a dialog: it carries the dialog's Call-ID, the remote
        /// party's tag in its From header and ours in its To header (RFC 3261 section 12.2.2). Tags are
        /// compared exactly, the way the transaction layer matches ACKs and PRACKs.
        /// </summary>
        /// <param name="dialogue">The dialog to match the request against.</param>
        /// <param name="sipRequest">The request to match.</param>
        /// <returns>True if the request is within the dialog.</returns>
        private static bool IsForDialogue(SIPDialogue dialogue, SIPRequest sipRequest) =>
            sipRequest.Header.CallId == dialogue.CallId &&
            sipRequest.Header.From?.FromTag != null &&
            sipRequest.Header.From.FromTag == dialogue.RemoteTag &&
            sipRequest.Header.To?.ToTag != null &&
            sipRequest.Header.To.ToTag == dialogue.LocalTag;

        /// <summary>
        /// Rejects a request within a dialog this user agent doesn't have with 481 Call/Transaction
        /// Does Not Exist, the response RFC 3261 section 12.2.2 gives for a dialog that isn't recreated.
        /// An ACK gets no response, so it's dropped. Only used when this user agent has exclusive use
        /// of the transport.
        /// </summary>
        /// <param name="sipRequest">The request that matched no dialog.</param>
        private void RejectNoDialogueRequest(SIPRequest sipRequest)
        {
            if (sipRequest.Method == SIPMethodsEnum.ACK)
            {
                logger.LogDebug("ACK for Call-ID {CallID} ignored, its tags aren't the dialog's.", sipRequest.Header.CallId);
                return;
            }

            logger.LogDebug("{Method} request for Call-ID {CallID} rejected, its tags aren't the dialog's.", sipRequest.Method, sipRequest.Header.CallId);

            var noDialogResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist, null);

            if (sipRequest.Method == SIPMethodsEnum.INVITE)
            {
                var uas = new UASInviteTransaction(m_transport, sipRequest, m_outboundProxy);
                uas.SendFinalResponse(noDialogResponse);
            }
            else
            {
                var nonInviteTx = new SIPNonInviteTransaction(m_transport, sipRequest, m_outboundProxy);
                nonInviteTx.SendResponse(noDialogResponse);
            }
        }

        /// <summary>
        /// Accepts and attempts to process an INVITE request from a 3rd party that is asking to use their incoming
        /// call request to replace the existing call. From RFC5589's perspective this is this user agent acting as the
        /// Transfer Target. The Transfer Target's operation is relatively simple. If the new INVITE succeeds in establishing
        /// a call it is used to replace the original call.
        /// </summary>
        /// <param name="uas">The user agent/transaction representing the incoming INVITE.</param>
        private async Task AcceptAttendedTransfer(SIPServerUserAgent uas)
        {
            // The desired experience when accepting an attended transfer is to:
            // - If the current call is not already on hold then put it on hold,
            // - Automatically answer the new call (maybe some kind of notification should be given but that seems 
            //   overkill and annoying since the initial caller would have most likely informed them the transfer
            //   was about to take place),
            // - Re-use the media session from the initial call but adjust to use new end points and re-select the codecs,
            // - If the new call is answered then it now becomes active and a BYE request should be sent to hangup the 
            //   original call.

            // While we process the transfer request we flag the original call so that any subsequent re-INVITE
            // requests or response (most likely relating to on/off hold) don't get applied to the media session.
            // The original call is the dialog being replaced, not the replacing INVITE's (that one becomes the call).
            _oldCallID = m_sipDialogue?.CallId;

            OnAttendedTransferRequested?.Invoke(uas.ClientTransaction.TransactionRequest);

            LogHoldState("an attended transfer arrived");

            // Captured before the answer, because answering replaces it and this is the dialog the
            // application needs named: the one being taken over.
            SIPDialogue replacedDialogue = m_sipDialogue;

            if (!IsOnLocalHold)
            {
                logger.LogDebug("Current call placed on hold.");
                PutOnHold();

                // Pause to give the hold request time to get processed. Otherwise the BYE request can get sent
                // before the hold request which will be interpreted as an missing dialog on the transferor and
                // which can be confusing.
                await Task.Delay(WAIT_ONHOLD_TIMEOUT).ConfigureAwait(false);
            }

            if (MediaSession.HasAudio)
            {
                MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
            }

            if (MediaSession.HasVideo)
            {
                MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.video, MediaStreamStatusEnum.SendRecv);
            }

            if (MediaSession.HasText)
            {
                MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.text, MediaStreamStatusEnum.SendRecv);
            }

            // Get the BYE request for the original dialog so it can be sent if answering the transfer call succeeds.
            SIPRequest byeRequest = m_sipDialogue.GetInDialogRequest(SIPMethodsEnum.BYE);

            LogHoldState("the call being replaced was put on hold");

            bool answerResult = await Answer(uas, MediaSession).ConfigureAwait(false);

            LogHoldState("the replacing call was answered");

            if (answerResult)
            {
                logger.LogDebug("Attended transfer was successfully answered, hanging up original call.");

                // The call is now the one we answered (m_uas). If the call being replaced was one we
                // placed, its descriptor must go: CallEnded matches a BYE against m_callDescriptor
                // first, so a BYE from the new party would be answered but never end the call. The
                // replaced call's hold doesn't carry over to the new one either.
                m_uac = null;
                m_callDescriptor = null;
                IsOnLocalHold = false;

                OnAttendedTransferAccepted?.Invoke(replacedDialogue);

                // Hanging up original call.
                SIPNonInviteTransaction byeTransaction = new SIPNonInviteTransaction(m_transport, byeRequest, m_outboundProxy);
                byeTransaction.SendRequest();
            }
            else
            {
                _oldCallID = null;
                logger.LogDebug("Attended transfer answer failed, taking original call off hold.");
                TakeOffHold();
            }
        }

        /// <summary>
        /// Once a call is established certain requests may need to be authenticated, e.g. a BYE request may be challenged. This method
        /// looks up the credentials that were used for the initial INVITE request.
        /// </summary>
        /// <returns>A username and password pair.</returns>
        internal (string, string) GetUsernameAndPassword()
        {
            string username = null;
            string password = null;
            // If we created the call, use the call descriptor
            if (m_callDescriptor != null)
            {
                username = string.IsNullOrWhiteSpace(m_callDescriptor.AuthUsername) ? m_callDescriptor.Username : m_callDescriptor.AuthUsername;
                password = m_callDescriptor.Password;
            }
            // Otherwise, use the sip account if we answered a call
            else if (m_answerSipAccount != null)
            {
                username = m_answerSipAccount.SIPUsername;
                password = m_answerSipAccount.SIPPassword;
            }
            return (username, password);
        }

        /// <summary>
        /// Takes care of sending a response based on whether the outbound proxy is set or not.
        /// </summary>
        /// <param name="response">The response to send.</param>
        /// <returns>Send result.</returns>
        private Task<SocketError> SendResponseAsync(SIPResponse response)
        {
            if (m_outboundProxy != null)
            {
                return m_transport.SendResponseAsync(m_outboundProxy, response);
            }
            else
            {
                return m_transport.SendResponseAsync(response);
            }
        }

        /// <summary>
        /// Event handler for a client call (one initiated by us) receiving a trying response.
        /// </summary>
        /// <param name="uac">The client user agent used to initiate the call.</param>
        /// <param name="sipResponse">The INVITE trying response.</param>
        private void ClientCallTryingHandler(ISIPClientUserAgent uac, SIPResponse sipResponse)
        {
            if (ClientCallTrying != null)
            {
                ClientCallTrying(uac, sipResponse);
            }
            else
            {
                logger.LogInformation("Call attempt to {Uri} received a trying response {ShortDescription}.", uac.CallDescriptor.Uri, sipResponse.ShortDescription);
            }
        }

        /// <summary>
        /// Event handler for a client call (one initiated by us) receiving an in progress response.
        /// </summary>
        /// <param name="uac">The client user agent used to initiate the call.</param>
        /// <param name="sipResponse">The INVITE ringing response.</param>
        /// <param name="attempt">For a call placed with Call(), its outcome. Null otherwise.</param>
        private async void ClientCallRingingHandler(ISIPClientUserAgent uac, SIPResponse sipResponse, CallAttempt attempt)
        {
            // This handler is async void, so nothing above it can catch an exception: every one is caught here
            // and passed to the application.
            try
            {
                if (sipResponse.StatusCode > 100 &&
                    sipResponse.StatusCode < 200 &&
                    sipResponse.Body != null)
                {
                    // Early media that can't be used leaves the call ringing: the answer can still have an SDP. A
                    // WebRTC media session takes it as a provisional answer, which the final answer completes.
                    var setDescriptionResult = SetRemoteSdp(SdpType.answer, sipResponse.Body, provisional: true);
                    logger.LogDebug("Set remote description for early media result {SetDescriptionResult}.", setDescriptionResult);

                    if (setDescriptionResult == SetDescriptionResultEnum.OK)
                    {
                        await MediaSession.Start()
                                          .ConfigureAwait(false);
                    }
                }

                if (ClientCallRinging != null)
                {
                    ClientCallRinging(uac, sipResponse);
                }
                else
                {
                    logger.LogInformation("Call attempt to {Uri} received a ringing response {ShortDescription}.", uac.CallDescriptor.Uri, sipResponse.ShortDescription);
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception handling the {ShortDescription} response to the call attempt, the call will be cancelled. {ErrorMessage}", sipResponse.ShortDescription, excp.Message);

                // What Call() throws once the cancel has ended the attempt.
                attempt?.SetException(excp);

                // Before the cancel and its ClientCallFailed.
                RaiseClientCallException(uac, excp);

                try
                {
                    Cancel();
                }
                catch (Exception cancelExcp)
                {
                    logger.LogError(cancelExcp, "The call attempt could not be cancelled. {ErrorMessage}", cancelExcp.Message);
                }

                // The cancel's failure handler has completed the attempt, unless the cancel didn't get that far.
                attempt?.Complete(false);
            }
        }

        /// <summary>
        /// Event handler for a client call (one initiated by us) failing.
        /// </summary>
        /// <param name="uac">The client user agent used to initiate the call.</param>
        /// <param name="errorMessage">An error message indicating the reason for the failure.</param>
        /// <param name="attempt">For a call placed with Call(), its outcome. Null otherwise.</param>
        private void ClientCallFailedHandler(ISIPClientUserAgent uac, string errorMessage, SIPResponse sipResponse, CallAttempt attempt)
        {
            try
            {
                logger.LogWarning("Call attempt to {Uri} failed with {ErrorMessage}.", uac.CallDescriptor?.Uri, errorMessage);

                _ringTimeout?.Dispose();

                ClientCallFailed?.Invoke(uac, errorMessage, sipResponse);

                // The attempt is over (cancelled, timed out, ...): end it as a turned-down one is in
                // ClientCallAnsweredHandler. Otherwise its client user agent and descriptor stay as this
                // user agent's, and a call it answers next is hungup on them: no BYE gets sent, and a BYE
                // from the caller doesn't end it (issue #1572).
                CallEnded(uac.CallDescriptor?.CallId, raiseHungup: false);
            }
            finally
            {
                // Once the attempt has been ended, so Call()'s caller doesn't race the clean-up.
                attempt?.Complete(false);
            }
        }

        /// <summary>
        /// Event handler for a client call (one initiated by us) being answered.
        /// </summary>
        /// <param name="uac">The client user agent used to initiate the call.</param>
        /// <param name="sipResponse">The INVITE final response.</param>
        /// <param name="attempt">For a call placed with Call(), its outcome. Null otherwise.</param>
        private async void ClientCallAnsweredHandler(ISIPClientUserAgent uac, SIPResponse sipResponse, CallAttempt attempt)
        {
            bool answered = false;

            // This handler is async void, so nothing above it can catch an exception: every one is caught here
            // and passed to the application, and the call attempt is ended.
            try
            {
                answered = await HandleClientCallAnswered(uac, sipResponse).ConfigureAwait(false);
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception handling the {ShortDescription} response to the call attempt, the call will be ended. {ErrorMessage}", sipResponse.ShortDescription, excp.Message);

                // What Call() throws once the call has been ended below.
                attempt?.SetException(excp);

                // Before ClientCallFailed, as for an exception before an answer.
                RaiseClientCallException(uac, excp);

                try
                {
                    ClientCallFailed?.Invoke(uac, $"Handling the {sipResponse.ShortDescription} response to the call attempt failed: {excp.Message}", sipResponse);
                }
                catch (Exception failedExcp)
                {
                    logger.LogError(failedExcp, "Exception in a ClientCallFailed handler. {ErrorMessage}", failedExcp.Message);
                }

                try
                {
                    // The answer may already have been turned down and hungup before the exception.
                    if (uac.SIPDialogue != null && uac.SIPDialogue.DialogueState != SIPDialogueStateEnum.Terminated)
                    {
                        uac.SIPDialogue.Hangup(m_transport, m_outboundProxy);
                    }

                    CallEnded(sipResponse.Header.CallId);
                }
                catch (Exception endExcp)
                {
                    logger.LogError(endExcp, "The call attempt could not be ended. {ErrorMessage}", endExcp.Message);
                }
            }
            finally
            {
                // Once the answer has been handled, its events raised and, if it failed, the call ended.
                attempt?.Complete(answered);
            }
        }

        /// <summary>
        /// Handles the final response to a client call (one initiated by us), setting the call up for a success
        /// response that has a usable SDP answer and ending it otherwise.
        /// </summary>
        /// <param name="uac">The client user agent used to initiate the call.</param>
        /// <param name="sipResponse">The INVITE final response.</param>
        /// <returns>True if the call was set up, false if it was ended.</returns>
        private async Task<bool> HandleClientCallAnswered(ISIPClientUserAgent uac, SIPResponse sipResponse)
        {
            _ringTimeout?.Dispose();

            if (!string.IsNullOrWhiteSpace(sipResponse.Body))
            {
                logger.LogDebug(sipResponse.Body);
            }

            if (sipResponse.StatusCode >= 200 && sipResponse.StatusCode <= 299)
            {
                if (sipResponse.Body == null && ((MediaSession as RTPSession)?.IsAudioStarted ?? false))
                {
                    // This is a special case where no SDP answer was received in the Ok response or the ACK 
                    // BUT an SDP answer was supplied in a 183 Session Progress response. 
                    // TODO: Find the specification that details this behaviour.
                    // See https://github.com/sipsorcery-org/sipsorcery/issues/414.
                    // A WebRTC media session took the early media's SDP as a provisional answer: it's the answer now.
                    var confirmResult = (MediaSession as RTPSession).ConfirmProvisionalAnswer();
                    if (confirmResult != SetDescriptionResultEnum.OK)
                    {
                        HandleErrorDuringAnswer(confirmResult, "error occurred taking the early media's answer as the answer");
                        return false;
                    }

                    m_sipDialogue = uac.SIPDialogue;
                    m_sipDialogue.DialogueState = SIPDialogueStateEnum.Confirmed;

                    logger.LogInformation("Call attempt to {Uri} was answered; no media update from early media.", uac.CallDescriptor.Uri);

                    ClientCallAnswered?.Invoke(uac, sipResponse);
                    return true;
                }
                else if (string.IsNullOrWhiteSpace(sipResponse.Body))
                {
                    HandleErrorDuringAnswer(SetDescriptionResultEnum.NoRemoteMedia, "The remote party did not provide an SDP answer.");
                    return false;
                }
                else
                {
                    // An answer that can't be parsed comes back as a result and fails the call. An exception, from
                    // the media session here or when it's started, goes to the application from the caller.
                    var setDescriptionResult = SetRemoteSdp(SdpType.answer, sipResponse.Body);

                    if (setDescriptionResult == SetDescriptionResultEnum.OK)
                    {
                        await MediaSession.Start()
                                          .ConfigureAwait(false);

                        m_sipDialogue = uac.SIPDialogue;
                        m_sipDialogue.DialogueState = SIPDialogueStateEnum.Confirmed;

                        logger.LogInformation("Call attempt to {URI} was answered.", uac.CallDescriptor.Uri);

                        ClientCallAnswered?.Invoke(uac, sipResponse);
                        return true;
                    }
                    else
                    {
                        HandleErrorDuringAnswer(setDescriptionResult, "error occurred setting the remote description");
                        return false;
                    }
                }
            }
            else
            {
                logger.LogWarning("Call attempt was answered with failure response {ShortDescription}.", sipResponse.ShortDescription);
                ClientCallFailed?.Invoke(uac, sipResponse.ReasonPhrase, sipResponse);
                CallEnded(sipResponse.Header.CallId);
                return false;
            }

            void HandleErrorDuringAnswer(SetDescriptionResultEnum setDescriptionResult, string errorText)
            {
                logger.LogWarning("Call attempt was answered with {ShortDescription} ({SetDescriptionResult}) but an {ErrorText}.", sipResponse.ShortDescription, setDescriptionResult, errorText);

                var errorMessage = $"Call attempt was answered with {sipResponse.ShortDescription} ({setDescriptionResult}) but an {errorText}.";
                ClientCallFailed?.Invoke(uac, errorMessage, sipResponse);
                uac.SIPDialogue?.Hangup(this.m_transport, this.m_outboundProxy);
                CallEnded(sipResponse.Header.CallId);
            }
        }

        /// <summary>
        /// The Warning header value for a 488 (Not Acceptable Here) to an offer we can't take: RFC 3261 sections
        /// 13.3.1.3 and 14.2 say such a response should say why, with the warning codes in section 20.43.
        /// </summary>
        /// <param name="request">The INVITE whose offer is rejected. Its URI's host and port name us.</param>
        /// <param name="result">Why the offer couldn't be taken.</param>
        internal static string GetOfferWarning(SIPRequest request, SetDescriptionResultEnum result)
        {
            int code;
            string text;

            switch (result)
            {
                case SetDescriptionResultEnum.AudioIncompatible:
                case SetDescriptionResultEnum.VideoIncompatible:
                case SetDescriptionResultEnum.TextIncompatible:
                    code = 305;
                    text = "Incompatible media format";
                    break;
                case SetDescriptionResultEnum.NoMatchingMediaType:
                case SetDescriptionResultEnum.NoLocalMedia:
                case SetDescriptionResultEnum.NoRemoteMedia:
                    code = 304;
                    text = "Media type not available";
                    break;
                case SetDescriptionResultEnum.DataChannelTransportNotSupported:
                    code = 302;
                    text = "Incompatible transport protocol";
                    break;
                case SetDescriptionResultEnum.CryptoNegotiationFailed:
                case SetDescriptionResultEnum.DtlsFingerprintDigestNotSupported:
                    code = 306;
                    text = "Attribute not understood";
                    break;
                case SetDescriptionResultEnum.MalformedDescription:
                    code = 307;
                    text = "Session description parameter not understood";
                    break;
                default:
                    code = 399;
                    text = "Miscellaneous warning";
                    break;
            }

            string agent = request?.URI?.Host;
            if (string.IsNullOrWhiteSpace(agent))
            {
                agent = "sipsorcery";
            }

            return $"{code} {agent} \"{text}: {result}\"";
        }

        /// <summary>
        /// Parses an SDP the remote party sent and sets it as the media session's remote description. An SDP
        /// that is missing or can't be parsed is the remote party's to fix, not an error here: it is a failed
        /// negotiation, returned as a result like any other description that can't be used. Anyone who can
        /// reach us can send one. An exception from the media session is not caught.
        /// </summary>
        /// <param name="sdpType">Whether the SDP is an offer or an answer.</param>
        /// <param name="sdpBody">The SDP from the remote party's request or response.</param>
        /// <param name="provisional">An answer from a provisional response (early media).</param>
        /// <returns>The result of setting the remote description, NoRemoteMedia if there was no SDP, or
        /// Error if it couldn't be parsed.</returns>
        internal SetDescriptionResultEnum SetRemoteSdp(SdpType sdpType, string sdpBody, bool provisional = false)
        {
            SDP remoteSdp;

            try
            {
                remoteSdp = SDP.ParseSDPDescription(sdpBody ?? string.Empty);
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "The SDP {SdpType} from the remote party could not be parsed. {ErrorMessage}", sdpType, excp.Message);
                return SetDescriptionResultEnum.Error;
            }

            if (remoteSdp == null)
            {
                logger.LogWarning("The remote party did not provide an SDP {SdpType}.", sdpType);
                return SetDescriptionResultEnum.NoRemoteMedia;
            }

            return provisional && MediaSession is RTPSession rtpSession
                ? rtpSession.SetRemoteProvisionalAnswer(remoteSdp)
                : MediaSession.SetRemoteDescription(sdpType, remoteSdp);
        }

        /// <summary>
        /// Passes an exception from handling a response to our call attempt to the application. The response
        /// handlers are async void, so there's nothing above them to catch it: let out, it would end the
        /// process, and only logged, the application would never see it.
        /// </summary>
        private void RaiseClientCallException(ISIPClientUserAgent uac, Exception excp)
        {
            try
            {
                ClientCallException?.Invoke(uac, excp);
            }
            catch (Exception handlerExcp)
            {
                // The application's handler for the exception threw in turn. There is nowhere left to pass it.
                logger.LogError(handlerExcp, "Exception in a ClientCallException handler. {ErrorMessage}", handlerExcp.Message);
            }
        }

        /// <summary>
        /// Builds the Referred-By header value for a transfer request. RFC3892 uses Referred-By to identify
        /// the referrer, which for any REFER this class sends is this user agent acting as the Transferor.
        /// It is taken from the dialogue the REFER is being sent on, so it is the identity the remote call
        /// party already knows us by, rather than from a consulted call which can present a different one.
        /// </summary>
        /// <returns>The Referred-By header value or null if the dialogue does not have a local identity.</returns>
        private string GetReferredByHeader()
        {
            if (m_sipDialogue?.LocalUserField?.URI == null)
            {
                return null;
            }

            return new SIPUserField(m_sipDialogue.LocalUserField.Name, m_sipDialogue.LocalUserField.URI.CopyOf(), null).ToString();
        }

        /// <summary>
        /// Builds the REFER request to initiate a blind transfer on an established call.
        /// </summary>
        /// <param name="referToUri">The SIP URI to transfer the call to.</param>
        /// <param name="customHeaders">Optional. Can be used to set custom SIP headers in the
        /// REFER request.</param>
        /// <returns>A SIP REFER request.</returns>
        private SIPRequest GetReferRequest(SIPURI referToUri, string[] customHeaders)
        {
            SIPRequest referRequest = m_sipDialogue.GetInDialogRequest(SIPMethodsEnum.REFER);
            referRequest.Header.ReferTo = referToUri.ToString();
            referRequest.Header.ReferredBy = GetReferredByHeader();
            referRequest.Header.Supported = SIPExtensionHeaders.NO_REFER_SUB;
            referRequest.Header.Contact = new List<SIPContactHeader> { SIPContactHeader.GetDefaultSIPContactHeader(referRequest.URI.Scheme) };

            if (customHeaders != null && customHeaders.Length > 0)
            {
                foreach (string header in customHeaders)
                {
                    referRequest.Header.UnknownHeaders.Add(header);
                }
            }

            return referRequest;
        }

        /// <summary>
        /// Builds the REFER request to initiate an attended transfer on an established call.
        /// </summary>
        /// <param name="target">A target dialogue representing the Transferee.</param>
        /// <param name="customHeaders">Optional. Can be used to set custom SIP headers in the
        /// REFER request.</param>
        /// <returns>A SIP REFER request.</returns>
        private SIPRequest GetReferRequest(SIPDialogue target, string[] customHeaders)
        {
            SIPRequest referRequest = m_sipDialogue.GetInDialogRequest(SIPMethodsEnum.REFER);
            SIPURI targetUri = target.RemoteTarget.CopyOf();
            referRequest.Header.Contact = new List<SIPContactHeader> { SIPContactHeader.GetDefaultSIPContactHeader(referRequest.URI.Scheme) };

            SIPParameters replacesHeaders = new SIPParameters();

            // The Replaces triple is expressed from the Transfer Target's point of view, its local tag is our
            // remote tag and vice versa. SIPDialogue normalises local and remote to our perspective so the
            // same expression is correct no matter which way the consulted call was placed.
            replacesHeaders.Set(SIPHeaderAncillary.SIP_REFER_REPLACES,
                SIPEscape.SIPURIParameterEscape($"{target.CallId};to-tag={target.RemoteTag};from-tag={target.LocalTag}"));

            referRequest.Header.ReferredBy = GetReferredByHeader();

            targetUri.Headers = replacesHeaders;
            var referTo = new SIPUserField(null, targetUri, null);
            referRequest.Header.ReferTo = referTo.ToString();

            if (customHeaders != null && customHeaders.Length > 0)
            {
                foreach (string header in customHeaders)
                {
                    referRequest.Header.UnknownHeaders.Add(header);
                }
            }

            return referRequest;
        }

        /// <summary>
        /// The current call has ended. Reset the state of the user agent.
        /// </summary>
        /// <param name="callId">The Call-ID of the call that has ended.</param>
        /// <param name="raiseHungup">False for a call attempt of ours that ended unanswered (cancelled,
        /// timed out, ...): it wasn't hungup, so <see cref="OnCallHungup"/> isn't raised for it.</param>
        /// <param name="isRemoteHangup">True if the far end ended the call with a BYE.</param>
        private void CallEnded(string callId, bool raiseHungup = true, bool isRemoteHangup = false)
        {
            bool isHungup = false;
            SIPDialogue hungupDialogue = null;

            try
            {
                m_semaphoreSlim.Wait();
                isHungup = CallEndedSynchronised(callId, raiseHungup, isRemoteHangup, out hungupDialogue);
            }
            catch (ObjectDisposedException)
            {
                //Swallow it
            }
            finally
            {
                TryReleaseSemaphore();
            }

            // Not while holding the semaphore: a handler can place a call, which waits for it if that fails at
            // once, or dispose of this user agent, which always does.
            if (isHungup)
            {
                OnCallHungup?.Invoke(hungupDialogue);
            }
        }

        /// <returns>True if <see cref="OnCallHungup"/> is to be raised, with <paramref name="hungupDialogue"/>.</returns>
        private bool CallEndedSynchronised(string callId, bool raiseHungup, bool isRemoteHangup, out SIPDialogue hungupDialogue)
        {
            hungupDialogue = null;
            var transfer = _pendingTransfer;

            if (transfer != null && transfer.Dialogue.CallId.Equals(callId, StringComparison.OrdinalIgnoreCase))
            {
                if (isRemoteHangup)
                {
                    // The transferor doesn't have to wait for the transfer's outcome. The call to the target needs
                    // this call's media, so the call ends when that one is answered or fails.
                    logger.LogDebug("The transferor hungup call {CallID}, its transfer goes on.", callId);
                    transfer.IsTransferorGone = true;
                    return false;
                }
                else if (m_callDescriptor == transfer.CallDescriptor)
                {
                    // We hungup before the target was called, so it isn't.
                    _pendingTransfer = null;
                }
            }

            // A call attempt that never became this user agent's call: as transferee, our call to the
            // transfer's target turned down (a 488, say). The established call, with another Call-ID,
            // goes on: its media stays open, it's taken off hold, and the call it was takes its place
            // again. Ending it here would close its media and report it hung up without a BYE.
            if (m_sipDialogue != null && !string.IsNullOrWhiteSpace(callId) &&
                !callId.Equals(m_sipDialogue.CallId, StringComparison.OrdinalIgnoreCase) &&
                m_callDescriptor != null && callId.Equals(m_callDescriptor.CallId, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogDebug("Call attempt {CallID} ended; the established call {DialogCallID} goes on.", callId, m_sipDialogue.CallId);
                _endedUac = m_uac;
                m_uac = transfer?.Uac;
                m_callDescriptor = transfer?.CallDescriptor;
                return false;
            }

            if (m_callDescriptor != null)
            {
                if (!string.IsNullOrWhiteSpace(callId) && callId.Equals(m_callDescriptor.CallId, StringComparison.OrdinalIgnoreCase))
                {
                    _endedUac = m_uac;
                    m_uac = null;
                    m_callDescriptor = null;

                    IsOnLocalHold = false;
                    IsOnRemoteHold = false;

                    if (MediaSession != null && !MediaSession.IsClosed)
                    {
                        MediaSession.Close("normal");
                        MediaSession = null;
                    }

                    hungupDialogue = m_sipDialogue;
                    m_sipDialogue = null;
                    return raiseHungup;
                }
            }
            else
            {
                if (m_uas != null)
                {
                    if (m_uas.SIPDialogue.CallId.Equals(callId, StringComparison.OrdinalIgnoreCase))
                    {
                        m_uas = null;

                        IsOnLocalHold = false;
                        IsOnRemoteHold = false;

                        if (MediaSession != null && !MediaSession.IsClosed)
                        {
                            MediaSession.Close("normal");
                            MediaSession = null;
                        }

                        hungupDialogue = m_sipDialogue;
                        m_sipDialogue = null;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Processes an in-dialog SDP offer from the remote party to check whether the 
        /// call hold status has changed.
        /// </summary>
        /// <param name="remoteSDP">The in-dialog SDP received from he remote party.</param>
        internal void CheckRemotePartyHoldCondition(SDP remoteSDP)
        {
            var mediaStreamStatus = remoteSDP.GetMediaStreamStatus(SDPMediaTypesEnum.audio, 0);

            if (mediaStreamStatus == MediaStreamStatusEnum.SendOnly)
            {
                if (!IsOnRemoteHold)
                {
                    IsOnRemoteHold = true;
                    RemotePutOnHold?.Invoke();
                }
            }
            else if (mediaStreamStatus == MediaStreamStatusEnum.SendRecv && IsOnRemoteHold)
            {
                if (IsOnRemoteHold)
                {
                    IsOnRemoteHold = false;
                    RemoteTookOffHold?.Invoke();
                }
            }
        }

        /// <summary>
        /// Records the hold state and the send/receive direction it implies.
        /// </summary>
        /// <remarks>
        /// The two flags are what decide whether this agent will send, and they are changed by
        /// several paths that do not obviously belong together - a hold request either way, an
        /// answer arriving, a transfer taking a call over. Logging them at each of those points
        /// is what turns "the call went one way" into a question with an answer.
        /// </remarks>
        private void LogHoldState(string context)
        {
            logger.LogDebug(
                "Hold state after {Context}: local hold {LocalHold}, remote hold {RemoteHold}, implies {StreamStatus}.",
                context, IsOnLocalHold, IsOnRemoteHold, GetStreamStatusForOnHoldState());
        }

        /// <summary>
        /// The direction this end wants for its media, given the hold state: what its offers have, and what
        /// its answers start from before the far end's offer narrows them (RFC 3264 section 6.1). Sendonly
        /// while this end holds the call, inactive if the far end holds it too (a recvonly stream is held by
        /// marking it inactive, RFC 3264 section 8.4), otherwise sendrecv: the far end holding the call
        /// doesn't change what this end wants, and a UA that didn't start a hold offers sendrecv (RFC 6337
        /// section 5.3). The far end's hold still stops this end sending: its sendonly offer or answer
        /// narrows the media session's tracks.
        /// </summary>
        internal MediaStreamStatusEnum GetStreamStatusForOnHoldState()
        {
            if (IsOnLocalHold)
            {
                return IsOnRemoteHold ? MediaStreamStatusEnum.Inactive : MediaStreamStatusEnum.SendOnly;
            }

            return MediaStreamStatusEnum.SendRecv;
        }

        /// <summary>
        /// Event handler for RTP events from the remote call party. Fires
        /// when the event is completed.
        /// </summary>
        /// <param name="rtpEvent">The received RTP event.</param>
        /// <param name="rtpHeader">THe RTP header on the packet that the event was received in.</param>
        private void OnRemoteRtpEvent(IPEndPoint remoteEP, RTPEvent rtpEvent, RTPHeader rtpHeader)
        {
            OnRtpEvent?.Invoke(rtpEvent, rtpHeader);

            if (OnDtmfTone != null)
            {
                if (_dtmfToneDetector.IsNewTone(rtpEvent, rtpHeader))
                {
                    OnDtmfTone.Invoke(rtpEvent.EventID, rtpEvent.Duration);
                }
            }
        }

        /// <summary>
        /// Event handler for the audio or video RTP session timing out.
        /// </summary>
        /// <param name="mediaType">The media type, audio or video, that timed out.</param>
        private void MediaSessionTimedOut(SDPMediaTypesEnum mediaType)
        {
            try
            {
                OnRtpTimeout?.Invoke(mediaType);
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception in OnRtpTimeout event handler. {ErrorMessage}", excp.Message);
            }

            if (!HangupOnRtpTimeout)
            {
                logger.LogWarning("RTP has timed out for media {MediaType}, automatic hangup is disabled.", mediaType);
                return;
            }

            // RtpTimeout on text media type is normal situation since there isn't a constant data flow.
            if (mediaType == SDPMediaTypesEnum.text)
            {
                return;
            }

            if (mediaType != SDPMediaTypesEnum.audio && IsAudioActive())
            {
                // A secondary stream, such as video, has stopped but the audio is still flowing. The call
                // itself is still good so don't hang it up.
                logger.LogWarning("RTP has timed out for media {MediaType} but audio is still active, not hanging up call.", mediaType);
                return;
            }

            if (!IsOnLocalHold && !IsOnRemoteHold)
            {
                logger.LogWarning("RTP has timed out for media {MediaType} hanging up call.", mediaType);
                Hangup();
            }
        }

        /// <summary>
        /// Checks whether the media session has an audio stream whose RTCP session is running and
        /// has not timed out, i.e. audio is still being received from the remote party.
        /// </summary>
        private bool IsAudioActive()
        {
            var audioRtcp = (MediaSession as RTPSession)?.AudioStream?.RtcpSession;

            return audioRtcp != null &&
                audioRtcp.StartedAt != DateTime.MinValue &&
                !audioRtcp.IsClosed &&
                !audioRtcp.IsTimedOut;
        }

        /// <summary>
        /// Calling close indicates the SIP user agent is no longer required and it should not
        /// respond to any NEW requests. It will still respond to BYE in-dialog requests in order
        /// to correctly deal with re-transmits.
        /// </summary>
        public void Close()
        {
            _isClosed = true;
            m_transport.SIPTransportRequestReceived -= SIPTransportRequestReceived;
        }

        /// <summary>
        /// Final cleanup if instance is being discarded.
        /// </summary>
        public void Dispose()
        {
            if (IsCallActive)
            {
                Hangup();
            }

            m_transport.SIPTransportRequestReceived -= SIPTransportRequestReceived;

            if (m_isTransportExclusive)
            {
                m_transport.Shutdown();
            }

            // Wait for completion of CallEnded and Answer methods
            m_semaphoreSlim.Wait();
            TryReleaseSemaphore();
            m_semaphoreSlim.Dispose();
        }

        private void TryReleaseSemaphore()
        {
            try
            {
                m_semaphoreSlim.Release();
            }
            catch (ObjectDisposedException)
            {
                //Swallow it
            }
        }
    }
}
