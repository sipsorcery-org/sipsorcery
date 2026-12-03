//-----------------------------------------------------------------------------
// Filename: Fakes.cs
//
// Description: Scriptable stand-ins for a call's media stream and the agent's
// engines, so AgentSession can be driven end to end without models or a
// network.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

internal static class TestAudio
{
    /// <summary>One clock for every fake, so their timestamps compare.</summary>
    public static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static short[] Tone(int milliseconds, int rateHz, double frequencyHz = 440, double amplitude = 8000)
    {
        var pcm = new short[rateHz * milliseconds / 1000];
        for (int i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (short)(amplitude * Math.Sin(2 * Math.PI * frequencyHz * i / rateHz));
        }
        return pcm;
    }

    public static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.ElapsedMilliseconds > timeoutMs)
            {
                Assert.Fail($"Timed out waiting for {what}.");
            }
            await Task.Delay(5);
        }
    }
}

internal sealed class FakeMediaStream : IAgentMediaStream
{
    private readonly object _sync = new();
    private readonly List<(TimeSpan At, short[] Pcm)> _sent = new();

    public FakeMediaStream(int outputRateHz = 8000, AgentMediaCapabilities capabilities = AgentMediaCapabilities.AudioOnly)
    {
        OutputSampleRateHz = outputRateHz;
        Capabilities = capabilities;
    }

    public AgentMediaCapabilities Capabilities { get; }

    public int OutputSampleRateHz { get; }

    public event Action<AudioSegment>? OnAudioReceived;

    public event Action<char>? OnDtmfReceived;

    public event Action<string>? OnTextReceived;

    public IVideoSource? Video { get; private set; }

    public List<IVideoSource?> VideoChanges { get; } = new();

    public bool HasCallerSubscribers => OnAudioReceived != null || OnTextReceived != null || OnDtmfReceived != null;

    public List<(TimeSpan At, short[] Pcm)> Sent
    {
        get
        {
            lock (_sync)
            {
                return _sent.ToList();
            }
        }
    }

    public int SentSamples
    {
        get
        {
            lock (_sync)
            {
                return _sent.Sum(s => s.Pcm.Length);
            }
        }
    }

    public void SendAudio(AudioSegment segment)
    {
        Assert.Equal(OutputSampleRateHz, segment.SampleRateHz);
        lock (_sync)
        {
            _sent.Add((TestAudio.Clock.Elapsed, segment.Pcm16.ToArray()));
        }
    }

    public Task SendDtmfAsync(char tone, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SendTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public bool SetVideoSource(IVideoSource? source)
    {
        if (!Capabilities.HasFlag(AgentMediaCapabilities.Video))
        {
            return false;
        }
        Video = source;
        VideoChanges.Add(source);
        return true;
    }

    public void Receive(short[] pcm, int rateHz) => OnAudioReceived?.Invoke(new AudioSegment(pcm, rateHz));

    public void ReceiveText(string text) => OnTextReceived?.Invoke(text);

    public void PressKey(char tone) => OnDtmfReceived?.Invoke(tone);
}

internal sealed class FakeRecognizer : ISpeechRecognizer
{
    private int _samplesWritten;

    public event Action? OnSpeechStarted;

    public event Action<string>? OnPartialUtterance;

    public event Action<string>? OnUtterance;

    public bool Started { get; private set; }

    public bool Disposed { get; private set; }

    public int SamplesWritten => Volatile.Read(ref _samplesWritten);

    public bool HasSubscribers => OnSpeechStarted != null || OnUtterance != null;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        Started = true;
        return Task.CompletedTask;
    }

    public void WriteAudio(ReadOnlySpan<short> pcm16, int sampleRateHz) => Interlocked.Add(ref _samplesWritten, pcm16.Length);

    public void SpeechStarted() => OnSpeechStarted?.Invoke();

    public void Hear(string text)
    {
        OnPartialUtterance?.Invoke(text);
        OnUtterance?.Invoke(text);
    }

    public void Dispose() => Disposed = true;
}

