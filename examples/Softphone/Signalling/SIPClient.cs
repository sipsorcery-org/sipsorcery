//-----------------------------------------------------------------------------
// Filename: SIPClient.cs
//
// Description: A SIP client for making and receiving calls. 
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//  
// History:
// 27 Mar 2012	Aaron Clauson	Refactored, Hobart, Australia.
// 03 Dec 2019  Aaron Clauson   Replace separate client and server user agents with full user agent.
// 19 Sep 2026  Aaron Clauson   Allow the audio scope to act as the outgoing video source when the
//                              remote party has video and this end has no camera.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;
using SIPSorceryMedia.Windows;
using AudioScope;

namespace SIPSorcery.SoftPhone
{
    public partial class SIPClient : IDisposable
    {
        private static string _sdpMimeContentType = SDP.SDP_MIME_CONTENTTYPE;
        private static int TRANSFER_RESPONSE_TIMEOUT_SECONDS = 10;

        private string m_sipUsername = SIPSoftPhoneState.Settings.SIPUsername;
        private string m_sipPassword = SIPSoftPhoneState.Settings.SIPPassword;
        private string m_sipServer = SIPSoftPhoneState.Settings.SIPServer;
        private string m_sipFromName = SIPSoftPhoneState.Settings.SIPFromName;
        private bool m_useWebRTCMedia = SIPSoftPhoneState.Settings.UseWebRTCMedia;

        private SIPTransport m_sipTransport;
        private SIPUserAgent m_userAgent;
        private SIPServerUserAgent m_pendingIncomingCall;
        private CancellationTokenSource _cts = new CancellationTokenSource();

        private int m_audioOutDeviceIndex = SIPSoftPhoneState.Settings.AudioOutDeviceIndex;

        private SoftphoneVideoSourcesEnum _videoSource;

        [GeneratedRegex(@"^SIP/2\.0 (?<statusCode>\d{3})")]
        private static partial Regex SipFragStatusCodeRegex();

        public event Action<SIPClient> CallAnswer;                 // Fires when an outgoing SIP call is answered.
        public event Action<SIPClient> CallEnded;                  // Fires when an incoming or outgoing call is over.
        public event Action<SIPClient, string> StatusMessage;      // Fires when the SIP client has a status message it wants to inform the UI about.

        public event Action<SIPClient> RemotePutOnHold;            // Fires when the remote call party puts us on hold.	
        public event Action<SIPClient> RemoteTookOffHold;          // Fires when the remote call party takes us off hold.

        public event Action<EncodedAudioFrame> OnRemoteAudio;                        // Fires when a decoded audio sample from the remote peer is ready.
        public event VideoSinkSampleDecodedDelegate OnRemoteVideo;    // Fires when a decoded video sample from the remote peer is ready.
        public event VideoSinkSampleDecodedDelegate OnAudioScopeFrame; // Fires when an audio scope frame is ready to be drawn locally.

        public event Action<SIPClient, TextEventArgs> TextReceived;// Fires when a realtime text block was received

        /// <summary>
        /// Once a call is established this holds the properties of the established SIP dialogue.
        /// </summary>
        public SIPDialogue Dialogue
        {
            get { return m_userAgent.Dialogue; }
        }

        private RTPSession MediaSession;

        /// <summary>
        /// Returns true of this SIP client is on an active call.
        /// </summary>
        public bool IsCallActive
        {
            get { return m_userAgent.IsCallActive; }
        }

        /// <summary>
        /// Returns true if this call is known to be on hold.
        /// </summary>
        public bool IsOnHold
        {
            get { return m_userAgent.IsOnLocalHold || m_userAgent.IsOnRemoteHold; }
        }

        /// <summary>Endpoint for sending and receiving realtime text</summary>
        public RttEndPoint RttEndPoint { get; set; }

