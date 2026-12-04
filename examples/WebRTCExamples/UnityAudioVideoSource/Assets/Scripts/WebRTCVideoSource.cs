//-----------------------------------------------------------------------------
// Filename: WebRTCVideoSource.cs
//
// Description: Streams the game's main camera view and audio to a browser over
// WebRTC using SIPSorcery - the modern (Unity 6 / URP / Cinemachine) successor
// to the original 2019 UnityVideoSource example. It is written for a project
// created from Unity's "Get Started With Unity" template, see README.md.
//
//   mirror camera tracks Camera.main (so the Game view is untouched)
//        v  renders to a fixed-size RenderTexture
//        v  ReadPixels each frame period -> RGBA32 -> flipped BGR24
//        v  background encode thread -> VP9Codec (SIPSorcery.VP9, managed: no native libraries)
//        v  RTCPeerConnection.SendVideo
//
//   game audio: the AudioListener's final mix (OnAudioFilterRead, GameAudioTap)
//        v  mono 16-bit PCM in 20ms frames on the Unity audio thread
//        v  background audio thread -> AudioEncoder (Opus)
//        v  RTCPeerConnection.SendAudio
//
// Setup is zero-touch: a RuntimeInitializeOnLoadMethod bootstraps the component
// when the scene starts, so just press Play, browse to http://localhost:8081
// and click Connect.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.VP9;
using SIPSorceryMedia.Abstractions;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using ILogger = Microsoft.Extensions.Logging.ILogger;

public class WebRTCVideoSource : MonoBehaviour
{
    // The stream's size. Unity's Mono runs SIPSorcery.VP9's netstandard2.1 build, which has no
    // SIMD: 640x360 encodes in about 15ms on 4 threads, well inside 25fps's 40ms, and 960x540 in
    // about 27ms on 8. Both need the editor's Release code optimisation (README.md).
    public const int WIDTH = 640;
    public const int HEIGHT = 360;
    public const int FPS = 25;
    public const int HTTP_PORT = 8081;

    // VP9 target bitrate, libvpx's realtime speed (5 to 9, higher is faster and a little lower in
    // quality) and the encoder's threads.
    private const int VIDEO_BITRATE_KBPS = 1000;
    private const int VP9_SPEED = 9;
    private static readonly int VP9_THREADS = Math.Min(4, Environment.ProcessorCount);

    private const int VIDEO_CLOCK = 90000;                       // RTP video sampling rate.
    private static readonly List<VideoFormat> VideoFormats = new()
    {
        new VideoFormat(VideoCodecsEnum.VP9, VP9Codec.VP9_SUGGESTED_FORMAT_ID, VIDEO_CLOCK)
    };

    // Opus only: every WebRTC browser must support it (RFC 7874). Adding PCMU as a fallback
    // backfires - SIPSorcery's answer lists static payload IDs first, so PCMU (0) would win
    // over Opus (111) and the game audio would be sent at telephone quality.
    private static readonly List<AudioFormat> AudioFormats = new()
    {
        AudioCommonlyUsedFormats.OpusWebRTC
    };

    private static ILogger logger;

    // Rendering / capture.
    private Camera _mirrorCamera;
    private RenderTexture _renderTexture;
    private Texture2D _readbackTexture;
    private float _nextCaptureTime;
    private bool _warnedNoCamera;

    // Encode pipeline (background thread - encoding must not stall the Unity main thread).
    private VP9Codec _encoder;
    private VideoCodecsEnum _negotiatedCodec = VideoCodecsEnum.VP9;
    private RTCPeerConnection _pcForEncode;                 // captured for SendVideo off-thread.
    private readonly BlockingCollection<(byte[] bgr, long captured)> _encodeQueue =
        new(new ConcurrentQueue<(byte[] bgr, long captured)>(), boundedCapacity: 2);
    private Thread _encodeThread;

    // Audio pipeline: 20ms PCM frames from the game's AudioListener, encoded off the audio thread.
    private GameAudioTap _audioTap;
    private readonly AudioEncoder _audioEncoder = new AudioEncoder(includeOpus: true);
    private AudioFormat _negotiatedAudioFormat;
    private readonly BlockingCollection<short[]> _audioQueue =
        new(new ConcurrentQueue<short[]>(), boundedCapacity: 10);
    private Thread _audioThread;

