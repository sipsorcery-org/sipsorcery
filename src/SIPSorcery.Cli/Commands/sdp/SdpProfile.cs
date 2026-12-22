//-----------------------------------------------------------------------------
// Filename: SdpProfile.cs
//
// Description: The session sdp explain offers and answers with: a SIP
// RTPSession or a WebRTC RTCPeerConnection, its tracks with their formats and
// directions, and its media options. The presets are the SDP negotiation
// golden tests' sessions, so what sdp explain says of an offer is what the
// golden transcripts say. A profile can also be a JSON file of the same shape:
// "sipsorcery sdp profiles <name>" prints a preset's to start from.
//
// The sessions are bound to the loopback address: sdp explain sends nothing,
// and a session bound to every address can raise a firewall prompt.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 2.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

/// <summary>
/// A profile that can't be read or built from.
/// </summary>
internal sealed class SdpProfileException : Exception
{
    public SdpProfileException(string message) : base(message)
    { }
}

/// <summary>
/// One track of a profile.
/// </summary>
internal sealed class SdpProfileTrack
{
    /// <summary>audio, video or text.</summary>
    public string Kind { get; set; } = "audio";

    /// <summary>sendrecv (the default), sendonly, recvonly or inactive.</summary>
    public string? Direction { get; set; }

    /// <summary>
    /// The formats, in order of preference, each as an a=rtpmap line has it with an optional fmtp after:
    /// "96 VP8/90000", "111 opus/48000/2 minptime=10;useinbandfec=1".
    /// </summary>
    public List<string> Formats { get; set; } = new();
}

/// <summary>
/// The session sdp explain offers and answers with.
/// </summary>
internal sealed class SdpProfile
{
    public const string SIP = "sip";

    public const string WEBRTC = "webrtc";

    private const string OPUS_WIDEBAND_FMTP = "minptime=10;useinbandfec=1;maxplaybackrate=16000;sprop-maxcapturerate=16000";

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    /// <summary>The preset's name, or for a file, its name without the extension.</summary>
    public string? Name { get; set; }

    public string? Description { get; set; }

    /// <summary>sip, for an RTPSession, or webrtc, for an RTCPeerConnection.</summary>
    public string Session { get; set; } = SIP;

    /// <summary>SIP only: SDES-SRTP none (the default), required, or optional (if the far end takes it up).</summary>
    public string? Sdes { get; set; }

    /// <summary>SIP only: RTP and RTCP on one port.</summary>
    public bool? RtcpMux { get; set; }

    /// <summary>SIP only: every stream on one port.</summary>
    public bool? Bundle { get; set; }

    /// <summary>WebRTC only: balanced (the default), max-compat or max-bundle.</summary>
    public string? BundlePolicy { get; set; }

    /// <summary>WebRTC only: a data channel.</summary>
    public bool? DataChannel { get; set; }

    public List<SdpProfileTrack> Tracks { get; set; } = new();

    /// <summary>
    /// The presets: the golden tests' sessions, and audio only and data only for WebRTC.
    /// </summary>
    public static IReadOnlyList<SdpProfile> Presets { get; } = new[]
    {
        Preset("sip-av", SIP, "SIP audio (PCMU, PCMA, G722) and video (VP8 96, H264 100).", null, Audio(), Video()),
        Preset("sip-av-text", SIP, "SIP audio, video, and text (t140 98, red 99).", null, Audio(), Video(), Text()),
        Preset("sip-audio", SIP, "SIP audio only (PCMU, PCMA, G722).", null, Audio()),
        Preset("sip-audio-sdes", SIP, "SIP audio only, with SDES-SRTP required.", p => p.Sdes = "required", Audio()),
        Preset("sip-audio-sdes-optional", SIP, "SIP audio only, with SDES-SRTP if the far end takes it up.", p => p.Sdes = "optional", Audio()),
        Preset("sip-opus", SIP, "SIP audio only: Opus 111 with a wideband fmtp, and PCMU.", null,
            Track("audio", $"111 OPUS/48000/2 {OPUS_WIDEBAND_FMTP}", "0 PCMU/8000")),
        Preset("sip-av-bare-h264", SIP, "SIP audio, and video with H264 100 and no fmtp at all.", null, Audio(), Track("video", "100 H264/90000")),
        Preset("webrtc-av", WEBRTC, "WebRTC audio (PCMU, PCMA, G722) and video (VP8 96, H264 100).", null, Audio(), Video()),
        Preset("webrtc-av-opus", WEBRTC, "WebRTC audio (Opus 111, PCMU) and video (VP8 96, H264 100): what browsers and WHIP clients send.", null,
            Track("audio", $"111 opus/48000/2 {OPUS_WIDEBAND_FMTP}", "0 PCMU/8000"), Video()),
        Preset("webrtc-audio", WEBRTC, "WebRTC audio only (PCMU, PCMA, G722).", null, Audio()),
        Preset("webrtc-audio-text", WEBRTC, "WebRTC audio and text (t140 98, red 99).", null, Audio(), Text()),
        Preset("webrtc-av-data", WEBRTC, "WebRTC audio, video and a data channel.", p => p.DataChannel = true, Audio(), Video()),
        Preset("webrtc-data", WEBRTC, "WebRTC with a data channel only.", p => p.DataChannel = true),
        Preset("webrtc-opus", WEBRTC, "WebRTC audio only: Opus 111 with a wideband fmtp, and PCMU.", null,
            Track("audio", $"111 opus/48000/2 {OPUS_WIDEBAND_FMTP}", "0 PCMU/8000")),
        Preset("webrtc-video-levels", WEBRTC, "WebRTC audio, and video with limits of its own: VP9 98, H264 100 (Baseline) and 101 (High).", null,
            Audio(), Track("video", "98 VP9/90000 max-fs=8160;max-fr=30",
                "100 H264/90000 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e028",
                "101 H264/90000 packetization-mode=1;profile-level-id=640c15")),
        Preset("webrtc-example-video", WEBRTC, "WebRTC audio, and video as the examples declare it: VP9 98, H264 100 and H265 102.", null,
            Audio(), Track("video", "98 VP9/90000", "100 H264/90000 packetization-mode=1", "102 H265/90000")),
    };

