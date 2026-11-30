//-----------------------------------------------------------------------------
// Filename: PeerConnectionMediaStream.cs
//
// Description: An IAgentMediaStream over an RTCPeerConnection: the agent's
// audio track (send and receive) and, optionally, a send-only video track for
// an in-process avatar. Caller audio is decoded from whatever was negotiated
// (Opus at 48 kHz by default, G.711 at 8 kHz) and agent speech is encoded
// back on a continuous 20 ms clock, silence between utterances.
//
// Create it before negotiating: it adds its tracks to the peer connection.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created, replacing WebRTCMaxHeadroom's wiring.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents.Internal;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.RealtimeAgents;

/// <summary>Options for a <see cref="PeerConnectionMediaStream"/>.</summary>
public sealed class PeerConnectionMediaStreamOptions
{
    /// <summary>
    /// The audio formats to offer, most preferred first. Default: Opus, then
    /// PCMU, PCMA and G.722.
    /// </summary>
    public IReadOnlyList<AudioFormat>? AudioFormats { get; init; }

    /// <summary>
    /// The video formats to offer for the avatar, most preferred first: the
    /// ones its encoder can produce. Null or empty means no video track.
    /// </summary>
    public IReadOnlyList<VideoFormat>? VideoFormats { get; init; }

    /// <summary>Logging; none if null.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }
}