        /// <summary>
        /// True once the call has negotiated a video stream from the remote party, which is what
        /// decides whether the UI has remote video to display. Only meaningful after the call has
        /// been answered, since until then there is no negotiated session to ask.
        /// </summary>
        public bool HasVideo => MediaSession?.VideoRemoteTrack != null;

        public SIPClient(SIPTransport sipTransport, SoftphoneVideoSourcesEnum videoSource)
        {
            m_sipTransport = sipTransport;
            _videoSource = videoSource;

            m_userAgent = new SIPUserAgent(m_sipTransport, null);
            m_userAgent.ClientCallTrying += CallTrying;
            m_userAgent.ClientCallRinging += CallRinging;
            m_userAgent.ClientCallAnswered += CallAnswered;
            m_userAgent.ClientCallFailed += CallFailed;
            m_userAgent.OnCallHungup += CallFinished;
            m_userAgent.ServerCallCancelled += IncomingCallCancelled;
            m_userAgent.OnTransferNotify += OnTransferNotify;
            m_userAgent.OnDtmfTone += OnDtmfTone;
        }

        /// <summary>
        /// Places an outgoing SIP call.
        /// </summary>
        /// <param name="destination">The SIP URI to place a call to. The destination can be a full SIP URI in which case the call will
        /// be placed anonymously directly to that URI. Alternatively it can be just the user portion of a URI in which case it will
        /// be sent to the configured SIP server.</param>
        /// <param name="protocol">Choose protocol to be used for the media streams of this SIP call</param>
        /// <param name="useAudio">Offer audio media type</param>
        /// <param name="useVideo">Offer video media type</param>
        /// <param name="useText">Offer text media type (RTT)</param>
        public async Task Call(string destination, SIPProtocolsEnum protocol = SIPProtocolsEnum.udp, bool useAudio = true, bool useVideo = true, bool useText = false)
        {
            // Determine if this is a direct anonymous call or whether it should be placed using the pre-configured SIP server account. 
            SIPURI callURI = null;
            string sipUsername = null;
            string sipPassword = null;
            string fromHeader = null;

            if (destination.Contains("@") || m_sipServer == null)
            {
                // Anonymous call direct to SIP server specified in the URI.
                callURI = SIPURI.ParseSIPURIRelaxed(destination);
                fromHeader = (new SIPFromHeader(m_sipFromName, SIPURI.ParseSIPURI(SIPFromHeader.DEFAULT_FROM_URI), null)).ToString();
            }
            else
            {
                // This call will use the pre-configured SIP account.
                callURI = SIPURI.ParseSIPURIRelaxed($"{destination}@{m_sipServer}");
                sipUsername = m_sipUsername;
                sipPassword = m_sipPassword;
                fromHeader = (new SIPFromHeader(m_sipFromName, new SIPURI(m_sipUsername, m_sipServer, null), null)).ToString();
            }

            if (!destination.Contains("transport"))
            {
                callURI.Protocol = protocol;
            }

            StatusMessage(this, $"Starting call to {callURI}.");

            var dstEndpoint = await SIPDns.ResolveAsync(callURI, false, _cts.Token);

            if (dstEndpoint == null)
            {
                StatusMessage(this, $"Call failed, could not resolve {callURI}.");
            }
            else
            {
                StatusMessage(this, $"Call progressing, resolved {callURI} to {dstEndpoint}.");
                System.Diagnostics.Debug.WriteLine($"DNS lookup result for {callURI}: {dstEndpoint}.");
                SIPCallDescriptor callDescriptor = new SIPCallDescriptor(sipUsername, sipPassword, callURI.ToString(), fromHeader, null, null, null, null, SIPCallDirection.Out, _sdpMimeContentType, null, null);

                // On an outgoing call there is no way to know whether the remote party has video
                // until the answer arrives, so offer it and decide what to do with it afterwards.
                MediaSession = !m_useWebRTCMedia ? CreateVoIPMediaSession(useAudio, useVideo, useText) : CreateWebRtcMediaSession(offerVideo: useVideo);

                m_userAgent.RemotePutOnHold += OnRemotePutOnHold;
                m_userAgent.RemoteTookOffHold += OnRemoteTookOffHold;

                await m_userAgent.InitiateCallAsync(callDescriptor, MediaSession);
            }
        }