    // WebRTC / signaling.
    private RTCPeerConnection _pc;
    private HttpListener _http;
    private CancellationTokenSource _cts;

    /// <summary>
    /// Creates the streaming GameObject automatically when the scene loads so no manual
    /// scene wiring is needed. Remove this method if you'd rather place the component
    /// in the scene yourself.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (FindAnyObjectByType<WebRTCVideoSource>() == null)
        {
            var go = new GameObject("WebRTCVideoSource");
            DontDestroyOnLoad(go);
            go.AddComponent<WebRTCVideoSource>();
        }
    }

    void Awake()
    {
        // Each stage reports its own failure - a silent exception here otherwise leaves the
        // scene playing with no listener and no clue why.
        try
        {
            // A streaming source must keep producing frames when the app (or the editor
            // in play mode) loses focus - e.g. the moment the user switches to the browser
            // to click Connect. Without this the player loop suspends and the video freezes.
            Application.runInBackground = true;

            SIPSorcery.LogFactory.Set(new UnityLoggerFactory());
            logger = SIPSorcery.LogFactory.CreateLogger("webrtc");

            BuildMirrorCamera();

            _readbackTexture = new Texture2D(WIDTH, HEIGHT, TextureFormat.RGBA32, mipChain: false);

            // Pure C# VP9 (SIPSorcery.VP9): nothing native to install or find.
            _encoder = new VP9Codec(VIDEO_BITRATE_KBPS, VP9_SPEED, threads: VP9_THREADS);

            _cts = new CancellationTokenSource();
            _encodeThread = new Thread(EncodeLoop) { IsBackground = true, Name = "vp9-encode" };
            _encodeThread.Start();

            AttachAudioTap();
            _audioThread = new Thread(AudioSendLoop) { IsBackground = true, Name = "audio-encode" };
            _audioThread.Start();

            StartHttpListener();
            StartCoroutine(CaptureLoop());

            logger.LogInformation($"WebRTC audio/video source running. Browse to http://localhost:{HTTP_PORT} and click Connect.");

#if UNITY_EDITOR
            // In Debug code optimisation (the editor's default) the debugger keeps Mono's JIT from
            // optimising, and the managed encoder runs about 4x slower: too slow for 25fps.
            if (UnityEditor.Compilation.CompilationPipeline.codeOptimization == UnityEditor.Compilation.CodeOptimization.Debug)
            {
                Debug.LogWarning("The editor is in Debug code optimisation, so VP9 encodes about 4x slower and the video " +
                    "runs below 25fps. Switch to Release with the bug icon at the right of the status bar.");
            }
#endif
        }
        catch (Exception excp)
        {
            Debug.LogError($"WebRTCVideoSource failed to initialise: {excp}");
        }
    }

    // --- Mirror camera ---------------------------------------------------------------------

    /// <summary>
    /// A second camera renders the stream so the player's Game view is untouched. It stays
    /// disabled - CaptureLoop renders it on demand with a render request, which keeps the
    /// stream alive even when the editor is unfocused or the Game view hidden (an enabled
    /// camera or WaitForEndOfFrame capture only runs when the editor repaints).
    /// </summary>
    private void BuildMirrorCamera()
    {
        _renderTexture = new RenderTexture(WIDTH, HEIGHT, 24);
        var camGo = new GameObject("WebRTCMirrorCamera");
        camGo.transform.SetParent(transform, false);
        _mirrorCamera = camGo.AddComponent<Camera>();
        _mirrorCamera.targetTexture = _renderTexture;
        _mirrorCamera.enabled = false;
        SyncMirrorCamera();
    }

    private void SyncMirrorCamera()
    {
        var main = Camera.main;
        if (main == null || _mirrorCamera == null)
        {
            if (main == null && !_warnedNoCamera)
            {
                // The Get Started template's scene ships without the player robot, and the
                // robot carries the camera - so an untouched template streams (and the Game
                // view shows) nothing. SIPSorcerySceneSetup places it in the editor.
                _warnedNoCamera = true;
                Debug.LogWarning("No camera tagged MainCamera in the scene, so there is nothing to stream. " +
                    "In the Get Started template the camera comes with the PlayerRobot prefab: use the editor menu " +
                    "SIPSorcery > Add Robot And Music To Scene, or drag Assets/Prefabs/PlayerRobot into the scene.");
            }
            return;
        }

        _mirrorCamera.transform.SetPositionAndRotation(main.transform.position, main.transform.rotation);
        _mirrorCamera.fieldOfView = main.fieldOfView;
        _mirrorCamera.nearClipPlane = main.nearClipPlane;
        _mirrorCamera.farClipPlane = main.farClipPlane;
        _mirrorCamera.clearFlags = main.clearFlags;
        _mirrorCamera.backgroundColor = main.backgroundColor;
        _mirrorCamera.cullingMask = main.cullingMask;
    }

    // --- Capture -> encode ----------------------------------------------------------------

    private IEnumerator CaptureLoop()
    {
        float nextKeyFrameTime = 0f;
        var renderRequest = new RenderPipeline.StandardRequest();

        while (!_cts.IsCancellationRequested)
        {
            yield return null;

            if (Time.realtimeSinceStartup < _nextCaptureTime || _pc == null ||
                _pc.connectionState != RTCPeerConnectionState.connected)
            {
                continue;
            }
            _nextCaptureTime = Time.realtimeSinceStartup + 1f / FPS;

            // Periodic keyframe insurance: caps how long any decode glitch can freeze the
            // picture, at a small bitrate cost.
            if (Time.realtimeSinceStartup >= nextKeyFrameTime)
            {
                nextKeyFrameTime = Time.realtimeSinceStartup + 3f;
                _encoder.ForceKeyFrame();
            }

            SyncMirrorCamera();
            if (RenderPipeline.SupportsRenderRequest(_mirrorCamera, renderRequest))
            {
                renderRequest.destination = _renderTexture;
                RenderPipeline.SubmitRenderRequest(_mirrorCamera, renderRequest);
            }

            var prevActive = RenderTexture.active;
            RenderTexture.active = _renderTexture;
            _readbackTexture.ReadPixels(new Rect(0, 0, WIDTH, HEIGHT), 0, 0, recalculateMipMaps: false);
            RenderTexture.active = prevActive;

            var bgr = ToBgrFlipped(_readbackTexture.GetRawTextureData<Color32>());
            if (!_encodeQueue.TryAdd((bgr, Stopwatch.GetTimestamp())))
            {
                // Encoder still busy with the previous frame - drop this one.
            }
        }
    }

    /// <summary>Unity textures are bottom-up RGBA; the encoder wants top-down BGR24.</summary>
    private static byte[] ToBgrFlipped(Unity.Collections.NativeArray<Color32> rgba)
    {
        var bgr = new byte[WIDTH * HEIGHT * 3];
        int d = 0;
        for (int y = HEIGHT - 1; y >= 0; y--)
        {
            int row = y * WIDTH;
            for (int x = 0; x < WIDTH; x++)
            {
                var px = rgba[row + x];
                bgr[d++] = px.b;
                bgr[d++] = px.g;
                bgr[d++] = px.r;
            }
        }
        return bgr;
    }

    private void EncodeLoop()
    {
        // Encoder throughput, logged every 5s, to show whether it keeps up with FPS.
        var report = Stopwatch.StartNew();
        var encodeTime = new Stopwatch();
        int frames = 0;
        long bytes = 0;
        long firstSent = 0, lastRtp = 0;
        try
        {
            foreach (var (bgr, captured) in _encodeQueue.GetConsumingEnumerable(_cts.Token))
            {
                if (frames == 0)
                {
                    report.Restart();   // frames only come while a browser is connected
                }
                encodeTime.Start();
                var encoded = _encoder.EncodeVideo(WIDTH, HEIGHT, bgr, VideoPixelFormatsEnum.Bgr, _negotiatedCodec);
                encodeTime.Stop();
                frames++;
                bytes += encoded?.Length ?? 0;

                var pc = _pcForEncode;
                if (encoded != null && pc != null && pc.connectionState == RTCPeerConnectionState.connected)
                {
                    // The RTP duration is the time since the last frame sent was captured, in
                    // 90kHz units: 3600 at a steady 25fps, more after a frame the capture loop
                    // dropped because the encoder was busy, so the browser plays in real time.
                    if (firstSent == 0)
                    {
                        firstSent = captured - Stopwatch.Frequency / FPS;
                    }
                    long rtp = (captured - firstSent) * VIDEO_CLOCK / Stopwatch.Frequency;
                    pc.SendVideo((uint)(rtp - lastRtp), encoded);
                    lastRtp = rtp;
                }

                if (report.Elapsed.TotalSeconds >= 5)
                {
                    double secs = report.Elapsed.TotalSeconds;
                    logger.LogInformation($"VP9: {frames / secs:0.0} fps encoded at {encodeTime.Elapsed.TotalMilliseconds / frames:0.0} ms a frame, " +
                        $"{bytes * 8 / secs / 1000:0} kbps.");
                    report.Restart();
                    encodeTime.Reset();
                    frames = 0;
                    bytes = 0;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception excp)
        {
            logger.LogError($"Encode loop failed: {excp}");
        }
    }

    // --- Game audio -> encode ------------------------------------------------------------

    /// <summary>
    /// Taps the game's final audio mix: Unity routes everything the AudioListener hears
    /// through OnAudioFilterRead on components beside it, so the tap goes on that GameObject
    /// (the player Robot in this scene).
    /// </summary>
    private void AttachAudioTap()
    {
        var listener = FindAnyObjectByType<AudioListener>();
        if (listener == null)
        {
            logger.LogWarning("No AudioListener in the scene - adding one so game audio can be streamed.");
            listener = gameObject.AddComponent<AudioListener>();
        }

        if (!listener.TryGetComponent(out _audioTap))
        {
            _audioTap = listener.gameObject.AddComponent<GameAudioTap>();
        }

        _audioTap.OnFrame += frame =>
        {
            var pc = _pcForEncode;
            if (pc != null && pc.connectionState == RTCPeerConnectionState.connected)
            {
                // Non-blocking: this runs on the Unity audio thread. A full queue means the
                // sender has stalled, and dropping a 20ms frame beats glitching the game audio.
                _audioQueue.TryAdd(frame);
            }
        };

        logger.LogInformation($"Streaming game audio from the AudioListener on '{listener.gameObject.name}' at {_audioTap.SampleRate}Hz.");
    }

    private void AudioSendLoop()
    {
        try
        {
            foreach (var frame in _audioQueue.GetConsumingEnumerable(_cts.Token))
            {
                var pc = _pcForEncode;
                var format = _negotiatedAudioFormat;
                if (pc == null || format.IsEmpty() || pc.connectionState != RTCPeerConnectionState.connected)
                {
                    continue;
                }

                var pcm = Resample(frame, _audioTap.SampleRate, format.ClockRate);
                var encoded = _audioEncoder.EncodeAudio(pcm, format);
                if (encoded != null && encoded.Length > 0)
                {
                    uint durationRtpUnits = (uint)((long)pcm.Length * format.RtpClockRate / format.ClockRate);
                    pc.SendAudio(durationRtpUnits, encoded);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception excp)
        {
            logger.LogError($"Audio send loop failed: {excp}");
        }
    }

    /// <summary>
    /// Converts one mono frame between sample rates: a pass-through when the rates match
    /// (Opus at a 48kHz output, the usual case), linear interpolation when upsampling and
    /// a box average when downsampling (e.g. a 96kHz output device).
    /// </summary>
    private static short[] Resample(short[] input, int inRate, int outRate)
    {
        if (inRate == outRate)
        {
            return input;
        }

        int outLength = (int)((long)input.Length * outRate / inRate);
        var output = new short[outLength];
        double step = (double)inRate / outRate;

        for (int i = 0; i < outLength; i++)
        {
            double pos = i * step;
            if (step > 1.0)
            {
                int start = (int)pos;
                int end = Math.Min(input.Length, (int)(pos + step));
                int sum = 0;
                for (int j = start; j < end; j++) { sum += input[j]; }
                output[i] = (short)(sum / Math.Max(1, end - start));
            }
            else
            {
                int idx = (int)pos;
                int next = Math.Min(idx + 1, input.Length - 1);
                double frac = pos - idx;
                output[i] = (short)(input[idx] + (input[next] - input[idx]) * frac);
            }
        }
        return output;
    }

    // --- WebRTC + signaling ----------------------------------------------------------------

    private void StartHttpListener()
    {
        try
        {
            _http = new HttpListener();
            _http.Prefixes.Add($"http://localhost:{HTTP_PORT}/");
            _http.Prefixes.Add($"http://127.0.0.1:{HTTP_PORT}/");
            _http.Start();
            Task.Run(() => HttpLoop(_cts.Token));
            Debug.Log($"HTTP signaling listener STARTED on http://localhost:{HTTP_PORT}/.");
        }
        catch (Exception excp)
        {
            Debug.LogError($"HTTP signaling listener FAILED to start on port {HTTP_PORT}: {excp}");
            throw;
        }
    }

    private async Task HttpLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _http.GetContextAsync().ConfigureAwait(false); }
            catch { break; }

            try
            {
                if (ctx.Request.HttpMethod == "POST" && ctx.Request.Url.AbsolutePath == "/offer")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream);
                    string offerJson = await reader.ReadToEndAsync().ConfigureAwait(false);
                    string answerJson = await HandleOffer(offerJson).ConfigureAwait(false);
                    await WriteResponse(ctx, answerJson, "application/json").ConfigureAwait(false);
                }
                else
                {
                    await WriteResponse(ctx, INDEX_HTML, "text/html").ConfigureAwait(false);
                }
            }
            catch (Exception excp)
            {
                logger.LogError($"HTTP handler error: {excp.Message}");
                try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
            }
        }
    }

    private static async Task WriteResponse(HttpListenerContext ctx, string body, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.ContentType = contentType;
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        ctx.Response.Close();
    }

    private async Task<string> HandleOffer(string offerJson)
    {
        if (!RTCSessionDescriptionInit.TryParse(offerJson, out var offer))
        {
            throw new ApplicationException("Could not parse SDP offer.");
        }

        _pc?.Close("replaced");
        var pc = new RTCPeerConnection();

        var videoTrack = new MediaStreamTrack(VideoFormats, MediaStreamStatusEnum.SendOnly);
        pc.addTrack(videoTrack);
        var audioTrack = new MediaStreamTrack(AudioFormats, MediaStreamStatusEnum.SendOnly);
        pc.addTrack(audioTrack);

        pc.OnVideoFormatsNegotiated += formats => _negotiatedCodec = formats[0].Codec;
        pc.OnAudioFormatsNegotiated += formats =>
        {
            _negotiatedAudioFormat = formats[0];
            logger.LogInformation($"Audio format negotiated: {formats[0].FormatName}/{formats[0].ClockRate}.");
        };
        // Video and audio are encoded on the EncodeLoop and AudioSendLoop background threads
        // and sent with pc.SendVideo and pc.SendAudio directly.

        // Answer the browser's picture-loss requests (PLI) with a keyframe - without this
        // a single undecodable inter-frame freezes the video permanently.
        pc.OnReceiveReport += (ep, media, report) =>
        {
            if (media == SDPMediaTypesEnum.video &&
                report?.Feedback?.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI)
            {
                logger.LogInformation("PLI received - forcing a keyframe.");
                _encoder.ForceKeyFrame();
            }
        };

        pc.onconnectionstatechange += state =>
        {
            logger.LogInformation($"Peer connection state: {state}.");
            if (state == RTCPeerConnectionState.connected)
            {
                _encoder.ForceKeyFrame();
            }
        };

        pc.setRemoteDescription(offer);
        var answer = pc.createAnswer();
        await pc.setLocalDescription(answer).ConfigureAwait(false);

        _pc = pc;
        _pcForEncode = pc;
        return answer.toJSON();
    }

    void OnDestroy()
    {
        _cts?.Cancel();
        _encodeQueue.CompleteAdding();
        _audioQueue.CompleteAdding();
        if (_audioTap != null)
        {
            Destroy(_audioTap);
        }
        try { _http?.Stop(); } catch { }
        _pc?.Close("component destroyed");
        _encoder?.Dispose();
        _renderTexture?.Release();
    }

    private const string INDEX_HTML = @"<!DOCTYPE html>
