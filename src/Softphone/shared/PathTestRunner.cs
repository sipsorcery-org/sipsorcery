using System.Diagnostics;
using SIPSorcery.Net;

namespace SIPSorcery.Softphone;

/// <summary>
/// One connection test on one call's SIP-side <see cref="RTPSession"/> (docs/bandwidth-test.md):
/// a <see cref="PathTest"/> with its sending thread, the probe and audio packets that arrive, this
/// end's half of the path (ICE's nominated pair, or plain RTP's direct path), the TURN TCP relay's
/// drops at this end, and the reports each way (sent by <see cref="Phone"/> in an INFO). The same
/// on both apps: nothing here touches the page or native media.
///
/// The sending thread keeps its own clock (a Stopwatch) and sends whatever's due each time it
/// wakes, as the library's AudioFramePacer does for audio. Windows wakes it about every 15.6 ms,
/// so there the spacing is uneven (two bursts together, now and then) while the rate stays right:
/// every packet carries its real send time, and nothing in the analysis assumes the nominal spacing.
/// </summary>
public sealed class PathTestRunner : IDisposable
{
    public PathTest Test { get; }
    public bool IsCaller => Test.IsCaller;
    /// <summary>Which test this is on the call (1 for the first; Test again makes the next).</summary>
    public int Number { get; }
    public PathReport? Ours { get; private set; }
    public PathReport? Theirs { get; private set; }
    public PathSummary? Summary { get; private set; }
    public bool Finished => Summary != null;

    /// <summary>The test as it goes, four times a second, for the page.</summary>
    public event Action<PathProgress>? Progress;
    /// <summary>The result: both reports put together (theirs missing if it never came).</summary>
    public event Action<PathSummary>? Done;

    private readonly RTPSession _rtp;
    private readonly Action<string> _log;
    private readonly Func<PathReport, Task<bool>> _sendReport;
    private readonly string _them;
    private readonly DateTime _started = DateTime.Now;
    private readonly Stopwatch _clock = new();
    private readonly Thread _thread;
    private readonly RtpIceChannel? _ice;
    private ChecklistEntry? _pair;
    private volatile bool _stop;
    private int _overhead;
    private bool _clockRunning;
    private long _reportSentAt = -1;
    private readonly Dictionary<int, int> _audioClock = new();
    private readonly object _audioLock = new();

    private const long WaitForMediaUs = 10_000_000, TheirReportWaitUs = 6_000_000, ProgressEveryUs = 250_000;

    /// <param name="metered">This end's on a metered network: the test is light (at both ends).</param>
    /// <param name="them">Their name, as the call shows it, for the summary.</param>
    /// <param name="sendReport">Sends our report to the far end (an INFO): true once it's taken.</param>
    public PathTestRunner(RTPSession rtp, bool caller, int number, uint testId, bool metered, string them,
        Action<string> log, Func<PathReport, Task<bool>> sendReport)
    {
        _rtp = rtp;
        _log = log;
        _sendReport = sendReport;
        _them = them;
        Number = number;
        _ice = (rtp as RTCPeerConnection)?.GetRtpChannel();
        Test = new PathTest(caller, testId, PathCaps.For(metered), PathHalf.Plain);
        Test.Log += log;
        _thread = new Thread(Loop) { IsBackground = true, Name = "path test", Priority = ThreadPriority.AboveNormal };
    }

    public void Start()
    {
        _rtp.OnRtpPacketReceived += OnRtp;
        _thread.Start();
    }

    /// <summary>Their report, from their INFO.</summary>
    public void TheirReport(PathReport report)
    {
        if (report.TestId != Test.TestId) return;
        Theirs = report;
        Test.TheirReportArrived();
    }

    /// <summary>Stops the test early (the user, or the call ending): the far end is told, and gets what there is.</summary>
    public void Stop(int code = 1) => Test.Abort(code);

    private long NowUs => _clock.ElapsedTicks * 1_000_000 / Stopwatch.Frequency;

    private void OnRtp(System.Net.IPEndPoint _, SDPMediaTypesEnum kind, RTPPacket pkt)
    {
        if (!_clockRunning) return;
        long now = NowUs;
        int wire = pkt.Header.Length + pkt.Payload.Length + _overhead;
        if (kind == SDPMediaTypesEnum.video && pkt.Header.PayloadType == PathProbe.PayloadType) Test.OnProbe(pkt.Payload, now, wire);
        else if (kind == SDPMediaTypesEnum.audio) Test.OnAudio(pkt.Header.Timestamp, ClockRate(pkt.Header.PayloadType), wire, now);
    }

    /// <summary>The RTP clock rate of one of their audio payload types (G.722's is 8 kHz, as RFC 3551 has it).</summary>
    private int ClockRate(int pt)
    {
        lock (_audioLock)
        {
            if (_audioClock.TryGetValue(pt, out int rate)) return rate;
            var f = _rtp.AudioStream?.RemoteTrack?.Capabilities?.FirstOrDefault(x => x.ID == pt)
                ?? _rtp.AudioStream?.LocalTrack?.Capabilities?.FirstOrDefault(x => x.ID == pt);
            rate = f is { } x ? x.RtpClockRate() : 8000;
            _audioClock[pt] = rate;
            return rate;
        }
    }

