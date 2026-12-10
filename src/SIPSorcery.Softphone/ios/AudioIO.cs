using System.Diagnostics;
using AVFoundation;
using CoreFoundation;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The microphone and the speaker for a call: an <see cref="AVAudioEngine"/> with voice
/// processing on (Apple's echo cancellation, noise suppression and gain control), started once
/// the call's audio session is active (CallKit activates it) and stopped when the call ends.
/// </summary>
/// <remarks>
/// <para>Capture: an <see cref="AVAudioSinkNode"/> on the input node takes the microphone at the
/// hardware's rate (48 kHz on most iPhones) on the audio I/O thread and copies it into a ring.
/// A send thread drains the ring, resamples to the codec's rate and hands it to
/// <see cref="SipCall.PushMicrophone"/>, which encodes and sends 20 ms packets. Nothing slow
/// (resampling, encoding, sockets, SRTP) runs on the I/O thread. If the sink node gives nothing,
/// a tap on the input node takes over.</para>
/// <para>Playout: an <see cref="AVAudioSourceNode"/> at 16 kHz mono into the main mixer (which
/// converts to the hardware's rate). Its render callback, on the I/O thread, reads the call's
/// jitter buffer 10 ms at a time and resamples from the codec's rate to 16 kHz (nothing to do
/// for G.722). The hardware's clock paces the reads; the jitter buffer absorbs the far end's
/// clock drifting from it.</para>
/// <para>Everything is logged: the session, the route and the formats at the start, and every
/// 5 s the levels both ways and how regularly the I/O callbacks come.</para>
/// </remarks>
public sealed unsafe class AudioIO
{
    /// <summary>The rate the speaker side is rendered at; the main mixer converts it to the hardware's.</summary>
    private const int PlayRate = 16000;
    private const int RingSize = 1 << 16;          // 1.4 s at 48 kHz.
    private const int RingMask = RingSize - 1;
    private const double IoBufferSeconds = 0.02;   // Asked for; iOS picks what it can.

    private AVAudioEngine? _engine;
    private AVAudioSourceNode? _source;
    private AVAudioSinkNode? _sink;
    private AVAudioFormat? _micFormat;
    private bool _tapInstalled;
    private NSObject? _configObserver;
    private NSTimer? _sinkWatchdog;
    private readonly AVAudioSourceNodeRenderHandlerRaw _render;
    private readonly AVAudioSinkNodeReceiverHandlerRaw _capture;
    private readonly List<long> _restarts = [];

    // The microphone, from the I/O thread to the send thread.
    private readonly float[] _ring = new float[RingSize];
    private long _ringWrite, _ringRead;
    private volatile int _micRate;                  // 0: no microphone.
    private bool _micAllowed;
    private int _micStride = 1;
    private readonly AutoResetEvent _micReady = new(false);
    private Thread? _sendThread;
    private volatile bool _stopSending;

    // The speaker side's reading of the jitter buffer: made by the send thread, used by the render callback.
    private volatile PlayPath? _play;
    private volatile SipCall? _call;

    // Counters written on the I/O thread, read for the log on the send thread.
    private long _micCallbacks, _micFrames, _micLast, _micGapMax, _overflows;
    private long _spkCallbacks, _spkFrames, _spkLast, _spkGapMax;
    private double _spkSquares;
    private long _spkSamples;
    private float _spkPeak;

    /// <summary>The call whose audio this is. Set before <see cref="Start"/>; null when there's none.</summary>
    public SipCall? Call
    {
        get => _call;
        set => _call = value;
    }

    /// <summary>Sends a beep (440 Hz, a fifth of a second each second) in place of the microphone.</summary>
    public bool SendTone { get; set; }

    public bool Running => _engine != null;

    /// <summary>True once the engine runs with a microphone (permission given and a usable format).</summary>
    public bool HasMicrophone => _engine != null && _micRate > 0;

    /// <summary>True when the audio's going to the loudspeaker (not the earpiece or a headset).</summary>
    public bool SpeakerOn { get; private set; }

    /// <summary>The audio route changed (a headset, the speaker). Raised on any thread.</summary>
    public event Action? RouteChanged;

