//-----------------------------------------------------------------------------
// Filename: PluginCallMediaStream.cs
//
// Description: An IAgentMediaStream over a softphone plugin's call: the pipe's
// PCM both ways, and the avatar's encoded video out. The softphone decodes and
// encodes the call's audio, so the agent hears and speaks at the call's own
// rate; it packetises the plugin's video as it is, so the avatar's encoder
// must be the codec the call agreed.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 19 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using SIPSorcery.RealtimeAgents;
using SIPSorcery.Softphone.Plugins;
using SIPSorceryMedia.Abstractions;

namespace AgentAvatar;

/// <summary>
/// One plugin call's media as an agent sees it: the caller's audio in, the agent's speech out
/// (paced by the session, 20 ms at a time), and, when the call has video, the avatar's frames.
/// </summary>
public sealed class PluginCallMediaStream : IAgentMediaStream, IDisposable
{
    private readonly PluginCall _call;
    private readonly VideoCodecsEnum? _videoCodec;
    private readonly object _videoLock = new();
    private IVideoSource? _videoSource;
    private uint _videoTimestamp;
    private long _framesSent;
    private bool _disposed;

    public PluginCallMediaStream(PluginCall call)
    {
        _call = call;
        _videoCodec = call.VideoCodec switch
        {
            PluginProtocol.VideoCodecs.VP8 => VideoCodecsEnum.VP8,
            PluginProtocol.VideoCodecs.VP9 => VideoCodecsEnum.VP9,
            PluginProtocol.VideoCodecs.H264 => VideoCodecsEnum.H264,
            _ => null,
        };
        _call.AudioReceived += OnCallAudio;
        _call.KeyframeRequested += OnKeyframeRequested;
    }

    /// <summary>The call's video codec, or null when it has none: then the agent has no face on it.</summary>
    public VideoCodecsEnum? VideoCodec => _videoCodec;

    /// <summary>The avatar's frames the softphone has taken.</summary>
    public long FramesSent => Interlocked.Read(ref _framesSent);

    /// <inheritdoc />
    /// <remarks>
    /// No DTMF: the softphone passes the caller's key presses on, but a plugin can't send any.
    /// No text either.
    /// </remarks>
    public AgentMediaCapabilities Capabilities => _videoCodec != null ? AgentMediaCapabilities.Video : AgentMediaCapabilities.AudioOnly;

    /// <inheritdoc />
    public int OutputSampleRateHz => _call.SampleRate;

    /// <inheritdoc />
    public event Action<AudioSegment>? OnAudioReceived;

    /// <inheritdoc />
    /// <remarks>Never raised: see <see cref="Capabilities"/>.</remarks>
    public event Action<char>? OnDtmfReceived
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    /// <remarks>Never raised: a plugin call carries no text.</remarks>
    public event Action<string>? OnTextReceived
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public void SendAudio(AudioSegment segment)
    {
        // The session resamples to OutputSampleRateHz; anything else is a bug upstream, and the
        // softphone would play it at the wrong speed.
        if (_disposed || segment.SampleRateHz != _call.SampleRate) return;
        _call.SendAudio(segment.Pcm16.Span);
    }

    /// <inheritdoc />
    public Task SendDtmfAsync(char tone, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("A softphone plugin can't send DTMF.");

    /// <inheritdoc />
    public Task SendTextAsync(string text, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("A softphone plugin call carries no text.");

    /// <inheritdoc />
    public bool SetVideoSource(IVideoSource? source)
    {
        if (_videoCodec is not { } codec) return false;
        lock (_videoLock)
        {
            if (_videoSource != null) _videoSource.OnVideoSourceEncodedSample -= OnEncodedFrame;
            _videoSource = null;
            if (source == null || _disposed) return true;

            // The avatar's encoder must make what the call agreed: the softphone sends the frames on as they are.
            var format = source.GetVideoSourceFormats().FirstOrDefault(f => f.Codec == codec);
            if (format.Codec != codec)
            {
                throw new InvalidOperationException($"The avatar's encoder can't make {codec}, the call's video codec.");
            }
            source.SetVideoSourceFormat(format);
            source.OnVideoSourceEncodedSample += OnEncodedFrame;
            _videoSource = source;
        }
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        _call.AudioReceived -= OnCallAudio;
        _call.KeyframeRequested -= OnKeyframeRequested;
        SetVideoSource(null);
    }

    private void OnCallAudio(short[] pcm, int rate)
    {
        if (!_disposed && pcm.Length > 0) OnAudioReceived?.Invoke(new AudioSegment(pcm, rate));
    }

    /// <summary>
    /// One frame from the avatar's encoder. <paramref name="duration"/> is the time since the last
    /// frame on the 90 kHz clock (the renderer measures it, so a skipped tick shows), which moves
    /// the frame's timestamp on.
    /// </summary>
    private void OnEncodedFrame(uint duration, byte[] frame)
    {
        IVideoSource? source;
        uint timestamp;
        lock (_videoLock)
        {
            source = _videoSource;
            timestamp = _videoTimestamp += duration;
        }
        if (_call.SendVideo(frame, timestamp)) Interlocked.Increment(ref _framesSent);
        else source?.ForceKeyFrame();   // not sent (the softphone's behind): the next must be a keyframe
    }

    /// <summary>The caller's phone lost some of the avatar's video, or is just starting on it.</summary>
    private void OnKeyframeRequested()
    {
        IVideoSource? source;
        lock (_videoLock) source = _videoSource;
        source?.ForceKeyFrame();
    }
}