/// <summary>
/// One WebRTC call's media as an agent sees it. Adds an audio track (and a
/// video track when <see cref="PeerConnectionMediaStreamOptions.VideoFormats"/>
/// is set) to the peer connection, so create it before the offer or answer.
/// Audio goes out once the connection connects, on a continuous clock.
/// </summary>
public sealed class PeerConnectionMediaStream : IAgentMediaStream, IDisposable
{
    /// <summary>The audio formats offered when the options name none.</summary>
    public static IReadOnlyList<AudioFormat> DefaultAudioFormats { get; } = new[]
    {
        AudioCommonlyUsedFormats.OpusWebRTC,
        new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
        new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA),
        new AudioFormat(SDPWellKnownMediaFormatsEnum.G722),
    };

    private readonly RTCPeerConnection _pc;
    private readonly ILogger _logger;
    private readonly AudioEncoder _encoder = new(includeOpus: true);
    private readonly AudioEncoder _decoder = new(includeOpus: true);
    private readonly AudioFrameClock _clock;
    private readonly bool _hasVideo;
    private readonly EncodedSampleDelegate _sendVideo;
    private readonly object _videoLock = new();

    private AudioFormat _sendFormat;
    private VideoFormat? _videoFormat;
    private IVideoSource? _videoSource;
    private uint? _lastEventTimestamp;
    private bool _decodeFailing;
    private bool _disposed;

    /// <param name="peerConnection">The call. Not owned: closing it is the host's job.</param>
    /// <param name="options">Formats and logging; defaults if null.</param>
    public PeerConnectionMediaStream(RTCPeerConnection peerConnection, PeerConnectionMediaStreamOptions? options = null)
    {
        _pc = peerConnection ?? throw new ArgumentNullException(nameof(peerConnection));
        _logger = (options?.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<PeerConnectionMediaStream>();

        var audioFormats = options?.AudioFormats is { Count: > 0 } offered ? offered.ToList() : DefaultAudioFormats.ToList();
        _sendFormat = audioFormats[0];
        _clock = new AudioFrameClock(_sendFormat.ClockRate, SendFrame, _logger);
        _pc.addTrack(new MediaStreamTrack(audioFormats, MediaStreamStatusEnum.SendRecv));

        if (options?.VideoFormats is { Count: > 0 } videoFormats)
        {
            _hasVideo = true;
            _pc.addTrack(new MediaStreamTrack(videoFormats.ToList(), MediaStreamStatusEnum.SendOnly));
        }

        _sendVideo = _pc.SendVideo;
        _pc.OnAudioFormatsNegotiated += OnAudioFormatsNegotiated;
        _pc.OnVideoFormatsNegotiated += OnVideoFormatsNegotiated;
        _pc.OnAudioFrameReceived += OnAudioFrameReceived;
        _pc.OnRtpEvent += OnRtpEvent;
        _pc.onconnectionstatechange += OnConnectionStateChange;

        if (_pc.connectionState == RTCPeerConnectionState.connected)
        {
            _clock.Start();
        }
    }

    /// <inheritdoc />
    public AgentMediaCapabilities Capabilities =>
        AgentMediaCapabilities.Dtmf | (_hasVideo ? AgentMediaCapabilities.Video : AgentMediaCapabilities.AudioOnly);

    /// <inheritdoc />
    public int OutputSampleRateHz => _clock.SampleRateHz;

    /// <summary>The audio format agent speech goes out in: the first offered until negotiation.</summary>
    public AudioFormat SendFormat
    {
        get { lock (_videoLock) { return _sendFormat; } }
    }

    /// <summary>The negotiated video format, or null before negotiation or without video.</summary>
    public VideoFormat? VideoFormat
    {
        get { lock (_videoLock) { return _videoFormat; } }
    }

    /// <summary>Speech waiting on the audio clock, in milliseconds (normally 20 to 60).</summary>
    public int QueuedMilliseconds
    {
        get
        {
            int rate = _clock.SampleRateHz;
            return rate > 0 ? _clock.QueuedSamples * 1000 / rate : 0;
        }
    }

    /// <inheritdoc />
    public event Action<AudioSegment>? OnAudioReceived;

    /// <inheritdoc />
    public event Action<char>? OnDtmfReceived;

    /// <inheritdoc />
    /// <remarks>No text on this stream: never raised.</remarks>
    public event Action<string>? OnTextReceived
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public void SendAudio(AudioSegment segment)
    {
        if (_disposed || segment.Pcm16.IsEmpty)
        {
            return;
        }

        if (segment.SampleRateHz != _clock.SampleRateHz)
        {
            _logger.LogWarning("Dropped {Ms} ms of agent speech at {Rate} Hz; the stream wants {Wanted} Hz.",
                segment.DurationMilliseconds, segment.SampleRateHz, _clock.SampleRateHz);
            return;
        }

        if (!_clock.IsRunning)
        {
            return; // Not connected yet, or closed: nothing to send on.
        }

        _clock.Write(segment.Pcm16.Span);
    }

    /// <inheritdoc />
    public Task SendDtmfAsync(char tone, CancellationToken cancellationToken = default)
    {
        byte key = ToneToEvent(tone) ?? throw new ArgumentOutOfRangeException(nameof(tone), tone, "Not a DTMF tone.");
        return _pc.SendDtmf(key, cancellationToken) ?? Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SendTextAsync(string text, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This peer connection stream carries no text.");

    /// <inheritdoc />
    public bool SetVideoSource(IVideoSource? source)
    {
        if (!_hasVideo)
        {
            return false;
        }

        lock (_videoLock)
        {
            if (_videoSource != null)
            {
                _videoSource.OnVideoSourceEncodedSample -= _sendVideo;
            }

            _videoSource = source;
            if (source != null)
            {
                if (_videoFormat is { } format)
                {
                    source.SetVideoSourceFormat(format);
                }

                source.OnVideoSourceEncodedSample += _sendVideo;
            }
        }

        return true;
    }

    /// <summary>Unhooks from the peer connection and stops the audio clock. Doesn't close the call.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pc.OnAudioFormatsNegotiated -= OnAudioFormatsNegotiated;
        _pc.OnVideoFormatsNegotiated -= OnVideoFormatsNegotiated;
        _pc.OnAudioFrameReceived -= OnAudioFrameReceived;
        _pc.OnRtpEvent -= OnRtpEvent;
        _pc.onconnectionstatechange -= OnConnectionStateChange;
        SetVideoSource(null);
        _clock.Dispose();
        _encoder.Dispose();
        _decoder.Dispose();
    }

    private void OnConnectionStateChange(RTCPeerConnectionState state)
    {
        switch (state)
        {
            case RTCPeerConnectionState.connected:
                _clock.Start();
                break;
            case RTCPeerConnectionState.failed:
            case RTCPeerConnectionState.closed:
                _clock.Stop();
                break;
        }
    }

    private void OnAudioFormatsNegotiated(List<AudioFormat> formats)
    {
        if (formats.Count == 0)
        {
            return;
        }

        var format = formats[0];
        lock (_videoLock)
        {
            _sendFormat = format;
        }

        _clock.SetSampleRate(format.ClockRate);
        _logger.LogDebug("Agent audio negotiated as {Format} at {Rate} Hz.", format.FormatName, format.ClockRate);
    }

    private void OnVideoFormatsNegotiated(List<VideoFormat> formats)
    {
        if (formats.Count == 0)
        {
            return;
        }

        lock (_videoLock)
        {
            _videoFormat = formats[0];
            _videoSource?.SetVideoSourceFormat(formats[0]);
        }

        _logger.LogDebug("Avatar video negotiated as {Format}.", formats[0].FormatName);
    }

    private void SendFrame(short[] pcm, int rateHz)
    {
        var format = SendFormat;
        if (format.ClockRate != rateHz)
        {
            return; // Renegotiated under the frame.
        }

        byte[] encoded = _encoder.EncodeAudio(pcm, format);
        uint duration = (uint)((long)pcm.Length * format.RtpClockRate / format.ClockRate);
        _pc.SendAudio(duration, encoded);
    }

    private void OnAudioFrameReceived(EncodedAudioFrame frame)
    {
        var handler = OnAudioReceived;
        if (handler == null || frame.EncodedAudio == null || frame.EncodedAudio.Length == 0)
        {
            return;
        }

        short[] pcm;
        try
        {
            pcm = _decoder.DecodeAudio(frame.EncodedAudio, frame.AudioFormat);
            _decodeFailing = false;
        }
        catch (Exception excp)
        {
            if (!_decodeFailing)
            {
                _decodeFailing = true;
                _logger.LogWarning(excp, "Failed to decode caller audio ({Format}).", frame.AudioFormat.FormatName);
            }
            return;
        }

        if (pcm.Length > 0)
        {
            handler(new AudioSegment(pcm, frame.AudioFormat.ClockRate));
        }
    }

    private void OnRtpEvent(IPEndPoint remote, RTPEvent rtpEvent, RTPHeader header)
    {
        // Every packet of one event carries the event's start timestamp (RFC 4733):
        // the first packet seen with a new timestamp is a new key press.
        if (_lastEventTimestamp == header.Timestamp)
        {
            return;
        }

        _lastEventTimestamp = header.Timestamp;
        if (EventToTone(rtpEvent.EventID) is { } tone)
        {
            OnDtmfReceived?.Invoke(tone);
        }
    }

    internal static char? EventToTone(byte eventId) => eventId switch
    {
        <= 9 => (char)('0' + eventId),
        10 => '*',
        11 => '#',
        >= 12 and <= 15 => (char)('A' + eventId - 12),
        _ => null,
    };

    internal static byte? ToneToEvent(char tone)
    {
        char upper = char.ToUpperInvariant(tone);
        return upper switch
        {
            >= '0' and <= '9' => (byte)(upper - '0'),
            '*' => (byte)10,
            '#' => (byte)11,
            >= 'A' and <= 'D' => (byte)(12 + upper - 'A'),
            _ => null,
        };
    }
}
