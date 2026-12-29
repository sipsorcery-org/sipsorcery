//-----------------------------------------------------------------------------
// Filename: TurnServer.cs
//
// Description: Implements a TURN Server as defined in RFC 5766.
//
// Provides relay-based NAT traversal for clients that cannot use direct
// peer-to-peer connectivity. Supports both TCP and UDP control channels,
// long-term credentials (RFC 5389 Section 10.2), permissions, and
// channel bindings.
//
// Author(s):
// SIPSorcery Contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.HighPerformance.Buffers;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Configuration for <see cref="TurnServer"/>.
    /// </summary>
    public class TurnServerConfig
    {
        /// <summary>
        /// The address to listen on for client connections. Default is <see cref="IPAddress.Loopback"/>.
        /// </summary>
        public IPAddress ListenAddress { get; set; } = IPAddress.Loopback;

        /// <summary>
        /// The port to listen on. Default is 3478 (standard STUN/TURN port).
        /// </summary>
        public int Port { get; set; } = 3478;

        /// <summary>
        /// Whether to accept TCP control connections. Default is true.
        /// </summary>
        public bool EnableTcp { get; set; } = true;

        /// <summary>
        /// Whether to accept UDP control datagrams. Default is true.
        /// </summary>
        public bool EnableUdp { get; set; } = true;

        /// <summary>
        /// The address advertised in XOR-RELAYED-ADDRESS responses. Set to a public IP
        /// when the server is behind NAT. Defaults to <see cref="ListenAddress"/>.
        /// </summary>
        public IPAddress RelayAddress { get; set; }

        /// <summary>
        /// Long-term credential username (RFC 5389 Section 10.2).
        /// </summary>
        public string Username { get; set; } = "turn-user";

        /// <summary>
        /// Long-term credential password.
        /// </summary>
        public string Password { get; set; } = "turn-pass";

        /// <summary>
        /// The REALM value for authentication challenges.
        /// </summary>
        public string Realm { get; set; } = "sipsorcery";

        /// <summary>
        /// Default allocation lifetime in seconds. Default is 600 (10 minutes).
        /// </summary>
        public int DefaultLifetimeSeconds { get; set; } = 600;

        /// <summary>
        /// Optional shared secret enabling REST-style ephemeral credentials
        /// (draft-uberti-behave-turn-rest, also referenced by RFC 8489 Section 9.2).
        /// When set, <see cref="Username"/> / <see cref="Password"/> are ignored. Clients must
        /// present <c>USERNAME = "{unix-expiry}:{userId}"</c> and
        /// <c>PASSWORD = base64(HMAC-SHA1(StaticAuthSecret, "USERNAME:REALM"))</c>. The expiry
        /// is enforced and expired credentials are rejected with 401 Unauthorized.
        /// </summary>
        public string StaticAuthSecret { get; set; }

        /// <summary>
        /// Inclusive lower bound for the relay UDP port. If both <see cref="RelayPortMin"/>
        /// and <see cref="RelayPortMax"/> are zero (the default) the relay socket is bound to
        /// an ephemeral port chosen by the OS.
        /// </summary>
        public int RelayPortMin { get; set; } = 0;

        /// <summary>
        /// Inclusive upper bound for the relay UDP port. See <see cref="RelayPortMin"/>.
        /// </summary>
        public int RelayPortMax { get; set; } = 0;
    }

    /// <summary>
    /// Represents a TURN allocation — the server-side state for a single client's relay session.
    /// </summary>
    public class TurnAllocation : IDisposable
    {
        /// <summary>Unique identifier (typically the client's remote endpoint string).</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>The UDP socket used to relay data to/from peers.</summary>
        public UdpClient RelaySocket { get; set; }

        /// <summary>The relay endpoint (IP + port) advertised to the client.</summary>
        public IPEndPoint RelayEndPoint { get; set; }

        /// <summary>When this allocation expires (UTC).</summary>
        public DateTime Expiry { get; set; }

        /// <summary>
        /// Installed permissions: peer IP address → expiry time.
        /// Per RFC 5766 Section 8, permissions expire after 300 seconds.
        /// </summary>
        public ConcurrentDictionary<string, DateTime> Permissions { get; } = new ConcurrentDictionary<string, DateTime>();

        /// <summary>Channel number → peer endpoint mapping.</summary>
        public ConcurrentDictionary<ushort, IPEndPoint> ChannelBindings { get; } = new ConcurrentDictionary<ushort, IPEndPoint>();

        /// <summary>Peer endpoint string → channel number (reverse lookup).</summary>
        public ConcurrentDictionary<string, ushort> ReverseChannelBindings { get; } = new ConcurrentDictionary<string, ushort>();

        // Internal: TCP stream for sending relay data back to the client (null for UDP clients).
        internal NetworkStream TcpStream { get; set; }

        // Internal: UDP client endpoint for sending relay data back (null for TCP clients).
        internal IPEndPoint UdpClientEndPoint { get; set; }

        // Internal: reference to the server's UDP control socket for sending responses.
        internal UdpClient UdpControlSocket { get; set; }

        // Internal: cancellation for the relay loop.
        internal CancellationTokenSource Cts { get; set; } = new CancellationTokenSource();

        // Internal: HMAC key used to sign responses for this allocation. Pre-computed once at
        // allocation time so REST/ephemeral creds (per-user key) and long-term creds (shared
        // key) can be handled uniformly without re-deriving on every message.
        internal byte[] HmacKey { get; set; }

        public void Dispose()
        {
            try { Cts.Cancel(); } catch { }
            try { Cts.Dispose(); } catch { }
            try { RelaySocket?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// A lightweight TURN relay server (RFC 5766) supporting TCP and UDP control channels.
    /// Provides NAT traversal by relaying UDP traffic between clients and peers.
    /// Intended for development, testing, and small-scale/embedded scenarios — not for
    /// production use at scale (use coturn or similar for that).
    /// </summary>
    /// <remarks>
    /// <para><strong>Known limitations (contributions welcome):</strong></para>
    /// <list type="bullet">
    ///   <item>Two credential modes: a single long-term username/password, or REST-style
    ///         ephemeral credentials (draft-uberti-behave-turn-rest /
    ///         RFC 8489 Section 9.2) when <see cref="TurnServerConfig.StaticAuthSecret"/> is
    ///         set. There is no per-user credential database for non-REST deployments.</item>
    ///   <item>No nonce validation/expiry — nonces are generated but never verified on subsequent
    ///         requests, so replay attacks are possible within the allocation lifetime.</item>
    ///   <item>No rate limiting or per-IP allocation caps — a misbehaving client can exhaust
    ///         server resources.</item>
    ///   <item>No TLS/DTLS for the control channel — credentials are sent in the clear unless the
    ///         transport is already secured.</item>
    ///   <item>UDP-only relay — the relay leg is always UDP; no TCP relay (RFC 6062) or
    ///         TURN-over-TLS (RFC 5766 Section 6).</item>
    ///   <item>No REQUESTED-TRANSPORT validation — the attribute is ignored entirely.</item>
    ///   <item>No EVEN-PORT / RESERVATION-TOKEN support.</item>
    ///   <item>IPv4 only (no IPv6 relay addresses).</item>
    ///   <item>Allocation lifetime is not capped — clients can request arbitrarily long lifetimes.</item>
    ///   <item>No ALTERNATE-SERVER support.</item>
    /// </list>
    /// <para>
    /// Because of the above this type is marked with
    /// <see cref="System.Diagnostics.CodeAnalysis.ExperimentalAttribute"/> and using it is a compile
    /// error until the <c>SIPSORCERY001</c> diagnostic is suppressed, so that the limitations are
    /// acknowledged rather than discovered in production. To suppress it for a project add
    /// <c>&lt;NoWarn&gt;$(NoWarn);SIPSORCERY001&lt;/NoWarn&gt;</c> to the csproj, or use
    /// <c>#pragma warning disable SIPSORCERY001</c> around the usage.
    /// </para>
    /// <para><strong>Security considerations:</strong></para>
    /// <list type="bullet">
    ///   <item>Default credentials (<c>turn-user</c> / <c>turn-pass</c>) — callers MUST configure
    ///         real credentials; defaults are intentionally weak to encourage replacement.</item>
    ///   <item>Default listen address is loopback — safe by default, but if bound to a public
    ///         interface without TLS, credentials travel in cleartext.</item>
    ///   <item>No input validation on allocation count or relay port range — in production you
    ///         would want to bound these.</item>
    /// </list>
    /// </remarks>
    /// <example>
    /// <code>
    /// var server = new TurnServer(new TurnServerConfig
    /// {
    ///     ListenAddress = IPAddress.Loopback,
    ///     Port = 3478,
    ///     Username = "user",
    ///     Password = "pass",
    ///     Realm = "example.com"
    /// });
    /// server.Start();
    /// // ... server is running ...
    /// server.Dispose(); // or server.Stop();
    /// </code>
    /// </example>
    [Experimental("SIPSORCERY001", UrlFormat = "https://github.com/sipsorcery-org/sipsorcery/blob/master/docs/diagnostics/{0}.md")]
    public class TurnServer : IDisposable
    {
        private const int PERMISSION_LIFETIME_SECONDS = 300; // RFC 5766 Section 8
        private const int CLEANUP_INTERVAL_SECONDS = 30;

        private static readonly ILogger logger = LogFactory.CreateLogger<TurnServer>();

        private readonly TurnServerConfig _config;
        private readonly byte[] _hmacKey;
        private readonly IPAddress _relayAddress;
        private readonly bool _useStaticAuthSecret;
        private readonly byte[] _realmBytes;
        private readonly byte[] _staticAuthSecretBytes;
        private int _nextRelayPortOffset = -1;

        private TcpListener _tcpListener;
        private CancellationTokenSource _tcpAcceptCts;
        private UdpClient _udpSocket;
        private Timer _cleanupTimer;
        private volatile bool _running;

        private readonly ConcurrentDictionary<string, TurnAllocation> _allocations =
            new ConcurrentDictionary<string, TurnAllocation>();

        // Cache of local interface IPv4 addresses, used by TranslateLocalSource to
        // recognize hairpinned relay packets. Refreshed lazily — interfaces don't change
        // often enough to warrant locking on the hot path.
        private HashSet<IPAddress> _localIPv4Cache;
        private DateTime _localIPv4CacheExpiry = DateTime.MinValue;

        /// <summary>
        /// Gets a read-only view of current allocations.
        /// </summary>
        public IReadOnlyDictionary<string, TurnAllocation> Allocations => _allocations;

        /// <summary>
        /// Raised each time accepting a client on the TCP listener fails. The parameters are the server, the exception
        /// and how many accepts in a row have now failed. The server keeps trying. It retries a single failure at once,
        /// since accept can fail for one connection, for example a client that aborted before it was accepted. After
        /// each further failure in a row it waits longer, doubling up to a second. A successful accept starts the count
        /// again. A listener that keeps failing may never recover on its own, for example once iOS has reclaimed the
        /// sockets of a suspended app: stop the server and start it again.
        /// </summary>
        public event Action<TurnServer, Exception, int> TcpAcceptFailed;

        /// <summary>
        /// Accepts the next client on the TCP listener. Unit tests replace it to make accepts fail.
        /// </summary>
        internal Func<TcpListener, Task<TcpClient>> AcceptTcpClient { get; set; } = listener => listener.AcceptTcpClientAsync();

        /// <summary>
        /// Translates a packet's observed source endpoint into the advertised relay endpoint
        /// when the source is one of this server's own relay sockets. Returns <c>null</c> if
        /// the endpoint isn't recognized as a local relay.
        ///
        /// This is the hook that makes hairpinning work when a peer on the same machine as
        /// the TURN server uses one of its allocations: the OS picks a local interface
        /// address as the source IP, which differs from the public IP advertised in
        /// <c>XOR-RELAYED-ADDRESS</c>. Wiring this method into
        /// <c>RTCPeerConnection.RemoteEndpointTranslator</c> lets the ICE source filter and
        /// candidate matcher reconcile the two views.
        /// </summary>
        public IPEndPoint TranslateLocalSource(IPEndPoint observedSource)
        {
            if (observedSource == null)
            {
                return null;
            }

            // Normalize IPv4-mapped IPv6 addresses to pure IPv4 for the comparison.
            var addr = observedSource.Address.IsIPv4MappedToIPv6
                ? observedSource.Address.MapToIPv4()
                : observedSource.Address;

            if (!IsLocalIPv4(addr))
            {
                return null;
            }

            // Does the port match one of our current allocations' relay ports?
            // Iteration is fine — allocation counts in the small-scale deployments this
            // server targets are well under the threshold where a hashed index would matter.
            foreach (var alloc in _allocations.Values)
            {
                if (alloc.RelayEndPoint?.Port == observedSource.Port)
                {
                    return new IPEndPoint(_relayAddress, observedSource.Port);
                }
            }

            return null;
        }

        private bool IsLocalIPv4(IPAddress address)
        {
            if (IPAddress.IsLoopback(address))
            {
                return true;
            }

            // Refresh the cache every 60 seconds to pick up interface changes (VPNs, etc).
            if (_localIPv4Cache == null || DateTime.UtcNow > _localIPv4CacheExpiry)
            {
                try
                {
                    _localIPv4Cache = new HashSet<IPAddress>(
                        NetworkInterface.GetAllNetworkInterfaces()
                            .Where(ni => ni.OperationalStatus == OperationalStatus.Up)
                            .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
                            .Where(uni => uni.Address.AddressFamily == AddressFamily.InterNetwork)
                            .Select(uni => uni.Address));
                }
                catch
                {
                    _localIPv4Cache = new HashSet<IPAddress>();
                }
                _localIPv4CacheExpiry = DateTime.UtcNow.AddSeconds(60);
            }

            return _localIPv4Cache.Contains(address);
        }

        /// <summary>
        /// Creates a new TURN server with the specified configuration.
        /// </summary>
        /// <param name="config">Server configuration.</param>
        public TurnServer(TurnServerConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _relayAddress = config.RelayAddress ?? config.ListenAddress;
            _useStaticAuthSecret = !string.IsNullOrEmpty(_config.StaticAuthSecret);
            _realmBytes = Encoding.UTF8.GetBytes(_config.Realm);

            if (_useStaticAuthSecret)
            {
                _staticAuthSecretBytes = Encoding.UTF8.GetBytes(_config.StaticAuthSecret);
            }
            else
            {
                // Long-term credential mode: HMAC key = MD5(username:realm:password)
                _hmacKey = DeriveLongTermKey(_config.Username, _config.Realm, _config.Password);
            }
            // REST mode (StaticAuthSecret set): _hmacKey stays null; the per-request key is
            // derived from the USERNAME attribute when an Allocate request arrives.
        }

        private static byte[] DeriveLongTermKey(string username, string realm, string password)
        {
            var input = Encoding.UTF8.GetBytes($"{username}:{realm}:{password}");
#if NET5_0_OR_GREATER
            return MD5.HashData(input);
#else
            using (var md5 = MD5.Create())
            {
                return md5.ComputeHash(input);
            }
#endif
        }

        /// <summary>
        /// Starts listening for client connections and datagrams.
        /// </summary>
        public void Start()
        {
            if (_running)
            {
                return;
            }

            _running = true;

            if (_config.EnableTcp)
            {
                _tcpListener = new TcpListener(_config.ListenAddress, _config.Port);
                _tcpListener.Start();
                _tcpAcceptCts = new CancellationTokenSource();
                _ = AcceptTcpClientsAsync(_tcpListener, _tcpAcceptCts.Token);
                logger.LogDebug("TURN server TCP listener started on {Address}:{Port}.",
                    _config.ListenAddress, _config.Port);
            }

            if (_config.EnableUdp)
            {
                _udpSocket = new UdpClient(new IPEndPoint(_config.ListenAddress, _config.Port));
                NetServices.DisableUdpConnectionReset(_udpSocket.Client);
                _ = ReceiveUdpAsync();
                logger.LogDebug("TURN server UDP listener started on {Address}:{Port}.",
                    _config.ListenAddress, _config.Port);
            }

            _cleanupTimer = new Timer(CleanExpiredAllocations, null,
                TimeSpan.FromSeconds(CLEANUP_INTERVAL_SECONDS),
                TimeSpan.FromSeconds(CLEANUP_INTERVAL_SECONDS));

            logger.LogInformation("TURN server started on {Address}:{Port} (TCP={Tcp}, UDP={Udp}).",
                _config.ListenAddress, _config.Port, _config.EnableTcp, _config.EnableUdp);

            // The compile time SIPSORCERY001 diagnostic can be suppressed once and then forgotten, so the
            // same caveat is repeated here for whoever is looking at the logs of a running process.
            logger.LogWarning("TURN server is intended for development, testing and small scale or embedded " +
                "scenarios and is not hardened for production use. It has no nonce validation, no rate limiting " +
                "or per-IP allocation caps and no TLS/DTLS on the control channel. Use coturn or an equivalent " +
                "for production deployments.");
        }

        /// <summary>
        /// Stops the server and disposes all allocations.
        /// </summary>
        public void Stop()
        {
            if (!_running)
            {
                return;
            }

            _running = false;

            _cleanupTimer?.Dispose();
            _cleanupTimer = null;

            // Cancelled before the listener stops, so the accept loop knows the failed accept that follows is the stop.
            _tcpAcceptCts?.Cancel();
            try { _tcpListener?.Stop(); } catch { }
            _tcpAcceptCts?.Dispose();
            _tcpAcceptCts = null;
            try { _udpSocket?.Dispose(); } catch { }

            foreach (var kvp in _allocations)
            {
                kvp.Value.Dispose();
            }
            _allocations.Clear();

            logger.LogInformation("TURN server stopped.");
        }

        public void Dispose()
        {
            Stop();
        }

        #region TCP handling

        /// <summary>
        /// Accepts clients on the TCP listener until the server is stopped.
        /// </summary>
        /// <param name="listener">The listener started by <see cref="Start"/>.</param>
        /// <param name="cancellationToken">Cancelled by <see cref="Stop"/>, before it stops the listener.</param>
        private async Task AcceptTcpClientsAsync(TcpListener listener, CancellationToken cancellationToken)
        {
            int consecutiveFailures = 0;

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    TcpClient client;

                    try
                    {
                        client = await AcceptTcpClient(listener).ConfigureAwait(false);
                    }
                    catch (Exception) when (cancellationToken.IsCancellationRequested)
                    {
                        // The server was stopped, which shuts the listener down under the accept. Depending on the
                        // platform that shows up as an ObjectDisposedException or a SocketException.
                        break;
                    }
                    catch (Exception acceptExcp)
                    {
                        // One failed accept is usually one client's connection, for example a client that aborted
                        // before it was accepted, and must not take the listener away from everyone else. A listener
                        // that has died fails every accept at once, so each further failure in a row waits longer
                        // before the next try. Stop ends the wait early.
                        consecutiveFailures = AcceptRetryBackoff.AddFailure(consecutiveFailures);

                        int retryDelay = AcceptRetryBackoff.GetDelayMilliseconds(consecutiveFailures);
                        ReportTcpAcceptFailure(acceptExcp, consecutiveFailures, retryDelay);

                        if (retryDelay > 0)
                        {
                            try
                            {
                                await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
                            }
                            catch (Exception) when (cancellationToken.IsCancellationRequested)
                            {
                                // Stop cancelled the wait. Older frameworks can throw ObjectDisposedException instead,
                                // if Stop has also disposed the token's source.
                                break;
                            }
                        }

                        continue;
                    }

                    if (consecutiveFailures > 0)
                    {
                        logger.LogInformation("TURN server TCP listener on {Address}:{Port} accepted a client after {AcceptFailures} failed accepts in a row.",
                            _config.ListenAddress, _config.Port, consecutiveFailures);
                        consecutiveFailures = 0;
                    }

                    if (cancellationToken.IsCancellationRequested)
                    {
                        client.Dispose();
                        break;
                    }

                    logger.LogDebug("TURN TCP client connected from {Remote}.", client.Client.RemoteEndPoint);
                    _ = HandleTcpClientAsync(client);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "TURN server TCP accept loop on {Address}:{Port} failed, no more TCP clients will be accepted. {ErrorMessage}",
                    _config.ListenAddress, _config.Port, ex.Message);
            }

            logger.LogDebug("TURN server TCP accept loop on {Address}:{Port} halted.", _config.ListenAddress, _config.Port);
        }

        /// <summary>
        /// Logs a failed accept and hands it to the application through <see cref="TcpAcceptFailed"/>. A run of failures
        /// is logged twice: a warning for its first failure, which on its own is usually one client's connection,
        /// and an error once the retries have slowed to their longest wait, after which it's left to the event.
        /// </summary>
        private void ReportTcpAcceptFailure(Exception acceptExcp, int consecutiveFailures, int retryDelay)
        {
            if (consecutiveFailures == 1)
            {
                logger.LogWarning(acceptExcp, "TURN server TCP listener on {Address}:{Port} failed to accept a client ({AcceptExcpType}), retrying. {AcceptExcpMessage}",
                    _config.ListenAddress, _config.Port, acceptExcp.GetType(), acceptExcp.Message);
            }
            else if (AcceptRetryBackoff.IsFirstAtMaxDelay(consecutiveFailures))
            {
                logger.LogError(acceptExcp, "TURN server TCP listener on {Address}:{Port} has failed {AcceptFailures} accepts in a row ({AcceptExcpType}), retrying every {RetryDelayMilliseconds} ms until one succeeds or the server is stopped. {AcceptExcpMessage}",
                    _config.ListenAddress, _config.Port, consecutiveFailures, acceptExcp.GetType(), retryDelay, acceptExcp.Message);
            }

            try
            {
                TcpAcceptFailed?.Invoke(this, acceptExcp, consecutiveFailures);
            }
            catch (Exception handlerExcp)
            {
                logger.LogError(handlerExcp, "Exception TURN server TcpAcceptFailed handler. {ErrorMessage}", handlerExcp.Message);
            }
        }

        private async Task HandleTcpClientAsync(TcpClient tcpClient)
        {
            var clientEndPoint = tcpClient.Client.RemoteEndPoint as IPEndPoint;
            var clientId = clientEndPoint?.ToString() ?? "unknown";
            var stream = tcpClient.GetStream();
            var header = new byte[4];
            var paddingBuffer = new byte[3];
            TurnAllocation allocation = null;

            try
            {
                while (_running && tcpClient.Connected)
                {
                    // TCP framing: read first 4 bytes to determine STUN message vs ChannelData.
                    if (!await ReadExactAsync(stream, header, 0, 4).ConfigureAwait(false))
                        break;

                    if ((header[0] & 0xC0) == 0x40)
                    {
                        // ChannelData: first 2 bytes = channel number, next 2 = data length
                        var channelNumber = (ushort)((header[0] << 8) | header[1]);
                        var dataLength = (ushort)((header[2] << 8) | header[3]);

                        var data = new byte[dataLength];
                        if (dataLength > 0 && !await ReadExactAsync(stream, data, 0, dataLength).ConfigureAwait(false))
                            break;

                        // Pad to 4-byte boundary (consume padding bytes from TCP stream)
                        var padding = (4 - (dataLength % 4)) % 4;
                        if (padding > 0)
                        {
                            if (!await ReadExactAsync(stream, paddingBuffer, 0, padding).ConfigureAwait(false))
                                break;
                        }

                        try
                        {
                            HandleChannelData(allocation, channelNumber, data, 0, data.Length);
                        }
                        catch (Exception channelDataExcp)
                        {
                            logger.LogWarning(channelDataExcp, "TURN server dropped channel data from TCP client {Client} that could not be processed. {ErrorMessage}", clientId, channelDataExcp.Message);
                        }
                    }
                    else
                    {
                        // STUN message: bytes 2-3 = attributes length
                        var msgLength = (ushort)((header[2] << 8) | header[3]);
                        var remaining = 16 + msgLength; // magic cookie(4) + txnId(12) + attributes
                        var fullMsg = new byte[4 + remaining];
                        Buffer.BlockCopy(header, 0, fullMsg, 0, 4);

                        if (remaining > 0 && !await ReadExactAsync(stream, fullMsg, 4, remaining).ConfigureAwait(false))
                            break;

                        // Parsing and processing are isolated from the read loop for the same reason as
                        // the UDP path. The framing above has already consumed exactly this message's
                        // bytes, so the stream stays in a consistent position and the connection can
                        // carry on with the next message rather than being dropped over one bad one.
                        // The reads themselves stay outside this try so a genuinely broken connection
                        // still exits via the IOException handler below instead of spinning.
                        STUNMessage stunMsg;

                        try
                        {
                            stunMsg = STUNMessage.ParseSTUNMessage(fullMsg, fullMsg.Length);
                        }
                        catch (Exception parseExcp)
                        {
                            logger.LogWarning(parseExcp, "TURN server dropped an unparseable STUN message from TCP client {Client}. {ErrorMessage}", clientId, parseExcp.Message);
                            continue;
                        }

                        if (stunMsg == null)
                        {
                            logger.LogWarning("Failed to parse STUN message from TCP client {Client}.", clientId);
                            continue;
                        }

                        try
                        {
                            ProcessMessage(stunMsg, clientId, clientEndPoint,
                                (responseWriter) => SendTcpResponseAsync(stream, responseWriter),
                                ref allocation,
                                stream, null, null);
                        }
                        catch (Exception processExcp) when (!(processExcp is System.IO.IOException) && !(processExcp is OperationCanceledException))
                        {
                            logger.LogWarning(processExcp, "TURN server failed to process a STUN message from TCP client {Client}. {ErrorMessage}", clientId, processExcp.Message);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (System.IO.IOException) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "TURN TCP client handler error for {Client}. {ErrorMessage}", clientId, ex.Message);
            }
            finally
            {
                if (allocation != null)
                {
                    _allocations.TryRemove(allocation.Id, out _);
                    allocation.Dispose();
                    logger.LogDebug("Cleaned up TCP allocation for {Client}.", clientId);
                }
                tcpClient.Dispose();
            }
        }

        /// <summary>
        /// Writes and flushes a TURN response to a TCP client.
        /// </summary>
        /// <param name="stream">The client stream.</param>
        /// <param name="responseWriter">The writer holding the response bytes. Its ownership is transferred
        /// to this method, which disposes of it once the response has been written.</param>
        /// <returns>A task that completes after the response is flushed.</returns>
        private static async Task SendTcpResponseAsync(NetworkStream stream, ArrayPoolBufferWriter<byte> responseWriter)
        {
            using (responseWriter)
            {
                await stream.WriteAsync(responseWriter.WrittenMemory).ConfigureAwait(false);
            }

            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, int offset, int count)
        {
            var totalRead = 0;
            while (totalRead < count)
            {
                var read = await stream.ReadAsync(buffer, offset + totalRead, count - totalRead).ConfigureAwait(false);
                if (read == 0) return false; // Connection closed
                totalRead += read;
            }
            return true;
        }

        #endregion

        #region UDP handling

        private async Task ReceiveUdpAsync()
        {
            try
            {
                while (_running)
                {
                    UdpReceiveResult result;
                    try
                    {
                        result = await _udpSocket.ReceiveAsync().ConfigureAwait(false);
                    }
                    catch (ObjectDisposedException) { break; }
                    catch (SocketException resetExcp) when (resetExcp.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        // An ICMP port unreachable for an earlier send, typically to a client that has
                        // gone. It says nothing about this socket, so keep serving everyone else.
                        continue;
                    }
                    catch (SocketException) { break; }

                    // Processing a datagram is isolated from the receive loop. The datagram is
                    // unauthenticated and arbitrary, and the STUN parser throws on input it does not
                    // recognise, so without this a single malformed datagram from anyone who can reach
                    // the port unwinds past the loop. The loop is started fire and forget with no
                    // supervision, so nothing would restart it and the UDP relay would stay down for
                    // every client until the process was restarted.
                    try
                    {
                        HandleUdpDatagram(result.Buffer, result.RemoteEndPoint);
                    }
                    catch (Exception datagramExcp)
                    {
                        logger.LogWarning(datagramExcp, "TURN server dropped a UDP datagram from {Remote} that could not be processed. {ErrorMessage}",
                            result.RemoteEndPoint, datagramExcp.Message);
                    }
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "TURN UDP receive loop error. {ErrorMessage}", ex.Message);
            }
        }

        private void HandleUdpDatagram(byte[] data, IPEndPoint remoteEndPoint)
        {
            var clientId = remoteEndPoint.ToString();

            if (data.Length >= 4 && (data[0] & 0xC0) == 0x40)
            {
                // ChannelData message
                var channelNumber = (ushort)((data[0] << 8) | data[1]);
                var dataLength = (ushort)((data[2] << 8) | data[3]);

                if (data.Length >= 4 + dataLength)
                {
                    // Find the allocation for this client
                    if (_allocations.TryGetValue(clientId, out var allocation))
                    {
                        HandleChannelData(allocation, channelNumber, data, 4, dataLength);
                    }
                }
                return;
            }

            var stunMsg = STUNMessage.ParseSTUNMessage(data, data.Length);
            if (stunMsg == null)
            {
                logger.LogWarning("Failed to parse STUN message from UDP client {Client}.", clientId);
                return;
            }

            _allocations.TryGetValue(clientId, out var udpAllocation);

            ProcessMessage(stunMsg, clientId, remoteEndPoint,
                (responseWriter) => SendUdpResponseAsync(remoteEndPoint, responseWriter),
                ref udpAllocation,
                null, remoteEndPoint, _udpSocket);
        }

        /// <summary>
        /// Sends a TURN response to a UDP client.
        /// </summary>
        /// <param name="remoteEndPoint">The client's endpoint.</param>
        /// <param name="responseWriter">The writer holding the response bytes. Its ownership is transferred
        /// to this method, which disposes of it once the response has been sent.</param>
        /// <returns>A task that completes after the send attempt.</returns>
        private async Task SendUdpResponseAsync(IPEndPoint remoteEndPoint, ArrayPoolBufferWriter<byte> responseWriter)
        {
            try
            {
                using (responseWriter)
                {
                    await _udpSocket.SendAsync(responseWriter.WrittenMemory, remoteEndPoint).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Failed to send UDP response to {Endpoint}. {ErrorMessage}", remoteEndPoint, ex.Message);
            }
        }

        #endregion

        #region Message processing

        private void ProcessMessage(
            STUNMessage msg,
            string clientId,
            IPEndPoint clientEndPoint,
            Func<ArrayPoolBufferWriter<byte>, Task> sendResponse,
            ref TurnAllocation allocation,
            NetworkStream tcpStream,
            IPEndPoint udpClientEndPoint,
            UdpClient udpControlSocket)
        {
            var msgType = msg.Header.MessageType;
            logger.LogDebug("TURN {Type} from {Client}.", msgType, clientId);

            // Each response is written to a pooled buffer, whose ownership is transferred to sendResponse.
            switch (msgType)
            {
                case STUNMessageTypesEnum.BindingRequest:
                    {
                        var response = HandleBindingRequest(msg, clientEndPoint);
                        var responseWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
                        response.WriteTo(responseWriter, null, false);
                        _ = sendResponse(responseWriter);
                    }
                    break;

                case STUNMessageTypesEnum.Allocate:
                    {
                        var (response, signingKey) = HandleAllocate(msg, clientId, clientEndPoint,
                            tcpStream, udpClientEndPoint, udpControlSocket,
                            ref allocation);
                        var responseWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
                        response.WriteTo(responseWriter, signingKey, signingKey is not null);
                        _ = sendResponse(responseWriter);
                    }
                    break;

                case STUNMessageTypesEnum.Refresh:
                    {
                        var response = HandleRefresh(msg, clientId, ref allocation);
                        var responseWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
                        SignResponse(responseWriter, response, allocation);
                        _ = sendResponse(responseWriter);
                    }
                    break;

                case STUNMessageTypesEnum.CreatePermission:
                    {
                        var response = HandleCreatePermission(msg, allocation);
                        var responseWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
                        SignResponse(responseWriter, response, allocation);
                        _ = sendResponse(responseWriter);
                    }
                    break;

                case STUNMessageTypesEnum.ChannelBind:
                    {
                        var response = HandleChannelBind(msg, allocation);
                        var responseWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
                        SignResponse(responseWriter, response, allocation);
                        _ = sendResponse(responseWriter);
                    }
                    break;

                case STUNMessageTypesEnum.SendIndication:
                    HandleSendIndication(msg, allocation);
                    break; // Indications get no response

                default:
                    logger.LogWarning("Unhandled STUN message type: {Type}.", msgType);
                    break;
            }
        }

        private STUNMessage HandleBindingRequest(STUNMessage request, IPEndPoint clientEndPoint)
        {
            var response = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
            response.Header.TransactionId = request.Header.TransactionId;
            // The whole point of a Binding response is to tell the client its reflexive
            // transport address as seen by the server — not the server's own address.
            if (clientEndPoint != null)
            {
                response.AddXORMappedAddressAttribute(clientEndPoint.Address, clientEndPoint.Port);
            }
            return response;
        }

        /// <summary>
        /// Serialize a response, signing it with the allocation's cached HMAC key when
        /// available, falling back to the server's static key (long-term cred mode). In REST
        /// mode without a known allocation the response goes out unsigned — the client will
        /// retry with fresh credentials anyway.
        /// </summary>
        /// <param name="writer">The writer to serialise the response to.</param>
        /// <param name="response">The response to serialise.</param>
        /// <param name="allocation">The client's allocation, or null if it has none.</param>
        /// <returns>The number of bytes written.</returns>
        private int SignResponse(IBufferWriter<byte> writer, STUNMessage response, TurnAllocation allocation)
        {
            var key = allocation?.HmacKey ?? _hmacKey;
            return response.WriteTo(writer, key, key is not null);
        }

        /// <summary>
        /// In REST mode, derive the per-user long-term HMAC key from the USERNAME in the
        /// request and validate the embedded expiry. Returns false (with rejectReason
        /// populated) when the credential is malformed or expired.
        /// </summary>
        private bool TryDeriveRestKey(STUNMessage request, out byte[] key, out string rejectReason)
        {
            key = null;
            rejectReason = null;

            var usernameAttr = request.GetFirstAttribute(STUNAttributeTypesEnum.Username);
            if (usernameAttr is null || usernameAttr.Value.IsEmpty)
            {
                rejectReason = "missing USERNAME";
                return false;
            }

            var username = Encoding.UTF8.GetString(usernameAttr.Value.Span);
            var colonIdx = username.IndexOf(':');
            if (colonIdx <= 0)
            {
                rejectReason = "USERNAME not in '<expiry>:<user>' form";
                return false;
            }

            if (!long.TryParse(username.Substring(0, colonIdx), out var expiryUnix))
            {
                rejectReason = "USERNAME expiry is not a unix timestamp";
                return false;
            }

            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (expiryUnix <= nowUnix)
            {
                rejectReason = "credential expired";
                return false;
            }

            // Compute the REST password: base64(HMAC-SHA1(staticAuthSecret, "USERNAME:REALM"))
            var msgBytes = Encoding.UTF8.GetBytes($"{username}:{_config.Realm}");
            string password;
#if NET6_0_OR_GREATER
            password = Convert.ToBase64String(HMACSHA1.HashData(_staticAuthSecretBytes, msgBytes));
#else
            using (var hmac = new HMACSHA1(_staticAuthSecretBytes))
            {
                password = Convert.ToBase64String(hmac.ComputeHash(msgBytes));
            }
#endif

            key = DeriveLongTermKey(username, _config.Realm, password);
            return true;
        }

        private (STUNMessage response, byte[] signingKey) HandleAllocate(
            STUNMessage request,
            string clientId,
            IPEndPoint clientEndPoint,
            NetworkStream tcpStream,
            IPEndPoint udpClientEndPoint,
            UdpClient udpControlSocket,
            ref TurnAllocation allocation)
        {
            // Check for MESSAGE-INTEGRITY — first request won't have it
            var hasIntegrity = HasAttribute(request, STUNAttributeTypesEnum.MessageIntegrity);

            if (!hasIntegrity)
            {
                // Send 401 Unauthorized with REALM and NONCE (unsigned)
                return (BuildAuthChallenge(request), null);
            }

            // Derive the HMAC key for this request. In long-term cred mode this is the static
            // _hmacKey; in REST mode it depends on the USERNAME attribute (and we also
            // validate the embedded expiry timestamp here).
            byte[] requestKey;
            if (_useStaticAuthSecret)
            {
                if (!TryDeriveRestKey(request, out requestKey, out var reason))
                {
                    logger.LogWarning("TURN Allocate: REST credential rejected from {Client}: {Reason}.",
                        clientId, reason);
                    return (BuildAuthChallenge(request), null);
                }
            }
            else
            {
                requestKey = _hmacKey;
            }

            if (!request.CheckIntegrity(requestKey))
            {
                // RFC 5389 section 10.2.2: a failed integrity check gets a 401 that carries REALM and
                // NONCE, like the first challenge. A bare 401 leaves the client nothing to retry with.
                logger.LogWarning("TURN Allocate: integrity check failed from {Client}.", clientId);
                return (BuildAuthChallenge(request), null);
            }

            // Check if there's already an allocation for this client
            if (allocation != null)
            {
                var errResponse = new STUNMessage(STUNMessageTypesEnum.AllocateErrorResponse);
                errResponse.Header.TransactionId = request.Header.TransactionId;
                errResponse.Attributes.Add(new STUNErrorCodeAttribute(437, "Allocation Mismatch"));
                return (errResponse, requestKey);
            }

            // Create the UDP relay socket — within the configured port range if set, else any.
            if (!TryBindRelaySocket(out var relaySocket))
            {
                logger.LogWarning("TURN Allocate: no free relay port in [{Min}..{Max}] for {Client}.",
                    _config.RelayPortMin, _config.RelayPortMax, clientId);
                var errResponse = new STUNMessage(STUNMessageTypesEnum.AllocateErrorResponse);
                errResponse.Header.TransactionId = request.Header.TransactionId;
                errResponse.Attributes.Add(new STUNErrorCodeAttribute(508, "Insufficient Capacity"));
                return (errResponse, requestKey);
            }
            var relayEndpoint = (IPEndPoint)relaySocket.Client.LocalEndPoint;

            allocation = new TurnAllocation
            {
                Id = clientId,
                RelaySocket = relaySocket,
                RelayEndPoint = relayEndpoint,
                Expiry = DateTime.UtcNow.AddSeconds(_config.DefaultLifetimeSeconds),
                TcpStream = tcpStream,
                UdpClientEndPoint = udpClientEndPoint,
                UdpControlSocket = udpControlSocket,
                HmacKey = requestKey,
            };

            _allocations[clientId] = allocation;

            // Start relaying UDP → client
            _ = RelayUdpToClientAsync(allocation);

            logger.LogInformation("TURN allocation created for {Client}: relay port {Port}.",
                clientId, relayEndpoint.Port);

            // Build success response
            var response = new STUNMessage(STUNMessageTypesEnum.AllocateSuccessResponse);
            response.Header.TransactionId = request.Header.TransactionId;

            // XOR-RELAYED-ADDRESS
            response.Attributes.Add(new STUNXORAddressAttribute(
                STUNAttributeTypesEnum.XORRelayedAddress,
                relayEndpoint.Port,
                _relayAddress,
                request.Header.TransactionId));

            // XOR-MAPPED-ADDRESS — per RFC 5766 §6.3, this is the client's reflexive
            // transport address (the source of the Allocate request as the server saw it),
            // not the server's own address.
            if (clientEndPoint != null)
            {
                response.Attributes.Add(new STUNXORAddressAttribute(
                    STUNAttributeTypesEnum.XORMappedAddress,
                    clientEndPoint.Port,
                    clientEndPoint.Address,
                    request.Header.TransactionId));
            }

            // LIFETIME
            response.Attributes.Add(new STUNAttribute(
                STUNAttributeTypesEnum.Lifetime, (uint)_config.DefaultLifetimeSeconds));

            return (response, requestKey);
        }

        private STUNMessage BuildAuthChallenge(STUNMessage request)
        {
            var errResponse = new STUNMessage(STUNMessageTypesEnum.AllocateErrorResponse);
            errResponse.Header.TransactionId = request.Header.TransactionId;
            errResponse.Attributes.Add(new STUNErrorCodeAttribute(401, "Unauthorized"));
            errResponse.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm,
                _realmBytes));
            errResponse.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce,
                Encoding.UTF8.GetBytes(GenerateNonce())));
            return errResponse;
        }

        /// <summary>
        /// Bind the relay UDP socket. If a relay port range is configured walk it in order
        /// and bind to the first free port; if no range is set let the OS pick an ephemeral
        /// port. Returns false when a range was set but every port in it is occupied.
        /// </summary>
        private bool TryBindRelaySocket(out UdpClient socket)
        {
            socket = null;
            if (_config.RelayPortMin <= 0 || _config.RelayPortMax < _config.RelayPortMin)
            {
                socket = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                NetServices.DisableUdpConnectionReset(socket.Client);
                return true;
            }

            var portCount = _config.RelayPortMax - _config.RelayPortMin + 1;
            var startOffset = (uint)Interlocked.Increment(ref _nextRelayPortOffset);

            for (int i = 0; i < portCount; i++)
            {
                var port = _config.RelayPortMin + (int)((startOffset + (uint)i) % (uint)portCount);
                try
                {
                    socket = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                    NetServices.DisableUdpConnectionReset(socket.Client);
                    return true;
                }
                catch (SocketException)
                {
                    // Port in use — try the next one.
                }
            }
            return false;
        }

        private STUNMessage HandleRefresh(STUNMessage request, string clientId, ref TurnAllocation allocation)
        {
            if (allocation == null)
            {
                var errResponse = new STUNMessage(STUNMessageTypesEnum.RefreshErrorResponse);
                errResponse.Header.TransactionId = request.Header.TransactionId;
                errResponse.Attributes.Add(new STUNErrorCodeAttribute(437, "Allocation Mismatch"));
                return errResponse;
            }

            // Extract requested lifetime
            var lifetimeAttr = request.GetFirstAttribute(STUNAttributeTypesEnum.Lifetime);
            uint lifetime = (uint)_config.DefaultLifetimeSeconds;
            if (lifetimeAttr is not null && lifetimeAttr.Value.Length >= 4)
            {
                lifetime = BinaryPrimitives.ReadUInt32BigEndian(lifetimeAttr.Value.Span);
            }

            if (lifetime == 0)
            {
                _allocations.TryRemove(allocation.Id, out _);
                allocation.Dispose();
                allocation = null;
                logger.LogInformation("TURN allocation deleted by refresh (lifetime=0) for {Client}.", clientId);
            }
            else
            {
                allocation.Expiry = DateTime.UtcNow.AddSeconds(lifetime);
            }

            var response = new STUNMessage(STUNMessageTypesEnum.RefreshSuccessResponse);
            response.Header.TransactionId = request.Header.TransactionId;
            response.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, lifetime));
            return response;
        }

        private STUNMessage HandleCreatePermission(STUNMessage request, TurnAllocation allocation)
        {
            if (allocation == null)
            {
                var errResponse = new STUNMessage(STUNMessageTypesEnum.CreatePermissionErrorResponse);
                errResponse.Header.TransactionId = request.Header.TransactionId;
                errResponse.Attributes.Add(new STUNErrorCodeAttribute(437, "Allocation Mismatch"));
                return errResponse;
            }

            var permissionExpiry = DateTime.UtcNow.AddSeconds(PERMISSION_LIFETIME_SECONDS);
            foreach (var attr in request.Attributes)
            {
                if (attr.AttributeType != STUNAttributeTypesEnum.XORPeerAddress)
                {
                    continue;
                }

                var xorAddr = new STUNXORAddressAttribute(
                    STUNAttributeTypesEnum.XORPeerAddress,
                    attr.Value, request.Header.TransactionId);
                var peerIp = xorAddr.Address.ToString();
                allocation.Permissions[peerIp] = permissionExpiry;
                logger.LogDebug("TURN permission added: {Address} (expires in {Seconds}s).",
                    peerIp, PERMISSION_LIFETIME_SECONDS);
            }

            var response = new STUNMessage(STUNMessageTypesEnum.CreatePermissionSuccessResponse);
            response.Header.TransactionId = request.Header.TransactionId;
            return response;
        }

        private STUNMessage HandleChannelBind(STUNMessage request, TurnAllocation allocation)
        {
            if (allocation == null)
            {
                var errResponse = new STUNMessage(STUNMessageTypesEnum.ChannelBindErrorResponse);
                errResponse.Header.TransactionId = request.Header.TransactionId;
                errResponse.Attributes.Add(new STUNErrorCodeAttribute(437, "Allocation Mismatch"));
                return errResponse;
            }

            var channelAttr = request.GetFirstAttribute(STUNAttributeTypesEnum.ChannelNumber);
            if (channelAttr is null || channelAttr.Value.Length < 2)
            {
                var errResponse = new STUNMessage(STUNMessageTypesEnum.ChannelBindErrorResponse);
                errResponse.Header.TransactionId = request.Header.TransactionId;
                errResponse.Attributes.Add(new STUNErrorCodeAttribute(400, "Bad Request"));
                return errResponse;
            }

            var channelNumber = BinaryPrimitives.ReadUInt16BigEndian(channelAttr.Value.Span);

            var peerAttr = request.GetFirstAttribute(STUNAttributeTypesEnum.XORPeerAddress);
            if (peerAttr is null || peerAttr.Value.Equals(default(ReadOnlyMemory<byte>)))
            {
                var errResponse = new STUNMessage(STUNMessageTypesEnum.ChannelBindErrorResponse);
                errResponse.Header.TransactionId = request.Header.TransactionId;
                errResponse.Attributes.Add(new STUNErrorCodeAttribute(400, "Bad Request"));
                return errResponse;
            }

            var peerAddr = new STUNXORAddressAttribute(
                STUNAttributeTypesEnum.XORPeerAddress,
                peerAttr.Value, request.Header.TransactionId);
            var peerEndpoint = new IPEndPoint(peerAddr.Address, peerAddr.Port);

            allocation.ChannelBindings[channelNumber] = peerEndpoint;
            allocation.ReverseChannelBindings[peerEndpoint.ToString()] = channelNumber;

            logger.LogDebug("TURN channel bind: 0x{Channel:X4} -> {Peer}.", channelNumber, peerEndpoint);

            var response = new STUNMessage(STUNMessageTypesEnum.ChannelBindSuccessResponse);
            response.Header.TransactionId = request.Header.TransactionId;
            return response;
        }

        private void HandleSendIndication(STUNMessage msg, TurnAllocation allocation)
        {
            if (allocation == null) return;

            var peerAttr = msg.GetFirstAttribute(STUNAttributeTypesEnum.XORPeerAddress);
            var dataAttr = msg.GetFirstAttribute(STUNAttributeTypesEnum.Data);

            if (peerAttr is null || peerAttr.Value.Equals(default(ReadOnlyMemory<byte>)) ||
                dataAttr is null || dataAttr.Value.Equals(default(ReadOnlyMemory<byte>))) return;

            var peerAddr = new STUNXORAddressAttribute(
                STUNAttributeTypesEnum.XORPeerAddress,
                peerAttr.Value, msg.Header.TransactionId);
            var peerEndpoint = new IPEndPoint(peerAddr.Address, peerAddr.Port);

            // Check permission before relaying
            if (!HasPermission(allocation, peerEndpoint.Address.ToString()))
            {
                logger.LogDebug("TURN SendIndication dropped: no permission for {Peer}.", peerEndpoint);
                return;
            }

            try
            {
                allocation.RelaySocket.Send(dataAttr.Value.Span, peerEndpoint);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Failed to relay UDP to {Peer}. {ErrorMessage}", peerEndpoint, ex.Message);
            }
        }

        /// <summary>
        /// Relays channel data to the peer bound to the channel.
        /// </summary>
        /// <param name="allocation">The client's TURN allocation.</param>
        /// <param name="channelNumber">The bound channel number.</param>
        /// <param name="data">The channel payload to relay.</param>
        /// <param name="offset">The position of the payload in the array.</param>
        /// <param name="length">The number of payload bytes.</param>
        private void HandleChannelData(
            TurnAllocation allocation,
            ushort channelNumber,
            byte[] data,
            int offset,
            int length)
        {
            if (allocation is null) return;

            if (allocation.ChannelBindings.TryGetValue(channelNumber, out var peer))
            {
                try
                {
                    if (offset is 0 && length == data.Length)
                    {
                        allocation.RelaySocket.Send(data, length, peer);
                    }
                    else
                    {
                        allocation.RelaySocket.Client.SendTo(
                            data, offset, length, SocketFlags.None, peer);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Failed to relay channel data to {Peer}. {ErrorMessage}", peer, ex.Message);
                }
            }
        }

        #endregion

        #region Relay (peer → client)

        private async Task RelayUdpToClientAsync(TurnAllocation allocation)
        {
            try
            {
                while (!allocation.Cts.IsCancellationRequested)
                {
                    UdpReceiveResult result;
                    try
                    {
                        result = await allocation.RelaySocket.ReceiveAsync().ConfigureAwait(false);
                    }
                    catch (ObjectDisposedException) { break; }
                    catch (SocketException resetExcp) when (resetExcp.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        // An ICMP port unreachable for an earlier relay to a peer that has gone.
                        continue;
                    }
                    catch (SocketException) { break; }

                    var now = DateTime.UtcNow;
                    var senderIp = result.RemoteEndPoint.Address.ToString();
                    var senderKey = result.RemoteEndPoint.ToString();

                    // Enforce permissions: drop if sender IP not permitted (RFC 5766 Section 8)
                    if (!HasPermission(allocation, senderIp, now))
                    {
                        logger.LogDebug("TURN relay dropped packet from {Sender}: no permission.", senderKey);
                        continue;
                    }

                    // Try to send as ChannelData if there's a binding
                    if (allocation.ReverseChannelBindings.TryGetValue(senderKey, out var channelNum))
                    {
                        // The ChannelData is written to a pooled buffer, whose ownership is transferred to the send.
                        var channelDataWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
                        BuildChannelData(channelDataWriter, channelNum, result.Buffer);
                        await SendToClientAsync(allocation, channelDataWriter.WrittenMemory, channelDataWriter).ConfigureAwait(false);
                    }
                    else
                    {
                        // Send as DataIndication
                        var indication = new STUNMessage(STUNMessageTypesEnum.DataIndication);
                        indication.AddXORPeerAddressAttribute(
                            result.RemoteEndPoint.Address, result.RemoteEndPoint.Port);
                        indication.Attributes.Add(new STUNAttribute(
                            STUNAttributeTypesEnum.Data, result.Buffer));

                        // The indication is written to a pooled buffer, whose ownership is transferred to the send.
                        var indicationWriter = new ArrayPoolBufferWriter<byte>(BufferUtils.PooledWriterInitialCapacity);
                        indication.WriteTo(indicationWriter, null, false);
                        await SendToClientAsync(allocation, indicationWriter.WrittenMemory, indicationWriter).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "UDP relay loop ended for allocation {Id}. {ErrorMessage}",
                    allocation.Id, ex.Message);
            }
        }

        /// <summary>
        /// Sends relayed data over the allocation's client transport.
        /// </summary>
        /// <param name="allocation">The client's TURN allocation.</param>
        /// <param name="data">The data to send to the client.</param>
        /// <param name="memoryOwner">The optional owner of the data's memory, transferred to this method, which
        /// disposes of it once the send has completed or failed.</param>
        /// <returns>A task that completes after the send attempt.</returns>
        private static async Task SendToClientAsync(TurnAllocation allocation, ReadOnlyMemory<byte> data, IDisposable memoryOwner)
        {
            try
            {
                using (memoryOwner)
                {
                    if (allocation.TcpStream is not null)
                    {
                        await allocation.TcpStream.WriteAsync(data).ConfigureAwait(false);
                    }
                    else if (allocation.UdpControlSocket is not null && allocation.UdpClientEndPoint is not null)
                    {
                        await allocation.UdpControlSocket.SendAsync(data, allocation.UdpClientEndPoint).ConfigureAwait(false);
                    }
                }
            }
            catch { }
        }

        #endregion

        #region Helpers

        private static bool HasPermission(TurnAllocation allocation, string peerIp)
        {
            return HasPermission(allocation, peerIp, DateTime.UtcNow);
        }

        private static bool HasPermission(TurnAllocation allocation, string peerIp, DateTime now)
        {
            if (allocation.Permissions.TryGetValue(peerIp, out var expiry))
            {
                if (now < expiry)
                {
                    return true;
                }

                allocation.Permissions.TryRemove(peerIp, out _);
            }
            return false;
        }

        private static bool HasAttribute(STUNMessage message, STUNAttributeTypesEnum attributeType)
        {
            foreach (var attribute in message.Attributes)
            {
                if (attribute.AttributeType == attributeType)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Writes a ChannelData message, padded to a multiple of four bytes, to a buffer writer.
        /// </summary>
        /// <param name="writer">The writer to write the message to.</param>
        /// <param name="channelNumber">The channel number bound to the peer.</param>
        /// <param name="data">The data relayed from the peer.</param>
        /// <returns>The number of bytes written.</returns>
        private static int BuildChannelData(IBufferWriter<byte> writer, ushort channelNumber, ReadOnlySpan<byte> data)
        {
            return TurnChannelData.Build(writer, channelNumber, data, true);
        }

        private static string GenerateNonce()
        {
            var nonceBytes = new byte[16];
#if NETSTANDARD2_1_OR_GREATER || NET5_0_OR_GREATER
            RandomNumberGenerator.Fill(nonceBytes);
#else
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(nonceBytes);
            }
#endif

#if NET5_0_OR_GREATER
            return Convert.ToHexString(nonceBytes).ToLowerInvariant();
#else
            var sb = new StringBuilder(nonceBytes.Length * 2);
            for (int i = 0; i < nonceBytes.Length; i++)
            {
                sb.Append(nonceBytes[i].ToString("x2"));
            }
            return sb.ToString();
#endif
        }

        private void CleanExpiredAllocations(object state)
        {
            var now = DateTime.UtcNow;
            foreach (var kvp in _allocations)
            {
                var allocation = kvp.Value;

                if (now > allocation.Expiry)
                {
                    if (_allocations.TryRemove(kvp.Key, out var removed))
                    {
                        removed.Dispose();
                        logger.LogInformation("TURN allocation expired and removed: {Id}.", kvp.Key);
                    }
                }
                else
                {
                    // Clean expired permissions
                    foreach (var perm in allocation.Permissions)
                    {
                        if (now > perm.Value)
                        {
                            allocation.Permissions.TryRemove(perm.Key, out _);
                        }
                    }
                }
            }
        }

        #endregion
    }
}
