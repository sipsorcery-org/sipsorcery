using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SIPSorcery.Net;

namespace SIPSorcery.Softphone;

/// <summary>
/// How WebRTC calls get through routers and mobile networks (Settings › Network):
/// <list type="bullet">
/// <item>STUN, on unless turned off: the far end gets the address the internet sees as well as this
/// device's own (a server reflexive candidate).</item>
/// <item>A TURN relay at Cloudflare, for when there's no direct way: from the Cloudflare Realtime
/// TURN key's ID and API token. Both apps have it: a phone on mobile data may get no UDP through
/// to the far end's relay, and with its own it reaches Cloudflare over TCP if need be.</item>
/// </list>
/// Plain RTP calls use neither: they have no ICE, and go to the addresses in their SDP as before.
///
/// Kept in <c>network-{profile}.json</c>, the API token protected like account passwords
/// (<see cref="AppData.Protect"/>). The token only gets relay passwords from Cloudflare's API; those
/// last <see cref="TurnTtlSeconds"/> and are fetched as the app starts and again before they run
/// out, so a call never waits for them. A call takes what's current as it starts
/// (<see cref="ForCall"/>) and keeps it. On the iPhone, whose timers stop while it's suspended,
/// <see cref="Refresh"/> gets new ones when it comes forward or a call rings, if they're half
/// spent.
/// </summary>
public sealed class NetworkSettings : IDisposable
{
    public const string DefaultStunServer = "stun:stun.cloudflare.com:3478";

    /// <summary>
    /// How long Cloudflare's relay passwords last: a day, fetched again after half that. A call
    /// keeps the ones it started with, so one that outlasted them could lose its relay.
    /// </summary>
    public const int TurnTtlSeconds = 24 * 3600;

