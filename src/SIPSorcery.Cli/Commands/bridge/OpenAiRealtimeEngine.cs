//-----------------------------------------------------------------------------
// Filename: OpenAiRealtimeEngine.cs
//
// Description: The OpenAI Realtime API over WebRTC as a RealtimeAgents
// ISpeechToSpeechEngine, for the "openai" endpoint's AgentSession. OpenAI does
// the listening, the thinking and the speaking; the session does the playout
// clock, barge-in, the transcript and the avatar.
//
// Caller audio arrives as 48 kHz PCM and is Opus-encoded in 20 ms frames onto the
// WebRTC audio track. The model's voice comes back as Opus RTP, paced in real time
// by OpenAI, and is decoded and raised on OnAudio.
//
// Over WebRTC the model's audio and the events about it travel separately (RTP and
// the data channel), so a reply is bracketed by the server's own
// output_audio_buffer.started and .stopped/.cleared events, which mark when it starts
// and stops sending audio. A few loud frames that beat the started event are held
// and played at its start. After CancelResponse (barge-in) the cancelled reply's
// audio still in flight is dropped until the server confirms the buffer is cleared.
//
// No tools: the CLI gives the agent none.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Dec 2026  Aaron Clauson   Created, from OpenAiAgentParticipant, for the move onto
//                              AgentSession.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Route;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.OpenAI.Realtime;
using SIPSorcery.OpenAI.Realtime.Models;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;
using RealtimeConversationItem = SIPSorcery.OpenAI.Realtime.Models.RealtimeConversationItem;

namespace SIPSorcery.Cli.Commands.Bridge;

public sealed class OpenAiRealtimeEngine : ISpeechToSpeechEngine
{
    /// <summary>Opus's native rate, both ways.</summary>
    public const int SAMPLE_RATE = 48000;

