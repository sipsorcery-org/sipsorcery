// SharpSRTP
// Copyright (C) 2025 Lukas Volf
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE 
// SOFTWARE.

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using SIPSorcery.Net.SharpSRTP.SRTP.Readers;
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
#if NET8_0_OR_GREATER
using HMac = System.Security.Cryptography.IncrementalHash;
using ReadOnlyBytes = System.ReadOnlySpan<byte>;
using Bytes = System.Span<byte>;
#else
using HMac = Org.BouncyCastle.Crypto.Macs.HMac;
using ReadOnlyBytes = System.ArraySegment<byte>;
using Bytes = byte[];
#endif

namespace SIPSorcery.Net.SharpSRTP.SRTP
{
    internal enum SrtpContextType
    {
        RTP,
        RTCP
    }

    internal class SsrcSrtpContext
    {
        /// <summary>
        /// The packets behind the highest index received that are still accepted, once each (RFC 3711 section 3.3.2,
        /// at least 64). As libwebrtc's, it is 1024: a packet the sender sends again after a generic NACK (RFC 4585)
        /// arrives a round trip after its successors, which at video rates is far more than 64 packets.
        /// </summary>
        public const int REPLAY_WINDOW_SIZE = 1024;

        private const int REPLAY_WINDOW_WORDS = REPLAY_WINDOW_SIZE / 64;

        /// <summary>
        /// Bit d is set once the packet with index S_l - d has been received.
        /// </summary>
        private readonly ulong[] _replayWindow = new ulong[REPLAY_WINDOW_WORDS];
        public bool LastSeqSet { get; private set; } = false;

        /// <summary>
        /// Receiver only - highest sequence number received.
        /// </summary>
        public uint S_l { get; private set; }
        public bool S_l_set { get; private set; } = false;

        /// <summary>
        /// Read-only replay check. Returns whether <paramref name="sequenceNumber"/> (a 32-bit packet
        /// index) is acceptable, WITHOUT mutating any state. Per RFC 3711 section 3.3 the replay list,
        /// s_l and ROC MUST NOT be advanced until the packet has been authenticated, so callers must do
        /// this read-only check before decryption and only call <see cref="UpdateReplayWindow"/> once
        /// the packet has authenticated.
        /// </summary>
        /// <param name="sequenceNumber">RTP/RTCP 32-bit packet index.</param>
        /// <returns>true if the packet is not a replay and is within the window; otherwise false.</returns>
        /// <remarks>https://datatracker.ietf.org/doc/html/rfc2401 Appendix C</remarks>
        public bool CheckReplayWindow(uint sequenceNumber)
        {
            // Until a packet has authenticated there is nothing to replay. Index 0 is not special: an RTP stream may
            // start at sequence number 0 - its first is random - and an SRTCP stream's first index is 0.
            if (!S_l_set)
            {
                return true;
            }

            if (sequenceNumber > S_l)
            {
                return true; /* new larger index */
            }

            var diff = (int)(S_l - sequenceNumber);
            if (diff >= REPLAY_WINDOW_SIZE)
            {
                return false; /* too old or wrapped */
            }

            if (IsReplayWindowMarked(diff))
            {
                return false; /* already seen */
            }

            return true; /* out of order but within the window and not yet seen */
        }

        /// <summary>
        /// Advances the replay window / highest-index state for an index that has already passed
        /// <see cref="CheckReplayWindow"/> AND been authenticated. Must only be called after the packet
        /// authenticates, per RFC 3711 section 3.3, otherwise an unauthenticated packet could desync the
        /// ROC for the whole stream.
        /// </summary>
        /// <param name="sequenceNumber">The 32-bit packet index that was authenticated.</param>
        public void UpdateReplayWindow(uint sequenceNumber)
        {
            if (!S_l_set)
            {
                // The first packet to authenticate starts the window, whatever its index.
                S_l = sequenceNumber;
                Array.Clear(_replayWindow, 0, REPLAY_WINDOW_WORDS);
                MarkReplayWindow(0);
                S_l_set = true;
                return;
            }

            // index 0 is marked as seen as any other: returning before it is let a replay of it through again
            if (sequenceNumber > S_l)
            {
                var diff = (int)(sequenceNumber - S_l);
                if (diff < REPLAY_WINDOW_SIZE)
                {
                    ShiftReplayWindow(diff);
                }
                else
                {
                    Array.Clear(_replayWindow, 0, REPLAY_WINDOW_WORDS); /* This packet has a "way larger" index */
                }
                MarkReplayWindow(0); /* set bit for this packet */
                S_l = sequenceNumber;
                S_l_set = true;
                return;
            }

            var d = (int)(S_l - sequenceNumber);
            if (d < REPLAY_WINDOW_SIZE)
            {
                MarkReplayWindow(d); /* mark as seen */
            }
            S_l_set = true;
        }

        private bool IsReplayWindowMarked(int distance) => (_replayWindow[distance >> 6] & (1UL << (distance & 63))) != 0;

        private void MarkReplayWindow(int distance) => _replayWindow[distance >> 6] |= 1UL << (distance & 63);

        /// <summary>
        /// Moves every mark <paramref name="distance"/> further behind the highest index, for a new highest index
        /// that far ahead. Marks that fall out of the window are dropped.
        /// </summary>
        private void ShiftReplayWindow(int distance)
        {
            int words = distance >> 6;
            int bits = distance & 63;
            for (int i = REPLAY_WINDOW_WORDS - 1; i >= 0; i--)
            {
                int source = i - words;
                ulong shifted = 0;
                if (source >= 0)
                {
                    shifted = _replayWindow[source] << bits;
                    if (bits != 0 && source > 0)
                    {
                        shifted |= _replayWindow[source - 1] >> (64 - bits);
                    }
                }
                _replayWindow[i] = shifted;
            }
        }

        /// <summary>
        /// Receiver only -- the 32-bit index (ROC * 65536 + SEQ) of a received SRTP packet, estimated from the
        /// highest index authenticated so far (RFC 3711 Appendix A). Until a packet has authenticated, the packet's
        /// own sequence number is the estimate, with ROC 0 (section 3.3.1), as libsrtp does. The state this reads
        /// is only set by <see cref="UpdateReplayWindow"/>, after authentication: a forged packet taken as the
        /// stream's start had every genuine one estimated against it, and refused, for up to 65,535 packets or for
        /// good.
        /// </summary>
        /// <param name="sequenceNumber">The packet's RTP sequence number.</param>
        public uint EstimateIndex(ushort sequenceNumber)
        {
            if (!S_l_set)
            {
                return sequenceNumber;
            }

            return SrtpContext.DetermineRtpIndex(S_l & 0xFFFF, sequenceNumber, S_l >> 16);
        }

        /// <summary>
        /// Sender only -- sets the SRTCP index of the next packet protected on this SSRC.
        /// </summary>
        public void SetSequence(uint sequenceNumber)
        {
            S_l = sequenceNumber;
            S_l_set = true;
        }

        /// <summary>
        /// Sender only -- the highest 32-bit packet index (ROC * 65536 + SEQ) protected so far on
        /// this SSRC. Per RFC 3711 section 3.2.1 each SRTP stream keeps its own ROC; SSRCs sharing an
        /// SrtpContext (e.g. audio + video bundled on one DTLS-SRTP transport) are tracked apart.
        /// </summary>
        public uint OutboundHighestIndex { get; private set; }

        /// <summary>
        /// Sender only -- whether <see cref="OutboundHighestIndex"/> holds a packet index yet.
        /// </summary>
        public bool OutboundHighestIndexSet { get; private set; }

        /// <summary>
        /// Sender only -- the rollover counter (ROC) of the highest packet index protected so far on
        /// this SSRC. Setting it keeps the low 16 bits (the sequence number) of that index.
        /// </summary>
        public uint OutboundRoc
        {
            get => OutboundHighestIndex >> 16;
            set => OutboundHighestIndex = (value << 16) | (OutboundHighestIndex & 0xFFFF);
        }