/// <summary>Synthesises each text as a tone, <c>SentenceMs</c> long, in <c>Segments</c> pieces.</summary>
internal sealed class FakeSynthesizer : ISpeechSynthesizer
{
    public int RateHz { get; init; } = 16000;

    public int SentenceMs { get; init; } = 100;

    public int Segments { get; init; } = 2;

    public string? FailOn { get; init; }

    public ConcurrentQueue<string> Texts { get; } = new();

    public int SamplesPerText => RateHz * SentenceMs / 1000;

    public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Texts.Enqueue(text);
        if (FailOn != null && text.Contains(FailOn, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The synthesiser fell over.");
        }

        var pcm = TestAudio.Tone(SentenceMs, RateHz);
        int size = pcm.Length / Segments;
        for (int i = 0; i < Segments; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            int count = i == Segments - 1 ? pcm.Length - i * size : size;
            yield return new AudioSegment(new ReadOnlyMemory<short>(pcm, i * size, count), RateHz);
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>Takes the whole sentence stream over one session, as a websocket engine would.</summary>
internal sealed class FakeStreamingSynthesizer : IStreamingSpeechSynthesizer
{
    private readonly FakeSynthesizer _inner = new();

    public ConcurrentQueue<string> Texts => _inner.Texts;

    public int StreamsOpened { get; private set; }

    public IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text, CancellationToken cancellationToken = default) =>
        _inner.SynthesizeAsync(text, cancellationToken);

    public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(IAsyncEnumerable<string> textChunks, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        StreamsOpened++;
        await foreach (var chunk in textChunks.WithCancellation(cancellationToken))
        {
            await foreach (var segment in _inner.SynthesizeAsync(chunk, cancellationToken))
            {
                yield return segment;
            }
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// A chat client that plays back scripted replies, one per call, and records
/// what it was sent.
/// </summary>
internal sealed class FakeChatClient : IChatClient
{
    private readonly ConcurrentQueue<IReadOnlyList<ChatResponseUpdate>> _replies = new();
    private readonly object _sync = new();
    private readonly List<(List<ChatMessage> Messages, ChatOptions? Options)> _calls = new();

    /// <summary>Delay before each streamed update, to let tests act mid-reply.</summary>
    public TimeSpan UpdateDelay { get; set; } = TimeSpan.Zero;

    public List<(List<ChatMessage> Messages, ChatOptions? Options)> Calls
    {
        get
        {
            lock (_sync)
            {
                return _calls.ToList();
            }
        }
    }

    public void Reply(params string[] chunks) =>
        _replies.Enqueue(chunks.Select(c => new ChatResponseUpdate(ChatRole.Assistant, c)).ToList());

    public void ReplyWithToolCall(string callId, string name, IDictionary<string, object?> arguments, string? textFirst = null)
    {
        var updates = new List<ChatResponseUpdate>();
        if (textFirst != null)
        {
            updates.Add(new ChatResponseUpdate(ChatRole.Assistant, textFirst));
        }
        updates.Add(new ChatResponseUpdate(ChatRole.Assistant, new List<AIContent> { new FunctionCallContent(callId, name, arguments) }));
        _replies.Enqueue(updates);
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            _calls.Add((messages.ToList(), options));
        }

        if (!_replies.TryDequeue(out var reply))
        {
            reply = new[] { new ChatResponseUpdate(ChatRole.Assistant, "Okay.") };
        }

        foreach (var update in reply)
        {
            if (UpdateDelay > TimeSpan.Zero)
            {
                await Task.Delay(UpdateDelay, cancellationToken);
            }
            else
            {
                await Task.Yield();
            }
            cancellationToken.ThrowIfCancellationRequested();
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

internal sealed class FakeMouth : IAvatarMouth
{
    private readonly object _sync = new();
    private readonly List<string> _calls = new();
    private readonly List<(TimeSpan At, int Samples)> _pushes = new();

    public FakeMouth(bool pacesAudioInternally)
    {
        PacesAudioInternally = pacesAudioInternally;
    }

    public bool PacesAudioInternally { get; }

    public List<string> Calls
    {
        get
        {
            lock (_sync)
            {
                return _calls.ToList();
            }
        }
    }

    public List<(TimeSpan At, int Samples)> Pushes
    {
        get
        {
            lock (_sync)
            {
                return _pushes.ToList();
            }
        }
    }

    public void BeginSpeech() => Record("begin");

    public void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        lock (_sync)
        {
            _pushes.Add((TestAudio.Clock.Elapsed, pcm16.Length));
        }
    }

    public void EndSpeech() => Record("end");

    public void AbortSpeech() => Record("abort");

    private void Record(string call)
    {
        lock (_sync)
        {
            _calls.Add(call);
        }
    }
}

#pragma warning disable CS0067 // The fake renderer never raises its video events.
internal sealed class FakeAvatarRenderer : IAvatarRenderer
{
    private readonly FakeMouth _mouth = new(pacesAudioInternally: true);

    public event EncodedSampleDelegate? OnVideoSourceEncodedSample;

    public event RawVideoSampleDelegate? OnVideoSourceRawSample;

    public event RawVideoSampleFasterDelegate? OnVideoSourceRawSampleFaster;

    public event SourceErrorDelegate? OnVideoSourceError;

    public bool VideoStarted { get; private set; }

    public bool VideoClosed { get; private set; }

    public bool Disposed { get; private set; }

    public List<string> MouthCalls => _mouth.Calls;

    public bool PacesAudioInternally => true;

    public void BeginSpeech() => _mouth.BeginSpeech();

    public void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz) => _mouth.PushAudio(pcm16, sampleRateHz);

    public void EndSpeech() => _mouth.EndSpeech();

    public void AbortSpeech() => _mouth.AbortSpeech();

    public Task PauseVideo() => Task.CompletedTask;

    public Task ResumeVideo() => Task.CompletedTask;

    public Task StartVideo()
    {
        VideoStarted = true;
        return Task.CompletedTask;
    }

    public Task CloseVideo()
    {
        VideoClosed = true;
        return Task.CompletedTask;
    }

    public List<VideoFormat> GetVideoSourceFormats() => new();

    public VideoFormat? SelectedFormat { get; private set; }

    public void SetVideoSourceFormat(VideoFormat videoFormat) => SelectedFormat = videoFormat;

    public void RestrictFormats(Func<VideoFormat, bool> filter)
    {
    }

    public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat)
    {
    }

    public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage)
    {
    }

    public void ForceKeyFrame()
    {
    }

    public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;

    public bool IsVideoSourcePaused() => false;

    public void Dispose() => Disposed = true;
}
#pragma warning restore CS0067

/// <summary>A tool policy that records what it was asked and answers with a verdict function.</summary>
internal sealed class RecordingToolPolicy : IAgentToolPolicy
{
    private readonly Func<AgentToolCall, ToolCallVerdict> _decide;

    public RecordingToolPolicy(Func<AgentToolCall, ToolCallVerdict>? decide = null)
    {
        _decide = decide ?? (_ => ToolCallVerdict.Allow);
    }

    public ConcurrentQueue<AgentToolCall> Reviewed { get; } = new();

    public ValueTask<ToolCallVerdict> ReviewAsync(AgentToolCall call, CancellationToken cancellationToken = default)
    {
        Reviewed.Enqueue(call);
        return new ValueTask<ToolCallVerdict>(_decide(call));
    }
}

internal sealed class FakeSpeechToSpeechEngine : ISpeechToSpeechEngine
{
    private int _samplesWritten;
    private int _cancels;

    public int InputSampleRateHz { get; init; } = 24000;

    public int OutputRateHz { get; init; } = 24000;

    public event Action? OnSpeechStarted;

    public event Action<string>? OnUserTranscript;

    public event Action? OnResponseStarted;

    public event Action<AudioSegment>? OnAudio;

    public event Action<string>? OnAgentTranscript;

    public event Action? OnResponseDone;

    public event Action<FunctionCallContent>? OnToolCall;

    public string? Instructions { get; private set; }

    public IReadOnlyList<AITool>? Tools { get; private set; }

    public int SamplesWritten => Volatile.Read(ref _samplesWritten);

    public int Cancels => Volatile.Read(ref _cancels);

    public bool Disposed { get; private set; }

    public ConcurrentQueue<(string Text, ChatRole Role, bool Respond)> TextsSent { get; } = new();

    public ConcurrentQueue<FunctionResultContent> ToolResults { get; } = new();

    /// <summary>Runs when the session sends text, e.g. to answer a host line with a response.</summary>
    public Action<string, ChatRole>? OnTextSent { get; set; }

    public Task StartAsync(string instructions, IReadOnlyList<AITool> tools, CancellationToken cancellationToken = default)
    {
        Instructions = instructions;
        Tools = tools;
        return Task.CompletedTask;
    }

    public void WriteAudio(ReadOnlySpan<short> pcm16) => Interlocked.Add(ref _samplesWritten, pcm16.Length);

    public Task SendTextAsync(string text, ChatRole role, bool respond, CancellationToken cancellationToken = default)
    {
        TextsSent.Enqueue((text, role, respond));
        OnTextSent?.Invoke(text, role);
        return Task.CompletedTask;
    }

    public Task SendToolResultAsync(FunctionResultContent result, CancellationToken cancellationToken = default)
    {
        ToolResults.Enqueue(result);
        return Task.CompletedTask;
    }

    public void CancelResponse() => Interlocked.Increment(ref _cancels);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    public void SpeechStarted() => OnSpeechStarted?.Invoke();

    public void UserSaid(string text) => OnUserTranscript?.Invoke(text);

    public void ResponseStarted() => OnResponseStarted?.Invoke();

    public void Audio(int milliseconds) => OnAudio?.Invoke(new AudioSegment(TestAudio.Tone(milliseconds, OutputRateHz), OutputRateHz));

    public void AgentSaid(string text) => OnAgentTranscript?.Invoke(text);

    public void ResponseDone() => OnResponseDone?.Invoke();

    public void ToolCall(FunctionCallContent call) => OnToolCall?.Invoke(call);
}

/// <summary>An encoder that records its calls, optionally slowly, and whether it was disposed mid-encode.</summary>
internal sealed class FakeVideoEncoder : IVideoEncoder
{
    private int _encoding;
    private int _encodes;

    public TimeSpan EncodeTime { get; init; }

    public List<VideoFormat> SupportedFormats { get; } = new() { new VideoFormat(VideoCodecsEnum.VP8, 96) };

    public (int Width, int Height, VideoPixelFormatsEnum Format, VideoCodecsEnum Codec) LastCall { get; private set; }

    public bool Encoding => Volatile.Read(ref _encoding) == 1;

    public int Encodes => Volatile.Read(ref _encodes);

    public bool Disposed { get; private set; }

    public bool DisposedWhileEncoding { get; private set; }

    /// <summary>Raised after each encode, on the encoding thread.</summary>
    public event Action? Encoded;

    public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
    {
        Volatile.Write(ref _encoding, 1);
        try
        {
            if (Disposed)
            {
                throw new ObjectDisposedException(nameof(FakeVideoEncoder));
            }
            Interlocked.Increment(ref _encodes);
            LastCall = (width, height, pixelFormat, codec);
            if (EncodeTime > TimeSpan.Zero)
            {
                Thread.Sleep(EncodeTime);
            }
            return new byte[] { 1, 2, 3 };
        }
        finally
        {
            Volatile.Write(ref _encoding, 0);
            Encoded?.Invoke();
        }
    }

    public void Dispose()
    {
        DisposedWhileEncoding |= Encoding;
        Disposed = true;
    }

    public byte[] EncodeVideoFaster(RawImage rawImage, VideoCodecsEnum codec) => throw new NotSupportedException();

    public void ForceKeyFrame()
    {
    }

    public IEnumerable<VideoSample> DecodeVideo(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) =>
        throw new NotSupportedException();

    public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) =>
        throw new NotSupportedException();
}
