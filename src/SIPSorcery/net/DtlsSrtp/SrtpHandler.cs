//-----------------------------------------------------------------------------
// Filename: SrtpHandler.cs
//
// Description: This class represents the SRTP handling for SIP calls
//
// Author(s):
// Kurt Kießling 
//
// History:
// 20 Jul 2021	Kurt Kießling	Created.
// 30 Dec 2025  Lukas Volf      New DTLS/SRTP impl
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using SIPSorcery.Net.SharpSRTP.SRTP;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Net
{
    public class SrtpHandler
    {
        private List<SDPSecurityDescription> _localSecurityDescriptions;
        private List<SDPSecurityDescription> _remoteSecurityDescriptions;

        internal ThreadSafeSrtpSessionContext Context { get; private set; }

        public bool IsNegotiationComplete { get; private set; }
        public SDPSecurityDescription LocalSecurityDescription { get; private set; }
        public SDPSecurityDescription RemoteSecurityDescription { get; private set; }

        /// <summary>The crypto lines we offered or answered with, or null before we've sent any.</summary>
        internal IReadOnlyList<SDPSecurityDescription> LocalSecurityDescriptions => _localSecurityDescriptions;

        public SrtpHandler()
        { }

        public int ProtectRTP(byte[] payload, int length, out int outputBufferLength)
        {
            return Context.ProtectRtp(payload, length, out outputBufferLength);
        }

        public int UnprotectRTP(byte[] payload, int length, out int outputBufferLength)
        {
            return Context.UnprotectRtp(payload, length, out outputBufferLength);
        }

        public int ProtectRTCP(byte[] payload, int length, out int outputBufferLength)
        {
            return Context.ProtectRtcp(payload, length, out outputBufferLength);
        }

        public int UnprotectRTCP(byte[] payload, int length, out int outputBufferLength)
        {
            return Context.UnprotectRtcp(payload, length, out outputBufferLength);
        }

        /// <summary>
        /// Whether a new description's crypto lines keep the remote keys already agreed: it has a line
        /// for the agreed suite, the same as the one agreed. A description without a line for that
        /// suite changes the keys (RFC 4568 section 7.1.4 lets a re-offer change suite).
        /// </summary>
        public bool RemoteSecurityDescriptionUnchanged(List<SDPSecurityDescription> securityDescriptions)
            => IsRemoteSecurityDescriptionUnchanged(LocalSecurityDescription, RemoteSecurityDescription, securityDescriptions);

        internal static bool IsRemoteSecurityDescriptionUnchanged(
            SDPSecurityDescription local,
            SDPSecurityDescription remote,
            IEnumerable<SDPSecurityDescription> securityDescriptions)
        {
            if (local == null || remote == null || securityDescriptions == null)
            {
                return false;
            }

            var remoteCryptoSuite = securityDescriptions.FirstOrDefault(x => x.CryptoSuite == local.CryptoSuite);
            return remoteCryptoSuite != null && remoteCryptoSuite.ToString() == remote.ToString();
        }

        /// <summary>
        /// Chooses the keys for a remote answer to our offer: the answer's first crypto line, and our line
        /// for the same suite, which has to have the same tag (RFC 4568 section 7.1.2: an answer accepts
        /// one of the offer's lines). Changes nothing.
        /// </summary>
        /// <param name="local">The crypto lines we offered.</param>
        /// <param name="answer">The answer's crypto lines. Must not be empty.</param>
        /// <returns>True if the answer accepts one of our lines.</returns>
        internal static bool TrySelectAnswerKeys(
            IReadOnlyList<SDPSecurityDescription> local,
            IReadOnlyList<SDPSecurityDescription> answer,
            out SDPSecurityDescription localChoice,
            out SDPSecurityDescription remoteChoice)
        {
            var remoteFirst = remoteChoice = answer[0];
            localChoice = local.FirstOrDefault(x => x.CryptoSuite == remoteFirst.CryptoSuite);
            return localChoice != null && localChoice.Tag == remoteChoice.Tag;
        }

        /// <summary>
        /// Takes the crypto lines of a remote offer. The keys are completed by our answer
        /// (<see cref="SetupLocal"/>); until then the stream keeps any it had.
        /// </summary>
        internal void AcceptRemoteOffer(List<SDPSecurityDescription> securityDescriptions)
        {
            _remoteSecurityDescriptions = securityDescriptions;
            IsNegotiationComplete = false;
        }

        /// <summary>
        /// Installs the keys of a remote answer to our offer, chosen by <see cref="TrySelectAnswerKeys"/>
        /// with a context made by <see cref="CreateSessionContext"/>. Can't fail.
        /// </summary>
        internal void AcceptRemoteAnswer(
            List<SDPSecurityDescription> securityDescriptions,
            SDPSecurityDescription localChoice,
            SDPSecurityDescription remoteChoice,
            SrtpSessionContext context)
        {
            _remoteSecurityDescriptions = securityDescriptions;
            LocalSecurityDescription = localChoice;
            RemoteSecurityDescription = remoteChoice;
            IsNegotiationComplete = true;
            Context = new ThreadSafeSrtpSessionContext(context);
        }

        public bool SetupLocal(List<SDPSecurityDescription> securityDescriptions, SdpType sdpType)
        {
            _localSecurityDescriptions = securityDescriptions;

            if (sdpType == SdpType.offer)
            {
                IsNegotiationComplete = false;
                return true;
            }

            if (_remoteSecurityDescriptions.Count == 0)
            {
                throw new ApplicationException("Setup local crypto failed. No cryto attribute in offer.");
            }

            if (_localSecurityDescriptions.Count == 0)
            {
                throw new ApplicationException("Setup local crypto failed. No crypto attribute in answer.");
            }

            var localSecurityDescription = LocalSecurityDescription = _localSecurityDescriptions.First();
            var remoteSecurityDescription = RemoteSecurityDescription = _remoteSecurityDescriptions.FirstOrDefault(x => x.CryptoSuite == localSecurityDescription.CryptoSuite);

            if (remoteSecurityDescription != null && remoteSecurityDescription.Tag == localSecurityDescription.Tag)
            {
                IsNegotiationComplete = true;

                Context = new ThreadSafeSrtpSessionContext(CreateSessionContext(localSecurityDescription, remoteSecurityDescription));

                return true;
            }

            return false;
        }

        public bool SetupRemote(List<SDPSecurityDescription> securityDescriptions, SdpType sdpType)
        {
            _remoteSecurityDescriptions = securityDescriptions;

            if (sdpType == SdpType.offer)
            {
                AcceptRemoteOffer(securityDescriptions);
                return true;
            }

            if (_localSecurityDescriptions == null || _localSecurityDescriptions.Count == 0)
            {
                throw new ApplicationException("Setup remote crypto failed. No cryto attribute in offer.");
            }

            if (_remoteSecurityDescriptions.Count == 0)
            {
                throw new ApplicationException("Setup remote crypto failed. No cryto attribute in answer.");
            }

            if (TrySelectAnswerKeys(_localSecurityDescriptions, _remoteSecurityDescriptions, out var localChoice, out var remoteChoice))
            {
                AcceptRemoteAnswer(securityDescriptions, localChoice, remoteChoice, CreateSessionContext(localChoice, remoteChoice));
                return true;
            }

            RemoteSecurityDescription = remoteChoice;
            LocalSecurityDescription = localChoice;
            return false;
        }

        /// <summary>
        /// The SRTP contexts for a pair of crypto lines: ours to protect what we send, the remote party's
        /// to unprotect what we receive. Changes nothing; throws if a line's suite or key can't be used.
        /// </summary>
        internal static SrtpSessionContext CreateSessionContext(SDPSecurityDescription localSecurityDescription, SDPSecurityDescription remoteSecurityDescription, byte[] mki = null)
        {
            // TODO: not tested
            var localProtectionProfile = SrtpProtocol.SrtpCryptoSuites[localSecurityDescription.CryptoSuite.ToString()];
            var remoteProtectionProfile = SrtpProtocol.SrtpCryptoSuites[remoteSecurityDescription.CryptoSuite.ToString()];

            var encodeRtpContext = new SrtpContext(SrtpContextType.RTP, localProtectionProfile, localSecurityDescription.KeyParams[0].Key, localSecurityDescription.KeyParams[0].Salt, mki);
            var encodeRtcpContext = new SrtpContext(SrtpContextType.RTCP, localProtectionProfile, localSecurityDescription.KeyParams[0].Key, localSecurityDescription.KeyParams[0].Salt, mki);
            var decodeRtpContext = new SrtpContext(SrtpContextType.RTP, remoteProtectionProfile, remoteSecurityDescription.KeyParams[0].Key, remoteSecurityDescription.KeyParams[0].Salt, mki);
            var decodeRtcpContext = new SrtpContext(SrtpContextType.RTCP, remoteProtectionProfile, remoteSecurityDescription.KeyParams[0].Key, remoteSecurityDescription.KeyParams[0].Salt, mki);

            return new SrtpSessionContext(encodeRtpContext, decodeRtpContext, encodeRtcpContext, decodeRtcpContext);
        }
    }
}
