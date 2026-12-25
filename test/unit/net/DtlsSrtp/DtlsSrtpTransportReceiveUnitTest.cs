//-----------------------------------------------------------------------------
// Filename: DtlsSrtpTransportReceiveUnitTest.cs
//
// Description: Tests for the receive side of the DtlsSrtpTransport, the
// DatagramTransport BouncyCastle reads handshake flights and, once the
// handshake is complete, SCTP packets from. Receive used to poll its queue
// with Thread.Sleep(25), delaying every packet by up to a poll interval and
// keeping its thread busy waking for the whole of each wait. It now blocks on
// the queue and returns as soon as a packet is written to it.
//
// History:
// 14 Oct 2026  Andy Ventura    Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using SIPSorcery.Net.SharpSRTP.DTLSSRTP;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class DtlsSrtpTransportReceiveUnitTest
    {
        private const int LONG_WAIT_MILLISECONDS = 10000;

        private readonly ILogger logger;

        public DtlsSrtpTransportReceiveUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A packet already queued is returned straight away, copied to the requested offset.
        /// </summary>
        [Fact]
        public void Receive_QueuedPacket_ReturnedAtOffset()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            transport.WriteToRecvStream(new byte[] { 1, 2, 3 });

            var buffer = new byte[8];
            int received = transport.Receive(buffer, 2, buffer.Length - 2, LONG_WAIT_MILLISECONDS);

            Assert.Equal(3, received);
            Assert.Equal(new byte[] { 0, 0, 1, 2, 3, 0, 0, 0 }, buffer);
        }

        /// <summary>
        /// With nothing written the receive waits for its timeout and then reports it with
        /// DTLS_RETRANSMISSION_CODE, which is what BouncyCastle and the SCTP transport expect.
        /// </summary>
        [Fact]
        public void Receive_NoPacket_TimesOut()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));

            var sw = Stopwatch.StartNew();
            int received = transport.Receive(new byte[DtlsSrtpTransport.MAXIMUM_MTU], 0, DtlsSrtpTransport.MAXIMUM_MTU, 200);
            sw.Stop();

            Assert.Equal(DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE, received);
            Assert.InRange(sw.ElapsedMilliseconds, 150, LONG_WAIT_MILLISECONDS);
        }

        /// <summary>
        /// A packet written while a receive is waiting wakes it. The old poll returned up to 25 ms
        /// (one sleep) late, a median of about 12 ms; waiting on the queue returns well inside
        /// a millisecond. The median keeps a scheduling hiccup in a single round from failing it.
        /// </summary>
        [Fact]
        public async Task Receive_PacketWrittenDuringWait_ReturnsPromptly()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const int ROUNDS = 20;

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            var latencies = new double[ROUNDS];

            for (int i = 0; i < ROUNDS; i++)
            {
                var receiveTask = Task.Factory.StartNew(() =>
                {
                    int received = transport.Receive(new byte[DtlsSrtpTransport.MAXIMUM_MTU], 0, DtlsSrtpTransport.MAXIMUM_MTU, LONG_WAIT_MILLISECONDS);
                    long returnedAt = Stopwatch.GetTimestamp();
                    Assert.Equal(1, received);
                    return returnedAt;
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                // Give the receive time to start waiting before the packet arrives.
                await Task.Delay(30);

                long writtenAt = Stopwatch.GetTimestamp();
                transport.WriteToRecvStream(new byte[] { (byte)i });

                var winner = await Task.WhenAny(receiveTask, Task.Delay(LONG_WAIT_MILLISECONDS));
                Assert.True(winner == receiveTask, "Receive did not return after a packet was written.");

                latencies[i] = (await receiveTask - writtenAt) * 1000.0 / Stopwatch.Frequency;
            }

            double median = latencies.OrderBy(x => x).ElementAt(ROUNDS / 2);

            logger.LogDebug("Receive wake latency median {Median:0.000} ms, max {Max:0.000} ms.", median, latencies.Max());

            Assert.True(median < 5, $"Median receive wake latency was {median:0.000} ms.");
        }

        /// <summary>
        /// Closing the transport before the handshake completes wakes a waiting receive, which
        /// fails with a user_canceled alert so BouncyCastle abandons the handshake.
        /// </summary>
        [Fact]
        public async Task Close_BeforeHandshakeComplete_WakesWaitingReceive()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));

            var receiveTask = Task.Factory.StartNew(
                () => transport.Receive(new byte[DtlsSrtpTransport.MAXIMUM_MTU], 0, DtlsSrtpTransport.MAXIMUM_MTU, LONG_WAIT_MILLISECONDS),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            await Task.Delay(50);

            var sw = Stopwatch.StartNew();
            transport.Close();

            var winner = await Task.WhenAny(receiveTask, Task.Delay(LONG_WAIT_MILLISECONDS));
            sw.Stop();

            Assert.True(winner == receiveTask, "Receive did not return after the transport was closed.");
            var alert = await Assert.ThrowsAsync<TlsFatalAlert>(() => receiveTask);
            Assert.Equal(AlertDescription.user_canceled, alert.AlertDescription);
            Assert.True(sw.ElapsedMilliseconds < LONG_WAIT_MILLISECONDS / 2, $"Receive took {sw.ElapsedMilliseconds} ms to return after close.");
        }

        /// <summary>
        /// A handshake with no remote peer, closed part way through, ends at the close rather
        /// than running on to the handshake timeout.
        /// </summary>
        [Fact]
        public async Task Close_DuringHandshake_HandshakeEndsPromptly()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            transport.TimeoutMilliseconds = LONG_WAIT_MILLISECONDS;

            var handshakeTask = Task.Factory.StartNew(() => transport.DoHandshake(out _),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            await Task.Delay(500);

            var sw = Stopwatch.StartNew();
            transport.Close();

            var winner = await Task.WhenAny(handshakeTask, Task.Delay(LONG_WAIT_MILLISECONDS / 2));
            sw.Stop();

            Assert.True(winner == handshakeTask, $"Handshake still running {sw.ElapsedMilliseconds} ms after close.");
            Assert.False(await handshakeTask);
            Assert.False(transport.IsHandshakeComplete());
        }

        /// <summary>
        /// Once the handshake has completed a close leaves receive semantics as they were: the
        /// SCTP receive thread keeps getting timeouts, which it ends on, rather than errors.
        /// </summary>
        [Fact]
        public async Task Close_AfterHandshakeComplete_ReceiveStillTimesOut()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var client = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            var server = new DtlsSrtpTransport(new DtlsSrtpServer(new BcTlsCrypto()));
            client.TimeoutMilliseconds = LONG_WAIT_MILLISECONDS;
            server.TimeoutMilliseconds = LONG_WAIT_MILLISECONDS;

            client.OnDataReady += server.WriteToRecvStream;
            server.OnDataReady += client.WriteToRecvStream;

            var serverTask = Task.Factory.StartNew(() => server.DoHandshake(out _),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var clientTask = Task.Factory.StartNew(() => client.DoHandshake(out _),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            var bothTask = Task.WhenAll(serverTask, clientTask);
            Assert.True(await Task.WhenAny(bothTask, Task.Delay(LONG_WAIT_MILLISECONDS)) == bothTask, "Handshake timed out.");
            Assert.True(await serverTask);
            Assert.True(await clientTask);

            client.Close();

            // Anything the server sent after the handshake is still delivered, then the timeout.
            int received = 0;
            for (int i = 0; i < 10 && received != DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE; i++)
            {
                received = client.Receive(new byte[DtlsSrtpTransport.MAXIMUM_MTU], 0, DtlsSrtpTransport.MAXIMUM_MTU, 100);
            }

            Assert.Equal(DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE, received);
        }

        /// <summary>
        /// Datagrams nothing receives are only kept up to a limit, and the first ones in are the ones kept. The queue
        /// had no limit, and grew for as long as the remote peer sent.
        /// </summary>
        [Fact]
        public void WriteToRecvStream_NothingReceiving_QueueIsLimited()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            transport.WriteToRecvStream(new byte[] { 1 });
            for (int i = 0; i < DtlsSrtpTransport.MAXIMUM_QUEUED_DATAGRAMS + 100; i++)
            {
                transport.WriteToRecvStream(new byte[] { 2 });
            }

            Assert.Equal(DtlsSrtpTransport.MAXIMUM_QUEUED_DATAGRAMS, transport.QueuedDatagrams);

            var buffer = new byte[8];
            Assert.Equal(1, transport.Receive(buffer, 0, buffer.Length, LONG_WAIT_MILLISECONDS));
            Assert.Equal(1, buffer[0]);

            // There's room for one again.
            transport.WriteToRecvStream(new byte[] { 3 });
            Assert.Equal(DtlsSrtpTransport.MAXIMUM_QUEUED_DATAGRAMS, transport.QueuedDatagrams);
        }

        /// <summary>
        /// A datagram bigger than the transport can receive isn't queued, which limits the bytes held as well as
        /// the count.
        /// </summary>
        [Fact]
        public void WriteToRecvStream_LargerThanTheReceiveLimit_NotQueued()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            transport.WriteToRecvStream(new byte[DtlsSrtpTransport.MAXIMUM_MTU + 1]);
            Assert.Equal(0, transport.QueuedDatagrams);
            transport.WriteToRecvStream(new byte[DtlsSrtpTransport.MAXIMUM_MTU]);
            Assert.Equal(1, transport.QueuedDatagrams);
        }

        /// <summary>
        /// A datagram too big for the buffer is dropped, and the same receive goes on to return the next
        /// one. Copying it threw, which BouncyCastle takes as fatal. See GHSA-x8r5-6rjr-439p.
        /// </summary>
        [Fact]
        public void Receive_OversizedPacket_DroppedAndNextReturned()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            transport.WriteToRecvStream(new byte[7]);
            transport.WriteToRecvStream(new byte[] { 1, 2, 3, 4, 5, 6 });

            // Room for six bytes, not the eight of the whole array.
            var buffer = new byte[8];
            int received = transport.Receive(buffer, 1, 6, LONG_WAIT_MILLISECONDS);

            Assert.Equal(6, received);
            Assert.Equal(new byte[] { 0, 1, 2, 3, 4, 5, 6, 0 }, buffer);
        }

        /// <summary>
        /// Oversized datagrams that keep arriving don't extend the wait, otherwise they could hold off the
        /// handshake's retransmissions.
        /// </summary>
        [Fact]
        public async Task Receive_OversizedPacketsKeepArriving_StillTimesOut()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));

            using (var stop = new CancellationTokenSource())
            {
                var writeTask = Task.Factory.StartNew(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        transport.WriteToRecvStream(new byte[DtlsSrtpTransport.MAXIMUM_MTU]);
                        Thread.Sleep(10);
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                var receiveTask = Task.Factory.StartNew(
                    () => transport.Receive(new byte[DtlsSrtpTransport.MAXIMUM_MTU], 0, DtlsSrtpTransport.MAXIMUM_MTU - 1, 300),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                var winner = await Task.WhenAny(receiveTask, Task.Delay(LONG_WAIT_MILLISECONDS));
                stop.Cancel();
                await writeTask;

                Assert.True(winner == receiveTask, "Receive did not time out while oversized datagrams were arriving.");
                Assert.Equal(DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE, await receiveTask);
            }
        }

        /// <summary>
        /// Oversized datagrams, which anyone able to send from the remote peer's address can produce, neither
        /// fail the handshake nor stop data being received once it has completed.
        /// </summary>
        [Fact]
        public async Task Receive_OversizedPacket_HandshakeAndDataSurvive()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var client = new DtlsSrtpTransport(new DtlsSrtpClient(new BcTlsCrypto()));
            var server = new DtlsSrtpTransport(new DtlsSrtpServer(new BcTlsCrypto()));
            client.TimeoutMilliseconds = LONG_WAIT_MILLISECONDS;
            server.TimeoutMilliseconds = LONG_WAIT_MILLISECONDS;

            // A handshake record's content type and version, then zeros.
            var oversized = new byte[DtlsSrtpTransport.MAXIMUM_MTU + 1];
            oversized[0] = 22;
            oversized[1] = 254;
            oversized[2] = 253;

            // One ahead of every flight, in both directions.
            client.OnDataReady += data => { server.WriteToRecvStream(oversized); server.WriteToRecvStream(data); };
            server.OnDataReady += data => { client.WriteToRecvStream(oversized); client.WriteToRecvStream(data); };

            var serverTask = Task.Factory.StartNew(() => server.DoHandshake(out _),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var clientTask = Task.Factory.StartNew(() => client.DoHandshake(out _),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            var bothTask = Task.WhenAll(serverTask, clientTask);
            Assert.True(await Task.WhenAny(bothTask, Task.Delay(LONG_WAIT_MILLISECONDS)) == bothTask, "Handshake timed out.");
            Assert.True(await serverTask);
            Assert.True(await clientTask);

            // The encrypted send goes through OnDataReady, so it too is behind an oversized datagram.
            client.Transport.Send(new byte[] { 1, 2, 3 }, 0, 3);

            var buffer = new byte[DtlsSrtpTransport.MAXIMUM_MTU];
            int received = DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE;
            for (int i = 0; i < 10 && received == DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE; i++)
            {
                received = server.Transport.Receive(buffer, 0, buffer.Length, 500);
            }

            Assert.Equal(3, received);
            Assert.Equal(new byte[] { 1, 2, 3 }, buffer.Take(3));
        }
    }
}
