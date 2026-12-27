//-----------------------------------------------------------------------------
// Filename: DtlsSrtpTransport.cs
//
// Description: This class represents the DTLS SRTP transport connection to use 
// as Client or Server.
//
// Author(s):
// Rafael Soares (raf.csoares@kyubinteractive.com)
//
// History:
// 01 Jul 2020	Rafael Soares   Created.
// 02 Jul 2020  Aaron Clauson   Switched underlying transport from socket to
//                              piped memory stream.
// 30 Dec 2025  Lukas Volf      New DTLS/SRTP impl
// 14 Oct 2026  Andy Ventura    Receive waits on the queue instead of polling it.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Tls;
using SIPSorcery.Net.SharpSRTP.DTLS;
using SIPSorcery.Net.SharpSRTP.DTLSSRTP;
using SIPSorcery.Net.SharpSRTP.SRTP;

namespace SIPSorcery.Net
{
    public delegate void OnDataReadyEvent(byte[] data);
    public delegate void OnDtlsAlertEvent(TlsAlertLevelsEnum alertLevel, TlsAlertTypesEnum alertType, string alertDescription);

    public class DtlsSrtpTransport : DatagramTransport
    {
        public const int MAXIMUM_MTU = 1472; // 1500 - 20 (IP) - 8 (UDP)
        public const int DTLS_RETRANSMISSION_CODE = -1;

        private static readonly ILogger logger = LogFactory.CreateLogger<DtlsSrtpTransport>();

        private IDtlsSrtpPeer _connection;

        /// <summary>
        /// The most datagrams held for <see cref="Receive(byte[], int, int, int)"/>. More than a remote peer can have
        /// in flight in full size packets within the SCTP receive window, and with <see cref="MAXIMUM_MTU"/> it
        /// limits the queue to about 3 MB.
        /// </summary>
        internal const int MAXIMUM_QUEUED_DATAGRAMS = 2048;

        private readonly BlockingCollection<byte[]> _data = new BlockingCollection<byte[]>(new ConcurrentQueue<byte[]>(), MAXIMUM_QUEUED_DATAGRAMS);

        /// <summary>1 once a datagram has been dropped as the queue was full, so that it's only logged once.</summary>
        private int _isQueueFullLogged;

        /// <summary>The number of datagrams waiting to be received.</summary>
        internal int QueuedDatagrams => _data.Count;

        /// <summary>
        /// Cancelled if the transport is closed before the DTLS handshake has completed. A handshake
        /// waiting on <see cref="Receive(byte[], int, int, int)"/> for the remote peer's next flight is
        /// then aborted instead of waiting out the handshake timeout.
        /// </summary>
        private readonly CancellationTokenSource _handshakeCancellation = new CancellationTokenSource();

        private volatile bool _isHandshakeComplete;
        private Certificate _peerCertificate;

        public DatagramTransport Transport { get; internal set; }
        public bool IsClient { get { return _connection is DtlsSrtpClient; } }
        internal SrtpKeys Keys { get; private set; }

        internal ThreadSafeSrtpSessionContext Context { get; private set; }

        public int TimeoutMilliseconds { get { return _connection.TimeoutMilliseconds; } set { _connection.TimeoutMilliseconds = value; } }

        public event OnDataReadyEvent OnDataReady;

        public event OnDtlsAlertEvent OnAlert;

        /// <summary>
        /// The SRTP protection profile the handshake agreed, one of <see cref="Org.BouncyCastle.Tls.SrtpProtectionProfile"/>'s
        /// values, or -1 until it has completed.
        /// </summary>
        public int SrtpProtectionProfile { get; private set; } = -1;

        /// <summary>
        /// The agreed SRTP protection profile's name as RFC 5764 and its successors give it, for example
        /// "SRTP_AES128_CM_HMAC_SHA1_80" or "SRTP_AEAD_AES_128_GCM"; null until the handshake has completed.
        /// </summary>
        public string SrtpProtectionProfileName => ProfileName(SrtpProtectionProfile);

        /// <summary>
        /// The most recent alert, from either side, other than a close_notify: "fatal handshake_failure", say,
        /// with its description if it had one. Null if there has been none. For diagnostics, as an alert is
        /// often the only account of why a handshake failed.
        /// </summary>
        public string LastAlert { get; private set; }

        private static readonly System.Collections.Generic.Dictionary<int, string> _profileNames = ProfileNames();