        /// <summary>
        /// Sender only -- the 32-bit packet index to protect an RTP packet with sequence number
        /// <paramref name="sequenceNumber"/>. The ROC is estimated from the highest index sent so far,
        /// the same way the receiver estimates it (RFC 3711 section 3.3.1 and Appendix A), rather than
        /// incremented when 0xFFFF is sent. Packets sent with explicit sequence numbers can skip 0xFFFF
        /// or send it again (a NACK retransmission after the wrap); counting 0xFFFF put the ROC one
        /// behind or one ahead of the receiver's, and nothing authenticated after the wrap.
        /// Does not change any state; call <see cref="UpdateOutboundIndex"/> once the packet is protected.
        /// </summary>
        public uint GetOutboundIndex(ushort sequenceNumber)
        {
            if (!OutboundHighestIndexSet)
            {
                // The first packet starts the stream at ROC 0, whatever its sequence number.
                return (uint)SrtpContext.GenerateRtpIndex(OutboundRoc, sequenceNumber);
            }

            var highestSeq = (ushort)(OutboundHighestIndex & 0xFFFF);
            var highestRoc = OutboundHighestIndex >> 16;

            if (highestRoc == 0 && (long)sequenceNumber - highestSeq > 32768)
            {
                // A packet from "before" the start of the stream: there is no ROC -1, so keep ROC 0.
                return sequenceNumber;
            }

            return SrtpContext.DetermineRtpIndex(highestSeq, sequenceNumber, highestRoc);
        }

        /// <summary>
        /// Sender only -- records that <paramref name="index"/> has been protected. The highest index
        /// only moves forward, so a retransmission of an older packet keeps the ROC it was sent with.
        /// </summary>
        public void UpdateOutboundIndex(uint index)
        {
            if (!OutboundHighestIndexSet || index > OutboundHighestIndex)
            {
                OutboundHighestIndex = index;
                OutboundHighestIndexSet = true;
            }
        }
    }

    /// <summary>
    /// SRTP context used for protecting/unprotecting RTP/RTCP packets as defined in RFC 3711.
    /// </summary>
    internal class SrtpContext : ISrtpContext
    {
        public Dictionary<uint, SsrcSrtpContext> ReplayProtection { get; } = new Dictionary<uint, SsrcSrtpContext>();

        public const int ERROR_GENERIC = -1;
        public const int ERROR_UNSUPPORTED_CIPHER = -2;
        public const int ERROR_HMAC_CHECK_FAILED = -3;
        public const int ERROR_REPLAY_CHECK_FAILED = -4;
        public const int ERROR_MASTER_KEY_ROTATION_REQUIRED = -5;
        public const int ERROR_MKI_CHECK_FAILED = -6;

        public const uint E_FLAG = 0x80000000;

        private readonly SrtpContextType _contextType;

        public SrtpContextType ContextType { get { return _contextType; } }

        public event EventHandler<EventArgs> OnRekeyingRequested;

        public HMac HMAC { get; private set; }
        public IBlockCipher PayloadCTR { get; private set; }
        public IBlockCipher PayloadF8 { get; private set; }
        public IAeadBlockCipher PayloadAEAD { get; private set; }
#if NET8_0_OR_GREATER
        /// <summary>
        /// Does the work of <see cref="PayloadAEAD"/> for the single AEAD_AES and AEAD_ARIA GCM ciphers.
        /// </summary>
        private Encryption.GcmEngine _payloadGcm;
#endif

        public byte[] Iv12 { get; } = new byte[Encryption.AEAD.BLOCK_SIZE];
        public byte[] Iv16 { get; } = new byte[Encryption.CTR.BLOCK_SIZE];

        public IBlockCipher HeaderCTR { get; private set; }
        public IBlockCipher HeaderF8 { get; private set; }

        public SrtpProtectionProfileConfiguration ProtectionProfile { get; set; }
        public SrtpCiphers Cipher { get; set; }
        public SrtpAuth Auth { get; set; }

        public ReadOnlyMemory<byte> MasterKey { get; set; }
        public ReadOnlyMemory<byte> MasterSalt { get; set; }

        /// <summary>
        /// Rollover counter.
        /// </summary>
        /// <summary>
        /// DEPRECATED. RFC 3711 section 3.2.1 specifies that the rollover
        /// counter is per-SSRC, not per-SrtpContext. Use
        /// <see cref="SsrcSrtpContext.OutboundRoc"/> on the per-SSRC
        /// context returned from <see cref="ReplayProtection"/> instead.
        /// This property is retained as a settable field for binary
        /// compatibility but is no longer read or written by ProtectRtp
        /// or UnprotectRtp.
        /// </summary>
        public uint Roc { get; set; } = 0;

        private long _masterKeySentCounter = 0;

        /// <summary>
        /// Specified how many times was the current master key used.
        /// </summary>
        public long MasterKeySentCounter { get { return _masterKeySentCounter; } }

        /// <summary>
        /// Key derivation rate.
        /// </summary>
        public ulong KeyDerivationRate { get; set; }

        /// <summary>
        /// From, To values, specifying the lifetime for a master key.
        /// </summary>
        //public int From { get; set; }
        //public int To { get; set; }

        /// <summary>
        /// Master Key Identifier.
        /// </summary>
        public ReadOnlyMemory<byte> Mki { get; private set; }

        /// <summary>
        /// The byte-length of the session keys for encryption.
        /// </summary>
        public int N_e { get; set; }

        /// <summary>
        /// Session key for encryption.
        /// </summary>
        public byte[] K_e { get; set; }

        /// <summary>
        /// The byte-length of k_s.
        /// </summary>
        public int N_s { get; set; }

        /// <summary>
        /// Session salting key.
        /// </summary>
        public byte[] K_s { get; set; }

        /// <summary>
        /// Session key for RTP header encyption. Not used in RTCP.
        /// </summary>
        public byte[] K_he { get; set; }

        /// <summary>
        /// Session salt for header encryption.
        /// </summary>
        public byte[] K_hs { get; set; }

        /// <summary>
        /// Gets or sets the encryption mask applied to RTP header extensions.
        /// </summary>
        /// <remarks>The encryption mask is used to protect the contents of RTP header extensions. If set to null, header extensions will not be encrypted.</remarks>
        public byte[] RtpHeaderExtensionsEncryptionMask { get; set; } = null;

        /// <summary>
        /// The byte-length of the session keys for authentication.
        /// </summary>
        public int N_a { get; set; }

        /// <summary>
        /// The session message authentication key.
        /// </summary>
        public byte[] K_a { get; set; }

        /// <summary>
        /// The byte-length of the output authentication tag.
        /// </summary>
        public int N_tag { get; set; }

        /// <summary>
        /// SRTP_PREFIX_LENGTH SHALL be zero for HMAC-SHA1.
        /// </summary>
        public int SRTP_PREFIX_LENGTH { get; set; } = 0;

        public SrtpContext(SrtpContextType contextType, SrtpProtectionProfileConfiguration protectionProfile, ReadOnlyMemory<byte> masterKey, ReadOnlyMemory<byte> masterSalt, ReadOnlyMemory<byte> mki = default)
        {
            this._contextType = contextType;
            this.ProtectionProfile = protectionProfile ?? throw new ArgumentNullException(nameof(protectionProfile));
            this.MasterKey = masterKey;
            this.MasterSalt = masterSalt;
            this.Mki = mki;

            Cipher = protectionProfile.Cipher;
            Auth = protectionProfile.Auth;
            N_e = protectionProfile.CipherKeyLength >> 3;
            N_a = protectionProfile.AuthKeyLength >> 3;
            N_s = protectionProfile.CipherSaltLength >> 3;
            N_tag = protectionProfile.AuthTagLength >> 3;
            SRTP_PREFIX_LENGTH = protectionProfile.SrtpPrefixLength;

            DeriveSessionKeys();
        }