    public AudioIO()
    {
        _render = Render;
        _capture = Capture;

        AVAudioSession.Notifications.ObserveRouteChange((_, e) =>
        {
            UpdateSpeaker();
            AppLog.Write($"audio: route changed ({e.Reason}): {Route()}");
            RouteChanged?.Invoke();
        });
        AVAudioSession.Notifications.ObserveInterruption((_, e) =>
            AppLog.Write($"audio: interruption {e.InterruptionType.ToString().ToLowerInvariant()}" +
                (e.InterruptionType == AVAudioSessionInterruptionType.Began ? $" ({e.Reason})" : $", options {e.Option}")));
        AVAudioSession.Notifications.ObserveMediaServicesWereReset((_, _) =>
        {
            AppLog.Write("audio: the media services were reset");
            DispatchQueue.MainQueue.DispatchAsync(() =>
            {
                if (_engine != null) Restart("media services reset");
            });
        });
        AVAudioSession.Notifications.ObserveMediaServicesWereLost((_, _) => AppLog.Write("audio: the media services were lost"));
    }

    /// <summary>
    /// The audio session for a call: play and record, voice chat (which the voice processing
    /// expects), Bluetooth headsets allowed. CallKit activates it; this only sets it up.
    /// </summary>
    public static void ConfigureSession()
    {
        var session = AVAudioSession.SharedInstance();
        var error = session.SetCategory(AVAudioSessionCategory.PlayAndRecord, AVAudioSessionMode.VoiceChat, AVAudioSessionCategoryOptions.AllowBluetooth);
        if (error != null) AppLog.Write($"audio: couldn't set the session's category: {error.LocalizedDescription}");
        if (!session.SetPreferredIOBufferDuration(IoBufferSeconds, out var bufferError))
            AppLog.Write($"audio: couldn't ask for {IoBufferSeconds * 1000:0} ms buffers: {bufferError?.LocalizedDescription}");
    }

    /// <summary>
    /// Starts the engine. Call on the main thread once the session is active. False if it couldn't.
    /// </summary>
    /// <param name="microphone">False when the app may not use the microphone: the speaker only.</param>
    public bool Start(bool microphone = true)
    {
        if (_engine != null) return true;
        _micAllowed = microphone;
        var session = AVAudioSession.SharedInstance();
        UpdateSpeaker();
        AppLog.Write($"audio: session {session.SampleRate:0} Hz, {session.IOBufferDuration * 1000:0.0} ms buffers, " +
            $"latency in {session.InputLatency * 1000:0} ms out {session.OutputLatency * 1000:0} ms, " +
            $"{(session.InputAvailable ? "input available" : "no input")}; {Route()}");

        AVAudioEngine? engine = null;
        try
        {
            engine = new AVAudioEngine();
            var input = engine.InputNode;
            // Before any connection: it changes the input and output nodes' formats.
            if (!input.SetVoiceProcessingEnabled(true, out var vpError))
                AppLog.Write($"audio: couldn't turn voice processing on: {vpError?.LocalizedDescription}");

            // The speaker side.
            var playFormat = new AVAudioFormat(AVAudioCommonFormat.PCMFloat32, PlayRate, 1, false);
            _source = new AVAudioSourceNode(playFormat, _render);
            engine.AttachNode(_source);
            Connect(engine, _source, engine.MainMixerNode, playFormat);

            // The microphone.
            var mic = input.GetBusOutputFormat(0);
            _micFormat = mic;
            bool micUsable = microphone && mic.SampleRate >= 8000 && mic.ChannelCount > 0 && mic.CommonFormat == AVAudioCommonFormat.PCMFloat32;
            AppLog.Write($"audio: voice processing {(input.VoiceProcessingEnabled ? "on" : "off")}; microphone {Describe(mic)}" +
                $"{(micUsable ? "" : microphone ? " (not usable: no microphone this call)" : " (not allowed: no microphone this call)")}; " +
                $"speaker side {PlayRate} Hz into the mixer, " +
                $"out {Describe(engine.OutputNode.GetBusOutputFormat(0))}");
            _ringRead = _ringWrite = 0;
            if (micUsable)
            {
                _micStride = mic.Interleaved ? (int)mic.ChannelCount : 1;
                _micRate = (int)mic.SampleRate;
                _sink = new AVAudioSinkNode(_capture);
                engine.AttachNode(_sink);
                Connect(engine, input, _sink, mic);
            }
            else _micRate = 0;

            engine.Prepare();
            if (!engine.StartAndReturnError(out var startError))
            {
                AppLog.Write($"audio: the engine didn't start: {startError?.LocalizedDescription} ({startError?.Domain} {startError?.Code})");
                Teardown(engine);
                return false;
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"audio: couldn't set the engine up: {ex.GetType().Name}: {ex.Message}");
            if (engine != null) Teardown(engine);
            return false;
        }

        _engine = engine;
        _configObserver = AVAudioEngine.Notifications.ObserveConfigurationChange(engine, (_, _) =>
            DispatchQueue.MainQueue.DispatchAsync(() =>
            {
                if (_engine == engine) Restart("the engine's configuration changed");
            }));
        ResetCounters();
        _stopSending = false;
        _sendThread = new Thread(SendLoop) { IsBackground = true, Name = "audio send", Priority = ThreadPriority.AboveNormal };
        _sendThread.Start();
        AppLog.Write("audio: running");

        // Some setups never call a sink node on the input; a tap does the same job, later.
        if (_sink != null)
            _sinkWatchdog = NSTimer.CreateScheduledTimer(1.5, _ =>
            {
                if (_engine == engine && _sink != null && Interlocked.Read(ref _micCallbacks) == 0) UseTap(engine);
            });
        return true;
    }

