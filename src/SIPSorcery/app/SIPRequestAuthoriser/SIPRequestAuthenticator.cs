//-----------------------------------------------------------------------------
// Filename: SIPRequestAuthenticator.cs
//
// Description: Central location to handle SIP Request authorisation.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 08 Mar 2009	Aaron Clauson   Created Hobart, Australia.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP.App
{
    public class SIPRequestAuthenticator
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<SIPRequestAuthenticator>();

        private static readonly SIPDigestNonces m_nonces = new SIPDigestNonces();

        /// <summary>
        /// Authenticates a SIP request. An Authorization header is accepted once: a nonce can only be used for another
        /// request if the client uses qop=auth and increases the nonce count. So call this once for each request, a
        /// second call for the same request asks for authentication again.
        /// </summary>
        public static SIPRequestAuthenticationResult AuthenticateSIPRequest(
            SIPEndPoint localSIPEndPoint,
            SIPEndPoint remoteEndPoint,
            SIPRequest sipRequest,
            ISIPAccount sipAccount)
        {
            return AuthenticateSIPRequest(sipRequest, sipAccount, m_nonces);
        }

        internal static SIPRequestAuthenticationResult AuthenticateSIPRequest(
            SIPRequest sipRequest,
            ISIPAccount sipAccount,
            SIPDigestNonces nonces)
        {
            try
            {
                if (sipAccount == null)
                {
                    return new SIPRequestAuthenticationResult(SIPResponseStatusCodesEnum.Forbidden, null);
                }
                else if (sipAccount.IsDisabled)
                {
                    logger.LogWarning("SIP account {SIPUsername}@{SIPDomain} is disabled for {Method}.", sipAccount.SIPUsername, sipAccount.SIPDomain, sipRequest.Method);

                    return new SIPRequestAuthenticationResult(SIPResponseStatusCodesEnum.Forbidden, null);
                }
                else
                {
                    if (!sipRequest.Header.HasAuthenticationHeader)
                    {
                        // Check for IP address authentication.
                        //if (!sipAccount.IPAddressACL.IsNullOrBlank())
                        //{
                        //    SIPEndPoint uaEndPoint = (!sipRequest.Header.ProxyReceivedFrom.IsNullOrBlank()) ? SIPEndPoint.ParseSIPEndPoint(sipRequest.Header.ProxyReceivedFrom) : remoteEndPoint;
                        //    if (Regex.Match(uaEndPoint.GetIPEndPoint().ToString(), sipAccount.IPAddressACL).Success)
                        //    {
                        //        // Successfully authenticated
                        //        return new SIPRequestAuthenticationResult(true, true);
                        //    }
                        //}

                        return GetChallenge(sipAccount, nonces, false);
                    }
                    else
                    {
                        // Check for IP address authentication.
                        //if (!sipAccount.IPAddressACL.IsNullOrBlank())
                        //{
                        //    SIPEndPoint uaEndPoint = (!sipRequest.Header.ProxyReceivedFrom.IsNullOrBlank()) ? SIPEndPoint.ParseSIPEndPoint(sipRequest.Header.ProxyReceivedFrom) : remoteEndPoint;
                        //    if (Regex.Match(uaEndPoint.GetIPEndPoint().ToString(), sipAccount.IPAddressACL).Success)
                        //    {
                        //        // Successfully authenticated
                        //        return new SIPRequestAuthenticationResult(true, true);
                        //    }
                        //}

                        SIPAuthenticationHeader reqAuthHeader = sipRequest.Header.AuthenticationHeaders.First();

                        string requestNonce = reqAuthHeader.SIPDigest.Nonce;
                        string uri = reqAuthHeader.SIPDigest.URI;
                        string response = reqAuthHeader.SIPDigest.Response;

                        if (requestNonce.IsNullOrBlank())
                        {
                            logger.LogWarning("Authentication failed, no nonce for realm={SIPDomain}, username={SIPUsername}, uri={URI}, method={Method}.", sipAccount.SIPDomain, sipAccount.SIPUsername, uri, sipRequest.Method);

                            return GetChallenge(sipAccount, nonces, false);
                        }

                        SIPAuthorisationDigest checkAuthReq = reqAuthHeader.SIPDigest;

                        if (sipAccount.SIPPassword != null)
                        {
                            checkAuthReq.SetCredentials(sipAccount.SIPUsername, sipAccount.SIPPassword, uri, sipRequest.Method.ToString());
                        }
                        else if (sipAccount.HA1Digest != null)
                        {
                            checkAuthReq.SetCredentials(sipAccount.HA1Digest, uri, sipRequest.Method.ToString());
                        }
                        else
                        {
                            throw new ApplicationException("SIP authentication cannot be attempted as neither a password or HA1 digest are available.");
                        }

                        string digest = checkAuthReq.GetDigest();

                        if (digest != response)
                        {
                            logger.LogWarning("Authentication token check failed for realm={SIPDomain}, username={SIPUsername}, uri={Uri}, nonce={RequestNonce}, method={SipRequestMethod}.", sipAccount.SIPDomain, sipAccount.SIPUsername, uri, requestNonce, sipRequest.Method);

                            return GetChallenge(sipAccount, nonces, false);
                        }

                        // The nonce count can only be trusted if the digest covers it, which is only the case for qop=auth.
                        // It's read after GetDigest, which is what sets the value the digest was calculated with.
                        uint? nonceCount = (checkAuthReq.Qop == SIPAuthorisationDigest.QOP_AUTHENTICATION_VALUE) ? (uint)checkAuthReq.NonceCount : (uint?)null;

                        if (!nonces.TryUse(requestNonce, nonceCount))
                        {
                            // Normal for a client that sends its last nonce again, but also what a replayed request looks like.
                            logger.LogWarning("Authentication failed, nonce stale or already used for realm={SIPDomain}, username={SIPUsername}, uri={URI}, nonce={Nonce}, method={Method}.", sipAccount.SIPDomain, sipAccount.SIPUsername, uri, requestNonce, sipRequest.Method);

                            return GetChallenge(sipAccount, nonces, true);
                        }

                        // Successfully authenticated
                        return new SIPRequestAuthenticationResult(true, false);
                    }
                }
            }
            catch (Exception excp)
            {
                logger.LogError(0, excp, "Exception AuthoriseSIPRequest. {ErrorMessage}", excp.Message);
                return new SIPRequestAuthenticationResult(SIPResponseStatusCodesEnum.InternalServerError, null);
            }
        }

        /// <summary>
        /// Gets a new nonce for a challenge. It can be used for two minutes.
        /// </summary>
        public static string GetNonce() => m_nonces.Create();

        private static SIPRequestAuthenticationResult GetChallenge(ISIPAccount sipAccount, SIPDigestNonces nonces, bool isStale)
        {
            SIPAuthenticationHeader authHeader = new SIPAuthenticationHeader(SIPAuthorisationHeadersEnum.WWWAuthenticate, sipAccount.SIPDomain, nonces.Create());

            // RFC 3261 section 22.4 item 8: a server must always send a qop.
            authHeader.SIPDigest.Qop = SIPAuthorisationDigest.QOP_AUTHENTICATION_VALUE;
            authHeader.SIPDigest.Stale = isStale;

            return new SIPRequestAuthenticationResult(SIPResponseStatusCodesEnum.Unauthorised, authHeader);
        }
    }
}