        public virtual void DeriveSessionKeys(ulong index = 0)
        {
            var labelBaseValue = _contextType == SrtpContextType.RTP ? 0 : 3;

            switch (Cipher)
            {
                case SrtpCiphers.NULL:
                case SrtpCiphers.AES_128_F8:
                case SrtpCiphers.AES_128_CM:
                case SrtpCiphers.AES_192_CM:
                case SrtpCiphers.AES_256_CM:
                case SrtpCiphers.AEAD_AES_128_GCM:
                case SrtpCiphers.AEAD_AES_256_GCM:
                case SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM:
                case SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM:
                    {
                        var aesKeys = Encryption.AES.CreateEngine();
                        this.K_e = GenerateSessionKey(aesKeys, Cipher, MasterKey, MasterSalt, N_e, labelBaseValue + 0, index, KeyDerivationRate, Iv16);
                        this.K_a = GenerateSessionKey(aesKeys, Cipher, MasterKey, MasterSalt, N_a, labelBaseValue + 1, index, KeyDerivationRate, Iv16);
                        this.K_s = GenerateSessionKey(aesKeys, Cipher, MasterKey, MasterSalt, N_s, labelBaseValue + 2, index, KeyDerivationRate, Iv16);
                        this.K_he = GenerateSessionKey(aesKeys, Cipher, MasterKey, MasterSalt, N_e, 6, index, KeyDerivationRate, Iv16);
                        this.K_hs = GenerateSessionKey(aesKeys, Cipher, MasterKey, MasterSalt, N_s, 7, index, KeyDerivationRate, Iv16);

                        if (Cipher >= SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM)
                        {
                            var aesPayload = Encryption.AES.CreateEngine();
                            aesPayload.Init(true, new KeyParameter(K_e, K_e.Length / 2, K_e.Length / 2));
                            this.PayloadCTR = aesPayload;

                            var aesHeader = Encryption.AES.CreateEngine();
                            aesHeader.Init(true, new KeyParameter(K_he, K_he.Length / 2, K_he.Length / 2));
                            this.HeaderCTR = aesHeader;
                        }
                        else
                        {
                            var aesPayload = Encryption.AES.CreateEngine();
                            aesPayload.Init(true, new KeyParameter(K_e));
                            this.PayloadCTR = aesPayload;

                            var aesHeader = Encryption.AES.CreateEngine();
                            aesHeader.Init(true, new KeyParameter(K_he));
                            this.HeaderCTR = aesHeader;
                        }

                        if (Cipher == SrtpCiphers.AES_128_F8)
                        {
                            this.PayloadF8 = Encryption.F8.CreateIvEngine(K_e, K_s);
                            this.HeaderF8 = Encryption.F8.CreateIvEngine(K_he, K_hs);
                        }
                        else if (Cipher == SrtpCiphers.AEAD_AES_128_GCM || Cipher == SrtpCiphers.AEAD_AES_256_GCM)
                        {
                            this.PayloadAEAD = new GcmBlockCipher(Encryption.AES.CreateEngine());
#if NET8_0_OR_GREATER
                            if (Encryption.GcmEngine.IsSupported)
                            {
                                this._payloadGcm = new Encryption.GcmEngine(Encryption.AES.CreateEngine(), K_e, N_tag);
                            }
#endif
                        }
                        else if (Cipher == SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM || Cipher == SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM)
                        {
                            this.PayloadAEAD = new GcmBlockCipher(Encryption.AES.CreateEngine());
                        }
                    }
                    break;

                case SrtpCiphers.ARIA_128_CTR:
                case SrtpCiphers.ARIA_256_CTR:
                case SrtpCiphers.AEAD_ARIA_128_GCM:
                case SrtpCiphers.AEAD_ARIA_256_GCM:
                    {
                        var ariaKeys = new AriaEngine();
                        this.K_e = GenerateSessionKey(ariaKeys, Cipher, MasterKey, MasterSalt, N_e, labelBaseValue + 0, index, KeyDerivationRate, Iv16);
                        this.K_a = GenerateSessionKey(ariaKeys, Cipher, MasterKey, MasterSalt, N_a, labelBaseValue + 1, index, KeyDerivationRate, Iv16);
                        this.K_s = GenerateSessionKey(ariaKeys, Cipher, MasterKey, MasterSalt, N_s, labelBaseValue + 2, index, KeyDerivationRate, Iv16);
                        this.K_he = GenerateSessionKey(ariaKeys, Cipher, MasterKey, MasterSalt, N_e, 6, index, KeyDerivationRate, Iv16);
                        this.K_hs = GenerateSessionKey(ariaKeys, Cipher, MasterKey, MasterSalt, N_s, 7, index, KeyDerivationRate, Iv16);

                        var ariaPayload = new AriaEngine();
                        ariaPayload.Init(true, new KeyParameter(K_e));
                        this.PayloadCTR = ariaPayload;

                        var ariaHeader = new AriaEngine();
                        ariaHeader.Init(true, new KeyParameter(K_he));
                        this.HeaderCTR = ariaHeader;

                        if (Cipher == SrtpCiphers.AEAD_ARIA_128_GCM || Cipher == SrtpCiphers.AEAD_ARIA_256_GCM)
                        {
                            this.PayloadAEAD = new GcmBlockCipher(new AriaEngine());
#if NET8_0_OR_GREATER
                            if (Encryption.GcmEngine.IsSupported)
                            {
                                this._payloadGcm = new Encryption.GcmEngine(new AriaEngine(), K_e, N_tag);
                            }
#endif
                        }
                    }
                    break;

                case SrtpCiphers.SEED_128_CTR:
                case SrtpCiphers.SEED_128_CCM:
                case SrtpCiphers.SEED_128_GCM:
                    {
                        var seedKeys = new SeedEngine();
                        this.K_e = GenerateSessionKey(seedKeys, Cipher, MasterKey, MasterSalt, N_e, labelBaseValue + 0, index, KeyDerivationRate, Iv16);
                        this.K_a = GenerateSessionKey(seedKeys, Cipher, MasterKey, MasterSalt, N_a, labelBaseValue + 1, index, KeyDerivationRate, Iv16);
                        this.K_s = GenerateSessionKey(seedKeys, Cipher, MasterKey, MasterSalt, N_s, labelBaseValue + 2, index, KeyDerivationRate, Iv16);
                        this.K_he = GenerateSessionKey(seedKeys, Cipher, MasterKey, MasterSalt, N_e, 6, index, KeyDerivationRate, Iv16);
                        this.K_hs = GenerateSessionKey(seedKeys, Cipher, MasterKey, MasterSalt, N_s, 7, index, KeyDerivationRate, Iv16);

                        var seedPayload = new SeedEngine();
                        seedPayload.Init(true, new KeyParameter(K_e));
                        this.PayloadCTR = seedPayload;

                        var seedHeader = new AriaEngine();
                        seedHeader.Init(true, new KeyParameter(K_he));
                        this.HeaderCTR = seedHeader;

                        if (Cipher == SrtpCiphers.SEED_128_CCM)
                        {
                            this.PayloadAEAD = new CcmBlockCipher(new SeedEngine());
                        }
                        else if (Cipher == SrtpCiphers.SEED_128_GCM)
                        {
                            this.PayloadAEAD = new GcmBlockCipher(new SeedEngine());
                        }
                    }
                    break;

                default:
                    throw new NotSupportedException($"Unsupported cipher {Cipher.ToString()}!");

            }

            switch (Auth)
            {
                case SrtpAuth.NONE:
                    break;

                case SrtpAuth.HMAC_SHA1:
                    this.HMAC = Authentication.HMAC.Create(K_a);
                    break;

                default:
                    throw new NotSupportedException($"Unsupported auth {Auth.ToString()}!");
            }
        }

        public static byte[] GenerateSessionKey(IBlockCipher engineKeys, SrtpCiphers cipher, ReadOnlyMemory<byte> masterKey, ReadOnlyMemory<byte> masterSalt, int length, int label, ulong index, ulong kdr, byte[] iv)
        {
            var key = GC.AllocateUninitializedArray<byte>(length);
            switch (cipher)
            {
                case SrtpCiphers.NULL:
                case SrtpCiphers.AES_128_CM:
                case SrtpCiphers.AES_128_F8:
                case SrtpCiphers.AES_192_CM:
                case SrtpCiphers.AES_256_CM:
                case SrtpCiphers.AEAD_AES_128_GCM:
                case SrtpCiphers.AEAD_AES_256_GCM:
                case SrtpCiphers.ARIA_128_CTR:
                case SrtpCiphers.ARIA_256_CTR:
                case SrtpCiphers.AEAD_ARIA_128_GCM:
                case SrtpCiphers.AEAD_ARIA_256_GCM:
                case SrtpCiphers.SEED_128_CTR:
                case SrtpCiphers.SEED_128_CCM:
                case SrtpCiphers.SEED_128_GCM:
                    {
                        engineKeys.Init(true, KeyParameter.Create(masterKey));
                        Encryption.CTR.GenerateSessionKeyIV(masterSalt, index, kdr, (byte)label, iv);
                        Encryption.CTR.Encrypt(engineKeys, key, key, iv);
                    }
                    break;

                case SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM:
                case SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM:
                    {
                        var innerSalt = masterSalt.Slice(0, masterSalt.Length / 2);
                        var innerKey = masterKey.Slice(0, masterKey.Length / 2);

                        Encryption.CTR.GenerateSessionKeyIV(innerSalt, index, kdr, (byte)label, iv);
                        engineKeys.Init(true, KeyParameter.Create(innerKey));
                        var halfLen = key.Length / 2;
                        Encryption.CTR.Encrypt(engineKeys, key.AsSpan(0, halfLen), key.AsSpan(0, halfLen), iv);

                        var outerSalt = masterSalt.Slice(masterSalt.Length / 2);
                        var outerKey = masterKey.Slice(masterKey.Length / 2);

                        Encryption.CTR.GenerateSessionKeyIV(outerSalt, index, kdr, (byte)label, iv);
                        engineKeys.Init(true, KeyParameter.Create(outerKey));
                        Encryption.CTR.Encrypt(engineKeys, key.AsSpan(halfLen), key.AsSpan(halfLen), iv);
                    }
                    break;

                default:
                    throw new NotSupportedException($"Unsupported cipher {cipher.ToString()}!");
            }

            return key;
        }