    /// <summary>Stops the engine. Safe to call when it isn't running.</summary>
    public void Stop()
    {
        if (_engine is not { } engine) return;
        _engine = null;
        _sinkWatchdog?.Invalidate();
        _sinkWatchdog = null;
        _configObserver?.Dispose();
        _configObserver = null;
        _stopSending = true;
        _micReady.Set();
        _sendThread?.Join(500);
        _sendThread = null;
        Teardown(engine);
        _play = null;
        AppLog.Write("audio: stopped");
    }

    private void Teardown(AVAudioEngine engine)
    {
        try
        {
            engine.Stop();
            if (_tapInstalled) engine.InputNode.RemoveTapOnBus(0);
            if (_sink != null) engine.DetachNode(_sink);
            if (_source != null) engine.DetachNode(_source);
            engine.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Write($"audio: stopping: {ex.GetType().Name}: {ex.Message}");
        }
        _tapInstalled = false;
        _sink = null;
        _source = null;
        _micRate = 0;
    }

    // A route change or a reset rebuilt the I/O: start again from scratch, but not endlessly.
    private void Restart(string why)
    {
        long now = Environment.TickCount64;
        _restarts.RemoveAll(t => now - t > 10_000);
        if (_restarts.Count >= 5)
        {
            AppLog.Write($"audio: {why}, the fifth time in 10 s; leaving it stopped");
            Stop();
            return;
        }
        _restarts.Add(now);
        AppLog.Write($"audio: {why}; starting again");
        bool microphone = _micAllowed;
        Stop();
        Start(microphone);
    }