        /// <summary>
        /// Cancels an outgoing SIP call that hasn't yet been answered.
        /// </summary>
        public void Cancel()
        {
            StatusMessage(this, $"Cancelling SIP call to {m_userAgent.CallDescriptor?.Uri}.");
            m_userAgent.Cancel();
        }

        /// <summary>
        /// Accepts an incoming call. This is the first step in answering a call.
        /// From this point the call can still be rejected, redirected or answered.
        /// </summary>
        /// <param name="sipRequest">The SIP request containing the incoming call request.</param>
        public void Accept(SIPRequest sipRequest)
        {
            m_pendingIncomingCall = m_userAgent.AcceptCall(sipRequest);
        }

        /// <summary>
        /// Answers an incoming SIP call.
        /// </summary>
        public async Task<bool> Answer()
        {
            if (m_pendingIncomingCall == null)
            {
                StatusMessage(this, $"There was no pending call available to answer.");
                return false;
            }
            else
            {
                var sipRequest = m_pendingIncomingCall.ClientTransaction.TransactionRequest;

                // Assume that if the INVITE request does not contain an SDP offer that it will be an 
                // audio only call.
                bool hasAudio = true;
                bool hasVideo = false;
                bool hasText = false;

                if (sipRequest.Body != null)
                {
                    SDP offerSDP = SDP.ParseSDPDescription(sipRequest.Body);
                    hasAudio = offerSDP.Media.Any(x => x.Media == SDPMediaTypesEnum.audio && x.MediaStreamStatus != MediaStreamStatusEnum.Inactive);
                    hasVideo = offerSDP.Media.Any(x => x.Media == SDPMediaTypesEnum.video && x.MediaStreamStatus != MediaStreamStatusEnum.Inactive);
                    hasText = offerSDP.Media.Any(x => x.Media == SDPMediaTypesEnum.text && x.MediaStreamStatus != MediaStreamStatusEnum.Inactive);

                    System.Diagnostics.Debug.WriteLine(sipRequest.Body);
                }

                // The offer already says whether the remote party has video, and an answer must not
                // add an m-line the offer did not contain, so only take a video stream if it did.
                MediaSession = !m_useWebRTCMedia ? CreateVoIPMediaSession(hasAudio, hasVideo, hasText) : CreateWebRtcMediaSession(offerVideo: hasVideo);

                m_userAgent.RemotePutOnHold += OnRemotePutOnHold;
                m_userAgent.RemoteTookOffHold += OnRemoteTookOffHold;

                bool result = await m_userAgent.Answer(m_pendingIncomingCall, MediaSession);
                m_pendingIncomingCall = null;

                return result;
            }
        }

        /// <summary>
        /// Redirects an incoming SIP call.
        /// </summary>
        public void Redirect(string destination)
        {
            m_pendingIncomingCall?.Redirect(SIPResponseStatusCodesEnum.MovedTemporarily, SIPURI.ParseSIPURIRelaxed(destination));
        }

        /// <summary>
        /// Puts the remote call party on hold.
        /// </summary>
        public async Task PutOnHold()
        {
            //await MediaSession.PutOnHold();
            m_userAgent.PutOnHold();
            StatusMessage(this, "Local party put on hold");
        }

        /// <summary>
        /// Takes the remote call party off hold.
        /// </summary>
        public async Task TakeOffHold()
        {
            //await MediaSession.TakeOffHold();
            m_userAgent.TakeOffHold();
            StatusMessage(this, "Local party taken off on hold");
        }

        /// <summary>
        /// Rejects an incoming SIP call.
        /// </summary>
        public void Reject()
        {
            m_pendingIncomingCall?.Reject(SIPResponseStatusCodesEnum.BusyHere, null, null);
        }