        public virtual int CalculateRequiredSrtpPayloadLength(int rtpLen)
        {
            var context = this;
            var mki = context.Mki;
            return rtpLen + mki.Length + context.N_tag + (Cipher >= SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM ? 1 : 0);
        }

        public virtual int ProtectRtp(ReadOnlyBytes input, Bytes output, out int outputBufferLength)
        {
            var context = this;
            var length = input.Length;

#if !NET8_0_OR_GREATER
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }
#endif

            if (output.Length < CalculateRequiredSrtpPayloadLength(length))
            {
                throw new ArgumentOutOfRangeException($"{nameof(ProtectRtp)} failed, {nameof(output)} buffer is too small!");
            }

            if (!context.IncrementMasterKeyUseCounter())
            {
                outputBufferLength = 0;
                return ERROR_MASTER_KEY_ROTATION_REQUIRED;
            }

            var ssrc = RtpReader.ReadSsrc(input);
            var sequenceNumber = RtpReader.ReadSequenceNumber(input);
            var offset = RtpReader.ReadHeaderLen(input);

            // RFC 3711 section 3.2.1 -- ROC is per-SSRC. Look up (or initialise)
            // the per-SSRC context for this stream. Audio + video bundled
            // on the same transport share this SrtpContext but MUST have
            // independent rollover counters; conflating them via a single
            // context-wide Roc field caused all streams sharing the
            // context to have their keystream desynchronise from the
            // receiver whenever ANY stream's sequence number wrapped.
            SsrcSrtpContext outboundCtx;
            if (!context.ReplayProtection.TryGetValue(ssrc, out outboundCtx))
            {
                outboundCtx = new SsrcSrtpContext();
                context.ReplayProtection.Add(ssrc, outboundCtx);
            }
            // Estimate the ROC from the highest index sent, as the receiver does, so packets sent with
            // explicit sequence numbers (gaps, NACK retransmissions) keep the receiver's ROC.
            var packetIndex = outboundCtx.GetOutboundIndex(sequenceNumber);
            var roc = packetIndex >> 16;
            var index = (ulong)packetIndex;

            // copy header from input to output
            input.Slice(0, offset).CopyTo(output.Slice(0, offset));

            // RFC6904
            var rtpExtensionsMask = RtpHeaderExtensionsEncryptionMask;
            if (rtpExtensionsMask != null && rtpExtensionsMask.Length > 0)
            {
                int extLen = RtpReader.ReadExtensionsLength(input);
                if (extLen <= 0)
                {
                    throw new InvalidOperationException("RTP header extensions encryption mask is set, but the RTP packet does not contain any header extensions!");
                }

                var rtpExtensionsOffset = RtpReader.ReadHeaderLenWithoutExtensions(input) + 4; // 4 bytes of "defined by profile" and "length" fields
                var ret = ProtectUnprotectRtpHeaderExtensions(input, output.Slice(rtpExtensionsOffset, extLen), rtpExtensionsMask, ssrc, roc, index);
                if (ret != 0)
                {
                    outputBufferLength = 0;
                    return ret;
                }
            }

            switch (context.Cipher)
            {
                case SrtpCiphers.NULL:
                    input.Slice(offset, length - offset).CopyTo(output.Slice(offset, length - offset));
                    break;

                case SrtpCiphers.AES_128_F8:
                    {
                        SRTP.Encryption.F8.GenerateRtpMessageKeyIV(context.PayloadF8, input, roc, context.Iv16);
                        SRTP.Encryption.F8.Encrypt(context.PayloadCTR, input.Slice(offset, length - offset), output.Slice(offset, length - offset), context.Iv16);
                    }
                    break;

                case SrtpCiphers.AES_128_CM:
                case SrtpCiphers.AES_192_CM:
                case SrtpCiphers.AES_256_CM:
                case SrtpCiphers.ARIA_128_CTR:
                case SrtpCiphers.ARIA_256_CTR:
                case SrtpCiphers.SEED_128_CTR:
                    {
                        SRTP.Encryption.CTR.GenerateMessageKeyIV(context.K_s, ssrc, index, context.Iv16);
                        SRTP.Encryption.CTR.Encrypt(context.PayloadCTR, input.Slice(offset, length - offset), output.Slice(offset, length - offset), context.Iv16);
                    }
                    break;

                case SrtpCiphers.AEAD_AES_128_GCM:
                case SrtpCiphers.AEAD_AES_256_GCM:
                case SrtpCiphers.AEAD_ARIA_128_GCM:
                case SrtpCiphers.AEAD_ARIA_256_GCM:
                case SrtpCiphers.SEED_128_CCM:
                case SrtpCiphers.SEED_128_GCM:
                    {
                        SRTP.Encryption.AEAD.GenerateMessageKeyIV(context.K_s, ssrc, index, context.Iv12);
                        EncryptAead(true, input.Slice(offset, length - offset), output, offset, output.Slice(0, offset));
                        length += context.N_tag;
                    }
                    break;

                case SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM:
                case SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM:
                    {
                        // form a synthetic RTP packet
                        var rtpHeaderLength = RtpReader.ReadHeaderLenWithoutExtensions(input);
                        var rtpExtensionsLength = RtpReader.ReadExtensionsLength(input);
                        var syntheticRtpPacketLen = length - rtpExtensionsLength + (context.N_tag / 2);
                        var syntheticRtpPacket = ArrayPool<byte>.Shared.Rent(syntheticRtpPacketLen);

                        try
                        {
                            // copy header without extensions
                            input.Slice(0, rtpHeaderLength).CopyTo(syntheticRtpPacket.AsSpan(0, rtpHeaderLength));

                            // set X bit to 0
                            syntheticRtpPacket[0] &= 0xEF;

                            // copy the original payload
                            input.Slice(offset, length - offset).CopyTo(syntheticRtpPacket.AsSpan(rtpHeaderLength, length - offset));

                            // apply inner cryptographic algorithm
                            var innerK_e = KeyParameter.Create(context.K_e.Slice(0, context.K_e.Length / 2));
                            var innerK_s = context.K_s.AsSpan(0, context.K_s.Length / 2);
                            SRTP.Encryption.AEAD.GenerateMessageKeyIV(innerK_s, ssrc, index, context.Iv12);
                            SRTP.Encryption.AEAD.Encrypt(context.PayloadAEAD, true, syntheticRtpPacket.Slice(rtpHeaderLength, length - rtpExtensionsLength - rtpHeaderLength), syntheticRtpPacket.Slice(rtpHeaderLength, syntheticRtpPacketLen - rtpHeaderLength), context.Iv12, innerK_e, context.N_tag / 2, syntheticRtpPacket.Slice(0, rtpHeaderLength));

                            // copy the protected payload back to the output buffer
                            syntheticRtpPacket.AsSpan(rtpHeaderLength, syntheticRtpPacketLen - rtpHeaderLength).CopyTo(output.Slice(offset, syntheticRtpPacketLen - rtpHeaderLength));
                            length += context.N_tag / 2;

                            // append OHB
                            output[length] = 0; // all empty OHB

                            length += 1;

                            // apply outer cryptographic algorithm
                            var outerK_e = KeyParameter.Create(context.K_e.Slice(context.K_e.Length / 2));
                            var outerK_s = context.K_s.AsSpan(context.K_s.Length / 2);
                            SRTP.Encryption.AEAD.GenerateMessageKeyIV(outerK_s, ssrc, index, context.Iv12);

                            SRTP.Encryption.AEAD.Encrypt(context.PayloadAEAD, true, output.Slice(offset, length - offset), output.Slice(offset), context.Iv12, outerK_e, context.N_tag / 2, output.Slice(0, offset));
                            length += context.N_tag / 2;
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(syntheticRtpPacket);
                        }
                    }
                    break;

                default:
                    {
                        outputBufferLength = 0;
                        return ERROR_UNSUPPORTED_CIPHER;
                    }
            }