        private static System.Collections.Generic.Dictionary<int, string> ProfileNames()
        {
            var names = new System.Collections.Generic.Dictionary<int, string>();
            foreach (var field in typeof(Org.BouncyCastle.Tls.SrtpProtectionProfile).GetFields(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (field.IsLiteral && field.FieldType == typeof(int) && field.GetValue(null) is int id && !names.ContainsKey(id))
                {
                    names[id] = field.Name;
                }
            }
            return names;
        }

        /// <summary>The name of an SRTP protection profile (RFC 5764's), or null if it isn't one.</summary>
        public static string ProfileName(int profile) =>
            profile >= 0 && _profileNames.TryGetValue(profile, out var name) ? name : null;

        internal DtlsSrtpTransport(IDtlsSrtpPeer connection)
        {
            this._connection = connection;
            this._connection.OnSessionStarted += DtlsSrtpTransport_OnSessionStarted;
            this._connection.OnAlert += DtlsSrtpTransport_OnAlert;
        }

        /// <summary>
        /// Creates a transport that takes the server role in the DTLS handshake (a=setup:passive), for an application
        /// that has its own socket instead of using an <see cref="RTCPeerConnection"/>.
        /// </summary>
        /// <remarks>
        /// Datagrams from the remote peer go in with <see cref="WriteToRecvStream(byte[])"/> and those to send come out
        /// of <see cref="OnDataReady"/>, which needs its handler before <see cref="DoHandshake(out string)"/> is called.
        /// The remote peer's certificate is not checked: compare the fingerprint of
        /// <see cref="GetRemoteCertificate"/> with the expected one once the handshake has completed.
        /// </remarks>
        /// <param name="certificate">The certificate to present to the remote peer.</param>
        /// <param name="privateKey">The certificate's private key, RSA or ECDSA.</param>
        public static DtlsSrtpTransport CreateServer(Certificate certificate, AsymmetricKeyParameter privateKey)
        {
            short signatureAlgorithm = GetSignatureAlgorithm(certificate, privateKey);
            // No MKI, the same as RTCPeerConnection.
            return new DtlsSrtpTransport(new DtlsSrtpServer(certificate, privateKey, signatureAlgorithm) { ForceDisableMKI = true });
        }

        /// <summary>
        /// Creates a transport that takes the client role in the DTLS handshake (a=setup:active). Otherwise the same as
        /// <see cref="CreateServer(Certificate, AsymmetricKeyParameter)"/>.
        /// </summary>
        /// <param name="certificate">The certificate to present to the remote peer.</param>
        /// <param name="privateKey">The certificate's private key, RSA or ECDSA.</param>
        public static DtlsSrtpTransport CreateClient(Certificate certificate, AsymmetricKeyParameter privateKey)
        {
            short signatureAlgorithm = GetSignatureAlgorithm(certificate, privateKey);
            return new DtlsSrtpTransport(new DtlsSrtpClient(certificate, privateKey, signatureAlgorithm));
        }

        private static short GetSignatureAlgorithm(Certificate certificate, AsymmetricKeyParameter privateKey)
        {
            // The DTLS peers generate a certificate of their own if either is missing.
            if (certificate == null)
            {
                throw new ArgumentNullException(nameof(certificate));
            }

            switch (privateKey)
            {
                case null:
                    throw new ArgumentNullException(nameof(privateKey));
                case RsaKeyParameters _:
                    return SignatureAlgorithm.rsa;
                case ECKeyParameters _:
                    return SignatureAlgorithm.ecdsa;
                default:
                    throw new ArgumentException("The private key must be RSA or ECDSA.", nameof(privateKey));
            }
        }

        private void DtlsSrtpTransport_OnSessionStarted(object sender, DtlsSessionStartedEventArgs e)
        {
            this._peerCertificate = e.PeerCertificate;
            this.Context = new ThreadSafeSrtpSessionContext(e.Context);
            this.SrtpProtectionProfile = e.ProtectionProfile;
        }

        private void DtlsSrtpTransport_OnAlert(object sender, DtlsAlertEventArgs args)
        {
            if (args.AlertType != TlsAlertTypesEnum.CloseNotify)
            {
                LastAlert = $"{args.Level} {args.AlertType}{(string.IsNullOrEmpty(args.Description) ? "" : $": {args.Description}")}";
            }
            OnAlert?.Invoke(args.Level, args.AlertType, args.Description);
        }

        public bool DoHandshake(out string handshakeError)
        {
            DtlsTransport transport = _connection.DoHandshake(out handshakeError, this, null);
            Transport = transport;
            _isHandshakeComplete = transport != null;
            return string.IsNullOrEmpty(handshakeError);
        }

        public bool IsHandshakeComplete()
        {
            return Transport != null;
        }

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

        public Certificate GetRemoteCertificate()
        {
            return _peerCertificate;
        }

        public int GetReceiveLimit() => MAXIMUM_MTU;

        public int GetSendLimit() => MAXIMUM_MTU;

        /// <summary>
        /// Queues a datagram from the remote peer for <see cref="Receive(byte[], int, int, int)"/>.
        /// </summary>
        /// <remarks>
        /// As with a socket's receive buffer, a datagram that doesn't fit is dropped: nothing has authenticated it,
        /// and DTLS handshakes and SCTP both resend what's lost. One larger than <see cref="MAXIMUM_MTU"/> could
        /// not be received, and isn't queued.
        /// </remarks>
        public void WriteToRecvStream(byte[] buffer)
        {
            if (buffer.Length > MAXIMUM_MTU)
            {
                logger.LogDebug("DTLS transport dropped a {Length} byte datagram, the most it can receive is {ReceiveLimit}.", buffer.Length, MAXIMUM_MTU);
            }
            else if (!_data.TryAdd(buffer) && Interlocked.Exchange(ref _isQueueFullLogged, 1) == 0)
            {
                logger.LogWarning("DTLS transport receive queue is full with {Count} datagrams, dropping those that don't fit.", MAXIMUM_QUEUED_DATAGRAMS);
            }
        }

        public void Close()
        {
            if (!_isHandshakeComplete)
            {
                _handshakeCancellation.Cancel();
            }

            var transport = Transport;
            if (transport != null)
            {
                Transport = null;
                transport.Close();
            }
        }

        public int Receive(byte[] buf, int off, int len, int waitMillis)
        {
            // As per the BouncyCastle DatagramReceiver contract a wait of zero is an infinite timeout.
            int timeout = waitMillis == 0 ? Timeout.Infinite : Math.Max(waitMillis, 0);
            int remaining = timeout;
            var waited = Stopwatch.StartNew();

            while (true)
            {
                byte[] data;

                try
                {
                    if (!_data.TryTake(out data, remaining, _handshakeCancellation.Token))
                    {
                        return DTLS_RETRANSMISSION_CODE;
                    }
                }
                catch (OperationCanceledException)
                {
                    // Closed before the handshake completed, no further flights will be delivered.
                    throw new TlsFatalAlert(AlertDescription.user_canceled);
                }

                if (data.Length <= len)
                {
                    Buffer.BlockCopy(data, 0, buf, off, data.Length);
                    return data.Length;
                }

                // Too big for the buffer, which is sized from GetReceiveLimit. BouncyCastle treats an exception
                // from here as fatal to the DTLS connection, and nothing has authenticated this datagram, so it's
                // dropped as RFC 6347 Section 4.1.2.7 has it for an invalid record. See GHSA-x8r5-6rjr-439p.
                logger.LogDebug("DTLS transport dropped a {Length} byte datagram, the most it can receive is {ReceiveLimit}.", data.Length, len);

                if (timeout != Timeout.Infinite)
                {
                    // Only what's left of the wait, so that a run of these can't put off a retransmission.
                    long left = timeout - waited.ElapsedMilliseconds;
                    if (left <= 0)
                    {
                        return DTLS_RETRANSMISSION_CODE;
                    }
                    remaining = (int)left;
                }
            }
        }

        public void Send(byte[] buf, int off, int len)
        {
            if (off != 0 || len < buf.Length)
            {
                buf = buf.AsSpan(off, len).ToArray();
            }
            OnDataReady?.Invoke(buf);
        }

#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1_OR_GREATER
        public int Receive(Span<byte> buffer, int waitMillis)
        {
            byte[] buff = buffer.ToArray();
            int len = Receive(buff, 0, buff.Length, waitMillis);
            if (len > 0)
            {
                buff.AsSpan(0, len).CopyTo(buffer);
            }
            return len;
        }

        public void Send(ReadOnlySpan<byte> buffer)
        {
            Send(buffer.ToArray(), 0, buffer.Length);
        }
#endif
    }
}