        /// <summary>
        /// Hangs up an established SIP call.
        /// </summary>
        public void Hangup()
        {
            if (m_userAgent.IsCallActive)
            {
                m_userAgent.Hangup();
                CallFinished(null);
            }
        }

        /// <summary>
        /// Sends a request to the remote call party to initiate a blind transfer to the
        /// supplied destination.
        /// </summary>
        /// <param name="destination">The SIP URI of the blind transfer destination.</param>
        /// <returns>True if the transfer was accepted or false if not.</returns>
        public Task<bool> BlindTransfer(string destination)
        {
            if (SIPURI.TryParse(destination, out var uri))
            {
                return m_userAgent.BlindTransfer(uri, TimeSpan.FromSeconds(TRANSFER_RESPONSE_TIMEOUT_SECONDS), _cts.Token);
            }
            else
            {
                StatusMessage(this, $"The transfer destination was not a valid SIP URI.");
                return Task.FromResult(false);
            }
        }

        /// <summary>
        /// Sends a request to the remote call party to initiate an attended transfer.
        /// </summary>
        /// <param name="transferee">The dialog that will be replaced on the initial call party.</param>
        /// <returns>True if the transfer was accepted or false if not.</returns>
        public Task<bool> AttendedTransfer(SIPDialogue transferee)
        {
            return m_userAgent.AttendedTransfer(transferee, TimeSpan.FromSeconds(TRANSFER_RESPONSE_TIMEOUT_SECONDS), _cts.Token);
        }

        /// <summary>
        /// Shuts down the SIP client.
        /// </summary>
        public void Shutdown()
        {
            Hangup();
        }

        /// <summary>
        /// Creates the frame producing video source for the configured option, or null when the
        /// option doesn't use one. <see cref="SoftphoneVideoSourcesEnum.Webcam"/> returns null
        /// because a webcam end point is its own source and sink and is created by the caller.
        /// </summary>
        /// <param name="encoder">Optional encoder for the source to raise encoded samples with.
        /// Supply one when whatever consumes the source expects encoded frames, as
        /// <see cref="VoIPMediaSession"/> does. Leave it null to take raw frames and encode them
        /// elsewhere, which is what the WebRTC path does.</param>
        private IVideoSource CreateRawVideoSource(IVideoEncoder encoder)
        {
            switch (_videoSource)
            {
                case SoftphoneVideoSourcesEnum.AudioScope:
                    var audioScopeSource = new AudioScopeVideoSource(encoder);

                    // The scope is also drawn locally. This is a separate event to the ones feeding
                    // the encoder, so it works whether or not the remote party ended up with a video
                    // stream for the scope to be sent on.
                    audioScopeSource.OnVideoSourceRawSample += (duration, width, height, sample, pixelFormat) =>
                        OnAudioScopeFrame?.Invoke(sample, (uint)width, (uint)height, AudioScopeRenderer.ROW_STRIDE, pixelFormat);

                    audioScopeSource.OnVideoSourceError += (error) => StatusMessage(this, error);

                    return audioScopeSource;

                case SoftphoneVideoSourcesEnum.TestPattern:
                    return new VideoTestPatternSource(encoder);

                default:
                    return null;
            }
        }

