//-----------------------------------------------------------------------------
// Filename: SrtpCipherSuiteUnitTest.cs
//
// Description: Checks the SRTP and SRTCP output of every cipher suite the
// library supports, whichever primitives (BouncyCastle, the platform's library
// or CPU instructions) produce it: the RFC 3711 Appendix B test vectors, round
// trips at every payload length from 0 to 200, digests of the output recorded
// before the primitives were first replaced, and the rejection of packets that
// don't authenticate.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Utilities.Encoders;
using SIPSorcery.Net.SharpSRTP.DTLSSRTP;
using SIPSorcery.Net.SharpSRTP.SRTP;
using SIPSorcery.Net.SharpSRTP.SRTP.Encryption;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    public class SrtpCipherSuiteUnitTest
    {
        private const uint SSRC = 0xCAFEBABE;
        private const int MAX_PAYLOAD_LENGTH = 200;
        private const int MAX_OVERHEAD = 64;

        /// <summary>The packets for payload lengths 0 to 200 wrap the sequence number, and so step the ROC, half way.</summary>
        private const ushort FIRST_SEQUENCE_NUMBER = 65436;

        private static readonly byte[] _mki = { 0x01, 0x02, 0x03 };

        /// <summary>Every distinct cipher and tag length that can be negotiated with SDES or DTLS.</summary>
        private static readonly Dictionary<string, SrtpProtectionProfileConfiguration> _suites =
            SrtpProtocol.SrtpCryptoSuites.Values
                .Concat(DtlsSrtpProtocol.DtlsProtectionProfiles.Values)
                .GroupBy(x => $"{x.Cipher}_{x.AuthTagLength}")
                .ToDictionary(x => x.Key, x => x.First());

        public static TheoryData<string> Suites
        {
            get
            {
                var data = new TheoryData<string>();
                foreach (var suite in _suites.Keys)
                {
                    data.Add(suite);
                }
                return data;
            }
        }

        // ---- RFC 3711 Appendix B ----

        [Fact]
        public void Rfc3711_B1_AesF8()
        {
            var key = Hex.Decode("234829008467be186c3de14aae72d62c");
            var salt = Hex.Decode("32f2870d");
            var header = Hex.Decode("806e5cba50681de55c621599");
            var plaintext = Hex.Decode("70736575646f72616e646f6d6e65737320697320746865206e6578742062657374207468696e67");
            var ciphertext = new byte[plaintext.Length];
            var iv = new byte[F8.BLOCK_SIZE];

            F8.GenerateRtpMessageKeyIV(F8.CreateIvEngine(key, salt), header, 0xd462564a, iv);
            Assert.Equal("595b699bbd3bc0df26062093c1ad8f73", Hex.ToHexString(iv));

            F8.Encrypt(WithKey(AES.CreateEngine(), key), plaintext, ciphertext, iv);
            Assert.Equal("019ce7a26e7854014a6366aa95d4eefd1ad4172a14f9faf455b7f1d4b62bd08f562c0eef7c4802", Hex.ToHexString(ciphertext));
        }

        [Fact]
        public void Rfc3711_B2_AesCounterMode()
        {
            var keystream = new byte[0xFF02 * CTR.BLOCK_SIZE];

            CTR.Encrypt(WithKey(AES.CreateEngine(), Hex.Decode("2B7E151628AED2A6ABF7158809CF4F3C")), keystream, keystream, Hex.Decode("F0F1F2F3F4F5F6F7F8F9FAFBFCFD0000"));

            string Block(int counter) => Hex.ToHexString(keystream, counter * CTR.BLOCK_SIZE, CTR.BLOCK_SIZE).ToUpperInvariant();
            Assert.Equal("E03EAD0935C95E80E166B16DD92B4EB4", Block(0x0000));
            Assert.Equal("D23513162B02D0F72A43A2FE4A5F97AB", Block(0x0001));
            Assert.Equal("41E95B3BB0A2E8DD477901E4FCA894C0", Block(0x0002));
            Assert.Equal("EC8CDF7398607CB0F2D21675EA9EA1E4", Block(0xFEFF));
            Assert.Equal("362B7C3C6773516318A077D7FC5073AE", Block(0xFF00));
            Assert.Equal("6A2CC3787889374FBEB4C81B17BA6C44", Block(0xFF01));
        }

        [Fact]
        public void Rfc3711_B3_KeyDerivation()
        {
            var context = new SrtpContext(
                SrtpContextType.RTP,
                SrtpProtocol.SrtpCryptoSuites[SrtpCryptoSuites.AES_CM_128_HMAC_SHA1_80],
                Hex.Decode("E1F97A0D3E018BE0D64FA32C06DE4139"),
                Hex.Decode("0EC675AD498AFEEBB6960B3AABE6"));

            Assert.Equal("c61e7a93744f39ee10734afe3ff7a087", Hex.ToHexString(context.K_e));
            Assert.Equal("30cbbc08863d8c85d49db34a9ae1", Hex.ToHexString(context.K_s));
            Assert.Equal("cebe321f6ff7716b6fd4ab49af256a156d38baa4", Hex.ToHexString(context.K_a));
        }

        // ---- AES engine ----

        /// <summary>FIPS 197 Appendix C.</summary>
        [Theory]
        [InlineData(16, "69c4e0d86a7b0430d8cdb78070b4c55a")]
        [InlineData(24, "dda97ca4864cdfe06eaf70a0ec0d7191")]
        [InlineData(32, "8ea2b7ca516745bfeafc49904b496089")]
        public void AesEngineMatchesFips197(int keyLength, string expectedCiphertext)
        {
            var engine = WithKey(AES.CreateEngine(), Enumerable.Range(0, keyLength).Select(x => (byte)x).ToArray());
            var block = Hex.Decode("00112233445566778899aabbccddeeff");

            Assert.Equal(CTR.BLOCK_SIZE, engine.ProcessBlock(block, 0, block, 0));

            Assert.Equal(expectedCiphertext, Hex.ToHexString(block));
        }

        [Theory]
        [InlineData(16)]
        [InlineData(24)]
        [InlineData(32)]
        public void AesEngineMatchesTheTableImplementation(int keyLength)
        {
            var random = new Random(keyLength);
            var key = new byte[keyLength];
            var block = new byte[CTR.BLOCK_SIZE];
            var expected = new byte[CTR.BLOCK_SIZE];
            var engine = AES.CreateEngine();

            for (var i = 0; i < 1000; i++)
            {
                random.NextBytes(key);
                random.NextBytes(block);
                WithKey(new AesEngine(), key).ProcessBlock(block, 0, expected, 0);
                WithKey(engine, key).ProcessBlock(block, 0, block, 0);

                Assert.Equal(expected, block);
            }
        }

        // ---- every suite ----

        /// <summary>
        /// The digests were recorded from the all-BouncyCastle implementation. They cover the result code, length
        /// and bytes of the packets with payloads of 0 to 200 bytes: RTP, RTCP and, where the suite can be used
        /// with them, RTP with an MKI and an RTP packet with encrypted header extensions.
        /// </summary>
        [Theory]
        [InlineData("NULL_80", "ef73e8515ed77cdbefdf7ee7ae13c34d")]
        [InlineData("NULL_32", "86e3241d5da60c968fe6f7c6738e53ab")]
        [InlineData("AES_128_CM_80", "dd5e086cd48f5fd52167eb7daabd2338")]
        [InlineData("AES_128_CM_32", "e602f2ff23f3d44164384d49cce82321")]
        [InlineData("AES_192_CM_80", "1c11e59181bfdc3afd7f65d70dd87f70")]
        [InlineData("AES_192_CM_32", "a4f7b6795b8e34617b6ec7de15769031")]
        [InlineData("AES_256_CM_80", "40834728842009c61c22941211a17a35")]
        [InlineData("AES_256_CM_32", "1db76741aa2f73084e8e189fdd736221")]
        [InlineData("AES_128_F8_80", "1be012c490f41f624310e1bd3fdae122")]
        [InlineData("AEAD_AES_128_GCM_128", "8d4f031a7466d86609a0d3e18a0dcabe")]
        [InlineData("AEAD_AES_256_GCM_128", "267ff26846ca253b74ac2ed160af3105")]
        [InlineData("DOUBLE_AEAD_AES_128_GCM_AEAD_AES_128_GCM_256", "312362809474afe6fe28a2ea2ca05cc8")]
        [InlineData("DOUBLE_AEAD_AES_256_GCM_AEAD_AES_256_GCM_256", "1851d0e999a7d871c6e0051735d2ec4f")]
        [InlineData("ARIA_128_CTR_80", "998bf17c158c589196de6401f754ecf8")]
        [InlineData("ARIA_128_CTR_32", "e967b0c4a3e3100b1785bc5a8001b003")]
        [InlineData("ARIA_256_CTR_80", "c3623cacaaaea15462908c017a579447")]
        [InlineData("ARIA_256_CTR_32", "665a0a7d351233f2e516bd99c57baf77")]
        [InlineData("AEAD_ARIA_128_GCM_128", "9c3f33325004c674d5eca5427be4814d")]
        [InlineData("AEAD_ARIA_256_GCM_128", "850f27acd9c724d3b3003884ca4153b4")]
        [InlineData("SEED_128_CTR_80", "d3ebaf18a3938d1bb3314b965307b7d8")]
        [InlineData("SEED_128_CCM_80", "80d5934da6de81bac52f40d4a32ad571")]
        [InlineData("SEED_128_GCM_96", "3cae5e515826ace951d8bb192c84291d")]
        public void ProtectedPacketsAreByteForByteAsRecorded(string suite, string expectedDigest)
        {
            using (var transcript = new MemoryStream())
            {
                foreach (var (type, mki) in Streams(suite))
                {
                    var sender = CreateContext(suite, type, mki);
                    for (var length = 0; length <= MAX_PAYLOAD_LENGTH; length++)
                    {
                        Record(transcript, sender, CreatePacket(type, length));
                    }
                }

                if (HasAuthTag(suite))
                {
                    // a header extension of 8 bytes, of which the second half is encrypted
                    var extended = CreatePacket(SrtpContextType.RTP, 160);
                    extended[0] |= 0x10;
                    Hex.Decode("BEDE0002").CopyTo(extended, 12);
                    var sender = CreateContext(suite, SrtpContextType.RTP);
                    sender.RtpHeaderExtensionsEncryptionMask = Hex.Decode("00000000FFFFFFFF00000000");
                    Record(transcript, sender, extended);
                }

                using (var sha256 = SHA256.Create())
                {
                    Assert.Equal(expectedDigest, Hex.ToHexString(sha256.ComputeHash(transcript.ToArray()), 0, 16));
                }
            }
        }

        [Fact]
        public void EverySuiteHasARecordedOutput()
        {
            var recorded = typeof(SrtpCipherSuiteUnitTest).GetMethod(nameof(ProtectedPacketsAreByteForByteAsRecorded))
                .GetCustomAttributes(typeof(InlineDataAttribute), false)
                .Select(x => (string)((InlineDataAttribute)x).GetData(null).Single()[0]);

            Assert.Equal(_suites.Keys.OrderBy(x => x), recorded.OrderBy(x => x));
        }

        /// <summary>
        /// Callers protect and unprotect in place; protecting into another buffer has to give the same. The
        /// sequence number wraps on the way, so this is also the ROC rollover of every suite.
        /// </summary>
        [Theory]
        [MemberData(nameof(Suites))]
        public void RoundTripsEveryLengthInPlaceAndBetweenBuffers(string suite)
        {
            foreach (var (type, mki) in Streams(suite))
            {
                var sender = CreateContext(suite, type, mki);
                var separateSender = CreateContext(suite, type, mki);
                var receiver = CreateContext(suite, type, mki);
                var separateReceiver = CreateContext(suite, type, mki);

                for (var length = 0; length <= MAX_PAYLOAD_LENGTH; length++)
                {
                    var packet = CreatePacket(type, length);

                    var buffer = WithRoom(packet);
                    Assert.Equal(0, Protect(sender, buffer, packet.Length, buffer, out var protectedLength));
                    Assert.True(protectedLength > packet.Length);

                    var separate = new byte[buffer.Length];
                    Assert.Equal(0, Protect(separateSender, packet, packet.Length, separate, out var separateLength));
                    Assert.Equal(buffer.Take(protectedLength), separate.Take(separateLength));

                    var decrypted = new byte[buffer.Length];
                    Assert.Equal(0, Unprotect(separateReceiver, buffer, protectedLength, decrypted, out var decryptedLength));
                    Assert.Equal(packet, decrypted.Take(decryptedLength));

                    Assert.Equal(0, Unprotect(receiver, buffer, protectedLength, buffer, out var unprotectedLength));
                    Assert.Equal(packet, buffer.Take(unprotectedLength));
                }

                if (type == SrtpContextType.RTP)
                {
                    Assert.Equal(1u, receiver.ReplayProtection[SSRC].S_l >> 16);
                }
            }
        }

        /// <summary>
        /// A change to any byte after the first (which gives the header's length) is rejected and leaves the replay
        /// window and ROC where they were, so the genuine packets around it are still accepted, once.
        /// </summary>
        [Theory]
        [MemberData(nameof(Suites))]
        public void TamperedPacketIsRejectedWithoutAdvancingTheReplayWindow(string suite)
        {
            foreach (var type in new[] { SrtpContextType.RTP, SrtpContextType.RTCP })
            {
                var sender = CreateContext(suite, type);
                var receiver = CreateContext(suite, type);
                var packets = Enumerable.Range(98, 4).Select(x => ProtectPacket(sender, CreatePacket(type, x))).ToArray();

                Assert.Equal(0, UnprotectCopy(receiver, packets[0]));
                var highestIndex = receiver.ReplayProtection[SSRC].S_l;

                for (var i = 1; i < packets[2].Length; i++)
                {
                    var tampered = (byte[])packets[2].Clone();
                    tampered[i] ^= 0x80;

                    // an AEAD suite authenticates in the decryption, after the replay check of the sequence number
                    var isOldSequenceNumber = !HasAuthTag(suite) && type == SrtpContextType.RTP && i == 2;
                    Assert.Equal(
                        isOldSequenceNumber ? SrtpContext.ERROR_REPLAY_CHECK_FAILED : SrtpContext.ERROR_HMAC_CHECK_FAILED,
                        Unprotect(receiver, tampered, tampered.Length, tampered, out var length));
                    Assert.Equal(0, length);
                }

                Assert.Equal(highestIndex, receiver.ReplayProtection[SSRC].S_l);

                // the sequence number wraps, and so the ROC steps, between packets 1 and 2; each is taken once, so the
                // replay window didn't move either
                foreach (var i in new[] { 1, 3, 2 })
                {
                    Assert.Equal(0, UnprotectCopy(receiver, packets[i]));
                    Assert.Equal(SrtpContext.ERROR_REPLAY_CHECK_FAILED, UnprotectCopy(receiver, packets[i]));
                }
            }
        }

        /// <summary>The wrapper locks each direction apart, so a context must not share state with the other one.</summary>
        [Theory]
        [MemberData(nameof(Suites))]
        public async Task DirectionsOfOneSessionRunInParallel(string suite)
        {
            const int packetCount = 5000;
            var local = CreateSession(suite);
            var remote = CreateSession(suite);
            var fromRemote = Enumerable.Range(0, packetCount).Select(i => Numbered(i)).ToArray();
            var lengths = fromRemote.Select(x => { Assert.Equal(0, remote.ProtectRtp(x, x.Length - MAX_OVERHEAD, out var length)); return length; }).ToArray();
            var toRemote = Enumerable.Range(0, packetCount).Select(i => Numbered(i)).ToArray();
            var results = new int[packetCount];

            var protect = Task.Run(() =>
            {
                for (var i = 0; i < packetCount; i++)
                {
                    results[i] = local.ProtectRtp(toRemote[i], toRemote[i].Length - MAX_OVERHEAD, out _);
                }
            });
            var unprotect = Task.Run(() => fromRemote.Select((x, i) => local.UnprotectRtp(x, lengths[i], out _)).ToArray());

            await protect;
            Assert.All(await unprotect, x => Assert.Equal(0, x));
            Assert.All(results, x => Assert.Equal(0, x));
            for (var i = 0; i < packetCount; i++)
            {
                Assert.Equal(0, remote.UnprotectRtp(toRemote[i], lengths[i], out var length));
                Assert.Equal(Numbered(i).Take(length), toRemote[i].Take(length));
                Assert.Equal(Numbered(i).Take(length), fromRemote[i].Take(length));
            }

            byte[] Numbered(int i)
            {
                var packet = CreatePacket(SrtpContextType.RTP, 160);
                packet[2] = (byte)(i >> 8);
                packet[3] = (byte)i;
                return WithRoom(packet);
            }
        }

        /// <summary>
        /// GCM gives its authentication key away if one nonce encrypts two messages: sending a sequence number twice
        /// running is refused, not encrypted.
        /// </summary>
        [Theory]
        [InlineData("AEAD_AES_128_GCM_128")]
        [InlineData("AEAD_AES_256_GCM_128")]
        public void GcmRefusesToReuseTheLastNonce(string suite)
        {
            var sender = CreateContext(suite, SrtpContextType.RTP);
            ProtectPacket(sender, CreatePacket(SrtpContextType.RTP, 20));

            Assert.Throws<ArgumentException>(() => ProtectPacket(sender, CreatePacket(SrtpContextType.RTP, 20)));

            ProtectPacket(sender, CreatePacket(SrtpContextType.RTP, 21));
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// Test case 4 of the GCM specification (McGrew and Viega): AES-128, a 96-bit IV, associated data and a
        /// plaintext that end within a block. Then the same in place, and a changed byte is refused.
        /// </summary>
        [Fact]
        public void GcmEngineMatchesTheSpecification()
        {
            var key = Hex.Decode("feffe9928665731c6d6a8f9467308308");
            var iv = Hex.Decode("cafebabefacedbaddecaf888");
            var associatedData = Hex.Decode("feedfacedeadbeeffeedfacedeadbeefabaddad2");
            var plaintext = Hex.Decode("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39");
            const string expected = "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091" +
                "5bc94fbc3221a5db94fae95ae7121a47";

            var output = new byte[plaintext.Length + 16];
            new GcmEngine(new AesEngine(), key, 16).Encrypt(true, plaintext, output, iv, associatedData);
            Assert.Equal(expected, Hex.ToHexString(output));

            var buffer = new byte[output.Length];
            plaintext.CopyTo(buffer, 0);
            new GcmEngine(AES.CreateEngine(), key, 16).Encrypt(true, buffer.AsSpan(0, plaintext.Length), buffer, iv, associatedData);
            Assert.Equal(expected, Hex.ToHexString(buffer));

            var receiver = new GcmEngine(AES.CreateEngine(), key, 16);
            receiver.Encrypt(false, buffer, buffer, iv, associatedData);
            Assert.Equal(Hex.ToHexString(plaintext), Hex.ToHexString(buffer, 0, plaintext.Length));

            output[5] ^= 1;
            var tampered = (byte[])output.Clone();
            Assert.Throws<InvalidCipherTextException>(() => receiver.Encrypt(false, tampered, tampered, iv, associatedData));
            Assert.Equal(Hex.ToHexString(output), Hex.ToHexString(tampered));
        }

        [Theory]
        [InlineData("AES_128_CM_80")]
        [InlineData("AES_128_CM_32")]
        [InlineData("AES_256_CM_80")]
        [InlineData("AEAD_AES_128_GCM_128")]
        [InlineData("AEAD_AES_256_GCM_128")]
        public void PacketsAreProtectedAndUnprotectedWithoutAllocating(string suite)
        {
            const int packetCount = 1000;
            foreach (var type in new[] { SrtpContextType.RTP, SrtpContextType.RTCP })
            {
                var sender = CreateContext(suite, type);
                var receiver = CreateContext(suite, type);
                var packet = CreatePacket(type, 165);
                var buffer = WithRoom(packet);
                var failures = 0;
                var allocatedBefore = 0L;

                for (var i = -1; i < packetCount; i++)
                {
                    if (i == 0)
                    {
                        allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    }
                    if (type == SrtpContextType.RTP)
                    {
                        buffer[2] = (byte)((i + 1) >> 8);
                        buffer[3] = (byte)(i + 1);
                    }
                    failures += Protect(sender, buffer, packet.Length, buffer, out var length);
                    failures += Unprotect(receiver, buffer, length, buffer, out _);
                }

                // less than a byte per packet: the shared array pool may have to replace a buffer it gave back to the GC
                Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocatedBefore, 0, packetCount - 1);
                Assert.Equal(0, failures);
            }
        }
#endif

        // ---- helpers ----

        /// <summary>Whether the suite authenticates with an HMAC after the packet, not in an AEAD cipher.</summary>
        private static bool HasAuthTag(string suite) => _suites[suite].Auth != SrtpAuth.NONE;

        /// <summary>
        /// The kinds of stream to check. An MKI only works for RTP with an HMAC: for an AEAD suite and for RTCP
        /// the receiving side doesn't look for it, or doesn't authenticate it, as the sending side does.
        /// </summary>
        private static IEnumerable<(SrtpContextType Type, byte[] Mki)> Streams(string suite)
        {
            yield return (SrtpContextType.RTP, null);
            yield return (SrtpContextType.RTCP, null);
            if (HasAuthTag(suite))
            {
                yield return (SrtpContextType.RTP, _mki);
            }
        }

        private static IBlockCipher WithKey(IBlockCipher engine, byte[] key)
        {
            engine.Init(true, new KeyParameter(key));
            return engine;
        }

        private static SrtpContext CreateContext(string suite, SrtpContextType type, byte[] mki = null)
        {
            var profile = _suites[suite];
            var key = Enumerable.Range(0x10, profile.CipherKeyLength >> 3).Select(x => (byte)x).ToArray();
            var salt = Enumerable.Range(0x80, profile.CipherSaltLength >> 3).Select(x => (byte)x).ToArray();
            return new SrtpContext(type, profile, key, salt, mki);
        }

        private static ThreadSafeSrtpSessionContext CreateSession(string suite) =>
            new ThreadSafeSrtpSessionContext(new SrtpSessionContext(
                CreateContext(suite, SrtpContextType.RTP),
                CreateContext(suite, SrtpContextType.RTP),
                CreateContext(suite, SrtpContextType.RTCP),
                CreateContext(suite, SrtpContextType.RTCP)));

        /// <summary>A packet of the given payload length, which also sets its RTP sequence number.</summary>
        private static byte[] CreatePacket(SrtpContextType type, int payloadLength)
        {
            var isRtp = type == SrtpContextType.RTP;
            var packet = new byte[(isRtp ? 12 : 8) + payloadLength];
            for (var i = 0; i < packet.Length; i++)
            {
                packet[i] = (byte)(i * 31 + payloadLength);
            }

            var sequenceNumber = FIRST_SEQUENCE_NUMBER + payloadLength;
            packet[0] = 0x80;
            packet[1] = (byte)(isRtp ? 0 : 200);
            packet[2] = (byte)(sequenceNumber >> 8);
            packet[3] = (byte)sequenceNumber;
            Hex.Decode(SSRC.ToString("x8")).CopyTo(packet, isRtp ? 8 : 4);
            return packet;
        }

        private static byte[] WithRoom(byte[] packet)
        {
            var buffer = new byte[packet.Length + MAX_OVERHEAD];
            packet.CopyTo(buffer, 0);
            return buffer;
        }

        private static void Record(Stream transcript, SrtpContext sender, byte[] packet)
        {
            var buffer = WithRoom(packet);
            transcript.WriteByte((byte)Protect(sender, buffer, packet.Length, buffer, out var length));
            transcript.WriteByte((byte)(length >> 8));
            transcript.WriteByte((byte)length);
            transcript.Write(buffer, 0, length);
        }

        private static byte[] ProtectPacket(SrtpContext sender, byte[] packet)
        {
            var buffer = WithRoom(packet);
            Assert.Equal(0, Protect(sender, buffer, packet.Length, buffer, out var length));
            return buffer.Take(length).ToArray();
        }

        private static int UnprotectCopy(SrtpContext receiver, byte[] packet) =>
            Unprotect(receiver, packet, packet.Length, new byte[packet.Length], out _);

        private static int Protect(SrtpContext context, byte[] input, int length, byte[] output, out int outputLength)
        {
            var segment = new ArraySegment<byte>(input, 0, length);
            return context.ContextType == SrtpContextType.RTP
                ? context.ProtectRtp(segment, output, out outputLength)
                : context.ProtectRtcp(segment, output, out outputLength);
        }

        private static int Unprotect(SrtpContext context, byte[] input, int length, byte[] output, out int outputLength)
        {
            var segment = new ArraySegment<byte>(input, 0, length);
            return context.ContextType == SrtpContextType.RTP
                ? context.UnprotectRtp(segment, output, out outputLength)
                : context.UnprotectRtcp(segment, output, out outputLength);
        }
    }
}
