//-----------------------------------------------------------------------------
// Filename: SrtpReceiveStateUnitTest.cs
//
// Description: SRTCP index and the state an SRTP receiver keeps per SSRC.
// - The SRTCP index is 31 bits (RFC 3711 section 3.4). It was cut to 16, so
//   after 65,536 packets on one SSRC it went back to 0 and reused the first
//   packets' keystream (and nonces), and the receiver refused the rest.
// - Nothing an unauthenticated packet carries may change the receiver's state
//   (RFC 3711 section 3.3). A forged first packet set the highest index the
//   genuine stream was estimated against, holding it up for thousands of
//   packets or for good; and every forged packet with a new SSRC left a
//   context behind.
//
// Author(s):
// Aaron Clauson
//
// History:
// 20 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using SIPSorcery.Net.SharpSRTP.SRTP;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    public class SrtpReceiveStateUnitTest
    {
        public const string CM = "AES_CM_HMAC_SHA1_80";
        public const string GCM = "AEAD_AES_128_GCM";

        /// <summary>
        /// The 65,537th SRTCP packet on an SSRC goes out with index 65,536, not 0 again, and the receiver takes
        /// every one.
        /// </summary>
        [Theory]
        [InlineData(CM)]
        [InlineData(GCM)]
        public void RtcpIndex_GoesOnPast16Bits(string profileName)
        {
            var sender = CreateContext(SrtpContextType.RTCP, profileName, 0x10);
            var receiver = CreateContext(SrtpContextType.RTCP, profileName, 0x10);
            const uint ssrc = 0x5566aabbu;
            int trailer = TrailingAuthLength(profileName);

            byte[] first = null;
            byte[] packet = null;
            for (int i = 0; i <= 65536; i++)
            {
                packet = ProtectRtcp(sender, ssrc);
                if (i == 0)
                {
                    first = packet;
                }

                int rc = UnprotectRtcp(receiver, packet);
                Assert.True(rc == 0, $"SRTCP packet {i} was refused ({rc}).");
            }

            Assert.Equal(SrtpContext.E_FLAG | 65536u, ReadUInt32(packet, packet.Length - trailer - 4));
            Assert.False(first.AsSpan(8, 24).SequenceEqual(packet.AsSpan(8, 24)),
                "The 65,537th packet was encrypted with the first one's keystream.");
        }

        /// <summary>
        /// A forged packet that arrives before the genuine stream's first is refused and leaves nothing behind:
        /// every genuine packet is taken, through a sequence number wrap. The forged sequence number was taken as
        /// the stream's highest, so genuine packets were refused as replays or with the wrong ROC; with the
        /// forged one more than 32,768 below the genuine first, for good.
        /// </summary>
        [Theory]
        [InlineData(CM, 1000, 20000)]
        [InlineData(CM, 1000, 40000)]
        [InlineData(CM, 40000, 1000)]
        [InlineData(GCM, 1000, 20000)]
        [InlineData(GCM, 1000, 40000)]
        [InlineData(GCM, 40000, 1000)]
        public void ForgedFirstPacket_DoesNotHoldUpTheGenuineStream(string profileName, int genuineFirst, int forgedSeq)
        {
            var sender = CreateContext(SrtpContextType.RTP, profileName, 0x10);
            var attacker = CreateContext(SrtpContextType.RTP, profileName, 0x40);
            var receiver = CreateContext(SrtpContextType.RTP, profileName, 0x10);
            const uint ssrc = 0x1234abcdu;

            Assert.Equal(SrtpContext.ERROR_HMAC_CHECK_FAILED, UnprotectRtp(receiver, ProtectRtp(attacker, ssrc, (ushort)forgedSeq)));

            // 30,000 packets take the stream that starts at 40000 past its wrap, to ROC 1.
            for (int i = 0; i < 30000; i++)
            {
                var seq = (ushort)((genuineFirst + i) & 0xFFFF);
                int rc = UnprotectRtp(receiver, ProtectRtp(sender, ssrc, seq));
                Assert.True(rc == 0, $"Genuine packet {i} (seq {seq}) was refused ({rc}).");
            }
        }

        /// <summary>
        /// Forged SRTP and SRTCP packets with SSRCs the receiver hasn't seen leave no per-SSRC state; a genuine
        /// packet still gets one.
        /// </summary>
        [Theory]
        [InlineData(CM)]
        [InlineData(GCM)]
        public void ForgedPacketsWithNewSsrcs_LeaveNoState(string profileName)
        {
            var attackerRtp = CreateContext(SrtpContextType.RTP, profileName, 0x40);
            var attackerRtcp = CreateContext(SrtpContextType.RTCP, profileName, 0x40);
            var senderRtp = CreateContext(SrtpContextType.RTP, profileName, 0x10);
            var senderRtcp = CreateContext(SrtpContextType.RTCP, profileName, 0x10);
            var receiverRtp = CreateContext(SrtpContextType.RTP, profileName, 0x10);
            var receiverRtcp = CreateContext(SrtpContextType.RTCP, profileName, 0x10);

            for (uint i = 0; i < 1000; i++)
            {
                uint ssrc = 0x10000000u + i;
                Assert.Equal(SrtpContext.ERROR_HMAC_CHECK_FAILED, UnprotectRtp(receiverRtp, ProtectRtp(attackerRtp, ssrc, 1)));
                Assert.Equal(SrtpContext.ERROR_HMAC_CHECK_FAILED, UnprotectRtcp(receiverRtcp, ProtectRtcp(attackerRtcp, ssrc)));
            }

            Assert.Empty(receiverRtp.ReplayProtection);
            Assert.Empty(receiverRtcp.ReplayProtection);

            const uint genuineSsrc = 0x20000000u;
            Assert.Equal(0, UnprotectRtp(receiverRtp, ProtectRtp(senderRtp, genuineSsrc, 1)));
            Assert.Equal(0, UnprotectRtcp(receiverRtcp, ProtectRtcp(senderRtcp, genuineSsrc)));
            Assert.Single(receiverRtp.ReplayProtection);
            Assert.Single(receiverRtcp.ReplayProtection);

            // And the state kept for it still refuses a replay.
            var packet = ProtectRtp(senderRtp, genuineSsrc, 2);
            Assert.Equal(0, UnprotectRtp(receiverRtp, packet));
            Assert.Equal(SrtpContext.ERROR_REPLAY_CHECK_FAILED, UnprotectRtp(receiverRtp, packet));
        }

        /// <summary>
        /// A packet sent again after a generic NACK (RFC 4585) arrives a round trip after the packets that followed
        /// it. The replay window takes packets up to 1023 behind the newest (RFC 3711 section 3.3.2 sets 64 as the
        /// least), once each, across its 64-bit words and the jumps that shift them.
        /// </summary>
        [Theory]
        [InlineData(CM)]
        [InlineData(GCM)]
        public void ReplayWindow_TakesPacketsUpTo1023Late_OnceEach(string profileName)
        {
            var sender = CreateContext(SrtpContextType.RTP, profileName, 0x10);
            var receiver = CreateContext(SrtpContextType.RTP, profileName, 0x10);
            const uint ssrc = 0x1234abcdu;
            var packets = new byte[4000][];
            for (int seq = 0; seq < packets.Length; seq++)
            {
                packets[seq] = ProtectRtp(sender, ssrc, (ushort)seq);
            }

            int[] heldBack = { 150, 176, 177, 640, 1135, 1136 };
            for (int seq = 0; seq < 1200; seq++)
            {
                if (Array.IndexOf(heldBack, seq) < 0)
                {
                    Assert.Equal(0, UnprotectRtp(receiver, packets[seq]));
                }
            }

            // The newest is 1199.
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[150]));   // 1049 behind.
            Assert.Equal(0, UnprotectRtp(receiver, packets[176]));      // 1023 behind.
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[176]));
            Assert.Equal(0, UnprotectRtp(receiver, packets[177]));
            Assert.Equal(0, UnprotectRtp(receiver, packets[640]));
            Assert.Equal(0, UnprotectRtp(receiver, packets[1136]));     // 63 behind, the end of the first word.
            Assert.Equal(0, UnprotectRtp(receiver, packets[1135]));     // 64 behind, the start of the second.
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[1135]));
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[640]));
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[1000]));

            // A jump of whole words, then one past the window that clears it.
            Assert.Equal(0, UnprotectRtp(receiver, packets[1327]));
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[1199]));
            Assert.Equal(0, UnprotectRtp(receiver, packets[1200]));
            Assert.Equal(0, UnprotectRtp(receiver, packets[3000]));
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[1327]));  // 1673 behind.
            Assert.Equal(0, UnprotectRtp(receiver, packets[2100]));     // 900 behind, never received.
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[2100]));
            Assert.NotEqual(0, UnprotectRtp(receiver, packets[3000]));
        }

        // ---- helpers ----

        private static SrtpContext CreateContext(SrtpContextType type, string profileName, byte keySeed)
        {
            SrtpProtectionProfileConfiguration profile;
            byte[] salt;
            if (profileName == GCM)
            {
                profile = new SrtpProtectionProfileConfiguration(SrtpCiphers.AEAD_AES_128_GCM, cipherKeyLength: 128,
                    cipherSaltLength: 96, maximumLifetime: int.MaxValue, auth: SrtpAuth.NONE, authKeyLength: 0, authTagLength: 128);
                salt = new byte[12];
            }
            else
            {
                profile = new SrtpProtectionProfileConfiguration(SrtpCiphers.AES_128_CM, cipherKeyLength: 128,
                    cipherSaltLength: 112, maximumLifetime: int.MaxValue, auth: SrtpAuth.HMAC_SHA1, authKeyLength: 160, authTagLength: 80);
                salt = new byte[14];
            }

            var key = new byte[16];
            for (int i = 0; i < key.Length; i++) { key[i] = (byte)(keySeed + i); }
            for (int i = 0; i < salt.Length; i++) { salt[i] = (byte)(0x80 + i); }
            return new SrtpContext(type, profile, key, salt);
        }

        /// <summary>The bytes after an SRTCP packet's index: the HMAC tag, if the profile has one.</summary>
        private static int TrailingAuthLength(string profileName) => profileName == GCM ? 0 : 10;

        private static byte[] ProtectRtp(SrtpContext sender, uint ssrc, ushort seq)
        {
            var rtp = new byte[12 + 20];
            rtp[0] = 0x80;
            rtp[1] = 96;
            rtp[2] = (byte)(seq >> 8);
            rtp[3] = (byte)seq;
            WriteUInt32(rtp, 8, ssrc);
            var output = new byte[sender.CalculateRequiredSrtpPayloadLength(rtp.Length)];
#if NET8_0_OR_GREATER
            int rc = sender.ProtectRtp(rtp.AsSpan(), output.AsSpan(), out int len);
#else
            int rc = sender.ProtectRtp(new ArraySegment<byte>(rtp), output, out int len);
#endif
            Assert.True(rc == 0, $"ProtectRtp failed ({rc}).");
            return output.AsSpan(0, len).ToArray();
        }

        private static int UnprotectRtp(SrtpContext receiver, byte[] packet)
        {
            var output = new byte[packet.Length];
#if NET8_0_OR_GREATER
            return receiver.UnprotectRtp(packet.AsSpan(), output.AsSpan(), out _);
#else
            return receiver.UnprotectRtp(new ArraySegment<byte>(packet), output, out _);
#endif
        }

        private static byte[] ProtectRtcp(SrtpContext sender, uint ssrc)
        {
            // A receiver report with one report block: 32 bytes, the last 24 encrypted.
            var rtcp = new byte[32];
            rtcp[0] = 0x81;
            rtcp[1] = 201;
            rtcp[3] = 7;
            WriteUInt32(rtcp, 4, ssrc);
            for (int i = 8; i < rtcp.Length; i++) { rtcp[i] = (byte)i; }
            var output = new byte[sender.CalculateRequiredSrtcpPayloadLength(rtcp.Length)];
#if NET8_0_OR_GREATER
            int rc = sender.ProtectRtcp(rtcp.AsSpan(), output.AsSpan(), out int len);
#else
            int rc = sender.ProtectRtcp(new ArraySegment<byte>(rtcp), output, out int len);
#endif
            Assert.True(rc == 0, $"ProtectRtcp failed ({rc}).");
            return output.AsSpan(0, len).ToArray();
        }

        private static int UnprotectRtcp(SrtpContext receiver, byte[] packet)
        {
            var output = new byte[packet.Length];
#if NET8_0_OR_GREATER
            return receiver.UnprotectRtcp(packet.AsSpan(), output.AsSpan(), out _);
#else
            return receiver.UnprotectRtcp(new ArraySegment<byte>(packet), output, out _);
#endif
        }

        private static void WriteUInt32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static uint ReadUInt32(byte[] buffer, int offset) =>
            (uint)(buffer[offset] << 24 | buffer[offset + 1] << 16 | buffer[offset + 2] << 8 | buffer[offset + 3]);
    }
}