        /// <summary>
        /// Creates the media session to use with the SIP call.
        /// </summary>
        /// <returns>A new media session object.</returns>
        private VoIPMediaSession CreateVoIPMediaSession(bool hasAudio, bool hasVideo, bool hasText)
        {
            var windowsAudioEndPoint = hasAudio ? new WindowsAudioEndPoint(new AudioEncoder(), m_audioOutDeviceIndex) : null;

            if (hasText)
            {
                RttEndPoint = new RttEndPoint();
                RttEndPoint.OnTextReceived += (e) => TextReceived?.Invoke(this, e);
            }
            else
            {
                RttEndPoint = null;
            }

            MediaEndPoints mediaEndPoints = new MediaEndPoints
            {
                AudioSink = windowsAudioEndPoint,
                AudioSource = windowsAudioEndPoint,
                TextSink = RttEndPoint,
                TextSource = RttEndPoint,
            };

            IVideoSource rawVideoSource = null;
            FFmpegVideoEndPoint videoSinkEndPoint = null;
            if (hasVideo)
            {
                // VoIPMediaSession drives the lifecycle of whatever is in MediaEndPoints and sends its
                // encoded samples, so a generated source goes in as the video source with an encoder of
                // its own, and a separate end point decodes the remote party's video.
                rawVideoSource = CreateRawVideoSource(new FFmpegVideoEncoder());

                if (_videoSource is SoftphoneVideoSourcesEnum.Webcam)
                {
                    var windowsVideoEndPoint = new WindowsVideoEndPoint(new FFmpegVideoEncoder());

                    mediaEndPoints.VideoSink = windowsVideoEndPoint;
                    mediaEndPoints.VideoSource = windowsVideoEndPoint;
                }
                else if (rawVideoSource != null)
                {
                    videoSinkEndPoint = new FFmpegVideoEndPoint();

                    mediaEndPoints.VideoSource = rawVideoSource;
                    mediaEndPoints.VideoSink = videoSinkEndPoint;
                } 
            }

            var mediaSession = new VoIPMediaSession(mediaEndPoints);
            mediaSession.AcceptRtpFromAny = true;

            mediaSession.OnAudioFrameReceived += (audioFrame) => OnRemoteAudio?.Invoke(audioFrame);

            if (rawVideoSource is AudioScopeVideoSource audioScope)
            {
                mediaSession.OnAudioFrameReceived += (audioFrame) => audioScope.PushAudio(audioFrame?.EncodedAudio, audioFrame?.AudioFormat);
            }

            if (videoSinkEndPoint != null)
            {
                // VoIPMediaSession only pushes the negotiated format to the video source, which is
                // enough when the source and sink are one object, as they are for a webcam. Here
                // they are separate so the sink needs telling as well.
                mediaSession.OnVideoFormatsNegotiated += (formats) => videoSinkEndPoint.SetVideoSinkFormat(formats.First());
            }

            if (mediaEndPoints.VideoSink != null)
            {
                mediaSession.OnVideoSinkSample += (sample, width, height, stride, pixelFormat) =>
                    OnRemoteVideo?.Invoke(sample, width, height, stride, pixelFormat);
            }

            return mediaSession;
        }