<html><head><title>Unity Audio/Video Source</title></head>
<body style='background:#111;color:#eee;font-family:sans-serif'>
<h2>Unity game camera and audio over SIPSorcery WebRTC</h2>
<video id='v' autoplay playsinline controls style='width:960px;max-width:100%;background:#000'></video><br/>
<button onclick='connect()'>Connect</button> <span id='stats'></span>
<script>
async function connect() {
  const pc = new RTCPeerConnection();
  pc.ontrack = e => { document.getElementById('v').srcObject = e.streams[0]; };
  setInterval(async () => {
    let video = '', audio = '';
    (await pc.getStats()).forEach(s => {
      if (s.type !== 'inbound-rtp') return;
      if (s.kind === 'video') video = `video ${s.frameWidth || 0}x${s.frameHeight || 0}, ${s.framesDecoded || 0} frames`;
      if (s.kind === 'audio') audio = `audio level ${(s.audioLevel || 0).toFixed(3)}, ${s.packetsReceived || 0} packets`;
    });
    document.getElementById('stats').textContent = `${pc.connectionState} | ${video} | ${audio}`;
  }, 1000);
  pc.addTransceiver('video', { direction: 'recvonly' });
  pc.addTransceiver('audio', { direction: 'recvonly' });
  const offer = await pc.createOffer();
  await pc.setLocalDescription(offer);
  await new Promise(r => { if (pc.iceGatheringState === 'complete') r();
    else pc.onicegatheringstatechange = () => pc.iceGatheringState === 'complete' && r(); });
  const resp = await fetch('/offer', { method: 'POST', body: JSON.stringify(pc.localDescription) });
  await pc.setRemoteDescription(await resp.json());
}
</script></body></html>";
}