    private const int FRAME_SAMPLES = SAMPLE_RATE / 50;     // 20 ms.
    private const uint FRAME_RTP_UNITS = FRAME_SAMPLES;     // The Opus RTP clock is 48 kHz too (RFC 7587).
    private const int MAX_HELD_FRAMES = 10;                 // Audio held for a reply not yet announced: 200 ms.
    private const int HOLD_PEAK = 64;                       // Quieter frames than this aren't worth holding.
    private const string CANCEL_NOT_ACTIVE = "response_cancel_not_active";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);
    private static readonly AudioFormat Opus = AudioCommonlyUsedFormats.OpusWebRTC;

    private readonly WebRTCEndPoint _endpoint;
    private readonly RealtimeVoicesEnum _voice;
    private readonly ILogger _logger;
    private readonly AudioEncoder _encoder = new(includeOpus: true);
    private readonly AudioEncoder _decoder = new(includeOpus: true);
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly object _inputLock = new();
    private readonly short[] _inputFrame = new short[FRAME_SAMPLES];
    private int _inputCount;

    // The reply state. The model's audio and the events about it arrive on different threads; both
    // raise their events under this lock so a reply's start always comes before its audio.
    private readonly object _replyLock = new();
    private readonly Queue<short[]> _held = new();
    private bool _replying;
    private bool _draining;
    private volatile bool _disposed;

    /// <inheritdoc/>
    public int InputSampleRateHz => SAMPLE_RATE;

    /// <summary>How long the connection took to come up, once it has.</summary>
    public long? ConnectTimeMs { get; private set; }

    /// <summary>Completes when the connection to OpenAI fails or closes.</summary>
    public Task Closed => _closed.Task;

    /// <inheritdoc/>
    public event Action? OnSpeechStarted;

    /// <inheritdoc/>
    public event Action<string>? OnUserTranscript;

    /// <inheritdoc/>
    public event Action? OnResponseStarted;

    /// <inheritdoc/>
    public event Action<AudioSegment>? OnAudio;

    /// <inheritdoc/>
    public event Action<string>? OnAgentTranscript;

    /// <inheritdoc/>
    public event Action? OnResponseDone;

    /// <inheritdoc/>
    /// <remarks>Never raised: the CLI's agent has no tools.</remarks>
    public event Action<FunctionCallContent>? OnToolCall
    {
        add { }
        remove { }
    }

    public OpenAiRealtimeEngine(string apiKey, RealtimeVoicesEnum voice, ILoggerFactory loggerFactory)
    {
        _voice = voice;
        _logger = loggerFactory.CreateLogger<OpenAiRealtimeEngine>();
        _endpoint = new WebRTCEndPoint(apiKey, loggerFactory);
    }

    /// <inheritdoc/>
    /// <remarks>Connects, waits for the data channel, and sets the voice, the persona (blank for
    /// OpenAI's own) and the caller's transcription.</remarks>
    public async Task StartAsync(string instructions, IReadOnlyList<AITool> tools, CancellationToken cancellationToken = default)
    {
        if (tools.Count > 0)
        {
            throw new NotSupportedException("The OpenAI Realtime engine takes no tools.");
        }

        _endpoint.OnAudioFrameReceived += OnModelAudio;
        _endpoint.OnDataChannelMessage += OnDataChannelMessage;
        _endpoint.OnPeerConnectionConnected += OnConnected;
        _endpoint.OnPeerConnectionFailed += OnFailed;
        _endpoint.OnPeerConnectionClosed += OnClosed;

        var stopwatch = Stopwatch.StartNew();
        var connect = await _endpoint.StartConnect().ConfigureAwait(false);
        if (connect.IsLeft)
        {
            throw new EdgeException($"Could not connect to the OpenAI Realtime API: {connect.LeftAsEnumerable().First().Message}");
        }

        try
        {
            await _connected.Task.WaitAsync(ConnectTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new EdgeException($"The OpenAI Realtime connection didn't come up within {ConnectTimeout.TotalSeconds:0} seconds.");
        }

        ConnectTimeMs = stopwatch.ElapsedMilliseconds;
        _logger.LogDebug("OpenAI Realtime connected in {Ms}ms.", ConnectTimeMs);

        // Server-side voice detection is on by default, so the model replies on its own to each
        // utterance. Whisper transcribes the caller, for the transcript.
        var update = _endpoint.DataChannelMessenger.SendSessionUpdate(_voice,
            string.IsNullOrWhiteSpace(instructions) ? null : instructions, transcriptionModel: TranscriptionModelEnum.Whisper1);
        if (update.IsLeft)
        {
            throw new EdgeException($"The OpenAI session update failed: {update.LeftAsEnumerable().First().Message}");
        }
    }

    /// <inheritdoc/>
    public void WriteAudio(ReadOnlySpan<short> pcm16)
    {
        if (_disposed || !_connected.Task.IsCompletedSuccessfully)
        {
            return;
        }

        lock (_inputLock)
        {
            while (!pcm16.IsEmpty)
            {
                int take = Math.Min(pcm16.Length, FRAME_SAMPLES - _inputCount);
                pcm16[..take].CopyTo(_inputFrame.AsSpan(_inputCount));
                _inputCount += take;
                pcm16 = pcm16[take..];

                if (_inputCount == FRAME_SAMPLES)
                {
                    _inputCount = 0;
                    _endpoint.SendAudio(FRAME_RTP_UNITS, _encoder.EncodeAudio(_inputFrame, Opus));
                }
            }
        }
    }

    /// <inheritdoc/>
    public Task SendTextAsync(string text, ChatRole role, bool respond, CancellationToken cancellationToken = default)
    {
        bool assistant = role == ChatRole.Assistant;
        _endpoint.SendDataChannelMessage(new RealtimeClientEventConversationItemCreate
        {
            EventID = Guid.NewGuid().ToString(),
            Item = new RealtimeConversationItem
            {
                Type = RealtimeConversationItemTypeEnum.message,
                Role = role == ChatRole.User ? RealtimeConversationRoleEnum.user
                    : assistant ? RealtimeConversationRoleEnum.assistant
                    : RealtimeConversationRoleEnum.system,
                Content = new List<RealtimeConversationContent>
                {
                    new()
                    {
                        Type = assistant ? RealtimeConversationContentTypeEnum.text : RealtimeConversationContentTypeEnum.input_text,
                        Text = text,
                    },
                },
            },
        });

        if (respond)
        {
            _endpoint.SendDataChannelMessage(new RealtimeClientEventResponseCreate { EventID = Guid.NewGuid().ToString() });
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SendToolResultAsync(FunctionResultContent result, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The OpenAI Realtime engine takes no tools.");

    /// <inheritdoc/>
    public void CancelResponse()
    {
        lock (_replyLock)
        {
            // The cancelled reply's audio still on its way is dropped until the server says it's cleared.
            _draining = _replying;
            _replying = false;
            _held.Clear();
        }

        if (_disposed || !_connected.Task.IsCompletedSuccessfully)
        {
            return;
        }

        _endpoint.SendDataChannelMessage(new RealtimeClientEventResponseCancel { EventID = Guid.NewGuid().ToString() });
        _endpoint.SendDataChannelMessage(new RealtimeClientEventOutputAudioBufferClear { EventID = Guid.NewGuid().ToString() });
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }
        _disposed = true;

        _endpoint.OnAudioFrameReceived -= OnModelAudio;
        _endpoint.OnDataChannelMessage -= OnDataChannelMessage;
        _endpoint.OnPeerConnectionConnected -= OnConnected;
        _endpoint.OnPeerConnectionFailed -= OnFailed;
        _endpoint.OnPeerConnectionClosed -= OnClosed;

        try { _endpoint.Close(); } catch { /* best effort */ }
        _closed.TrySetResult();

        lock (_inputLock)
        {
            _encoder.Dispose();
        }
        lock (_replyLock)
        {
            _decoder.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    private void OnConnected() => _connected.TrySetResult();

    private void OnFailed()
    {
        _connected.TrySetException(new EdgeException("The OpenAI Realtime connection failed."));
        _closed.TrySetResult();
    }

    private void OnClosed()
    {
        _connected.TrySetException(new EdgeException("The OpenAI Realtime connection closed."));
        _closed.TrySetResult();
    }

    /// <summary>An event from OpenAI on the data channel. Internal for the tests.</summary>
    internal void OnDataChannelMessage(RTCDataChannel dc, RealtimeEventBase message)
    {
        switch (message)
        {
            case RealtimeServerEventInputAudioBufferSpeechStarted:
                OnSpeechStarted?.Invoke();
                break;

            case RealtimeServerEventConversationItemInputAudioTranscriptionCompleted you
                when !string.IsNullOrWhiteSpace(you.Transcript):
                OnUserTranscript?.Invoke(you.Transcript.Trim());
                break;

            case RealtimeServerEventResponseAudioTranscriptDone ai
                when !string.IsNullOrWhiteSpace(ai.Transcript):
                OnAgentTranscript?.Invoke(ai.Transcript!.Trim());
                break;

            case RealtimeServerEventOutputAudioBufferStarted:
                StartReply();
                break;

            case RealtimeServerEventOutputAudioBufferStopped:
            case RealtimeServerEventOutputAudioBufferCleared:
                EndReply();
                break;

            case RealtimeServerEventError error:
                if (error.Error.Code == CANCEL_NOT_ACTIVE)
                {
                    _logger.LogDebug("OpenAI: {Message}", error.Error.Message);
                }
                else
                {
                    _logger.LogWarning("OpenAI Realtime error: {Message}", error.Error.Message);
                }
                break;
        }
    }

    /// <summary>The server has started sending a reply: announce it, then play what came ahead of the event.</summary>
    private void StartReply()
    {
        lock (_replyLock)
        {
            if (_disposed)
            {
                return;
            }

            _draining = false;
            _replying = true;
            OnResponseStarted?.Invoke();
            while (_held.TryDequeue(out var held))
            {
                OnAudio?.Invoke(new AudioSegment(held, SAMPLE_RATE));
            }
        }
    }

    /// <summary>The server has stopped sending the reply (it's finished, or cleared by a barge-in).</summary>
    private void EndReply()
    {
        lock (_replyLock)
        {
            _replying = false;
            _draining = false;
            _held.Clear();
            OnResponseDone?.Invoke();
        }
    }

    /// <summary>The model's voice: one 20 ms Opus frame. Internal for the tests.</summary>
    internal void OnModelAudio(EncodedAudioFrame frame)
    {
        if (frame.EncodedAudio == null || frame.EncodedAudio.Length == 0)
        {
            return;
        }

        lock (_replyLock)
        {
            if (_disposed || _draining)
            {
                return;
            }

            short[] pcm;
            try
            {
                pcm = _decoder.DecodeAudio(frame.EncodedAudio, Opus);
            }
            catch (Exception excp)
            {
                _logger.LogDebug("OpenAI voice decode failed: {Error}", excp.Message);
                return;
            }

            if (pcm.Length == 0)
            {
                return;
            }

            if (_replying)
            {
                OnAudio?.Invoke(new AudioSegment(pcm, SAMPLE_RATE));
            }
            else if (Peak(pcm) >= HOLD_PEAK)
            {
                // Ahead of the reply's started event: hold it for the reply's start.
                if (_held.Count == MAX_HELD_FRAMES)
                {
                    _held.Dequeue();
                }
                _held.Enqueue(pcm);
            }
        }
    }

    private static int Peak(short[] pcm)
    {
        int peak = 0;
        foreach (short s in pcm)
        {
            peak = Math.Max(peak, Math.Abs((int)s));
        }
        return peak;
    }
}