        /// <summary>
        /// Creates the media session to use with the SIP call.
        /// </summary>
        /// <returns>A new media session object.</returns>
        private RTCPeerConnection CreateWebRtcMediaSession(bool offerVideo)
        {
            var windowsAudioEndPoint = new WindowsAudioEndPoint(new AudioEncoder(), m_audioOutDeviceIndex);
            IVideoEndPoint videoEndPoint = null;

            var pc = new RTCPeerConnection();
            pc.AcceptRtpFromAny = true;

            MediaStreamTrack audioTrack = new MediaStreamTrack(windowsAudioEndPoint.GetAudioSourceFormats(), MediaStreamStatusEnum.SendRecv);
            pc.addTrack(audioTrack);

            pc.OnAudioFormatsNegotiated += (formats) => windowsAudioEndPoint.SetAudioSinkFormat(formats.First());
            windowsAudioEndPoint.OnAudioSourceEncodedSample += pc.SendAudio;
            pc.OnAudioFrameReceived += (audioFrame) => OnRemoteAudio?.Invoke(audioFrame);
            pc.OnAudioFrameReceived += windowsAudioEndPoint.GotEncodedMediaFrame;

            // The peer connection is wired up event by event rather than from a MediaEndPoints, so
            // a generated source hands its raw frames to an end point that encodes them for sending
            // and decodes the remote party's video for display.
            var rawVideoSource = CreateRawVideoSource(encoder: null);

            if (_videoSource is SoftphoneVideoSourcesEnum.Webcam)
            {
                videoEndPoint = new WindowsVideoEndPoint(new FFmpegVideoEncoder());
                //videoEndPoint.RestrictFormats(f => f.Codec == VideoCodecsEnum.H265);
            }
            else if (rawVideoSource != null)
            {
                videoEndPoint = new FFmpegVideoEndPoint();
                rawVideoSource.OnVideoSourceRawSampleFaster += videoEndPoint.ExternalVideoSourceRawSampleFaster;
            }

            if (rawVideoSource is AudioScopeVideoSource audioScope)
            {
                pc.OnAudioFrameReceived += (audioFrame) => audioScope.PushAudio(audioFrame?.EncodedAudio, audioFrame?.AudioFormat);
            }

            if (videoEndPoint != null)
            {
                var videoTrack = new MediaStreamTrack(videoEndPoint.GetVideoSourceFormats());
                pc.addTrack(videoTrack);

                pc.OnVideoFormatsNegotiated += (formats) => videoEndPoint.SetVideoSinkFormat(formats.First());
                pc.OnVideoFormatsNegotiated += (formats) => videoEndPoint.SetVideoSourceFormat(formats.First());
                videoEndPoint.OnVideoSourceEncodedSample += pc.SendVideo;
                // The remote party asks for a key frame (an RTCP PLI or FIR) when it joins late or loses packets it can't get again.
                pc.OnKeyFrameRequested += _ => videoEndPoint.ForceKeyFrame();
                pc.OnVideoFrameReceived += videoEndPoint.GotVideoFrame;
                videoEndPoint.OnVideoSinkDecodedSample += (byte[] sample, uint width, uint height, int stride, VideoPixelFormatsEnum pixelFormat) =>
                    OnRemoteVideo?.Invoke(sample, width, height, stride, pixelFormat);
            }

            pc.onconnectionstatechange += async (state) =>
            {
                if (state == RTCPeerConnectionState.connected)
                {
                    await windowsAudioEndPoint.Start();

                    if (videoEndPoint != null)
                    {
                        await videoEndPoint.StartVideo();
                        await videoEndPoint.StartVideoSink();

                        RequestPeerConnectionKeyFrame(pc);
                    }

                    if (rawVideoSource != null)
                    {
                        await rawVideoSource.StartVideo();
                    }
                }
                else if (state == RTCPeerConnectionState.closed || state == RTCPeerConnectionState.failed)
                {
                    if (rawVideoSource != null)
                    {
                        await rawVideoSource.CloseVideo();
                    }

                    await windowsAudioEndPoint.Close();

                    if (videoEndPoint != null)
                    {
                        await videoEndPoint.Close();
                    }
                }
            };

            return pc;
        }

        private void RequestPeerConnectionKeyFrame(RTCPeerConnection pc)
        {
            if (pc != null && pc.connectionState == RTCPeerConnectionState.connected &&
                pc.VideoLocalTrack != null && pc.VideoRemoteTrack != null)
            {
                var localVideoSsrc = pc.VideoLocalTrack.Ssrc;
                var remoteVideoSsrc = pc.VideoRemoteTrack.Ssrc;

                RTCPFeedback pli = new RTCPFeedback(localVideoSsrc, remoteVideoSsrc, PSFBFeedbackTypesEnum.PLI);
                pc.SendRtcpFeedback(SDPMediaTypesEnum.video, pli);
            }
        }

        /// <summary>
        /// A trying response has been received from the remote SIP UAS on an outgoing call.
        /// </summary>
        private void CallTrying(ISIPClientUserAgent uac, SIPResponse sipResponse)
        {
            StatusMessage(this, $"Call trying: {sipResponse.StatusCode} {sipResponse.ReasonPhrase}.");
        }

