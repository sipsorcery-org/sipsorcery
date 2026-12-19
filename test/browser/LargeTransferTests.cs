//-----------------------------------------------------------------------------
// Filename: LargeTransferTests.cs
//
// Description: A large transfer from SIPSorcery to a browser over a data
// channel (issue #1391).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 19 Dec 2026	Claude Code - Opus 5.5	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.Net;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    public class LargeTransferTests : BrowserTestBase
    {
        private const string LABEL = "bulk";
        private const int MESSAGE_SIZE = 65536;

        /// <summary>
        /// A transfer that makes no progress for this long has stalled.
        /// </summary>
        private const int STALL_SECONDS = 30;

        /// <summary>
        /// DTLS datagrams counted in but not handed up as records, allowed for the counters starting at slightly
        /// different moments: the receive already waiting when the transport is wrapped isn't counted.
        /// </summary>
        private const int DISCARD_ALLOWANCE = 4;

        public LargeTransferTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        private static int EnvInt(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), out int value) ? value : fallback;

        /// <summary>
        /// SIPSorcery sends 200 MB to the browser over a data channel in 64 KB messages, as fast as the channel
        /// takes them, waiting only while bufferedAmount is over 4 MB, as an application would. Every byte
        /// arrives, the channel stays open, and every DTLS datagram from the browser decrypts.
        ///
        /// Issue #1391: the browser's connection failed part way through such transfers. SIPSorcery's RTP channel
        /// could have two UDP receives outstanding on the one buffer (fixed by #1895), so datagrams from the
        /// browser overwrote each other and failed DTLS decryption. BouncyCastle 1.9 answered with a fatal
        /// bad_record_mac alert, which ended the connection; BouncyCastle 2 drops a record that fails, so since
        /// then the transfer only lost packets. A bulk transfer hits the race within seconds: at 200 MB this test
        /// caught it in half the runs, each time with thousands of records dropped.
        ///
        /// For measuring throughput: SIPSORCERY_BULK_MB sets the size, SIPSORCERY_BULK_BUFFERED the bufferedAmount
        /// limit (0 queues everything at once) and SIPSORCERY_BULK_LOSS drops that many in 1000 of SIPSorcery's
        /// outgoing SCTP packets that carry DATA. The output logs the SCTP sender's windows every second.
        /// </summary>
        [Fact]
        public async Task SipsorcerySendsToBrowser()
        {
            long total = EnvInt("SIPSORCERY_BULK_MB", 200) * 1024L * 1024L;
            long bufferedLimit = EnvInt("SIPSORCERY_BULK_BUFFERED", 4 * 1024 * 1024);
            int lossPerMille = EnvInt("SIPSORCERY_BULK_LOSS", 0);

            var (sip, signalling) = Connect();
            await sip.CreateDataChannelAsync(LABEL);
            await signalling.NegotiateAsync(Side.Sipsorcery);
            await signalling.WaitConnectedAsync();

            Browser.WaitForChannel(LABEL);
            await signalling.UntilAsync(() => sip.Channel(LABEL)?.readyState == RTCDataChannelState.open,
                () => $"SIPSorcery's data channel is {sip.Channel(LABEL)?.readyState.ToString() ?? "not announced"}.");
            Browser.CountChannel(LABEL);

            // The SCTP transport's DTLS transport is wrapped to count the records it hands up, against the DTLS
            // datagrams that arrive: the difference is the records DTLS discarded, as it does one that fails
            // decryption (RFC 6347 section 4.1.2.7).
            var sctp = sip.Pc.sctp!;
            var counting = new CountingTransport(sctp.transport, lossPerMille);
            long dtlsDatagrams = 0;
            sip.Pc.GetRtpChannel().OnRTPDataReceived += (localPort, remoteEndPoint, buffer) =>
            {
                // DTLS records start with a content type from 20 to 63 (RFC 7983).
                if (buffer.Length > 0 && buffer[0] >= 20 && buffer[0] <= 63)
                {
                    Interlocked.Increment(ref dtlsDatagrams);
                }
            };
            typeof(RTCSctpTransport).GetProperty(nameof(RTCSctpTransport.transport))!.SetValue(sctp, counting);

            var channel = sip.Channel(LABEL)!;
            string? sipError = null;
            channel.onerror += e => sipError = e;

            var payload = new byte[MESSAGE_SIZE];
            new Random(1391).NextBytes(payload);
            long queued = 0;
            Exception? sendException = null;
            using var stop = new CancellationTokenSource();

            Output.WriteLine($"Sending {total / (1024 * 1024)} MB in {MESSAGE_SIZE} byte messages, bufferedAmount limit {bufferedLimit}" +
                (lossPerMille > 0 ? $", dropping {lossPerMille} in 1000 outgoing DATA packets." : "."));
            var watch = Stopwatch.StartNew();

            var sender = Task.Run(async () =>
            {
                try
                {
                    while (Interlocked.Read(ref queued) < total && !stop.IsCancellationRequested && channel.readyState == RTCDataChannelState.open)
                    {
                        while (bufferedLimit > 0 && channel.bufferedAmount > (ulong)bufferedLimit &&
                            !stop.IsCancellationRequested && channel.readyState == RTCDataChannelState.open)
                        {
                            await Task.Delay(1).ConfigureAwait(false);
                        }

                        int count = (int)Math.Min(MESSAGE_SIZE, total - Interlocked.Read(ref queued));
                        channel.send(payload, 0, count);
                        Interlocked.Add(ref queued, count);
                    }
                }
                catch (Exception ex)
                {
                    sendException = ex;
                }
            });

            BrowserChannelStats stats;
            string outcome;
            long lastBytes = -1;
            var sinceProgress = Stopwatch.StartNew();

            while (true)
            {
                await Task.Delay(1000);
                stats = Browser.ChannelStats(LABEL);

                Output.WriteLine($"{watch.Elapsed.TotalSeconds,6:F1}s browser {stats.Bytes / (1024.0 * 1024.0),7:F1} MB, channel {stats.ReadyState}, " +
                    $"connection {stats.ConnectionState}, SCTP {stats.SctpState}; SIPSorcery queued {Interlocked.Read(ref queued) / (1024.0 * 1024.0):F1} MB, " +
                    $"{SenderState(sip.Pc)}; DTLS datagrams in {Interlocked.Read(ref dtlsDatagrams)}, records up {counting.Received}, DATA dropped {counting.Dropped}.");

                if (stats.Bytes >= total)
                {
                    outcome = "complete";
                    break;
                }
                if (stats.ReadyState != "open")
                {
                    outcome = $"the browser's channel is {stats.ReadyState}, its connection {stats.ConnectionState}";
                    break;
                }
                if (sendException != null)
                {
                    outcome = $"SIPSorcery's send failed: {sendException.Message}";
                    break;
                }
                if (stats.Bytes != lastBytes)
                {
                    lastBytes = stats.Bytes;
                    sinceProgress.Restart();
                }
                else if (sinceProgress.Elapsed.TotalSeconds > STALL_SECONDS)
                {
                    outcome = $"no progress for {STALL_SECONDS} s";
                    break;
                }
            }

            stop.Cancel();
            await sender;

            double seconds = watch.Elapsed.TotalSeconds;
            long discarded = Interlocked.Read(ref dtlsDatagrams) - counting.Received;
            Output.WriteLine($"Outcome: {outcome} after {seconds:F1} s, the browser received {stats.Bytes / (1024.0 * 1024.0):F1} MB " +
                $"in {stats.Messages} messages ({stats.Bytes * 8 / seconds / 1e6:F0} Mbit/s); DTLS discarded {discarded} records.");
            Output.WriteLine($"Browser channel error: {stats.Error?.ToString() ?? "none"}. SIPSorcery channel error: {sipError ?? "none"}, " +
                $"SCTP transport {sip.Pc.sctp?.state}.");
            Output.WriteLine($"Browser events: {Browser.Events()}");

            Assert.True(outcome == "complete", $"The transfer didn't complete: {outcome}, after {stats.Bytes} of {total} bytes.");
            Assert.Equal((total + MESSAGE_SIZE - 1) / MESSAGE_SIZE, stats.Messages);
            Assert.Null(stats.Error);
            Assert.Null(sipError);
            Assert.True(discarded <= DISCARD_ALLOWANCE,
                $"DTLS discarded {discarded} records from the browser: received datagrams that failed decryption.");
        }

        /// <summary>
        /// The SCTP sender's congestion and receiver windows and bytes in flight, read by reflection: for the log only.
        /// </summary>
        private static string SenderState(RTCPeerConnection pc)
        {
            try
            {
                var association = pc.sctp?.RTCSctpAssociation;
                if (association == null)
                {
                    return "no SCTP association";
                }

                const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
                var dataSender = typeof(SctpAssociation).GetField("_dataSender", Instance)!.GetValue(association)!;
                var type = dataSender.GetType();
                object? Field(string name) => type.GetField(name, Instance)?.GetValue(dataSender);
                object? Property(string name) => type.GetProperty(name, Instance)?.GetValue(dataSender);

                return $"cwnd {Field("_congestionWindow")}, rwnd {Field("_receiverWindow")}, outstanding {Property("_outstandingBytes")}";
            }
            catch (Exception ex)
            {
                return $"SCTP sender state unavailable ({ex.GetType().Name})";
            }
        }

        /// <summary>
        /// Wraps the DTLS transport under SIPSorcery's SCTP transport. It counts the records the DTLS transport
        /// hands up and can drop some of the SCTP packets sent that carry DATA (chunk type 0, the first chunk
        /// after the 12 byte common header).
        /// </summary>
        private sealed class CountingTransport : Org.BouncyCastle.Tls.DatagramTransport
        {
            private readonly Org.BouncyCastle.Tls.DatagramTransport _inner;
            private readonly int _lossPerMille;
            private readonly Random _random = new Random(1391);
            private long _received;
            private long _dropped;

            public long Received => Interlocked.Read(ref _received);

            public long Dropped => Interlocked.Read(ref _dropped);

            public CountingTransport(Org.BouncyCastle.Tls.DatagramTransport inner, int lossPerMille)
            {
                _inner = inner;
                _lossPerMille = lossPerMille;
            }

            private int CountReceived(int length)
            {
                if (length > 0)
                {
                    Interlocked.Increment(ref _received);
                }
                return length;
            }

            private bool Drop(ReadOnlySpan<byte> packet)
            {
                if (_lossPerMille <= 0 || packet.Length <= 12 || packet[12] != 0)
                {
                    return false;
                }

                lock (_random)
                {
                    if (_random.Next(1000) >= _lossPerMille)
                    {
                        return false;
                    }
                }

                Interlocked.Increment(ref _dropped);
                return true;
            }

            public int GetReceiveLimit() => _inner.GetReceiveLimit();

            public int GetSendLimit() => _inner.GetSendLimit();

            public int Receive(byte[] buf, int off, int len, int waitMillis) => CountReceived(_inner.Receive(buf, off, len, waitMillis));

            public int Receive(Span<byte> buffer, int waitMillis) => CountReceived(_inner.Receive(buffer, waitMillis));

            public void Send(byte[] buf, int off, int len)
            {
                if (!Drop(buf.AsSpan(off, len)))
                {
                    _inner.Send(buf, off, len);
                }
            }

            public void Send(ReadOnlySpan<byte> buffer)
            {
                if (!Drop(buffer))
                {
                    _inner.Send(buffer);
                }
            }

            public void Close() => _inner.Close();
        }
    }
}