    // The sink node gave nothing: take the microphone with a tap instead (larger buffers, so
    // more delay, but it works wherever the input does).
    private void UseTap(AVAudioEngine engine)
    {
        AppLog.Write($"audio: the microphone's sink node gave nothing in 1.5 s (the speaker side had {Interlocked.Read(ref _spkCallbacks)} callbacks); trying a tap");
        try
        {
            engine.Stop();
            if (_sink != null) engine.DetachNode(_sink);
            _sink = null;
            var input = engine.InputNode;
            var mic = _micFormat!;
            AVAudioNodeTapBlock tap = (buffer, _) =>
            {
                var channels = buffer.FloatChannelData;
                if (channels == IntPtr.Zero) return;
                var data = *(float**)channels;
                Store(data, (int)buffer.FrameLength, buffer.Stride == 0 ? 1 : (int)buffer.Stride);
            };
            uint frames = (uint)(mic.SampleRate * IoBufferSeconds);
            if (OperatingSystem.IsIOSVersionAtLeast(27))
            {
                if (!input.InstallTapOnBus(0, frames, mic, out var tapError, tap))
                    throw new InvalidOperationException(tapError?.LocalizedDescription ?? "no reason given");
            }
            else
            {
#pragma warning disable CA1422 // Before iOS 27 there's only this one, which throws an Objective-C exception.
                input.InstallTapOnBus(0, frames, mic, tap);
#pragma warning restore CA1422
            }
            _tapInstalled = true;
            engine.Prepare();
            if (!engine.StartAndReturnError(out var error))
                AppLog.Write($"audio: the engine didn't start again with the tap: {error?.LocalizedDescription}");
        }
        catch (Exception ex)
        {
            AppLog.Write($"audio: the tap failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // The I/O thread: the microphone's samples into the ring.
    private int Capture(IntPtr timestamp, uint frameCount, IntPtr inputData)
    {
        var list = (byte*)inputData;
        if (list == null || *(uint*)list < 1) return 0;
        // AudioBufferList: mNumberBuffers, then AudioBuffers of 16 bytes from offset 8
        // (mNumberChannels, mDataByteSize, mData).
        int bytes = *(int*)(list + 12);
        var data = *(float**)(list + 16);
        int stride = _micStride;
        Store(data, Math.Min((int)frameCount, bytes / (sizeof(float) * stride)), stride);
        return 0;
    }

    private void Store(float* data, int frames, int stride)
    {
        long now = Stopwatch.GetTimestamp();
        if (_micLast != 0 && now - _micLast > _micGapMax) _micGapMax = now - _micLast;
        _micLast = now;
        _micCallbacks++;
        _micFrames += frames;
        if (data == null || frames <= 0) return;

        long w = _ringWrite;
        if (w + frames - Volatile.Read(ref _ringRead) > RingSize)
        {
            _overflows++;   // The send thread's fallen behind: drop this lot.
            return;
        }
        for (int i = 0; i < frames; i++) _ring[(w + i) & RingMask] = data[i * stride];
        Volatile.Write(ref _ringWrite, w + frames);
        _micReady.Set();
    }

    // The I/O thread: 16 kHz for the speaker, from the jitter buffer.
    private int Render(IntPtr isSilence, IntPtr timestamp, uint frameCount, IntPtr outputData)
    {
        long now = Stopwatch.GetTimestamp();
        if (_spkLast != 0 && now - _spkLast > _spkGapMax) _spkGapMax = now - _spkLast;
        _spkLast = now;
        _spkCallbacks++;
        _spkFrames += frameCount;

        var list = (byte*)outputData;
        if (list == null) return 0;
        uint buffers = *(uint*)list;
        for (uint b = 0; b < buffers; b++)
        {
            var buffer = list + 8 + b * 16;
            var data = *(float**)(buffer + 8);
            int n = Math.Min((int)frameCount, *(int*)(buffer + 4) / sizeof(float));
            if (data == null || n <= 0) continue;
            var output = new Span<float>(data, n);
            if (b > 0)
            {
                // A mono format has one buffer; if there's another, the same again.
                new Span<float>(*(float**)(list + 8 + 8), n).CopyTo(output);
                continue;
            }
            var play = _play;
            if (play == null)
            {
                output.Clear();
                if (isSilence != IntPtr.Zero) *(byte*)isSilence = 1;
                continue;
            }
            play.Fill(output);
            double squares = 0;
            float peak = _spkPeak;
            foreach (var s in output)
            {
                squares += s * s;
                float a = Math.Abs(s);
                if (a > peak) peak = a;
            }
            _spkPeak = peak;
            _spkSquares += squares;
            _spkSamples += n;
        }
        return 0;
    }

    // The send thread: the microphone out to the call, and the speaker side set up for it.
    private void SendLoop()
    {
        var hw = new float[4096];
        float[] codec = [];
        Resampler? down = null;
        double tonePhase = 0;
        long toneSample = 0;
        double micSquares = 0;
        long micSamples = 0;
        float micPeak = 0;
        long lastLog = Stopwatch.GetTimestamp();

        while (!_stopSending)
        {
            _micReady.WaitOne(100);
            var call = _call;
            int codecRate = call is { State: CallState.Connected } ? call.CodecRate : 0;

            // The speaker side follows the call's jitter buffer.
            var playout = call?.Playout;
            var play = _play;
            if (playout == null) _play = null;
            else if (play == null || play.Playout != playout)
            {
                _play = new PlayPath(playout, PlayRate);
                AppLog.Detail($"audio: playing {playout.SampleRate} Hz audio at {PlayRate} Hz");
            }

            while (true)
            {
                long r = _ringRead;
                int n = (int)Math.Min(Volatile.Read(ref _ringWrite) - r, hw.Length);
                if (n <= 0) break;
                for (int i = 0; i < n; i++) hw[i] = _ring[(r + i) & RingMask];
                Volatile.Write(ref _ringRead, r + n);

                int micRate = _micRate;
                if (codecRate == 0 || micRate == 0) continue;
                if (down == null || down.InRate != micRate || down.OutRate != codecRate)
                {
                    down = new Resampler(micRate, codecRate);
                    codec = new float[down.MaxOutput(hw.Length)];
                    AppLog.Detail($"audio: microphone {micRate} Hz to {codecRate} Hz");
                }
                int m = down.Process(hw.AsSpan(0, n), codec);
                for (int i = 0; i < m; i++)
                {
                    float s = codec[i];
                    micSquares += s * s;
                    if (Math.Abs(s) > micPeak) micPeak = Math.Abs(s);
                }
                micSamples += m;
                if (SendTone)
                {
                    for (int i = 0; i < m; i++)
                    {
                        bool on = toneSample++ % codecRate < codecRate / 5;
                        codec[i] = on ? 0.25f * (float)Math.Sin(tonePhase) : 0f;
                        tonePhase += 2 * Math.PI * 440 / codecRate;
                    }
                    tonePhase %= 2 * Math.PI;
                }
                call!.PushMicrophone(codec.AsSpan(0, m));
            }

            if (Stopwatch.GetElapsedTime(lastLog).TotalSeconds >= 5)
            {
                lastLog = Stopwatch.GetTimestamp();
                LogLevels(final: false, micSquares, micSamples, micPeak);
                micSquares = 0;
                micSamples = 0;
                micPeak = 0;
            }
        }
        LogLevels(final: true, micSquares, micSamples, micPeak);
    }

    private long _loggedAt, _loggedMicCallbacks, _loggedMicFrames, _loggedSpkCallbacks, _loggedSpkFrames, _loggedSpkSamples;
    private double _loggedSpkSquares;

    private void ResetCounters()
    {
        _micCallbacks = _micFrames = _micLast = _micGapMax = _overflows = 0;
        _spkCallbacks = _spkFrames = _spkLast = _spkGapMax = 0;
        _spkSquares = 0;
        _spkSamples = 0;
        _spkPeak = 0;
        _loggedAt = Stopwatch.GetTimestamp();
        _loggedMicCallbacks = _loggedMicFrames = _loggedSpkCallbacks = _loggedSpkFrames = _loggedSpkSamples = 0;
        _loggedSpkSquares = 0;
    }

    // Every 5 s: how loud each way, and how regularly the I/O thread called.
    private void LogLevels(bool final, double micSquares = 0, long micSamples = 0, float micPeak = 0)
    {
        double seconds = Stopwatch.GetElapsedTime(_loggedAt).TotalSeconds;
        if (seconds <= 0.5) return;
        _loggedAt = Stopwatch.GetTimestamp();
        long micCallbacks = _micCallbacks - _loggedMicCallbacks, micFrames = _micFrames - _loggedMicFrames;
        long spkCallbacks = _spkCallbacks - _loggedSpkCallbacks, spkFrames = _spkFrames - _loggedSpkFrames;
        long spkSamples = _spkSamples - _loggedSpkSamples;
        double spkSquares = _spkSquares - _loggedSpkSquares;
        _loggedMicCallbacks = _micCallbacks;
        _loggedMicFrames = _micFrames;
        _loggedSpkCallbacks = _spkCallbacks;
        _loggedSpkFrames = _spkFrames;
        _loggedSpkSamples = _spkSamples;
        _loggedSpkSquares = _spkSquares;
        float spkPeak = Interlocked.Exchange(ref _spkPeak, 0);
        double micGap = Interlocked.Exchange(ref _micGapMax, 0) * 1000.0 / Stopwatch.Frequency;
        double spkGap = Interlocked.Exchange(ref _spkGapMax, 0) * 1000.0 / Stopwatch.Frequency;

        string mic = _micRate == 0 ? "no microphone"
            : $"mic {(micSamples > 0 ? Level(micSquares / micSamples, micPeak) : "not sent")}{(SendTone ? " (the test tone goes in its place)" : "")}, " +
              $"{micCallbacks / seconds:0}/s of {(micCallbacks > 0 ? micFrames / micCallbacks : 0)} frames, longest gap {micGap:0} ms";
        string speaker = $"speaker {(spkSamples > 0 ? Level(spkSquares / spkSamples, spkPeak) : "silent (no call audio yet)")}, " +
            $"{spkCallbacks / seconds:0}/s of {(spkCallbacks > 0 ? spkFrames / spkCallbacks : 0)} frames, longest gap {spkGap:0} ms";
        long overflows = Interlocked.Exchange(ref _overflows, 0);
        AppLog.Write($"audio{(final ? " (last)" : "")}: {mic}; {speaker}{(overflows > 0 ? $"; {overflows} microphone buffers dropped" : "")}");
    }

    private static string Level(double meanSquare, float peak) =>
        $"{Db(Math.Sqrt(meanSquare)):0} dBFS (peak {Db(peak):0})";

    private static double Db(double level) => level > 1e-6 ? 20 * Math.Log10(level) : -120;

    /// <summary>Sends the audio to the loudspeaker, or back to the earpiece (or headset).</summary>
    public void SetSpeaker(bool on)
    {
        var session = AVAudioSession.SharedInstance();
        if (!session.OverrideOutputAudioPort(on ? AVAudioSessionPortOverride.Speaker : AVAudioSessionPortOverride.None, out var error))
            AppLog.Write($"audio: couldn't switch the speaker {(on ? "on" : "off")}: {error?.LocalizedDescription}");
        else AppLog.Write($"audio: speaker {(on ? "on" : "off")}");
        UpdateSpeaker();
        RouteChanged?.Invoke();
    }

    private void UpdateSpeaker()
    {
        try
        {
            var speaker = AVAudioSession.PortBuiltInSpeaker.ToString();
            SpeakerOn = AVAudioSession.SharedInstance().CurrentRoute.Outputs.Any(o => o.PortType.ToString() == speaker);
        }
        catch
        {
            SpeakerOn = false;
        }
    }

    /// <summary>The current route, for the log: "in Built-In Microphone, out Receiver".</summary>
    public static string Route()
    {
        try
        {
            var route = AVAudioSession.SharedInstance().CurrentRoute;
            static string Ports(AVAudioSessionPortDescription[] ports) =>
                ports.Length == 0 ? "none" : string.Join(" + ", ports.Select(p => p.PortName));
            return $"in {Ports(route.Inputs)}, out {Ports(route.Outputs)}";
        }
        catch (Exception ex)
        {
            return $"route unknown ({ex.Message})";
        }
    }

    // iOS 27's Connect gives an error where the older one throws an Objective-C exception.
    private static void Connect(AVAudioEngine engine, AVAudioNode from, AVAudioNode to, AVAudioFormat format)
    {
        if (OperatingSystem.IsIOSVersionAtLeast(27))
        {
            if (!engine.Connect(from, to, format, out var error))
                throw new InvalidOperationException($"couldn't connect {from.GetType().Name} to {to.GetType().Name}: {error?.LocalizedDescription}");
        }
        else
        {
#pragma warning disable CA1422
            engine.Connect(from, to, format);
#pragma warning restore CA1422
        }
    }

    private static string Describe(AVAudioFormat f) =>
        $"{f.SampleRate:0} Hz, {f.ChannelCount} channel{(f.ChannelCount == 1 ? "" : "s")}, {f.CommonFormat}{(f.Interleaved ? " interleaved" : "")}";
}