// --- Unity logging bridge (same pattern as the UnityVideoSink example) --------------------

public class UnityLoggerFactory : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => new UnityLogger(categoryName);
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }
}

public class UnityLogger : ILogger
{
    private readonly string _category;
    public UnityLogger(string category) { _category = category; }
    public IDisposable BeginScope<TState>(TState state) => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
        Func<TState, Exception, string> formatter)
    {
        var msg = $"[{_category}] {formatter(state, exception)}";
        if (logLevel >= LogLevel.Error) { Debug.LogError(msg); }
        else if (logLevel == LogLevel.Warning) { Debug.LogWarning(msg); }
        else { Debug.Log(msg); }
    }
}

/// <summary>
/// Sits on the AudioListener's GameObject and copies the game's final audio mix as it is
/// rendered: downmixed to mono 16-bit PCM and handed out in fixed 20ms frames. It only
/// reads the buffer, so local playback is unaffected.
/// </summary>
public class GameAudioTap : MonoBehaviour
{
    /// <summary>Raised on the Unity audio thread with each complete 20ms frame.</summary>
    public event Action<short[]> OnFrame;

    public int SampleRate { get; private set; }

    private short[] _frame;
    private int _frameFill;

    void Awake()
    {
        // AudioSettings must be read on the main thread, so cache it before the audio thread
        // starts calling OnAudioFilterRead.
        SampleRate = AudioSettings.outputSampleRate;
        _frame = new short[SampleRate / 50];
    }

    void OnAudioFilterRead(float[] data, int channels)
    {
        if (_frame == null)
        {
            return;
        }

        for (int i = 0; i + channels <= data.Length; i += channels)
        {
            float sum = 0f;
            for (int c = 0; c < channels; c++)
            {
                sum += data[i + c];
            }

            float sample = sum / channels;
            if (sample > 1f) { sample = 1f; } else if (sample < -1f) { sample = -1f; }
            _frame[_frameFill++] = (short)(sample * short.MaxValue);

            if (_frameFill == _frame.Length)
            {
                OnFrame?.Invoke(_frame);
                _frame = new short[_frame.Length];
                _frameFill = 0;
            }
        }
    }
}