    private const string CloudflareApi = "https://rtc.live.cloudflare.com/v1/turn/";
    // The relay used when Cloudflare's answer doesn't list one of its own. UDP: the relay is for
    // media, and Cloudflare's relays take UDP on 3478.
    private const string CloudflareTurnUdp = "turn:turn.cloudflare.com:3478?transport=udp";
    private const string CloudflareTurnTcp = "turn:turn.cloudflare.com:3478?transport=tcp";
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1), LaterRetry = TimeSpan.FromMinutes(5);
    // stun:host or stun:host:port, the host a name, an IPv4 address or a bracketed IPv6 one.
    private static readonly Regex StunAddress = new(@"^stun:(?<host>\[[0-9a-f:.]+\]|[a-z0-9.-]+)(:(?<port>\d{1,5}))?$", RegexOptions.IgnoreCase);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed class FileModel
    {
        public bool Stun { get; set; } = true;
        public string StunServer { get; set; } = DefaultStunServer;
        public bool Turn { get; set; }
        public string? TurnKeyId { get; set; }
        public string? TurnToken { get; set; }   // protected (AppData.Protect)
        public bool RelayOnly { get; set; }
    }

    // The relay's addresses in the order ICE tries them: TURN over UDP, then over TCP. One ICE server
    // each, since the library opens a TCP socket only for a server whose whole urls is a TCP one.
    private sealed record Relay(IReadOnlyList<RTCIceServer> Servers, string Host, DateTime Expires);

    /// <summary>A new WebRTC call's STUN and TURN servers, and the same in words for its log line.</summary>
    public sealed record CallIce(RTCConfiguration Configuration, string Describe, bool RelayOnly);

    private readonly object _lock = new();
    private readonly string _path;
    private readonly string _api;
    private readonly bool _testRelayOnly;
    private readonly HttpClient _http;
    private FileModel _file = new();
    private Relay? _relay;
    private bool _fetching;
    private int _failures;
    private int _generation;   // bumped by each TURN change, so a fetch for the old settings is dropped
    private Timer? _timer;
    private bool _disposed;

    /// <param name="profile">The profile (--profile): each has its own file.</param>
    /// <param name="canRelay">This app offers the TURN relay (the desktop's and the iPhone's); elsewhere it's off and not shown.</param>
    /// <param name="testApi">Testing (--turn-api): a stand-in for Cloudflare's TURN API, in place of rtc.live.cloudflare.com.</param>
    /// <param name="testRelayOnly">Testing (--relay-only): this run's WebRTC calls use only the relay, as if Always relay were on.</param>
    /// <param name="http">For tests: how the API is reached.</param>
    public NetworkSettings(string profile, bool canRelay, string? testApi = null, bool testRelayOnly = false, HttpMessageHandler? http = null)
    {
        CanRelay = canRelay;
        _api = string.IsNullOrWhiteSpace(testApi) ? CloudflareApi : testApi.TrimEnd('/') + "/";
        _testRelayOnly = testRelayOnly;
        _http = http != null ? new HttpClient(http) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(15);
        _path = Path.Combine(AppData.Directory, $"network-{profile}.json");
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<FileModel>(File.ReadAllText(_path), JsonOpts) is { } f) _file = f;
        }
        catch (Exception ex)
        {
            LoadNote = $"network: couldn't read {Path.GetFileName(_path)} ({ex.Message}); STUN on, no relay";
        }
        if (string.IsNullOrWhiteSpace(_file.StunServer)) _file.StunServer = DefaultStunServer;
    }

    /// <summary>STUN on WebRTC calls.</summary>
    public bool Stun { get { lock (_lock) return _file.Stun; } }
    /// <summary>The STUN server, as a <c>stun:host:port</c> address.</summary>
    public string StunServer { get { lock (_lock) return _file.StunServer; } }
    /// <summary>Why the last STUN server typed wasn't taken, until one is.</summary>
    public string? StunError { get; private set; }

    /// <summary>This app offers the TURN relay (the desktop's and the iPhone's).</summary>
    public bool CanRelay { get; }
    /// <summary>The Cloudflare TURN relay is turned on.</summary>
    public bool Turn { get { lock (_lock) return CanRelay && _file.Turn; } }
    public string? TurnKeyId { get { lock (_lock) return _file.TurnKeyId; } }
    /// <summary>An API token is saved (it's never sent back to the page).</summary>
    public bool HasTurnToken { get { lock (_lock) return !string.IsNullOrEmpty(_file.TurnToken); } }
    /// <summary>Always relay, to test it: WebRTC calls offer only the relay's address.</summary>
    public bool RelayOnly { get { lock (_lock) return _file.RelayOnly; } }
    /// <summary>--relay-only: on for this run whatever the setting.</summary>
    public bool RelayOnlyForced => _testRelayOnly;

    /// <summary>Relay passwords are being fetched from Cloudflare's API now.</summary>
    public bool Fetching { get { lock (_lock) return _fetching; } }

    /// <summary>The relay as Settings shows it: ready, getting passwords, or what's wrong. Null while it's off.</summary>
    public string? TurnStatus { get; private set; }
    /// <summary>"ok", "bad" or "" for <see cref="TurnStatus"/>.</summary>
    public string TurnTone { get; private set; } = "";

    /// <summary>A note for the log if the file couldn't be read.</summary>
    public string? LoadNote { get; }

    /// <summary>Something Settings shows has changed.</summary>
    public event Action? Changed;
    public event Action<string>? Log;

    /// <summary>Gets the relay's passwords, if it's on and has none coming. As the page is first ready.</summary>
    public void Start()
    {
        int gen;
        lock (_lock)
        {
            if (_relay != null || _timer != null) return;
            gen = _generation;
        }
        Fetch(gen, "as the app starts");
    }

    /// <summary>
    /// New relay passwords if the ones there are half spent or gone, and none are on the way: the
    /// renewal timer doesn't run while an iPhone app is suspended, which can be for days. As it
    /// comes forward, as a call rings, and as a call finds them stale (for the next one).
    /// </summary>
    public void Refresh(string why)
    {
        int gen;
        lock (_lock)
        {
            if (!CanRelay || !_file.Turn || _fetching) return;
            if (_relay is { } r && r.Expires > DateTime.UtcNow.AddSeconds(TurnTtlSeconds / 2)) return;
            gen = _generation;
        }
        Fetch(gen, why);
    }

    /// <summary>Settings' STUN switch and server. An empty server means the default; one that isn't a STUN address isn't taken.</summary>
    public void SetStun(bool on, string? server)
    {
        server = string.IsNullOrWhiteSpace(server) ? DefaultStunServer : server.Trim();
        // A bare host (and port) is taken as stun:; another scheme (turn:, stuns:) isn't a STUN server.
        if (!Regex.IsMatch(server, "^(stuns?|turns?):", RegexOptions.IgnoreCase)) server = "stun:" + server;
        var m = StunAddress.Match(server);
        bool valid = m.Success && Uri.CheckHostName(m.Groups["host"].Value.Trim('[', ']')) != UriHostNameType.Unknown &&
            (!m.Groups["port"].Success || int.Parse(m.Groups["port"].Value) is > 0 and <= 65535);
        lock (_lock)
        {
            StunError = valid ? null : $"\"{server}\" isn't a STUN server's address (stun:host or stun:host:port)";
            if (_file.Stun != on || (valid && _file.StunServer != server))
            {
                _file.Stun = on;
                if (valid) _file.StunServer = server;
                Save();
            }
        }
        Log?.Invoke(valid ? $"settings: STUN {(on ? $"on, {server}" : "off")}" : $"settings: {StunError}");
        Changed?.Invoke();
    }

    /// <summary>
    /// Settings' relay: on or off, the key's ID, a new API token (null keeps the saved one), and
    /// Always relay. A change of key gets new passwords at once.
    /// </summary>
    public void SetTurn(bool on, string? keyId, string? token, bool relayOnly)
    {
        if (!CanRelay) return;
        int gen;
        bool refetch;
        lock (_lock)
        {
            keyId = string.IsNullOrWhiteSpace(keyId) ? null : keyId.Trim();
            token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
            bool keyChanged = keyId != _file.TurnKeyId || token != null;
            refetch = on && (keyChanged || !_file.Turn);
            _file.Turn = on;
            _file.TurnKeyId = keyId;
            if (token != null) _file.TurnToken = AppData.Protect(token);
            _file.RelayOnly = relayOnly;
            Save();
            if (keyChanged || !on)
            {
                _generation++;
                _relay = null;
                _failures = 0;
                _timer?.Dispose();
                _timer = null;
            }
            gen = _generation;
            if (!on) SetStatus(null, "");
        }
        Log?.Invoke($"settings: relay {(on ? $"on, key {keyId ?? "(none)"}{(relayOnly ? ", always relay" : "")}" : "off")}");
        if (refetch) Fetch(gen, "the settings changed");
        Changed?.Invoke();
    }

    /// <summary>
    /// The STUN and TURN servers for a WebRTC call starting now, or null for none (it offers only
    /// this device's own addresses). With Always relay, only the relay's, if there are passwords for
    /// it; without them the call uses what there is, and says so in the log. (Passwords are fetched
    /// as the app starts and renewed on a timer, retried every few minutes if that fails: a call
    /// doesn't fetch them.) <paramref name="forceRelay"/> puts Always relay on for this call alone
    /// (a connection test's Test through the relay).
    /// </summary>
    public CallIce? ForCall(bool forceRelay = false)
    {
        Relay? relay;
        bool stun, turn, relayOnly;
        string stunServer;
        lock (_lock)
        {
            relay = _relay is { } r && r.Expires > DateTime.UtcNow.AddMinutes(1) ? r : null;
            (stun, stunServer, turn, relayOnly) = (_file.Stun, _file.StunServer, CanRelay && _file.Turn, _file.RelayOnly || _testRelayOnly || forceRelay);
        }
        var servers = new List<RTCIceServer>();
        var words = new List<string>();
        bool onlyRelay = relayOnly && relay != null;
        if (stun && !onlyRelay)
        {
            servers.Add(new RTCIceServer { urls = stunServer });
            words.Add($"STUN {(stunServer.StartsWith("stun:", StringComparison.OrdinalIgnoreCase) ? stunServer[5..] : stunServer)}");
        }
        if (relay != null)
        {
            servers.AddRange(relay.Servers);
            words.Add($"TURN {relay.Host}{(onlyRelay ? ", relay only" : "")}");
        }
        else if (turn) words.Add($"no relay ({TurnStatus?.Split(". ")[0].TrimEnd('.') ?? "no passwords yet"}){(relayOnly ? ", so not relay only" : "")}");
        if (turn && relay == null) Refresh("a call found none");
        if (servers.Count == 0) return null;
        var config = new RTCConfiguration
        {
            iceServers = servers,
            iceTransportPolicy = onlyRelay ? RTCIceTransportPolicy.relay : RTCIceTransportPolicy.all,
        };
        return new CallIce(config, string.Join(", ", words), onlyRelay);
    }

    // Gets relay passwords from Cloudflare's API, unless it's off, without a key, or already at it.
    private void Fetch(int gen, string why)
    {
        string? keyId, token;
        lock (_lock)
        {
            if (_disposed || !CanRelay || !_file.Turn || _fetching || gen != _generation) return;
            keyId = _file.TurnKeyId;
            token = null;
            if (_file.TurnToken is { Length: > 0 } p)
            {
                try { token = AppData.Unprotect(p); }
                catch (Exception ex)
                {
                    SetStatus($"The saved API token can't be read here ({ex.Message}): enter it again", "bad");
                    return;
                }
            }
            if (keyId == null || token == null)
            {
                SetStatus(keyId == null && token == null ? "Needs the TURN key's ID and API token" : keyId == null ? "Needs the TURN key's ID" : "Needs the API token", "bad");
                return;
            }
            _fetching = true;
            SetStatus("Getting relay passwords from Cloudflare…", "");
        }
        Changed?.Invoke();
        Log?.Invoke($"network: getting relay passwords from Cloudflare ({why})");
        _ = Task.Run(() => FetchAsync(gen, keyId, token));
    }

    private async Task FetchAsync(int gen, string keyId, string token)
    {
        Relay? relay = null;
        string? error = null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{_api}keys/{Uri.EscapeDataString(keyId)}/credentials/generate-ice-servers")
            {
                Content = new StringContent($"{{\"ttl\":{TurnTtlSeconds}}}", Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await _http.SendAsync(req).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var detail = body.Length > 160 ? body[..160] + "…" : body;
                // Its body says more only when the status doesn't.
                error = (int)resp.StatusCode switch
                {
                    401 or 403 => $"Cloudflare turned the API token down ({(int)resp.StatusCode})",
                    404 => "Cloudflare doesn't know that TURN key ID (404)",
                    _ => $"Cloudflare's API said {(int)resp.StatusCode} {resp.ReasonPhrase}" + (string.IsNullOrWhiteSpace(detail) || detail.Trim() == resp.ReasonPhrase ? "" : $": {detail.Trim()}"),
                };
            }
            else relay = ParseRelay(body) ?? throw new InvalidDataException("Cloudflare's answer had no relay passwords in it");
        }
        catch (Exception ex)
        {
            error = $"Couldn't reach Cloudflare's API: {ex.Message}";
        }

        bool changed;
        lock (_lock)
        {
            _fetching = false;
            changed = !_disposed && gen == _generation;
            if (changed)
            {
                TimeSpan next;
                if (relay != null)
                {
                    _relay = relay;
                    _failures = 0;
                    next = TimeSpan.FromSeconds(TurnTtlSeconds / 2);
                    SetStatus($"Relay ready: {relay.Host}. Its passwords last until {relay.Expires.ToLocalTime():ddd HH:mm}.", "ok");
                }
                else
                {
                    next = _failures++ == 0 ? FirstRetry : LaterRetry;
                    // Passwords that are still good keep working meanwhile.
                    var still = _relay is { } r && r.Expires > DateTime.UtcNow.AddMinutes(1) ? $" The relay's current passwords last until {r.Expires.ToLocalTime():HH:mm}." : "";
                    SetStatus($"{error}. Trying again at {DateTime.Now + next:HH:mm}.{still}", "bad");
                }
                _timer?.Dispose();
                _timer = new Timer(_ => Fetch(gen, relay != null ? "renewing its passwords" : "trying again"), null, next, Timeout.InfiniteTimeSpan);
            }
        }
        if (!changed) return;
        Log?.Invoke(relay != null ? $"network: relay passwords from Cloudflare, for {relay.Host}, until {relay.Expires.ToLocalTime():yyyy-MM-dd HH:mm}" : $"network: {error}");
        Changed?.Invoke();
    }

    /// <summary>
    /// The relay from Cloudflare's answer: <c>{"iceServers": [{"urls": [...], "username", "credential"}]}</c>
    /// (an object in place of the list, in older answers). Of its addresses, TURN over UDP and then
    /// TURN over TCP: from some networks Cloudflare's TURN answers UDP from only some source ports
    /// (one in five from a home broadband line, 12 December 2026) and TCP every time, and ICE tries
    /// the next server once 25 requests to one go unanswered, about 1.3 s. TURN over TLS only when
    /// the answer has nothing else, since the library tries a turns: server before any turn: one.
    /// </summary>
    private static Relay? ParseRelay(string json)
    {
        var root = JsonNode.Parse(json);
        var list = root?["iceServers"] switch
        {
            JsonArray a => a.OfType<JsonObject>().ToList(),
            JsonObject o => [o],
            _ => [],
        };
        foreach (var s in list)
        {
            var user = (string?)s["username"];
            var pass = (string?)s["credential"];
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass)) continue;
            var urls = s["urls"] switch
            {
                JsonArray a => a.Select(u => (string?)u).Where(u => u != null).Cast<string>().ToList(),
                JsonValue v when v.TryGetValue<string>(out var one) => [one],
                _ => [],
            };
            var turn = urls.Select(u => STUNUri.TryParse(u, out var uri) ? (url: u, uri) : default)
                .Where(t => t.uri != null).ToList();
            var udp = turn.FirstOrDefault(t => t.uri.Scheme == STUNSchemesEnum.turn && t.uri.Protocol == ProtocolType.Udp).url;
            var tcp = turn.FirstOrDefault(t => t.uri.Scheme == STUNSchemesEnum.turn && t.uri.Protocol == ProtocolType.Tcp).url;
            var tls = turn.FirstOrDefault(t => t.uri.Scheme == STUNSchemesEnum.turns).url;
            List<string> use = udp != null || tcp != null ? [.. new[] { udp, tcp }.OfType<string>()]
                : tls != null ? [tls]
                : [CloudflareTurnUdp, CloudflareTurnTcp];
            var servers = use.Select(u => new RTCIceServer { urls = u, username = user, credential = pass, credentialType = RTCIceCredentialType.password }).ToList();
            return new Relay(servers, Describe(use), DateTime.UtcNow.AddSeconds(TurnTtlSeconds));
        }
        return null;
    }

    /// <summary>The relay's addresses for people: <c>turn.cloudflare.com:3478 (UDP, then TCP)</c>.</summary>
    private static string Describe(List<string> urls)
    {
        var parsed = urls.Select(u => STUNUri.TryParse(u, out var uri) ? uri : null).OfType<STUNUri>().ToList();
        if (parsed.Count == 0) return string.Join(", ", urls);
        static string Way(STUNUri u) => u.Scheme == STUNSchemesEnum.turns ? "TLS" : u.Protocol.ToString().ToUpperInvariant();
        return parsed.All(u => u.Host == parsed[0].Host && u.Port == parsed[0].Port)
            ? $"{parsed[0].Host}:{parsed[0].Port} ({string.Join(", then ", parsed.Select(Way))})"
            : string.Join(", then ", parsed.Select(u => $"{u.Host}:{u.Port} ({Way(u)})"));
    }

    private void SetStatus(string? text, string tone)
    {
        TurnStatus = text;
        TurnTone = tone;
    }

    private void Save()
    {
        try { File.WriteAllText(_path, JsonSerializer.Serialize(_file, JsonOpts)); }
        catch (Exception ex) { Log?.Invoke($"network: couldn't save {Path.GetFileName(_path)} ({ex.Message})"); }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
        _http.Dispose();
    }
}