    /// <summary>This end's half of the path: ICE's nominated pair (its local candidate), or plain RTP's.</summary>
    private PathHalf OurHalf()
    {
        if (_ice?.NominatedEntry?.LocalCandidate is not { } c)
        {
            var ep = _rtp.AudioStream?.DestinationEndPoint;
            int ipv = ep?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !ep.Address.IsIPv4MappedToIPv6 ? 6 : 4;
            return PathHalf.Plain with { Ip = ipv };
        }
        bool relay = c.type == RTCIceCandidateType.relay;
        string? relayProto = !relay || c.IceServer is not { } s ? null
            : s.Uri.Scheme == STUNSchemesEnum.turns ? "tls"
            : s.Protocol == System.Net.Sockets.ProtocolType.Tcp ? "tcp" : "udp";
        string? host = relay ? c.IceServer?.Uri.Host : null;
        if (host != null && host.EndsWith("cloudflare.com", StringComparison.OrdinalIgnoreCase)) host = "Cloudflare";
        return new PathHalf(relay ? "relay" : "direct", c.type.ToString(), c.protocol.ToString().ToLowerInvariant(), relayProto,
            c.address?.Contains(':') == true ? 6 : 4, host);
    }

    private void Loop()
    {
        try
        {
            // A WebRTC leg's media can't go until ICE and DTLS are done: the test's clock starts then.
            var waited = Stopwatch.StartNew();
            while (!_stop && _rtp is RTCPeerConnection pc && pc.connectionState != RTCPeerConnectionState.connected)
            {
                if (waited.ElapsedMilliseconds > WaitForMediaUs / 1000 || pc.connectionState is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                {
                    _log("path test: the call's media never connected");
                    Finish(null);
                    return;
                }
                Thread.Sleep(20);
            }
            if (_stop) return;
            var half = OurHalf();
            _pair = _ice?.NominatedEntry;
            bool secure = _rtp is RTCPeerConnection || _rtp.AudioStream?.IsSecurityContextReady() == true;
            // Estimated per packet on the wire: UDP and IP, SRTP's tag, and a relay's framing.
            _overhead = 8 + (half.Ip == 6 ? 40 : 20) + (secure ? 10 : 0) + (half.Kind == "relay" ? 4 : 0);
            Test.SetPath(half);
            _log($"path test {Number} as {(IsCaller ? "caller" : "callee")}: our end {half.Describe()}");
            _clock.Start();
            _clockRunning = true;
            long nextProgress = 0;
            uint upSeen = 0, downSeen = 0;
            while (!_stop)
            {
                long now = NowUs;
                // A new ICE pair mid-test (a restart, Wi-Fi to mobile data) ends it: it's another path.
                if (_ice != null && _pair != null && !ReferenceEquals(_ice.NominatedEntry, _pair) && Test.Aborted == null && Ours == null)
                {
                    _log("path test: the ICE pair changed mid-test");
                    Test.Abort(2);
                }
                if (_ice != null) Test.SetTcpDrops(_ice.TurnTcpMediaPacketsDropped, _ice.TurnTcpMediaBytesDropped);
                foreach (var (payload, ts, marker) in Test.Poll(now))
                {
                    try { _rtp.SendRtpRaw(SDPMediaTypesEnum.video, payload, ts, marker ? 1 : 0, PathProbe.PayloadType); }
                    catch (Exception ex) { _log($"path test: send failed: {ex.Message}"); }
                }
                if (now >= nextProgress)
                {
                    nextProgress = now + ProgressEveryUs;
                    var p = Test.Progress(upSeen, downSeen);
                    if (p.Up.Count > 0) upSeen = p.Up[^1].N;
                    if (p.Down.Count > 0) downSeen = p.Down[^1].N;
                    Progress?.Invoke(p);
                }
                if (Ours == null && Test.ReportDue)
                {
                    Ours = Test.BuildReport(now);
                    _reportSentAt = now;
                    var report = Ours;
                    _ = Task.Run(async () =>
                    {
                        bool ok = false;
                        try { ok = await _sendReport(report); } catch (Exception ex) { _log($"path test: sending our results failed: {ex.Message}"); }
                        if (!ok) _log("path test: they didn't take our results");
                    });
                }
                if (Ours != null && (Theirs != null || now - _reportSentAt > TheirReportWaitUs))
                {
                    if (Theirs == null) _log("path test: their results never came");
                    // A last few heartbeats, so their side's feedback on us is complete too.
                    Thread.Sleep(100);
                    Finish(Ours);
                    return;
                }
                Thread.Sleep(1);
            }
        }
        catch (Exception ex)
        {
            _log($"path test failed: {ex.Message}");
            Finish(Ours);
        }
    }

    private int _finished;

    private void Finish(PathReport? ours)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        _stop = true;
        _rtp.OnRtpPacketReceived -= OnRtp;
        ours ??= new PathReport { TestId = Test.TestId, Role = IsCaller ? "caller" : "callee", Aborted = Test.Aborted ?? "the call's media never connected" };
        Summary = PathSummary.Combine(ours, Theirs, _them, _started);
        foreach (var line in Summary.Text.Split('\n')) _log($"path test: {line.TrimEnd()}");
        Done?.Invoke(Summary);
    }

    /// <summary>
    /// The call's over: the test stops where it is, and its result is what this end has (its own
    /// report, theirs if it came), marked as stopped because the call ended.
    /// </summary>
    public void Dispose()
    {
        _stop = true;
        _rtp.OnRtpPacketReceived -= OnRtp;
        if (Volatile.Read(ref _finished) != 0) return;
        if (!_clockRunning) { Test.Abort(3); Finish(null); return; }
        if (Test.Aborted == null && Ours == null) Test.Abort(3);
        Finish(Ours ?? Test.BuildReport(NowUs));
    }
}
