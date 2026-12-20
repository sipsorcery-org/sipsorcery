using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using CoreFoundation;
using DnsClient;
using Network;
using SIPSorcery.SIP;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Calls on an IPv6-only network with NAT64, the kind App Review tests on (guideline 2.5.5) and
/// some mobile networks are (PLAN.md section 4, IPv6-only networks). sipsorcery.com, most SIP
/// servers, STUN and TURN servers and the far ends' media are IPv4, and an IPv4 address can't be
/// sent to from such a network: only the IPv6 address the network's NAT64 gateway gives it.
/// <list type="bullet">
/// <item>The library's sockets translate (SIPSorcery.Sys.Nat64): this sets a
/// <see cref="Nat64Translator"/> on it that asks <c>getaddrinfo</c>, as Apple asks apps to. Given
/// an IPv4 literal and <c>AI_DEFAULT</c> it gives the synthesised IPv6 address on an IPv6-only
/// network, and the IPv4 address itself on any other.</item>
/// <item>SIP's DNS goes to public resolvers through the same translation (<see cref="UseNameServers"/>):
/// the library can't find the phone's own (PLAN.md section 4, DNS), and on an IPv6-only network
/// the IPv4 addresses it would fall back to can't be reached either.</item>
/// <item>A path monitor (Network framework) says when the phone changes network: the translator
/// forgets what it knew and SIP's DNS starts again.</item>
/// </list>
/// Set up at launch, before anything of the library's touches the network: the library keeps the
/// local address it finds for reaching the internet.
/// </summary>
public static class Nat64Network
{
    // Darwin's values (sys/socket.h, netdb.h).
    private const int AF_UNSPEC = 0;
    private const int AF_INET6 = 30;
    private const int SOCK_DGRAM = 2;
    private const int AI_DEFAULT = 0x00000600;   // AI_V4MAPPED_CFG | AI_ADDRCONFIG

    /// <summary>Darwin's struct addrinfo: unlike Linux's, the canonical name comes before the address.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AddrInfo
    {
        public int ai_flags;
        public int ai_family;
        public int ai_socktype;
        public int ai_protocol;
        public uint ai_addrlen;
        public IntPtr ai_canonname;
        public IntPtr ai_addr;
        public IntPtr ai_next;
    }

    [DllImport(ObjCRuntime.Constants.libSystemLibrary)]
    private static extern int getaddrinfo(string node, string? service, ref AddrInfo hints, out IntPtr res);

    [DllImport(ObjCRuntime.Constants.libSystemLibrary)]
    private static extern void freeaddrinfo(IntPtr res);

