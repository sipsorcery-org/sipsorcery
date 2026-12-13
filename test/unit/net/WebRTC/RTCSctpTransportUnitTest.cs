//-----------------------------------------------------------------------------
// Filename: RTCSctpTransportUnitTest.cs
//
// Description: Unit tests for RTCSctpTransport: the SCTP association's set up
// when both ends start it at once, as a browser and SIPSorcery do once DTLS
// is up.
//
// History:
// 13 Dec 2026	Claude Code - Opus 5.5	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Tls;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCSctpTransportUnitTest
    {
        private readonly ILogger logger;

        public RTCSctpTransportUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The browser's INIT reached SIPSorcery first, so its COOKIE ECHO establishes the association before
        /// the peer connection asks for one (<see cref="RTCSctpTransport.Associate"/>). No INIT goes out (RFC
        /// 9260 section 5.1 sends one only from CLOSED), and the association stays established and the transport
        /// connected. The transport used to be put back to connecting, and a data channel created after that
        /// waited for a connection that had already happened.
        /// </summary>
        [Fact]
        public void CookieEchoFirst_AssociateSendsNoInitAndTheTransportStaysConnected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var dtls = new RecordingDatagramTransport();
            var sctp = new RTCSctpTransport(5000, 5000, 0);
            sctp.Start(dtls, false);

            try
            {
                var association = sctp.RTCSctpAssociation;
                association.GotCookie(CookieFor(association));
                Assert.Equal(SctpAssociationState.Established, association.State);
                Assert.Equal(RTCSctpTransportState.Connected, sctp.state);

                sctp.Associate();

                Assert.Equal(SctpAssociationState.Established, association.State);
                Assert.Equal(RTCSctpTransportState.Connected, sctp.state);
                Assert.DoesNotContain(SctpChunkType.INIT, dtls.SentChunkTypes());
            }
            finally
            {
                sctp.Close();
            }
        }

        /// <summary>
        /// The peer connection's <see cref="RTCSctpTransport.Associate"/> and the browser's COOKIE ECHO, on the
        /// receive thread, at the same moment, many times over. Whichever is first, the other can't undo it: an
        /// association the cookie established stays established, with no INIT after its COOKIE ACK, and the
        /// transport stays connected. The INIT used to go out after the cookie, putting the association back to
        /// COOKIE-WAIT, and a data channel opened in between was refused and never opened (seen on CI with Edge).
        /// </summary>
        [Fact]
        public async Task AssociateAndCookieEchoAtOnce_NeitherUndoesTheOther()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            for (int i = 0; i < 300; i++)
            {
                var dtls = new RecordingDatagramTransport();
                var sctp = new RTCSctpTransport(5000, 5000, 0);
                sctp.Start(dtls, false);

                try
                {
                    var association = sctp.RTCSctpAssociation;
                    var cookie = CookieFor(association);
                    bool cookieTaken = false;

                    using (var barrier = new Barrier(2))
                    {
                        var associate = Task.Run(() =>
                        {
                            barrier.SignalAndWait();
                            sctp.Associate();
                        });

                        var cookieEcho = Task.Run(() =>
                        {
                            barrier.SignalAndWait();
                            try
                            {
                                association.GotCookie(cookie);
                                cookieTaken = true;
                            }
                            catch (ApplicationException)
                            {
                                // The INIT went first and this association doesn't take a cookie in COOKIE-WAIT:
                                // the INIT ACK path carries on, as before.
                            }
                        });

                        await Task.WhenAll(associate, cookieEcho);
                    }

                    var chunks = dtls.SentChunkTypes();

                    if (cookieTaken)
                    {
                        Assert.True(association.State == SctpAssociationState.Established, $"Run {i}: the association is {association.State} after the cookie established it; sent {string.Join(", ", chunks)}.");
                        Assert.True(sctp.state == RTCSctpTransportState.Connected, $"Run {i}: the transport is {sctp.state} with the association established.");
                        int cookieAck = chunks.IndexOf(SctpChunkType.COOKIE_ACK);
                        Assert.True(cookieAck >= 0, $"Run {i}: no COOKIE ACK was sent.");
                        Assert.DoesNotContain(SctpChunkType.INIT, chunks.Skip(cookieAck + 1));
                    }
                    else
                    {
                        Assert.Equal(SctpAssociationState.CookieWait, association.State);
                        Assert.Equal(RTCSctpTransportState.Connecting, sctp.state);
                        Assert.Contains(SctpChunkType.INIT, chunks);
                    }
                }
                finally
                {
                    sctp.Close();
                }
            }
        }

        /// <summary>
        /// The cookie the transport put in its INIT ACK to the remote party's INIT, echoed back: the
        /// association's own tag and TSN, as <see cref="RTCSctpTransport"/> answers.
        /// </summary>
        private static SctpTransportCookie CookieFor(SctpAssociation association) => new SctpTransportCookie
        {
            SourcePort = 5000,
            DestinationPort = 5000,
            RemoteTag = 0x12345678,
            RemoteTSN = 1000,
            RemoteARwnd = SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW,
            Tag = association.VerificationTag,
            TSN = association.TSN,
            ARwnd = SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW,
            CreatedAt = DateTime.UtcNow,
            Lifetime = 60,
            PeerSupportsForwardTsn = true,
        };

        /// <summary>
        /// A DTLS transport that records what's sent over it and receives nothing.
        /// </summary>
        private sealed class RecordingDatagramTransport : DatagramTransport
        {
            private readonly ManualResetEventSlim _closed = new ManualResetEventSlim(false);

            public ConcurrentQueue<byte[]> Sent { get; } = new ConcurrentQueue<byte[]>();

            /// <summary>The types of the chunks sent, in order.</summary>
            public List<SctpChunkType> SentChunkTypes() =>
                Sent.SelectMany(buffer => SctpPacket.Parse(buffer, 0, buffer.Length).Chunks)
                    .Where(chunk => chunk.KnownType.HasValue)
                    .Select(chunk => chunk.KnownType.Value)
                    .ToList();

            public int GetReceiveLimit() => 1500;

            public int GetSendLimit() => 1500;

            public int Receive(byte[] buf, int off, int len, int waitMillis)
            {
                _closed.Wait(waitMillis);
                return DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE;
            }

            public void Send(byte[] buf, int off, int len) => Sent.Enqueue(buf.AsSpan(off, len).ToArray());

#if NET6_0_OR_GREATER
            public int Receive(Span<byte> buffer, int waitMillis)
            {
                _closed.Wait(waitMillis);
                return DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE;
            }

            public void Send(ReadOnlySpan<byte> buffer) => Sent.Enqueue(buffer.ToArray());
#endif

            public void Close() => _closed.Set();
        }
    }
}
