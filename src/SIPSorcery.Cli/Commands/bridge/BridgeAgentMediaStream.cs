//-----------------------------------------------------------------------------
// Filename: BridgeAgentMediaStream.cs
//
// Description: The bridge's side of an agent call as a RealtimeAgents
// IAgentMediaStream, so an AgentSession can sit on a two-way route. The other
// participant's audio frames are decoded and raised as caller audio; the agent's
// speech is Opus-encoded at 48 kHz in 20 ms frames and the avatar's video goes
// out as H264, both as bridge media frames.
//
// The session sends speech only while it speaks; the bridge peers already cope
// with gaps (the terminal pads them with silence).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Dec 2026  Aaron Clauson   Created, for the move onto AgentSession.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Route;
using SIPSorcery.Media;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Cli.Commands.Bridge;

public sealed class BridgeAgentMediaStream : IAgentMediaStream, IDisposable
{
    /// <summary>The rate the agent speaks at: Opus's own.</summary>
    public const int SAMPLE_RATE = 48000;

    private const int FRAME_SAMPLES = SAMPLE_RATE / 50;     // 20 ms.
    private const uint FRAME_RTP_UNITS = FRAME_SAMPLES;     // The Opus RTP clock is 48 kHz too (RFC 7587).

    private static readonly AudioFormat Opus = AudioCommonlyUsedFormats.OpusWebRTC;

    private readonly Action<MediaFrame> _send;
    private readonly bool _hasVideo;
    private readonly ILogger _logger;
    private readonly VideoFormat _h264 = RouteVideoFormats.H264;
    private readonly AudioEncoder _encoder = new(includeOpus: true);
    private readonly AudioEncoder _decoder = new(includeOpus: true);
    private readonly object _sendLock = new();
    private readonly object _receiveLock = new();
    private readonly object _videoLock = new();
    private readonly short[] _frame = new short[FRAME_SAMPLES];
    private int _frameCount;
    private uint _audioTimestamp;
    private uint _videoTimestamp;
    private IVideoSource? _videoSource;
    private bool _decodeFailing;
    private volatile bool _disposed;

    /// <param name="send">Takes each frame the agent sends: its speech and, with video, its face.</param>
    /// <param name="hasVideo">True when the other participant takes the agent's video (an --avatar route).</param>
    public BridgeAgentMediaStream(Action<MediaFrame> send, bool hasVideo, ILogger logger)
    {
        _send = send;
        _hasVideo = hasVideo;
        _logger = logger;
    }

    /// <inheritdoc/>
    public AgentMediaCapabilities Capabilities => _hasVideo ? AgentMediaCapabilities.Video : AgentMediaCapabilities.AudioOnly;

    /// <inheritdoc/>
    public int OutputSampleRateHz => SAMPLE_RATE;

    /// <inheritdoc/>
    public event Action<AudioSegment>? OnAudioReceived;

    /// <inheritdoc/>
    /// <remarks>The bridge carries no telephone events: never raised.</remarks>
    public event Action<char>? OnDtmfReceived
    {
        add { }
        remove { }
    }

    /// <inheritdoc/>
    /// <remarks>The bridge carries no text: never raised.</remarks>
    public event Action<string>? OnTextReceived
    {
        add { }
        remove { }
    }

    /// <summary>An audio frame from the other participant: decoded and raised as the caller's audio.</summary>
    public void Receive(MediaFrame frame)
    {
        if (_disposed || frame.Kind != MediaKind.Audio || frame.Payload.Length == 0)
        {
            return;
        }

        // Opus is decoded at its native 48 kHz whatever rate the frame was encoded at: Concentus produces
        // silence when asked to decode at a non-native rate.
        var format = frame.AudioFormat.IsEmpty() || frame.AudioFormat.Codec == AudioCodecsEnum.OPUS ? Opus : frame.AudioFormat;

        short[] pcm;
        lock (_receiveLock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                pcm = _decoder.DecodeAudio(frame.Payload, format);
                _decodeFailing = false;
            }
            catch (Exception excp)
            {
                if (!_decodeFailing)
                {
                    _decodeFailing = true;
                    _logger.LogWarning("The agent couldn't decode the caller's audio ({Format}): {Error}", format.FormatName, excp.Message);
                }
                return;
            }
        }

        if (pcm.Length > 0)
        {
            OnAudioReceived?.Invoke(new AudioSegment(pcm, format.ClockRate));
        }
    }

    /// <inheritdoc/>
    public void SendAudio(AudioSegment segment)
    {
        if (_disposed || segment.Pcm16.IsEmpty)
        {
            return;
        }

        if (segment.SampleRateHz != SAMPLE_RATE)
        {
            _logger.LogWarning("Dropped {Ms} ms of agent speech at {Rate} Hz; the bridge wants {Wanted} Hz.",
                segment.DurationMilliseconds, segment.SampleRateHz, SAMPLE_RATE);
            return;
        }

        lock (_sendLock)
        {
            var pcm = segment.Pcm16.Span;
            while (!pcm.IsEmpty && !_disposed)
            {
                int take = Math.Min(pcm.Length, FRAME_SAMPLES - _frameCount);
                pcm[..take].CopyTo(_frame.AsSpan(_frameCount));
                _frameCount += take;
                pcm = pcm[take..];

                if (_frameCount == FRAME_SAMPLES)
                {
                    _frameCount = 0;
                    byte[] encoded = _encoder.EncodeAudio(_frame, Opus);
                    if (encoded.Length > 0)
                    {
                        _audioTimestamp += FRAME_RTP_UNITS;
                        _send(MediaFrame.ForAudio(encoded, _audioTimestamp, FRAME_RTP_UNITS, Opus));
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    public Task SendDtmfAsync(char tone, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The bridge carries no telephone events.");

    /// <inheritdoc/>
    public Task SendTextAsync(string text, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The bridge carries no text.");

    /// <inheritdoc/>
    /// <remarks>The face is encoded as H264, the bridge's video codec.</remarks>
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
                _videoSource.OnVideoSourceEncodedSample -= OnVideoSample;
            }

            _videoSource = source;
            if (source != null)
            {
                source.RestrictFormats(format => format.Codec == VideoCodecsEnum.H264);
                source.SetVideoSourceFormat(_h264);
                source.OnVideoSourceEncodedSample += OnVideoSample;
            }
        }

        return true;
    }

    /// <summary>Takes the video off and stops sending. Doesn't touch the other participant.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SetVideoSource(null);
        lock (_sendLock)
        {
            _encoder.Dispose();
        }
        lock (_receiveLock)
        {
            _decoder.Dispose();
        }
    }

    private void OnVideoSample(uint durationRtpUnits, byte[] sample)
    {
        if (_disposed)
        {
            return;
        }

        uint timestamp;
        lock (_videoLock)
        {
            _videoTimestamp += durationRtpUnits;
            timestamp = _videoTimestamp;
        }
        _send(MediaFrame.ForVideo(sample, timestamp, _h264, durationRtpUnits));
    }
}