    /// <summary>
    /// Public resolvers for SIP's DNS lookups, reached over IPv4 or through the NAT64 gateway: as
    /// the library's own fallback (Google's), and Cloudflare's. The IPv6 ones follow, for a network
    /// with IPv6 to the internet.
    /// </summary>
    private static readonly IPAddress[] ResolversIPv4 = [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.4.4")];
    private static readonly IPAddress[] ResolversIPv6 = [IPAddress.Parse("2001:4860:4860::8888"), IPAddress.Parse("2606:4700:4700::1111")];

    private static Nat64Translator? _translator;
    private static NWPathMonitor? _monitor;
    private static string? _lastPath;

    /// <summary>The translator, once <see cref="Start"/> has run.</summary>
    public static Nat64Translator? Translator => _translator;

    /// <summary>
    /// The network changed, to one that reaches the internet: why, for the log. Raised for each such
    /// path after the first, even one described as the last was (one Wi-Fi network for another); the
    /// phone works out whether its addresses changed (<see cref="Phone.NetworkChanged"/>).
    /// </summary>
    public static event Action<string>? PathChanged;

    /// <summary>Sets the library's translator and SIP's DNS, and starts watching for network changes.</summary>
    public static void Start()
    {
        var translator = new Nat64Translator(Synthesize);
        translator.Log += AppLog.Write;
        _translator = translator;
        SIPSorcery.Sys.Nat64.Translator = translator;
        UseNameServers("at launch");

        try
        {
            _monitor = new NWPathMonitor();
            _monitor.SnapshotHandler = OnPath;
            _monitor.SetQueue(new DispatchQueue("nat64.path"));
            _monitor.Start();
        }
        catch (Exception ex)
        {
            // Without it a change of network isn't noticed until an answer is older than
            // Nat64Translator.FreshFor; SIP's DNS keeps the servers it has.
            AppLog.Write($"network: can't watch for changes ({ex.GetType().Name}: {ex.Message})");
        }
    }

    private static void OnPath(NWPath path)
    {
        string kinds = string.Join("+", new[] { NWInterfaceType.Wifi, NWInterfaceType.Cellular, NWInterfaceType.Wired, NWInterfaceType.Other }
            .Where(path.UsesInterfaceType).Select(k => k.ToString().ToLowerInvariant()));
        string described = $"{path.Status.ToString().ToLowerInvariant()}, {(kinds.Length > 0 ? kinds : "no interface")}, " +
            $"IPv4 {(path.HasIPV4 ? "yes" : "no")}, IPv6 {(path.HasIPV6 ? "yes" : "no")}, DNS {(path.HasDns ? "yes" : "no")}";
        bool first = _lastPath == null;
        bool same = described == _lastPath;
        _lastPath = described;
        if (first)
        {
            AppLog.Write($"network: {described}{(path.HasIPV6 && !path.HasIPV4 ? " (IPv6 only: IPv4 through NAT64)" : "")}");
            return;
        }

        if (!same)
        {
            AppLog.Write($"network: changed to {described}{(path.HasIPV6 && !path.HasIPV4 ? " (IPv6 only: IPv4 through NAT64)" : "")}");
            _translator?.Reset();
            UseNameServers("the network changed");
        }

        // SIP and the calls move to the new network once it reaches the internet.
        if (path.Status == NWPathStatus.Satisfied)
            PathChanged?.Invoke(same ? "the network changed" : $"the network changed to {(kinds.Length > 0 ? kinds : "no interface")}");
    }

    /// <summary>
    /// SIP's DNS lookups (SRV, then A or AAAA) go to public resolvers, each reached as this network
    /// can: through the NAT64 gateway on an IPv6-only network. Tried in order, the first that
    /// answers being used, as a network without IPv6 to the internet can't reach the IPv6 ones.
    /// </summary>
    public static void UseNameServers(string why)
    {
        var translator = _translator;
        if (translator == null) return;

        var servers = ResolversIPv4.Select(a => translator.Synthesize(a) ?? a)
            .Concat(ResolversIPv6)
            .Select(a => new NameServer(a))
            .ToArray();
        SIPDns.LookupClient = new LookupClient(new LookupClientOptions(servers)
        {
            Retries = SIPDns.DNS_RETRIES_PER_SERVER,
            Timeout = TimeSpan.FromSeconds(SIPDns.DNS_TIMEOUT_SECONDS),
            UseCache = true,
            CacheFailedResults = true,
            FailedResultsCacheDuration = TimeSpan.FromSeconds(SIPDns.CACHE_FAILED_RESULTS_DURATION),
            UseRandomNameServer = false,
        });
        AppLog.Write($"sip dns: {why}, asking {string.Join(", ", servers.Select(s => s.Address))}");
    }

    /// <summary>
    /// What reaches an IPv4 address from this network: <c>getaddrinfo</c> on the literal with
    /// <c>AI_DEFAULT</c>, which gives the synthesised IPv6 address on an IPv6-only network with
    /// NAT64, and the IPv4 address itself on any other. Null when it gives nothing IPv6.
    /// </summary>
    private static IPAddress? Synthesize(IPAddress ipv4)
    {
        var hints = new AddrInfo { ai_family = AF_UNSPEC, ai_socktype = SOCK_DGRAM, ai_flags = AI_DEFAULT };
        int error = getaddrinfo(ipv4.ToString(), null, ref hints, out IntPtr list);
        if (error != 0)
        {
            // EAI_NONAME (8) with no network at all, or none that reaches IPv4.
            throw new InvalidOperationException($"getaddrinfo failed with {error}");
        }

        try
        {
            for (IntPtr at = list; at != IntPtr.Zero;)
            {
                var info = Marshal.PtrToStructure<AddrInfo>(at);
                if (info.ai_family == AF_INET6 && info.ai_addr != IntPtr.Zero && info.ai_addrlen >= 24)
                {
                    // struct sockaddr_in6: length, family, port, flow information, then the 16 bytes.
                    byte[] bytes = new byte[16];
                    Marshal.Copy(info.ai_addr + 8, bytes, 0, 16);
                    var address = new IPAddress(bytes);
                    if (!address.IsIPv4MappedToIPv6) return address;
                }
                at = info.ai_next;
            }
            return null;
        }
        finally
        {
            freeaddrinfo(list);
        }
    }
}