    /// <summary>
    /// A preset by name, or a profile from a JSON file.
    /// </summary>
    public static SdpProfile Load(string nameOrPath)
    {
        var preset = Presets.FirstOrDefault(x => string.Equals(x.Name, nameOrPath, StringComparison.OrdinalIgnoreCase));
        if (preset != null)
        {
            return Parse(preset.ToJson());
        }

        if (!File.Exists(nameOrPath))
        {
            throw new SdpProfileException($"No profile \"{nameOrPath}\": give a JSON file, or one of {string.Join(", ", Presets.Select(x => x.Name))}.");
        }

        string json;
        try
        {
            json = File.ReadAllText(nameOrPath);
        }
        catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
        {
            throw new SdpProfileException($"Couldn't read the profile {nameOrPath}: {excp.Message}");
        }

        var profile = Parse(json, nameOrPath);
        profile.Name ??= Path.GetFileNameWithoutExtension(nameOrPath);
        return profile;
    }

    /// <summary>
    /// A profile from its JSON, checked.
    /// </summary>
    public static SdpProfile Parse(string json, string what = "the profile")
    {
        SdpProfile? profile;

        try
        {
            profile = JsonSerializer.Deserialize<SdpProfile>(json, _jsonOptions);
        }
        catch (JsonException excp)
        {
            throw new SdpProfileException($"Couldn't read {what}: {excp.Message}");
        }

        if (profile == null)
        {
            throw new SdpProfileException($"{what} is empty.");
        }

        profile.Validate();
        return profile;
    }

    /// <summary>
    /// The preset for an SDP from the far end, when none is given: webrtc-av if it has a DTLS fingerprint or a
    /// DTLS-SRTP protocol, otherwise sip-av.
    /// </summary>
    public static SdpProfile ForSdp(string sdp, out string reason)
    {
        bool webRtc = sdp.Contains("a=fingerprint:", StringComparison.OrdinalIgnoreCase) ||
            sdp.Contains("UDP/TLS/RTP/SAVP", StringComparison.OrdinalIgnoreCase);
        reason = webRtc ? "their SDP has DTLS" : "their SDP has no DTLS";
        return Load(webRtc ? "webrtc-av" : "sip-av");
    }

    public string ToJson() => JsonSerializer.Serialize(this, _jsonOptions);

    public static string ToJson(IReadOnlyList<SdpProfile> profiles) => JsonSerializer.Serialize(profiles, _jsonOptions);

    /// <summary>
    /// Checks the profile can be built from, throwing <see cref="SdpProfileException"/> for the first thing wrong.
    /// </summary>
    public void Validate()
    {
        bool isSip = string.Equals(Session, SIP, StringComparison.OrdinalIgnoreCase);
        bool isWebRtc = string.Equals(Session, WEBRTC, StringComparison.OrdinalIgnoreCase);

        if (!isSip && !isWebRtc)
        {
            throw new SdpProfileException($"The session is \"{Session}\": it's sip or webrtc.");
        }

        if (isWebRtc && (Sdes != null || RtcpMux != null || Bundle != null))
        {
            throw new SdpProfileException("sdes, rtcpMux and bundle are for a sip session: a webrtc one has DTLS-SRTP, rtcp-mux and BUNDLE.");
        }

        if (isSip && (BundlePolicy != null || DataChannel != null))
        {
            throw new SdpProfileException("bundlePolicy and dataChannel are for a webrtc session.");
        }

        _ = GetSecureMediaOption();
        _ = GetBundlePolicy();

        if ((Tracks == null || Tracks.Count == 0) && DataChannel != true)
        {
            throw new SdpProfileException("The profile has no tracks and no data channel.");
        }

        foreach (var track in Tracks ?? new List<SdpProfileTrack>())
        {
            _ = CreateTrack(track);
        }
    }