            var mki = context.Mki;
            if (context.Auth != SrtpAuth.NONE)
            {
                // the ROC is authenticated but not sent: the MKI and the tag take its place
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(length, 4), roc);
                SRTP.Authentication.HMAC.GenerateAuthTag(context.HMAC, output.Slice(0, length + 4), output.Slice(length + mki.Length, context.N_tag));
            }

            if (mki.Length > 0)
            {
                mki.Span.CopyTo(output.Slice(length, mki.Length));
                length += mki.Length;
            }

            if (context.Auth != SrtpAuth.NONE)
            {
                length += context.N_tag;
            }

            // The packet is protected: advance the highest sent index (RFC 3711 section 3.3.1).
            outboundCtx.UpdateOutboundIndex(packetIndex);

            outputBufferLength = length;

            return 0;
        }

        /// <summary>
        /// Encrypts or decrypts with the payload key of a single AEAD cipher and the IV in <see cref="Iv12"/>. Throws
        /// if the packet isn't authentic, see <see cref="Encryption.AEAD.IsAuthenticationFailure"/>.
        /// </summary>
        private void EncryptAead(bool encrypt, ReadOnlyBytes input, Bytes output, int outputOffset, ReadOnlyBytes associatedData)
        {
#if NET8_0_OR_GREATER
            if (_payloadGcm != null)
            {
                _payloadGcm.Encrypt(encrypt, input, output.Slice(outputOffset), Iv12, associatedData);
                return;
            }
#endif
            SRTP.Encryption.AEAD.Encrypt(PayloadAEAD, encrypt, input, output.Slice(outputOffset), Iv12, K_e, N_tag, associatedData);
        }

        public int ProtectUnprotectRtpHeaderExtensions(ReadOnlySpan<byte> payload, Span<byte> rtpExtensions, ReadOnlySpan<byte> rtpExtensionsMask, uint ssrc, uint roc, ulong index)
        {
            var context = this;

            var rtpExtensionsEncrypted = ArrayPool<byte>.Shared.Rent(rtpExtensions.Length);

            try
            {
                // in case of Double AEAD, this should use the outer cryptographic key
                switch (context.Cipher)
                {
                    case SrtpCiphers.NULL:
                        return 0;

                    case SrtpCiphers.AES_128_F8:
                        {
                            SRTP.Encryption.F8.GenerateRtpMessageKeyIV(context.HeaderF8, payload, roc, context.Iv16);
                            SRTP.Encryption.F8.Encrypt(context.HeaderCTR, rtpExtensions, rtpExtensionsEncrypted.AsSpan(0, rtpExtensions.Length), context.Iv16);
                        }
                        break;

                    case SrtpCiphers.AES_128_CM:
                    case SrtpCiphers.AES_192_CM:
                    case SrtpCiphers.AES_256_CM:
                    case SrtpCiphers.ARIA_128_CTR:
                    case SrtpCiphers.ARIA_256_CTR:
                    case SrtpCiphers.SEED_128_CTR:
                    case SrtpCiphers.AEAD_AES_128_GCM:
                    case SrtpCiphers.AEAD_AES_256_GCM:
                    case SrtpCiphers.AEAD_ARIA_128_GCM:
                    case SrtpCiphers.AEAD_ARIA_256_GCM:
                    case SrtpCiphers.SEED_128_CCM:
                    case SrtpCiphers.SEED_128_GCM:
                        {
                            SRTP.Encryption.CTR.GenerateMessageKeyIV(context.K_hs, ssrc, index, context.Iv16);
                            SRTP.Encryption.CTR.Encrypt(context.HeaderCTR, rtpExtensions, rtpExtensionsEncrypted.AsSpan(0, rtpExtensions.Length), context.Iv16);
                        }
                        break;

                    case SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM:
                    case SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM:
                        {
                            var outerK_hs = context.K_hs.AsSpan(context.K_hs.Length / 2);
                            SRTP.Encryption.CTR.GenerateMessageKeyIV(outerK_hs, ssrc, index, context.Iv16);
                            SRTP.Encryption.CTR.Encrypt(context.HeaderCTR, rtpExtensions, rtpExtensionsEncrypted.AsSpan(0, rtpExtensions.Length), context.Iv16);
                        }
                        break;

                    default:
                        return ERROR_UNSUPPORTED_CIPHER;
                }

                for (var i = 0; i < rtpExtensions.Length; i++)
                {
                    // EncryptedHeader = (Encrypt(Key, Plaintext) AND MASK) OR (Plaintext AND (NOT MASK))
                    rtpExtensions[i] = unchecked((byte)((rtpExtensionsEncrypted[i] & rtpExtensionsMask[i]) | (rtpExtensions[i] & ~rtpExtensionsMask[i])));
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rtpExtensionsEncrypted);
            }

            return 0;
        }

        public virtual int UnprotectRtp(ReadOnlyBytes input, Bytes output, out int outputBufferLength)
        {
            var context = this;
            var length = input.Length;

#if !NET8_0_OR_GREATER
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }
#endif

            ReadOnlySpan<byte> inputSpan = input;
            var mki = context.Mki;

            var mkiSpan = mki.Span;
            for (var i = 0; i < mki.Length; i++)
            {
                if (inputSpan[length - mki.Length - context.N_tag + i] != mkiSpan[i])
                {
                    outputBufferLength = 0;
                    return ERROR_MKI_CHECK_FAILED;
                }
            }

            if (!context.IncrementMasterKeyUseCounter())
            {
                outputBufferLength = 0;
                return ERROR_MASTER_KEY_ROTATION_REQUIRED;
            }

            var ssrc = RtpReader.ReadSsrc(input);
            var sequenceNumber = RtpReader.ReadSequenceNumber(input);

            // A new SSRC's context is kept only once its packet has authenticated (as libsrtp keeps a stream
            // cloned from its template): stored before, every forged packet with a made-up SSRC left one behind.
            var isNewSsrc = !context.ReplayProtection.TryGetValue(ssrc, out var ssrcContext);
            if (isNewSsrc)
            {
                ssrcContext = new SsrcSrtpContext();
            }

            // Derive ROC/index for this packet from the last authenticated index. RFC 3711 section 3.3.1.
            var index = ssrcContext.EstimateIndex(sequenceNumber);
            var roc = index >> 16;

            if (context.Auth != SrtpAuth.NONE)
            {
                var authenticatedLen = length - mki.Length - context.N_tag;
                // hashing the ROC with a second call costs more than this copy
                var msgAuth = ArrayPool<byte>.Shared.Rent(authenticatedLen + 4);
                try
                {
                    input.Slice(0, authenticatedLen).CopyTo(msgAuth.AsSpan(0, authenticatedLen));
                    BinaryPrimitives.WriteUInt32BigEndian(msgAuth.AsSpan(authenticatedLen, 4), roc);

                    if (!SRTP.Authentication.HMAC.VerifyAuthTag(context.HMAC, msgAuth.Slice(0, authenticatedLen + 4), inputSpan.Slice(authenticatedLen + mki.Length, context.N_tag)))
                    {
                        outputBufferLength = 0;
                        return ERROR_HMAC_CHECK_FAILED;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(msgAuth);
                }
            }

            var offset = RtpReader.ReadHeaderLen(input);

            // Read-only replay check. The window/ROC state is NOT advanced here; that only happens once
            // the packet has authenticated (UpdateReplayWindow below). RFC 3711 section 3.3.
            if (!ssrcContext.CheckReplayWindow(index))
            {
                outputBufferLength = 0;
                return ERROR_REPLAY_CHECK_FAILED;
            }

            try
            {
                switch (context.Cipher)
                {
                    case SrtpCiphers.NULL:
                        {
                            var dataLen = length - mki.Length - context.N_tag;
                            input.Slice(0, dataLen).CopyTo(output.Slice(0, dataLen));
                            outputBufferLength = dataLen;
                        }
                        break;

                    case SrtpCiphers.AES_128_F8:
                        {
                            SRTP.Encryption.F8.GenerateRtpMessageKeyIV(context.PayloadF8, input, roc, context.Iv16);
                            var decLen = length - mki.Length - context.N_tag;
                            input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                            SRTP.Encryption.F8.Encrypt(context.PayloadCTR, input.Slice(offset, decLen - offset), output.Slice(offset, decLen - offset), context.Iv16);
                            outputBufferLength = decLen;
                        }
                        break;

                    case SrtpCiphers.AES_128_CM:
                    case SrtpCiphers.AES_192_CM:
                    case SrtpCiphers.AES_256_CM:
                    case SrtpCiphers.ARIA_128_CTR:
                    case SrtpCiphers.ARIA_256_CTR:
                    case SrtpCiphers.SEED_128_CTR:
                        {
                            SRTP.Encryption.CTR.GenerateMessageKeyIV(context.K_s, ssrc, index, context.Iv16);
                            var decLen = length - mki.Length - context.N_tag;
                            input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                            SRTP.Encryption.CTR.Encrypt(context.PayloadCTR, input.Slice(offset, decLen - offset), output.Slice(offset, decLen - offset), context.Iv16);
                            outputBufferLength = decLen;
                        }
                        break;

                    case SrtpCiphers.AEAD_AES_128_GCM:
                    case SrtpCiphers.AEAD_AES_256_GCM:
                    case SrtpCiphers.AEAD_ARIA_128_GCM:
                    case SrtpCiphers.AEAD_ARIA_256_GCM:
                    case SrtpCiphers.SEED_128_CCM:
                    case SrtpCiphers.SEED_128_GCM:
                        {
                            SRTP.Encryption.AEAD.GenerateMessageKeyIV(context.K_s, ssrc, index, context.Iv12);
                            input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                            EncryptAead(false, input.Slice(offset, length - mki.Length - offset), output, offset, input.Slice(0, offset));
                            outputBufferLength = length - mki.Length - context.N_tag;
                        }
                        break;

                    case SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM:
                    case SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM:
                        {
                            // apply outer cryptographic algorithm
                            var outerK_e = KeyParameter.Create(context.K_e.Slice(context.K_e.Length / 2));
                            var outerK_s = context.K_s.AsSpan(context.K_s.Length / 2);
                            SRTP.Encryption.AEAD.GenerateMessageKeyIV(outerK_s, ssrc, index, context.Iv12);
                            SRTP.Encryption.AEAD.Encrypt(context.PayloadAEAD, false, input.Slice(offset, length - mki.Length - offset), output.Slice(offset), context.Iv12, outerK_e, context.N_tag / 2, input.Slice(0, offset));

                            // copy header from input to output
                            input.Slice(0, offset).CopyTo(output.Slice(0, offset));

                            // calculate OHB size - it can now be larger than 1 byte if it was modified
                            var lastOhbByteIndex = length - mki.Length - context.N_tag / 2 - 1;
                            var ohbConfig = output[lastOhbByteIndex];
                            var ohbLength = 1;
                            if ((ohbConfig & 0x01) == 0x01)
                            {
                                ohbLength += 2;
                            }
                            if ((ohbConfig & 0x02) == 0x02)
                            {
                                ohbLength += 1;
                            }

                            // form a synthetic RTP packet
                            var rtpHeaderLength = RtpReader.ReadHeaderLenWithoutExtensions(output);
                            var rtpExtensionsLength = RtpReader.ReadExtensionsLength(output);
                            var syntheticRtpPacketLen = length - rtpExtensionsLength - (context.N_tag / 2) - ohbLength;
                            var syntheticRtpPacket = ArrayPool<byte>.Shared.Rent(syntheticRtpPacketLen);

                            try
                            {
                                // copy header without extensions
                                output.Slice(0, rtpHeaderLength).CopyTo(syntheticRtpPacket.AsSpan(0, rtpHeaderLength));

                                // preserve incoming x bit
                                byte outerFirstByte = output[0];

                                // set X bit to 0
                                syntheticRtpPacket[0] &= 0xEF;

                                // restore original header values from the OHB
                                if ((ohbConfig & 0x01) == 0x01)
                                {
                                    syntheticRtpPacket[2] = output[lastOhbByteIndex - ohbLength - 1];
                                    syntheticRtpPacket[3] = output[lastOhbByteIndex - ohbLength];
                                }
                                if ((ohbConfig & 0x02) == 0x02)
                                {
                                    var pt = output[lastOhbByteIndex - ohbLength];
                                    syntheticRtpPacket[1] = (byte)((syntheticRtpPacket[1] & 0x80) | (pt & 0x7F));
                                }
                                if ((ohbConfig & 0x04) == 0x04)
                                {
                                    var markerBit = (ohbConfig & 0x08) == 0x08;
                                    syntheticRtpPacket[1] = (byte)((markerBit ? 0x80 : 0x00) | (syntheticRtpPacket[1] & 0x7F));
                                }

                                // copy the payload including the inner authentication tag
                                output.Slice(offset, length - offset - mki.Length - context.N_tag / 2 - ohbLength).CopyTo(syntheticRtpPacket.AsSpan(rtpHeaderLength, length - offset - mki.Length - context.N_tag / 2 - ohbLength));

                                var innerSsrc = RtpReader.ReadSsrc(syntheticRtpPacket);
                                var innerSequenceNumber = RtpReader.ReadSequenceNumber(syntheticRtpPacket);
                                var innerIndex = ssrcContext.EstimateIndex(innerSequenceNumber);

                                // apply inner cryptographic algorithm
                                var innerK_e = KeyParameter.Create(context.K_e.Slice(0, context.K_e.Length / 2));
                                var innerK_s = context.K_s.AsSpan(0, context.K_s.Length / 2);
                                SRTP.Encryption.AEAD.GenerateMessageKeyIV(innerK_s, innerSsrc, innerIndex, context.Iv12);
                                SRTP.Encryption.AEAD.Encrypt(context.PayloadAEAD, false, syntheticRtpPacket.Slice(rtpHeaderLength, syntheticRtpPacketLen - rtpHeaderLength), syntheticRtpPacket.Slice(rtpHeaderLength, syntheticRtpPacketLen - rtpHeaderLength), context.Iv12, innerK_e, context.N_tag / 2, syntheticRtpPacket.Slice(0, rtpHeaderLength));

                                // copy the unprotected payload back to the output buffer
                                syntheticRtpPacket.AsSpan(rtpHeaderLength, syntheticRtpPacketLen - rtpHeaderLength - context.N_tag / 2).CopyTo(output.Slice(offset, syntheticRtpPacketLen - rtpHeaderLength - context.N_tag / 2));

                                // copy the synthetic header back to the output buffer
                                syntheticRtpPacket.AsSpan(0, rtpHeaderLength).CopyTo(output.Slice(0, rtpHeaderLength));

                                // restore preserved incoming x bit value
                                output[0] = outerFirstByte;

                                // update the output buffer length
                                outputBufferLength = offset + syntheticRtpPacketLen - rtpHeaderLength - context.N_tag / 2;
                            }
                            finally
                            {
                                ArrayPool<byte>.Shared.Return(syntheticRtpPacket);
                            }
                        }
                        break;

                    default:
                        {
                            outputBufferLength = 0;
                            return ERROR_UNSUPPORTED_CIPHER;
                        }
                }
            }
            catch (Exception excp) when (SRTP.Encryption.AEAD.IsAuthenticationFailure(excp))
            {
                // AEAD (GCM/CCM) authentication failed. Drop the packet WITHOUT advancing the replay
                // window / ROC, so a single unauthenticated, corrupted or reordered packet cannot desync
                // the ROC and cause every subsequent packet to fail to decrypt. RFC 3711 section 3.3.
                outputBufferLength = 0;
                return ERROR_HMAC_CHECK_FAILED;
            }

            // The packet has now been authenticated (HMAC above for HMAC profiles, or the AEAD decrypt
            // for GCM/CCM profiles). Only now is it safe to advance the replay window / ROC.
            // RFC 3711 section 3.3.
            ssrcContext.UpdateReplayWindow(index);
            if (isNewSsrc)
            {
                context.ReplayProtection.Add(ssrc, ssrcContext);
            }

            // because of CCM/GCM, RTP headers must be unprotected only after the payload is unprotected and HMAC is verified
            // RFC6904
            var rtpExtensionsMask = RtpHeaderExtensionsEncryptionMask;
            if (rtpExtensionsMask != null && rtpExtensionsMask.Length > 0)
            {
                int extLen = RtpReader.ReadExtensionsLength(output);
                if (extLen <= 0)
                {
                    throw new InvalidOperationException("RTP header extensions encryption mask is set, but the RTP packet does not contain any header extensions!");
                }

                var rtpExtensionsOffset = RtpReader.ReadHeaderLenWithoutExtensions(output) + 4; // 4 bytes of "defined by profile" and "length" fields
                var ret = ProtectUnprotectRtpHeaderExtensions(output, output.Slice(rtpExtensionsOffset, extLen), rtpExtensionsMask, ssrc, roc, index);
                if (ret != 0)
                {
                    outputBufferLength = 0;
                    return ret;
                }
            }

            return 0;
        }

        public virtual int CalculateRequiredSrtcpPayloadLength(int rtcpLen)
        {
            var context = this;
            var mki = context.Mki;
            return rtcpLen + 4 + mki.Length + context.N_tag;
        }

        public int ProtectRtcp(ReadOnlyBytes input, Bytes output, out int outputBufferLength)
        {
            var context = this;
            var length = input.Length;

#if !NET8_0_OR_GREATER
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }
#endif

            if (output.Length < CalculateRequiredSrtcpPayloadLength(length))
            {
                throw new ArgumentOutOfRangeException($"{nameof(ProtectRtcp)} failed, {nameof(output)} buffer is too small!");
            }

            if (!context.IncrementMasterKeyUseCounter())
            {
                outputBufferLength = 0;
                return ERROR_MASTER_KEY_ROTATION_REQUIRED;
            }

            var ssrc = RtcpReader.ReadSsrc(input);
            var offset = RtcpReader.GetHeaderLen();

            SsrcSrtpContext ssrcContext;
            if (context.ReplayProtection.TryGetValue(ssrc, out ssrcContext) == false)
            {
                ssrcContext = new SsrcSrtpContext();
                context.ReplayProtection.Add(ssrc, ssrcContext);
            }

            var index = ssrcContext.S_l | E_FLAG;

            switch (context.Cipher)
            {
                case SrtpCiphers.NULL:
                    input.Slice(0, length).CopyTo(output.Slice(0, length));
                    break;

                case SrtpCiphers.AES_128_F8:
                    {
                        SRTP.Encryption.F8.GenerateRtcpMessageKeyIV(context.PayloadF8, input, index, context.Iv16);
                        input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                        SRTP.Encryption.F8.Encrypt(context.PayloadCTR, input.Slice(offset, length - offset), output.Slice(offset, length - offset), context.Iv16);
                    }
                    break;

                case SrtpCiphers.AES_128_CM:
                case SrtpCiphers.AES_192_CM:
                case SrtpCiphers.AES_256_CM:
                case SrtpCiphers.ARIA_128_CTR:
                case SrtpCiphers.ARIA_256_CTR:
                case SrtpCiphers.SEED_128_CTR:
                    {
                        SRTP.Encryption.CTR.GenerateMessageKeyIV(context.K_s, ssrc, ssrcContext.S_l, context.Iv16);
                        input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                        SRTP.Encryption.CTR.Encrypt(context.PayloadCTR, input.Slice(offset, length - offset), output.Slice(offset, length - offset), context.Iv16);
                    }
                    break;

                case SrtpCiphers.AEAD_AES_128_GCM:
                case SrtpCiphers.AEAD_AES_256_GCM:
                case SrtpCiphers.AEAD_ARIA_128_GCM:
                case SrtpCiphers.AEAD_ARIA_256_GCM:
                case SrtpCiphers.SEED_128_CCM:
                case SrtpCiphers.SEED_128_GCM:
                    {
                        SRTP.Encryption.AEAD.GenerateMessageKeyIV(context.K_s, ssrc, ssrcContext.S_l, context.Iv12);
                        var associatedDataRented = ArrayPool<byte>.Shared.Rent(offset + 4);
                        try
                        {
                            input.Slice(0, offset).CopyTo(associatedDataRented.AsSpan(0, offset));
                            BinaryPrimitives.WriteUInt32BigEndian(associatedDataRented.AsSpan(offset, 4), index);
                            input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                            EncryptAead(true, input.Slice(offset, length - offset), output, offset, associatedDataRented.Slice(0, offset + 4));
                            length += context.N_tag;
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(associatedDataRented);
                        }
                    }
                    break;

                case SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM:
                case SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM:
                    {
                        // RTCP under Double AEAD is protected only with the outer layer
                        var outerK_e = KeyParameter.Create(context.K_e.Slice(context.K_e.Length / 2));
                        var outerK_s = context.K_s.AsSpan(context.K_s.Length / 2);
                        SRTP.Encryption.AEAD.GenerateMessageKeyIV(outerK_s, ssrc, ssrcContext.S_l, context.Iv12);
                        var associatedDataRented = ArrayPool<byte>.Shared.Rent(offset + 4);
                        try
                        {
                            input.Slice(0, offset).CopyTo(associatedDataRented.AsSpan(0, offset));
                            BinaryPrimitives.WriteUInt32BigEndian(associatedDataRented.AsSpan(offset, 4), index);
                            input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                            SRTP.Encryption.AEAD.Encrypt(context.PayloadAEAD, true, input.Slice(offset, length - offset), output.Slice(offset), context.Iv12, outerK_e, context.N_tag / 2, associatedDataRented.Slice(0, offset + 4));
                            length += context.N_tag / 2;
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(associatedDataRented);
                        }
                    }
                    break;

                default:
                    {
                        outputBufferLength = 0;
                        return ERROR_UNSUPPORTED_CIPHER;
                    }
            }

            BinaryPrimitives.WriteUInt32BigEndian(output.Slice(length, 4), index);
            length += 4;

            var mki = context.Mki;
            if (mki.Length > 0)
            {
                mki.Span.CopyTo(output.Slice(length, mki.Length));
                length += mki.Length;
            }

            if (context.Auth != SrtpAuth.NONE)
            {
                SRTP.Authentication.HMAC.GenerateAuthTag(context.HMAC, output.Slice(0, length), output.Slice(length, context.N_tag));
                length += context.N_tag;
            }

            // The SRTCP index is 31 bits (RFC 3711 section 3.4). Cut to 16 it went back to 0 after 65,536 packets
            // and reused the keystream (and with AEAD the nonce) of the first. It can't reach 2^31 under one key:
            // IncrementMasterKeyUseCounter refuses the 2^31st SRTCP packet.
            ssrcContext.SetSequence((ssrcContext.S_l + 1) & 0x7FFFFFFF);
            outputBufferLength = length;

            return 0;
        }

        public virtual int UnprotectRtcp(ReadOnlyBytes input, Bytes output, out int outputBufferLength)
        {
            var context = this;
            var length = input.Length;

#if !NET8_0_OR_GREATER
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }
#endif

            ReadOnlySpan<byte> inputSpan = input;
            var mki = context.Mki;

            for (var i = 0; i < mki.Length; i++)
            {
                if (inputSpan[length - context.N_tag - mki.Length + i] != mki.Span[i])
                {
                    outputBufferLength = 0;
                    return ERROR_MKI_CHECK_FAILED;
                }
            }

            if (!context.IncrementMasterKeyUseCounter())
            {
                outputBufferLength = 0;
                return ERROR_MASTER_KEY_ROTATION_REQUIRED;
            }

            var ssrc = RtcpReader.ReadSsrc(input);
            var offset = RtcpReader.GetHeaderLen();

            // As in UnprotectRtp, a new SSRC's context is kept only once its packet has authenticated.
            var isNewSsrc = !context.ReplayProtection.TryGetValue(ssrc, out var ssrcContext);
            if (isNewSsrc)
            {
                ssrcContext = new SsrcSrtpContext();
            }

            var originalIndex = RtcpReader.SrtcpReadIndex(input, context.N_a > 0 ? (context.N_tag + mki.Length) : 0);
            var index = originalIndex;
            var isEncrypted = false;

            if ((index & E_FLAG) == E_FLAG)
            {
                index = index & ~E_FLAG;
                isEncrypted = true;
            }
            else if (context.PayloadAEAD != null)
            {
                // An AEAD profile authenticates only in the decrypt below, which an unencrypted packet (E flag
                // clear) skips. Such a packet would be taken with no check at all, and its index would move the
                // replay window: one corrupted or forged packet with a high index then has every genuine one
                // refused as a replay. Unencrypted SRTCP isn't used with AEAD profiles, so refuse it.
                outputBufferLength = 0;
                return ERROR_HMAC_CHECK_FAILED;
            }

            if (context.Auth != SrtpAuth.NONE)
            {
                if (!SRTP.Authentication.HMAC.VerifyAuthTag(context.HMAC, input.Slice(0, length - context.N_tag - mki.Length), inputSpan.Slice(length - context.N_tag, context.N_tag)))
                {
                    outputBufferLength = 0;
                    return ERROR_HMAC_CHECK_FAILED;
                }
            }

            if (!ssrcContext.CheckReplayWindow(index))
            {
                outputBufferLength = 0;
                return ERROR_REPLAY_CHECK_FAILED;
            }

            if (isEncrypted)
            {
                try
                {
                    switch (context.Cipher)
                    {
                        case SrtpCiphers.NULL:
                            {
                                var dataLen = length - 4 - context.N_tag - mki.Length;
                                input.Slice(0, dataLen).CopyTo(output.Slice(0, dataLen));
                                outputBufferLength = dataLen;
                            }
                            break;

                        case SrtpCiphers.AES_128_F8:
                            {
                                var decLen = length - 4 - context.N_tag - mki.Length;
                                SRTP.Encryption.F8.GenerateRtcpMessageKeyIV(context.PayloadF8, input, originalIndex, context.Iv16);
                                input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                                SRTP.Encryption.F8.Encrypt(context.PayloadCTR, input.Slice(offset, decLen - offset), output.Slice(offset, decLen - offset), context.Iv16);
                                outputBufferLength = decLen;
                            }
                            break;

                        case SrtpCiphers.AES_128_CM:
                        case SrtpCiphers.AES_192_CM:
                        case SrtpCiphers.AES_256_CM:
                        case SrtpCiphers.ARIA_128_CTR:
                        case SrtpCiphers.ARIA_256_CTR:
                        case SrtpCiphers.SEED_128_CTR:
                            {
                                var decLen = length - 4 - context.N_tag - mki.Length;
                                SRTP.Encryption.CTR.GenerateMessageKeyIV(context.K_s, ssrc, index, context.Iv16);
                                input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                                SRTP.Encryption.CTR.Encrypt(context.PayloadCTR, input.Slice(offset, decLen - offset), output.Slice(offset, decLen - offset), context.Iv16);
                                outputBufferLength = decLen;
                            }
                            break;

                        case SrtpCiphers.AEAD_AES_128_GCM:
                        case SrtpCiphers.AEAD_AES_256_GCM:
                        case SrtpCiphers.AEAD_ARIA_128_GCM:
                        case SrtpCiphers.AEAD_ARIA_256_GCM:
                        case SrtpCiphers.SEED_128_CCM:
                        case SrtpCiphers.SEED_128_GCM:
                            {
                                SRTP.Encryption.AEAD.GenerateMessageKeyIV(context.K_s, ssrc, index, context.Iv12);
                                var associatedDataRented = ArrayPool<byte>.Shared.Rent(offset + 4);
                                try
                                {
                                    input.Slice(0, offset).CopyTo(associatedDataRented.AsSpan(0, offset));
                                    BinaryPrimitives.WriteUInt32BigEndian(associatedDataRented.AsSpan(offset, 4), originalIndex);
                                    input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                                    EncryptAead(false, input.Slice(offset, length - 4 - mki.Length - offset), output, offset, associatedDataRented.Slice(0, offset + 4));
                                    outputBufferLength = length - 4 - context.N_tag - mki.Length;
                                }
                                finally
                                {
                                    ArrayPool<byte>.Shared.Return(associatedDataRented);
                                }
                            }
                            break;

                        case SrtpCiphers.DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM:
                        case SrtpCiphers.DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM:
                            {
                                // RTCP under Double AEAD is protected only with the outer layer
                                var outerK_e = KeyParameter.Create(context.K_e.Slice(context.K_e.Length / 2));
                                var outerK_s = context.K_s.AsSpan(context.K_s.Length / 2);
                                SRTP.Encryption.AEAD.GenerateMessageKeyIV(outerK_s, ssrc, index, context.Iv12);
                                var associatedDataRented = ArrayPool<byte>.Shared.Rent(offset + 4);
                                try
                                {
                                    input.Slice(0, offset).CopyTo(associatedDataRented.AsSpan(0, offset));
                                    BinaryPrimitives.WriteUInt32BigEndian(associatedDataRented.AsSpan(offset, 4), originalIndex);
                                    input.Slice(0, offset).CopyTo(output.Slice(0, offset));
                                    SRTP.Encryption.AEAD.Encrypt(context.PayloadAEAD, false, input.Slice(offset, length - 4 - mki.Length - offset), output.Slice(offset), context.Iv12, outerK_e, context.N_tag / 2, associatedDataRented.Slice(0, offset + 4));
                                    outputBufferLength = length - 4 - context.N_tag / 2 - mki.Length;
                                }
                                finally
                                {
                                    ArrayPool<byte>.Shared.Return(associatedDataRented);
                                }
                            }
                            break;

                        default:
                            {
                                outputBufferLength = 0;
                                return ERROR_UNSUPPORTED_CIPHER;
                            }
                    }
                }
                catch (Exception excp) when (SRTP.Encryption.AEAD.IsAuthenticationFailure(excp))
                {
                    // AEAD (GCM/CCM) authentication failed. Drop the packet WITHOUT advancing the replay
                    // window / ROC, so a single unauthenticated, corrupted or reordered packet cannot desync
                    // the ROC and cause every subsequent packet to fail to decrypt. RFC 3711 section 3.3.
                    outputBufferLength = 0;
                    return ERROR_HMAC_CHECK_FAILED;
                }
            }
            else
            {
                var dataLen = length - 4 - context.N_tag - mki.Length;
                input.Slice(0, dataLen).CopyTo(output.Slice(0, dataLen));
                outputBufferLength = dataLen;
            }

            // The packet has now been authenticated (HMAC above for HMAC profiles, or the AEAD decrypt
            // for GCM/CCM profiles). Only now is it safe to advance the replay window.
            ssrcContext.UpdateReplayWindow(index);
            if (isNewSsrc)
            {
                context.ReplayProtection.Add(ssrc, ssrcContext);
            }

            return 0;
        }

        public static uint DetermineRtpIndex(uint s_l, ushort SEQ, ulong ROC)
        {
            // RFC 3711 - Appendix A
            ulong v;
            if (s_l < 32768)
            {
                // The subtraction MUST be signed. SEQ and s_l are 16 bit sequence values, but with
                // unsigned arithmetic a reordered packet (SEQ slightly below s_l) wraps the
                // subtraction to a huge value, incorrectly selecting ROC-1 and corrupting the HMAC
                // input/keystream IV, so legitimate out-of-order packets fail authentication. The
                // ROC-1 branch is only for stragglers from before a sequence wrap, i.e. when SEQ is
                // in the upper half FAR ABOVE a recently wrapped s_l.
                if ((long)SEQ - s_l > 32768)
                {
                    v = (ROC - 1) % 4294967296L;
                }
                else
                {
                    v = ROC;
                }
            }
            else
            {
                if (s_l - 32768 > SEQ)
                {
                    v = (ROC + 1) % 4294967296L;
                }
                else
                {
                    v = ROC;
                }
            }
            return (uint)(SEQ + v * 65536U);
        }

        public static ulong GenerateRtpIndex(uint ROC, ushort SEQ)
        {
            // RFC 3711 - 3.3.1
            // i = 2 ^ 16 * ROC + SEQ
            return ((ulong)ROC << 16) | SEQ;
        }

        /// <summary>
        /// Increments the master key use counter.
        /// </summary>
        public virtual bool IncrementMasterKeyUseCounter()
        {
            var currentValue = Interlocked.Increment(ref _masterKeySentCounter);
            var maxAllowedValue = _contextType == SrtpContextType.RTP ? 281474976710656L : 2147483648L;
            if (currentValue >= maxAllowedValue)
            {
                OnRekeyingRequested?.Invoke(this, new EventArgs());

                // at this point we shall not transmit any other packets protected by these keys
                return false;
            }

            return true;
        }
    }
}
