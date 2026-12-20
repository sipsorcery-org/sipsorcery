//-----------------------------------------------------------------------------
// Filename: SIPResponse.cs
//
// Description: SIP Response.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 17 Sep 2005	Aaron Clauson	Created, Dublin, Ireland.
// 26 Nov 2019  Aaron Clauson   Added SIPMessageBase inheritance.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP
{
    public enum SIPResponseParserError
    {
        None = 0,
        TooLarge = 1,
    }

    /// <summary>
    /// Represents a SIP Response.
    /// </summary>
    public class SIPResponse : SIPMessageBase
    {
        /// <summary>
        /// The version string for the SIP response.
        /// </summary>
        public string SIPVersion;

        /// <summary>
        /// The status of the SIP response, e.g OK or NotAuthorized.
        /// </summary>
        public SIPResponseStatusCodesEnum Status;

        /// <summary>
        /// The status code of the SIP response, e.g. 200 for an OK response.
        /// </summary>
        public int StatusCode;

        /// <summary>
        /// Returns true if a successful status code
        /// </summary>
        public bool IsSuccessStatusCode
        {
            get { return (StatusCode >= 200) && (StatusCode <= 204); }
        }

        /// <summary>
        /// The optional reason phrase for the SIP response.
        /// </summary>
        public string ReasonPhrase;

        /// <summary>
        /// A short one line summary of the SIP response. Useful for logging or diagnostics.
        /// </summary>
        public string ShortDescription
        {
            get { return $"{Header?.CSeqMethod} {StatusCode} {ReasonPhrase}"; }
        }
        private SIPResponse(
            Encoding sipEncoding,
            Encoding sipBodyEncoding) : this(SIPResponseStatusCodesEnum.None, string.Empty, sipEncoding, sipBodyEncoding)
        { }

        private SIPResponse() : this(SIPResponseStatusCodesEnum.None, string.Empty)
        { }

        public SIPResponse(
            SIPResponseStatusCodesEnum responseStatus,
            string reasonPhrase)
        {
            SIPVersion = m_sipFullVersion;
            StatusCode = (int)responseStatus;
            Status = responseStatus;
            ReasonPhrase = reasonPhrase;
            ReasonPhrase = responseStatus.ToString();
        }

        /// <summary>
        /// SIPResponse Constructor.
        /// </summary>
        /// <param name="responseStatus">The status code for the response.</param>
        /// <param name="reasonPhrase">Optional description for the response. Should be kept short.</param>
        /// <param name="sipEncoding"></param>
        /// <param name="sipBodyEncoding"></param>
        public SIPResponse(
            SIPResponseStatusCodesEnum responseStatus,
            string reasonPhrase,
            Encoding sipEncoding,
            Encoding sipBodyEncoding) : base(sipEncoding, sipBodyEncoding)
        {
            SIPVersion = m_sipFullVersion;
            StatusCode = (int)responseStatus;
            Status = responseStatus;
            ReasonPhrase = reasonPhrase;
            ReasonPhrase = responseStatus.ToString();
        }

        public static SIPResponse ParseSIPResponse(SIPMessageBuffer sipMessageBuffer) =>
            ParseSIPResponse(sipMessageBuffer, sipMessageBuffer.SIPEncoding, sipMessageBuffer.SIPBodyEncoding);

        /// <summary>
        /// Parses a SIP response from a SIP message object.
        /// </summary>
        /// <param name="sipMessageBuffer">The SIP message to parse a response from.</param>
        /// <param name="sipEncoding"></param>
        /// <param name="sipBodyEncoding"></param>
        /// <returns>A new SIP response object.</returns>
        public static SIPResponse ParseSIPResponse(SIPMessageBuffer sipMessageBuffer, Encoding sipEncoding, Encoding sipBodyEncoding)
        {
            try
            {
                SIPResponse sipResponse = new SIPResponse(sipEncoding, sipBodyEncoding);
                sipResponse.LocalSIPEndPoint = sipMessageBuffer.LocalSIPEndPoint;
                sipResponse.RemoteSIPEndPoint = sipMessageBuffer.RemoteSIPEndPoint;
                var statusLine = sipMessageBuffer.FirstLine.AsSpan();
                var firstSpacePosn = statusLine.IndexOf(' ');

                sipResponse.SIPVersion = statusLine.Slice(0, firstSpacePosn).Trim().ToString();
                statusLine = statusLine.Slice(firstSpacePosn).Trim();
                sipResponse.StatusCode = Convert.ToInt32(statusLine.Slice(0, 3).ToString());
                sipResponse.Status = SIPResponseStatusCodes.GetStatusTypeForCode(sipResponse.StatusCode);
                sipResponse.ReasonPhrase = statusLine.Slice(3).Trim().ToString();

                sipResponse.Header = SIPHeader.ParseSIPHeaders(sipMessageBuffer.SIPHeaders);
                sipResponse.BodyBuffer = sipMessageBuffer.Body;

                return sipResponse;
            }
            catch (SIPValidationException)
            {
                throw;
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception ParseSIPResponse: {SipMessage}. {ErrorMessage}", sipMessageBuffer.RawMessage, excp.Message);
                throw new SIPValidationException(SIPValidationFieldsEnum.Response, "Error parsing SIP Response");
            }
        }

        public static SIPResponse ParseSIPResponse(string sipMessageStr) =>
            ParseSIPResponse(sipMessageStr, SIPConstants.DEFAULT_ENCODING, SIPConstants.DEFAULT_ENCODING);

        /// <summary>
        /// Parses a SIP response from a string.
        /// </summary>
        /// <param name="sipMessageStr">The string to parse the SIP response from.</param>
        /// <param name="sipEncoding"></param>
        /// <param name="sipBodyEncoding"></param>
        /// <returns>A new SIP response object.</returns>
        public static SIPResponse ParseSIPResponse(string sipMessageStr, Encoding sipEncoding, Encoding sipBodyEncoding)
        {
            try
            {
                SIPMessageBuffer sipMessage = SIPMessageBuffer.ParseSIPMessage(sipMessageStr, sipEncoding, sipBodyEncoding, null, null);
                return SIPResponse.ParseSIPResponse(sipMessage, sipEncoding, sipBodyEncoding);
            }
            catch (SIPValidationException)
            {
                throw;
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception ParseSIPResponse: {SipMessage}. {ErrorMessage}", sipMessageStr, excp.Message);
                throw new SIPValidationException(SIPValidationFieldsEnum.Response, "Error parsing SIP Response");
            }
        }

        /// <summary>
        /// Returns a string representing the full SIP response.
        /// </summary>
        /// <returns>A string representation of the SIP response.</returns>
        public override string ToString()
        {
            string reasonPhrase = (!ReasonPhrase.IsNullOrBlank()) ? $" {ReasonPhrase}" : null;

            var message =
                $"{SIPVersion} {StatusCode}{reasonPhrase}{m_CRLF}{Header}";

            if (Body != null)
            {
                message += m_CRLF + Body;
            }
            else
            {
                message += m_CRLF;
            }

            return message;
        }

        /// <summary>
        /// Creates an identical copy of the SIP Response for the caller.
        /// </summary>
        /// <returns>New copy of the SIPResponse.</returns>
        public SIPResponse Copy()
        {
            SIPResponse copy = new SIPResponse();
            copy.SIPVersion = SIPVersion;
            copy.Status = Status;
            copy.StatusCode = StatusCode;
            copy.ReasonPhrase = ReasonPhrase;
            copy.Header = Header?.Copy();
            copy.SIPEncoding = SIPEncoding;
            copy.SIPBodyEncoding = SIPBodyEncoding;

            if (_body != null && _body.Length > 0)
            {
                copy._body = new byte[_body.Length];
                Buffer.BlockCopy(_body, 0, copy._body, 0, copy._body.Length);
            }

            copy.Created = Created;
            copy.LocalSIPEndPoint = LocalSIPEndPoint?.CopyOf();
            copy.RemoteSIPEndPoint = RemoteSIPEndPoint?.CopyOf();
            copy.SendFromHintChannelID = SendFromHintChannelID;
            copy.SendFromHintConnectionID = SendFromHintConnectionID;

            return copy;
        }

        /// <summary>
        /// Sets the send from hints for this response based on a local SIP end point.
        /// The local SIP end point should generally be the one a related request or response was
        /// received on.
        /// </summary>
        /// <param name="localEndPoint">The SIP end point to base the send from hints on.</param>
        public void SetSendFromHints(SIPEndPoint localEndPoint)
        {
            SendFromHintChannelID = localEndPoint?.ChannelID;
            SendFromHintConnectionID = localEndPoint?.ConnectionID;
        }

        /// <summary>
        /// Helper method to create a SIP response for a SIP request. This method can be thought of as creating a 
        /// vanilla (or no frills) response for a request. It's suitable for generating error responses. For requests that
        /// require an action such as creating a call or registering a contact the response will require additional 
        /// information and this method will not be suitable.
        /// </summary>
        /// <param name="sipRequest">The SIP request to create the response for.</param>
        /// <param name="responseCode">The response code.</param>
        /// <param name="reasonPhrase">Optional reason phrase to set on the response (needs to be short).</param>
        /// <returns>A SIP response object. Where the request has no header, or is missing one of the From, To,
        /// CSeq, Call-ID or Via headers, the response uses a fallback for it: the local end point the request
        /// was received on (or the request URI) for From and To, a CSeq of 1 with the request's method, a new
        /// Call-ID, and a Via for the end point the request came from (none if that is not known).</returns>
        public static SIPResponse GetResponse(SIPRequest sipRequest, SIPResponseStatusCodesEnum responseCode, string reasonPhrase)
        {
            if (sipRequest == null)
            {
                throw new ArgumentNullException(nameof(sipRequest));
            }

            try
            {
                SIPResponse response = new SIPResponse(responseCode, reasonPhrase);
                response.SetSendFromHints(sipRequest.LocalSIPEndPoint);

                if (reasonPhrase != null)
                {
                    response.ReasonPhrase = reasonPhrase;
                }

                SIPHeader requestHeader = sipRequest.Header;
                SIPFromHeader from = requestHeader?.From ?? new SIPFromHeader(null, GetFallbackURI(sipRequest), null);
                SIPToHeader to = requestHeader?.To ?? new SIPToHeader(null, GetFallbackURI(sipRequest), null);
                int cSeq = (requestHeader != null && requestHeader.CSeq != -1) ? requestHeader.CSeq : 1;
                string callId = requestHeader?.CallId ?? CallProperties.CreateNewCallId();

                response.Header = new SIPHeader(from, to, cSeq, callId);
                response.Header.CSeqMethod = (requestHeader != null) ? requestHeader.CSeqMethod : sipRequest.Method;

                if (requestHeader == null || requestHeader.Vias == null || requestHeader.Vias.Length == 0)
                {
                    if (sipRequest.RemoteSIPEndPoint != null)
                    {
                        response.Header.Vias.PushViaHeader(new SIPViaHeader(sipRequest.RemoteSIPEndPoint, CallProperties.CreateBranchId()));
                    }
                }
                else
                {
                    response.Header.Vias = requestHeader.Vias;
                }

                response.Header.MaxForwards = Int32.MinValue;
                response.Header.Allow = m_allowedSIPMethods;

                return response;
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception SIPResponse.GetResponse. {ErrorMessage}", excp.Message);
                throw;
            }
        }

        /// <summary>
        /// The URI for a From or To header that a request is missing: the local end point the request was
        /// received on or, for a request that was not received, the request URI.
        /// </summary>
        private static SIPURI GetFallbackURI(SIPRequest sipRequest)
        {
            if (sipRequest.LocalSIPEndPoint != null)
            {
                return new SIPURI(sipRequest.URI?.Scheme ?? SIPSchemesEnum.sip, sipRequest.LocalSIPEndPoint);
            }

            return sipRequest.URI?.CopyOf();
        }

        /// <summary>
        /// Used to create a SIP response for a request when it was not possible to parse the incoming SIP request. 
        /// The response generated by this method may or may not make it back to the requester. Because the SIP 
        /// request could not be parsed there are no Via headers available and without those the return network
        /// path is missing. Instead a new Via header is generated that may get through if the requester is only
        /// one SIP hop away.
        /// </summary>
        /// <param name="localSIPEndPoint">The local SIP end point the request was received on.</param>
        /// <param name="remoteSIPEndPoint">The remote SIP end point the request was received on.</param>
        /// <param name="responseCode">The response code to set on the response.</param>
        /// <param name="reasonPhrase">Optional reason phrase to set on the response (keep short).</param>
        public static SIPResponse GetResponse(SIPEndPoint localSIPEndPoint, SIPEndPoint remoteSIPEndPoint, SIPResponseStatusCodesEnum responseCode, string reasonPhrase)
        {
            try
            {
                SIPResponse response = new SIPResponse(responseCode, reasonPhrase);
                response.SetSendFromHints(localSIPEndPoint);
                SIPSchemesEnum sipScheme = (localSIPEndPoint.Protocol == SIPProtocolsEnum.tls) ? SIPSchemesEnum.sips : SIPSchemesEnum.sip;
                SIPFromHeader from = new SIPFromHeader(null, new SIPURI(sipScheme, localSIPEndPoint), null);
                SIPToHeader to = new SIPToHeader(null, new SIPURI(sipScheme, localSIPEndPoint), null);
                int cSeq = 1;
                string callId = CallProperties.CreateNewCallId();
                response.Header = new SIPHeader(from, to, cSeq, callId);
                response.Header.CSeqMethod = SIPMethodsEnum.NONE;
                response.Header.Vias.PushViaHeader(new SIPViaHeader(new SIPEndPoint(localSIPEndPoint.Protocol, remoteSIPEndPoint.GetIPEndPoint()), CallProperties.CreateBranchId()));
                response.Header.MaxForwards = Int32.MinValue;
                response.Header.Allow = m_allowedSIPMethods;

                return response;
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception SIPResponse.GetResponse. {ErrorMessage}", excp.Message);
                throw;
            }
        }

        public byte[] GetBytes()
        {
            string reasonPhrase = (!ReasonPhrase.IsNullOrBlank()) ? $" {ReasonPhrase}" : null;
            string firstLine = $"{SIPVersion} {StatusCode}{reasonPhrase}{m_CRLF}";
            return base.GetBytes(firstLine);
        }
    }
}