        /// <summary>
        /// A ringing response has been received from the remote SIP UAS on an outgoing call.
        /// </summary>
        private void CallRinging(ISIPClientUserAgent uac, SIPResponse sipResponse)
        {
            StatusMessage(this, $"Call ringing: {sipResponse.StatusCode} {sipResponse.ReasonPhrase}.");
        }

        /// <summary>
        /// An outgoing call was rejected by the remote SIP UAS on an outgoing call.
        /// </summary>
        private void CallFailed(ISIPClientUserAgent uac, string errorMessage, SIPResponse failureResponse)
        {
            StatusMessage(this, $"Call failed: {errorMessage}.");
            CallFinished(null);
        }

        /// <summary>
        /// An outgoing call was successfully answered.
        /// </summary>
        /// <param name="uac">The local SIP user agent client that initiated the call.</param>
        /// <param name="sipResponse">The SIP answer response received from the remote party.</param>
        private void CallAnswered(ISIPClientUserAgent uac, SIPResponse sipResponse)
        {
            StatusMessage(this, $"Call answered: {sipResponse.StatusCode} {sipResponse.ReasonPhrase}.");
            CallAnswer?.Invoke(this);
        }

        /// <summary>
        /// Cleans up after a SIP call has completely finished.
        /// </summary>
        private void CallFinished(SIPDialogue dialogue)
        {
            m_pendingIncomingCall = null;
            CallEnded(this);
        }

        /// <summary>
        /// An incoming call was cancelled by the caller.
        /// </summary>
        private void IncomingCallCancelled(ISIPServerUserAgent uas, SIPRequest cancelRequest)
        {
            //SetText(m_signallingStatus, "incoming call cancelled for: " + uas.CallDestination + ".");
            CallFinished(null);
        }

        /// <summary>
        /// Event handler for NOTIFY requests that provide updates about the state of a 
        /// transfer.
        /// </summary>
        /// <param name="sipFrag">The SIP snippet containing the transfer status update.</param>
        private void OnTransferNotify(string sipFrag)
        {
            if (sipFrag?.Contains("SIP/2.0 200") == true)
            {
                // The transfer attempt got a successful answer. Can hangup the call.
                Hangup();
            }
            else
            {
                var statusCodeMatch = SipFragStatusCodeRegex().Match(sipFrag);
                if (statusCodeMatch.Success)
                {
                    int statusCode = Int32.Parse(statusCodeMatch.Result("${statusCode}"));
                    SIPResponseStatusCodesEnum responseStatusCode = (SIPResponseStatusCodesEnum)statusCode;
                    StatusMessage(this, $"Transfer failed {responseStatusCode}");
                }
            }
        }

        /// <summary>
        /// Event handler for DTMF events on the remote call party's RTP stream.
        /// </summary>
        /// <param name="dtmfKey">The DTMF key pressed.</param>
        private void OnDtmfTone(byte dtmfKey, int duration)
        {
            StatusMessage(this, $"DTMF event from remote call party {dtmfKey} duration {duration}.");
        }

        /// <summary>	
        /// Event handler that notifies us the remote party has put us on hold.	
        /// </summary>	
        private void OnRemotePutOnHold()
        {
            RemotePutOnHold?.Invoke(this);
        }

        /// <summary>	
        /// Event handler that notifies us the remote party has taken us off hold.	
        /// </summary>	
        private void OnRemoteTookOffHold()
        {
            RemoteTookOffHold?.Invoke(this);
        }

        /// <summary>
        /// Requests the RTP session to send a RTP event representing a DTMF tone to the
        /// remote party.
        /// </summary>
        /// <param name="tone">A byte representing the tone to send. Must be between 0 and 15.</param>
        public Task SendDTMF(byte tone)
        {
            if (m_userAgent != null)
            {
                return m_userAgent.SendDtmf(tone);
            }
            else
            {
                return Task.FromResult(0);
            }
        }

        public void Dispose()
        {
            //MediaSession?.VideoSink.OnVideoSinkDecodedSampleFaster -= OnVideoRemoteSampleReady;
        }
    }
}
