//-----------------------------------------------------------------------------
// Filename: IMediaSession.cs
//
// Description: An interface for managing the Media in a SIP session
//
// Author(s):
// Yizchok G.
//
// History:
// 12/23/2019	Yitzchok	  Created.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.Net;

namespace SIPSorcery.SIP.App
{
    /// <summary>
    /// The type of the SDP packet being set.
    /// </summary>
    public enum SdpType
    {
        answer = 0,
        offer = 1
    }

    /// <summary>
    /// Offering and Answering SDP messages so that it can be
    /// signaled to the other party using the SIPUserAgent.
    /// 
    /// The implementing class is responsible for ensuring that the client
    /// can send media to the other party including creating and managing
    /// the RTP streams and processing the audio and video.
    /// </summary>
    public interface IMediaSession
    {
        /// <summary>
        /// Indicates whether the session supports real time text. 
        /// </summary>
        bool HasText { get; }

        /// <summary>
        /// Indicates whether the session supports audio.
        /// </summary>
        bool HasAudio { get; }

        /// <summary>
        /// Indicates whether the session supports video.
        /// </summary>
        bool HasVideo { get; }

        /// <summary>
        /// Indicates whether the session has been closed.
        /// </summary>
        bool IsClosed { get; }

        /// <summary>
        /// The SDP description from the remote party describing
        /// their audio/video sending and receive capabilities.
        /// </summary>
        SDP RemoteDescription { get; }

        /// <summary>
        /// Set if the session has been bound to a specific IP address.
        /// Normally not required but some esoteric call or network set ups may need.
        /// </summary>
        IPAddress RtpBindAddress { get; }

        /// <summary>
        /// Fired when the RTP channel is closed.
        /// </summary>
        event Action<string> OnRtpClosed;

        /// <summary>
        /// Fired when an RTP event (typically representing a DTMF tone) is
        /// detected.
        /// </summary>
        event Action<IPEndPoint, RTPEvent, RTPHeader> OnRtpEvent;

        /// <summary>
        /// Fired when no RTP or RTCP packets are received for a pre-defined period (typically 30s).
        /// </summary>
        event Action<SDPMediaTypesEnum> OnTimeout;

        /// <summary>
        /// Creates an SDP offer from the session's local media tracks. Creating it changes nothing, as
        /// WebRTC's createOffer doesn't (RFC 9429 section 4.1.8), so one can be made just to look at:
        /// to send it, set it first with <see cref="SetLocalDescription"/>, which makes it the session's
        /// own offer. Only the SDP's version changes now, going up when the SDP differs from the last one
        /// (RFC 3264 section 8).
        /// </summary>
        /// <param name="connectionAddress">Optional. If set this address will be used
        /// as the Connection address in the SDP offer. If not set an attempt will be
        /// made to determine the best matching address.</param>
        /// <returns>A new SDP offer representing the session's local media tracks.</returns>
        SDP CreateOffer(IPAddress connectionAddress = null);

        /// <summary>
        /// Sets an offer or answer from <see cref="CreateOffer"/> or <see cref="CreateAnswer"/> as the
        /// session's own, when it's sent, as WebRTC's setLocalDescription does. The changes creating it
        /// worked out are made now: a local track an earlier exchange left inactive goes back to the
        /// direction the application last set with <see cref="SetMediaStreamStatus"/>, or its default
        /// direction, video tracks get their FEC payload types, with SDES the keys are set up (an
        /// answer completes the key exchange), and a WebRTC peer connection takes it as its local
        /// description. A remote answer can't be set while an offer has been created but none set.
        /// </summary>
        /// <param name="sdpType">Whether it's an offer or an answer.</param>
        /// <param name="sessionDescription">The SDP the last CreateOffer or CreateAnswer returned. What's
        /// added to it before it's sent is sent, but changes nothing here.</param>
        /// <returns>OK, or why it wasn't set, which changes nothing:
        /// <see cref="SetDescriptionResultEnum.LocalDescriptionModified"/> if it isn't the offer or answer
        /// last created, or for a WebRTC peer connection
        /// <see cref="SetDescriptionResultEnum.WrongSignalingState"/>.</returns>
        SetDescriptionResultEnum SetLocalDescription(SdpType sdpType, SDP sessionDescription);

        /// <summary>
        /// Sets the remote party's offer or answer. The whole description is checked first:
        /// one that fails returns why and changes nothing, so a call goes on as it was. One
        /// that succeeds sets the formats and direction each stream agreed and its RTP/RTCP
        /// end points, and declines the streams it rejects.
        /// </summary>
        /// <param name="sdpType">Whether the SDP being set is an offer or answer.</param>
        /// <param name="sessionDescription">The SDP description from the remote party.</param>
        /// <returns>If successful an OK enum result. If not an enum result indicating the 
        /// failure cause.</returns>
        SetDescriptionResultEnum SetRemoteDescription(SdpType sdpType, SDP sessionDescription);

        /// <summary>
        /// Creates an SDP answer to the remote offer from the local media tracks. The offer must have
        /// been set first with SetRemoteDescription, which applied what it agreed. As with
        /// <see cref="CreateOffer"/>, creating it changes nothing (RFC 9429 section 4.1.9): set it with
        /// <see cref="SetLocalDescription"/> to send it, which completes the exchange.
        /// </summary>
        /// <param name="connectionAddress">Optional. If set this address will be used as 
        /// the SDP Connection address. If not specified the Operating System routing table
        /// will be used to lookup the address used to connect to the SDP connection address
        /// from the remote offer.</param>
        /// <returns>An SDP answer matching the offer and the local media tracks contained
        /// in the session.</returns>
        SDP CreateAnswer(IPAddress connectionAddress = null);

        /// <summary>
        /// Needs to be called prior to sending media. Performs any set up tasks such as 
        /// starting audio/video capture devices and starting RTCP reporting.
        /// </summary>
        Task Start();

        /// <summary>
        /// Sets the stream status on all local audio or all video media track.
        /// </summary>
        /// <param name="kind">The type of the media track. Must be audio or video.</param>
        /// <param name="status">The stream status for the media track. The next offer has it, inactive
        /// included, which holds the call (RFC 3264 section 8.4), and answers allow no more than it. The
        /// track sends at once only as far as the remote party's last description allows (RFC 3264 section
        /// 7): a call it holds isn't sent to until an exchange says so.</param>
        void SetMediaStreamStatus(SDPMediaTypesEnum kind, MediaStreamStatusEnum status);

        /// <summary>
        /// Attempts to send a DTMF tone to the remote party.
        /// </summary>
        /// <param name="tone">The digit representing the DTMF tone to send.</param>
        /// <param name="ct">A cancellation token that should be set if the DTMF send should be 
        /// cancelled before completing. Depending on the duration a DTMF send can require 
        /// multiple RTP packets. This token can be used to cancel any further RTP packets
        /// being sent for the tone.</param>
        Task SendDtmf(byte tone, CancellationToken ct);

        /// <summary>
        /// Closes the session. This will stop any audio/video capturing and rendering devices as
        /// well as the RTP and RTCP sessions and sockets.
        /// </summary>
        /// <param name="reason">Optional. A descriptive reason for closing the session.</param>
        void Close(string reason);
    }
}