    /// <summary>
    /// A new session as the profile describes it.
    /// </summary>
    /// <param name="bindToLoopback">Bind its sockets to loopback, as an offline or in-process session needs; false
    /// for a call with something elsewhere, which gets the library's default.</param>
    public RTPSession CreateSession(bool bindToLoopback = true)
    {
        Validate();
        var bindAddress = bindToLoopback ? IPAddress.Loopback : null;

        if (string.Equals(Session, WEBRTC, StringComparison.OrdinalIgnoreCase))
        {
            var pc = new RTCPeerConnection(new RTCConfiguration
            {
                X_BindAddress = bindAddress,
                bundlePolicy = GetBundlePolicy(),
            });

            foreach (var track in Tracks)
            {
                pc.addTrack(CreateTrack(track));
            }

            if (DataChannel == true)
            {
                _ = pc.createDataChannel("data");
            }

            return pc;
        }

        var session = new RTPSession(new RtpSessionConfig
        {
            IsMediaMultiplexed = Bundle == true,
            IsRtcpMultiplexed = RtcpMux == true,
            RtpSecureMediaOption = GetSecureMediaOption(),
            BindAddress = bindAddress,
        });

        foreach (var track in Tracks)
        {
            session.addTrack(CreateTrack(track));
        }

        return session;
    }

    /// <summary>
    /// A format as a profile gives it: "&lt;payload type&gt; &lt;name&gt;/&lt;clock rate&gt;[/&lt;channels&gt;] [&lt;fmtp&gt;]".
    /// </summary>
    public static SDPAudioVideoMediaFormat ParseFormat(SDPMediaTypesEnum kind, string text)
    {
        var fields = (text ?? string.Empty).Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);

        if (fields.Length < 2 ||
            !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var payloadType) || payloadType > 127 ||
            !fields[1].Contains('/'))
        {
            throw new SdpProfileException($"The format \"{text}\" isn't \"<payload type> <name>/<clock rate>[/<channels>] [<fmtp>]\", e.g. \"96 VP8/90000\".");
        }

        return new SDPAudioVideoMediaFormat(kind, payloadType, fields[1], fields.Length > 2 ? fields[2].Trim() : null);
    }

    private static MediaStreamTrack CreateTrack(SdpProfileTrack track)
    {
        if (!Enum.TryParse<SDPMediaTypesEnum>(track.Kind, true, out var kind) ||
            (kind != SDPMediaTypesEnum.audio && kind != SDPMediaTypesEnum.video && kind != SDPMediaTypesEnum.text))
        {
            throw new SdpProfileException($"A track's kind is \"{track.Kind}\": it's audio, video or text.");
        }

        var direction = (track.Direction ?? "sendrecv").ToLowerInvariant() switch
        {
            "sendrecv" => MediaStreamStatusEnum.SendRecv,
            "sendonly" => MediaStreamStatusEnum.SendOnly,
            "recvonly" => MediaStreamStatusEnum.RecvOnly,
            "inactive" => MediaStreamStatusEnum.Inactive,
            _ => throw new SdpProfileException($"A track's direction is \"{track.Direction}\": it's sendrecv, sendonly, recvonly or inactive."),
        };

        if (track.Formats == null || track.Formats.Count == 0)
        {
            throw new SdpProfileException($"The {kind} track has no formats.");
        }

        return new MediaStreamTrack(kind, false, track.Formats.Select(x => ParseFormat(kind, x)).ToList(), direction);
    }

    private RtpSecureMediaOptionEnum GetSecureMediaOption() => (Sdes ?? "none").ToLowerInvariant() switch
    {
        "none" => RtpSecureMediaOptionEnum.None,
        "required" => RtpSecureMediaOptionEnum.SdpCryptoNegotiation,
        "optional" => RtpSecureMediaOptionEnum.SdpCryptoBestEffort,
        _ => throw new SdpProfileException($"sdes is \"{Sdes}\": it's none, required or optional."),
    };

    private RTCBundlePolicy GetBundlePolicy() => (BundlePolicy ?? "balanced").ToLowerInvariant() switch
    {
        "balanced" => RTCBundlePolicy.balanced,
        "max-compat" => RTCBundlePolicy.max_compat,
        "max-bundle" => RTCBundlePolicy.max_bundle,
        _ => throw new SdpProfileException($"bundlePolicy is \"{BundlePolicy}\": it's balanced, max-compat or max-bundle."),
    };

    private static SdpProfile Preset(string name, string session, string description, Action<SdpProfile>? options, params SdpProfileTrack[] tracks)
    {
        var profile = new SdpProfile { Name = name, Description = description, Session = session, Tracks = tracks.ToList() };
        options?.Invoke(profile);
        return profile;
    }

    private static SdpProfileTrack Track(string kind, params string[] formats) => new() { Kind = kind, Formats = formats.ToList() };

    private static SdpProfileTrack Audio() => Track("audio", "0 PCMU/8000", "8 PCMA/8000", "9 G722/8000");

    private static SdpProfileTrack Video() => Track("video", "96 VP8/90000", "100 H264/90000 packetization-mode=1;profile-level-id=42e01f");

    private static SdpProfileTrack Text() => Track("text", "98 t140/1000", "99 red/1000 98/98/98");
}
