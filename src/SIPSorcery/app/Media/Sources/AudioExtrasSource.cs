//-----------------------------------------------------------------------------
// Filename: AudioExtrasSource.cs
//
// Description: Implements an audio source that can generate samples from a
// variety of non-live sources. For examples signal generators or reading
// samples from files.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 19 Mar 2020	Aaron Clauson	Created, Dublin, Ireland.
// 21 Apr 2020  Aaron Clauson   Added alaw and mulaw decode classes.
// 31 May 2020  Aaron Clauson   Refactored codecs and signal generator to 
//                              separate class files.
// 19 Aug 2020  Aaron Clauson   Renamed from RtpAudioSession to
//                              AudioExtrasSource.
// 10 Dec 2026  Claude Code     Paced frames against a clock rather than
//                              one per timer tick (issue 1477).
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Media
{
    public enum AudioSourcesEnum
    {
        /// <summary>
        /// Plays music samples from a file. The file will be played in a loop until
        /// another source option is set.
        /// </summary>
        Music = 0,

        /// <summary>
        /// Send an audio stream of silence. Note this option does result
        /// in audio RTP packet getting sent.
        /// </summary>
        Silence = 1,

        /// <summary>
        /// White noise static.
        /// </summary>
        WhiteNoise = 2,

        /// <summary>
        /// A continuous sine wave.
        /// </summary>
        SineWave = 3,

        /// <summary>
        /// Pink noise static.
        /// </summary>
        PinkNoise = 4,

        /// <summary>
        /// Don't generate any audio samples.
        /// </summary>
        None = 5,

        /// <summary>
        /// A soft, slowly-evolving ambient chord ("pad"). Several detuned sine partials voicing a
        /// consonant chord, each gently swelling in and out, for a calm, continuous texture rather
        /// than a static (and rather electrical-sounding) drone.
        /// </summary>
        Pad = 6,
    }

    public class AudioSourceOptions
    {
        /// <summary>
        /// The type of audio source to use.
        /// </summary>
        public AudioSourcesEnum AudioSource;

        /// <summary>
        /// The sampling rate used to generate the input or if the source is
        /// being generated the sample rate to generate it at.
        /// </summary>
        public AudioSamplingRatesEnum MusicInputSamplingRate = AudioSamplingRatesEnum.Rate8KHz;

        /// <summary>
        /// If the audio source is set to music this must be the path to a raw PCM 8K sampled file.
        /// If set to null or the file doesn't exist the default embedded resource music file will
        /// be used.
        /// </summary>
        public string MusicFile;
    }

    /// <summary>
    /// An audio source implementation that provides a diverse range of audio source options.
    /// The available options encompass signal generation, playback from file and more.
    /// </summary>
    public class AudioExtrasSource : IAudioSource
    {
        public const int AUDIO_SAMPLE_PERIOD_MILLISECONDS_DEFAULT = 20;
        public const int AUDIO_SAMPLE_PERIOD_MILLISECONDS_MIN = 20;
        public const int AUDIO_SAMPLE_PERIOD_MILLISECONDS_MAX = 500;

        private const string MUSIC_RESOURCE_PATH = "SIPSorcery.media.Macroform_-_Simplicity.raw";
        private static float LINEAR_MAXIMUM = 32767f;

        private static readonly ILogger Log = LogFactory.CreateLogger<AudioExtrasSource>();

        private MediaFormatManager<AudioFormat> _audioFormatManager;
        private BinaryReader _musicStreamReader;
        private SignalGenerator _signalGenerator;
        private long _padSampleClock;                   // Running sample counter for the ambient pad source.
        private AudioFramePacer _sendSamplePacer;
        private AudioSourceOptions _audioOpts;
        private bool _isStarted;
        private bool _isPaused;
        private bool _isClosed;
        private IAudioEncoder _audioEncoder;

        // Takes the audio being sent to the rate of the selected format, when it's another one.
        private PcmStreamResampler _resampler;
        private readonly object _resamplerLock = new object();

        // Fields for interrupting the main audio source with a different stream. For example playing
        // an announcement over music etc.
        private AudioFramePacer _streamSourcePacer;
        private BinaryReader _streamSourceReader;
        private bool _streamSendInProgress;             // When a send for stream is in progress it takes precedence over the existing audio source.
        private AudioSamplingRatesEnum _streamSourceRate = AudioSamplingRatesEnum.Rate8KHz;

        /// <summary>
        /// Fires when the current send audio from stream operation completes. Send from
        /// stream operations are intended to be short snippets of audio that get sent 
        /// as interruptions to the primary audio stream.
        /// </summary>
        public event Action OnSendFromAudioStreamComplete;

        public event EncodedSampleDelegate OnAudioSourceEncodedSample;

        public event Action<EncodedAudioFrame> OnAudioSourceEncodedFrameReady;

        /// <summary>
        /// This audio source DOES NOT generate raw samples. Subscribe to the encoded samples event
        /// to get samples ready for passing to the RTP transport layer.
        /// </summary>
        [Obsolete("This audio source only produces encoded samples. Do not subscribe to this event.")]
        public event RawAudioSampleDelegate OnAudioSourceRawSample { add { } remove { } }

#pragma warning disable CS0067
        public event SourceErrorDelegate OnAudioSourceError;
        public event SourceErrorDelegate OnAudioSinkError;
#pragma warning restore CS0067

        public AudioExtrasSource()
        {
            _audioEncoder = new AudioEncoder();
            _audioFormatManager = new MediaFormatManager<AudioFormat>(_audioEncoder.SupportedFormats);
            _audioOpts = new AudioSourceOptions { AudioSource = AudioSourcesEnum.None };
        }

        public int _audioSamplePeriodMilliseconds = AUDIO_SAMPLE_PERIOD_MILLISECONDS_DEFAULT;
        public int AudioSamplePeriodMilliseconds
        {
            get => _audioSamplePeriodMilliseconds;
            set
            {
                if (value < AUDIO_SAMPLE_PERIOD_MILLISECONDS_MIN || value > AUDIO_SAMPLE_PERIOD_MILLISECONDS_MAX)
                {
                    throw new ApplicationException($"Invalid value for the audio sample period. Must be between {AUDIO_SAMPLE_PERIOD_MILLISECONDS_MIN} and {AUDIO_SAMPLE_PERIOD_MILLISECONDS_MAX}ms.");
                }
                else
                {
                    _audioSamplePeriodMilliseconds = value;
                }
            }
        }

        /// <summary>
        /// Instantiates an audio source that can generate output samples from a variety of different
        /// non-live sources.
        /// </summary>
        /// <param name="audioOptions">Optional. The options that determine the type of audio to stream to the remote party. 
        /// Example type of audio sources are music, silence, white noise etc.</param>
        public AudioExtrasSource(
            IAudioEncoder audioEncoder,
            AudioSourceOptions audioOptions = null)
        {
            _audioEncoder = audioEncoder;
            _audioFormatManager = new MediaFormatManager<AudioFormat>(_audioEncoder.SupportedFormats);
            _audioOpts = audioOptions ?? new AudioSourceOptions { AudioSource = AudioSourcesEnum.None };
        }

        public void ExternalAudioSourceRawSample(AudioSamplingRatesEnum samplingRate, uint durationMilliseconds, short[] sample) =>
            throw new NotImplementedException();
        public bool HasEncodedAudioSubscribers() => OnAudioSourceEncodedSample != null;
        public bool IsAudioSourcePaused() => _isPaused;
        public void RestrictFormats(Func<AudioFormat, bool> filter) => _audioFormatManager.RestrictFormats(filter);
        public List<AudioFormat> GetAudioSourceFormats() => _audioFormatManager.GetSourceFormats();
        public void SetAudioSourceFormat(AudioFormat audioFormat) => _audioFormatManager.SetSelectedFormat(audioFormat);

        public Task CloseAudio()
        {
            if (!_isClosed)
            {
                _isClosed = true;
                _sendSamplePacer?.Dispose();
                CloseMusicStream();
                StopSendFromAudioStream();
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Initialises the audio source as required.
        /// </summary>
        public Task StartAudio()
        {
            if (_audioFormatManager.SelectedFormat.IsEmpty())
            {
                throw new ApplicationException("The sending format for the Audio Extras Source has not been set. Cannot start source.");
            }
            else
            {
                if (!_isStarted)
                {
                    _isStarted = true;
                    SetSource(_audioOpts);
                }

                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// Stops this source generating audio until <see cref="ResumeAudio"/> is called. The
        /// pacer keeps running; each frame period simply produces nothing.
        /// </summary>
        /// <remarks>
        /// Useful while the session is not able to send - held by the far end, or mid transfer -
        /// where offering samples achieves nothing and produces a warning per packet.
        /// </remarks>
        public Task PauseAudio()
        {
            _isPaused = true;
            return Task.CompletedTask;
        }

        public Task ResumeAudio()
        {
            _isPaused = false;
            return Task.CompletedTask;
        }

        /// <summary>
        /// Attempts to send audio samples from a stream, typically a file, input.
        /// </summary>
        /// <param name="audioStream">The stream containing the 16 bit PCM sampled at either 8 or 16Khz 
        /// to send to the remote party.</param>
        /// <param name="streamSampleRate">The sample rate of the supplied PCM samples. Supported rates are
        /// 8 or 16 KHz.</param>
        /// <returns>A task that completes once the stream has been fully sent.</returns>
        public Task SendAudioFromStream(Stream audioStream, AudioSamplingRatesEnum streamSampleRate)
        {
            if (!_isClosed && audioStream != null && audioStream.Length > 0)
            {
                // Stop any existing send from stream operation.
                StopSendFromAudioStream();

                TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                Action handler = null;
                handler = () =>
                {
                    tcs.TrySetResult(true);
                    OnSendFromAudioStreamComplete -= handler;
                };
                OnSendFromAudioStreamComplete += handler;

                InitialiseSendAudioFromStream(audioStream, streamSampleRate);

                _streamSourcePacer.Start();

                return tcs.Task;
            }
            else
            {
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// Cancels an in-progress send audio from stream operation.
        /// </summary>
        public void CancelSendAudioFromStream()
        {
            StopSendFromAudioStream();
        }

        /// <summary>
        /// Convenience method for audio sources when only default options are required,
        /// e.g. the default music file rather than a custom one.
        /// </summary>
        /// <param name="audioSource">The audio source to set. The call will fail
        /// if the source requires additional options, e.g. stream from file.</param>
        public void SetSource(AudioSourcesEnum audioSource)
        {
            SetSource(new AudioSourceOptions { AudioSource = audioSource });
        }

        /// <summary>
        /// Sets the source for the session. Overrides any existing source.
        /// </summary>
        /// <param name="sourceOptions">The new audio source.</param>
        public void SetSource(AudioSourceOptions sourceOptions)
        {
            if (!_isStarted)
            {
                // Audio source is being adjusted prior to starting.
                _audioOpts = sourceOptions;
            }
            else
            {
                // If required start the audio source.
                if (sourceOptions != null)
                {
                    _sendSamplePacer?.Dispose();
                    CloseMusicStream();
                    StopSendFromAudioStream();

                    _audioOpts = sourceOptions;

                    if (_audioOpts.AudioSource == AudioSourcesEnum.None)
                    {
                        // Do nothing, all other sources have already been stopped.
                    }
                    else if (_audioOpts.AudioSource == AudioSourcesEnum.Silence)
                    {
                        StartSendSamplePacer(SendSilenceSample);
                    }
                    else if (_audioOpts.AudioSource == AudioSourcesEnum.PinkNoise ||
                         _audioOpts.AudioSource == AudioSourcesEnum.WhiteNoise ||
                         _audioOpts.AudioSource == AudioSourcesEnum.SineWave)
                    {
                        _signalGenerator = new SignalGenerator(_audioFormatManager.SelectedFormat.ClockRate, 1);

                        switch (_audioOpts.AudioSource)
                        {
                            case AudioSourcesEnum.PinkNoise:
                                _signalGenerator.Type = SignalGeneratorType.Pink;
                                break;
                            case AudioSourcesEnum.SineWave:
                                _signalGenerator.Type = SignalGeneratorType.Sin;
                                break;
                            case AudioSourcesEnum.WhiteNoise:
                            default:
                                _signalGenerator.Type = SignalGeneratorType.White;
                                break;
                        }

                        StartSendSamplePacer(SendSignalGeneratorSample);
                    }
                    else if (_audioOpts.AudioSource == AudioSourcesEnum.Music)
                    {
                        if (string.IsNullOrWhiteSpace(_audioOpts.MusicFile) || !File.Exists(_audioOpts.MusicFile))
                        {
                            if (!string.IsNullOrWhiteSpace(_audioOpts.MusicFile))
                            {
                                Log.LogWarning("Music file not set or not found, using default music resource.");
                            }

                            var assem = typeof(VideoTestPatternSource).GetTypeInfo().Assembly;
                            var audioStream = assem.GetManifestResourceStream(MUSIC_RESOURCE_PATH);

                            _musicStreamReader = new BinaryReader(audioStream);
                        }
                        else
                        {
                            _musicStreamReader = new BinaryReader(new FileStream(_audioOpts.MusicFile, FileMode.Open, FileAccess.Read));
                        }

                        StartSendSamplePacer(SendMusicSample);
                    }
                    else if (_audioOpts.AudioSource == AudioSourcesEnum.Pad)
                    {
                        StartSendSamplePacer(SendPadSample);
                    }
                }
            }
        }

        /// <summary>
        /// Starts sending a frame of the main audio source every sample period, the first one straight away.
        /// </summary>
        /// <remarks>
        /// The send methods return without sending while the source is paused or a stream is being sent, and the
        /// pacer counts those frames as sent, so the main source doesn't catch up with a burst afterwards.
        /// </remarks>
        private void StartSendSamplePacer(Action sendSample)
        {
            _sendSamplePacer = new AudioFramePacer(sendSample, _audioSamplePeriodMilliseconds);
            _sendSamplePacer.Start();
        }

        /// <summary>
        /// Sends a stream containing 16 bit PCM audio to the remote party. Calling this method
        /// will pause the existing audio source until the stream has been sent.
        /// </summary>
        /// <param name="audioStream">The stream containing the 16 bit PCM, sampled at either 8 or 16 Khz,
        /// to send to the remote party.</param>
        /// <param name="streamSampleRate">The sample rate of the supplied PCM samples. Supported rates are
        /// 8 or 16 KHz.</param>
        private void InitialiseSendAudioFromStream(Stream audioStream, AudioSamplingRatesEnum streamSampleRate)
        {
            if (!_isClosed && audioStream != null && audioStream.Length > 0)
            {
                Log.LogDebug("Sending audio stream length {AudioStreamLength}.", audioStream.Length);

                _streamSendInProgress = true;
                _streamSourceRate = streamSampleRate;

                _streamSourceReader = new BinaryReader(audioStream);
                // As before, the stream's first frame is due one sample period from now.
                _streamSourcePacer = new AudioFramePacer(SendStreamSample, _audioSamplePeriodMilliseconds, _audioSamplePeriodMilliseconds);
            }
        }

        /// <summary>
        /// Sends audio samples read from a file.
        /// </summary>
        private void SendMusicSample()
        {
            try
            {
                // Read once, SetSource can replace it on another thread.
                var reader = _musicStreamReader;

                if (!_isClosed && !_isPaused && !_streamSendInProgress && reader != null)
                {
                    short[] pcm;
                    int samplesRead;
                    int sampleRate = (int)_audioOpts.MusicInputSamplingRate;

                    // Only the read is done with the lock. The audio is sent without it as a handler for the sample
                    // could wait on a thread that's closing this source, which waits for the lock.
                    lock (reader)
                    {
                        pcm = GetPcmSampleFromReader(reader, (AudioSamplingRatesEnum)sampleRate, out samplesRead);

                        if (samplesRead == 0 && reader.BaseStream?.CanRead == true)
                        {
                            reader.BaseStream.Position = 0;
                        }
                    }

                    if (samplesRead > 0)
                    {
                        EncodeAndSend(pcm, sampleRate);
                    }
                }
            }
            catch (Exception e)
            {
                Log.LogWarning(e, "Stream Closed.");
            }
        }

        /// <summary>
        /// Sends the sounds of silence.
        /// </summary>
        private void SendSilenceSample()
        {
            try
            {
                if (!_isClosed && !_isPaused && !_streamSendInProgress && _sendSamplePacer != null)
                {
                    lock (_sendSamplePacer)
                    {
                        short[] silencePcm = new short[_audioFormatManager.SelectedFormat.ClockRate / 1000 * _audioSamplePeriodMilliseconds];
                        EncodeAndSend(silencePcm, _audioFormatManager.SelectedFormat.ClockRate);
                    }
                }
            }
            catch (Exception e)
            {
                Log.LogError(e, "Exception sending silence sample");
            }
        }

        /// <summary>
        /// Sends a sample from a signal generator generated waveform.
        /// </summary>
        private void SendSignalGeneratorSample()
        {
            try
            {
                if (!_isClosed && !_isPaused && !_streamSendInProgress && _sendSamplePacer != null)
                {
                    lock (_sendSamplePacer)
                    {
                        // Get the signal generator to generate the samples and then convert from signed linear to PCM.
                        float[] linear = new float[_audioFormatManager.SelectedFormat.ClockRate / 1000 * _audioSamplePeriodMilliseconds];
                        _signalGenerator.Read(linear, 0, linear.Length);
                        short[] pcm = linear.Select(x => (short)(x * LINEAR_MAXIMUM)).ToArray();

                        EncodeAndSend(pcm, _audioFormatManager.SelectedFormat.ClockRate);
                    }
                }
            }
            catch (Exception e)
            {
                Log.LogError(e, "Exception sending signal generator sample");
            }
        }

        /// <summary>
        /// Sends a sample of a soft, slowly-evolving ambient chord ("pad"). The chord is built from
        /// several detuned sine partials, each with its own slow amplitude swell, which gives a calm,
        /// continuously-evolving texture rather than a static (and rather electrical-sounding) drone.
        /// </summary>
        private void SendPadSample()
        {
            try
            {
                if (!_isClosed && !_isPaused && !_streamSendInProgress && _sendSamplePacer != null)
                {
                    lock (_sendSamplePacer)
                    {
                        int rate = _audioFormatManager.SelectedFormat.ClockRate;
                        int count = rate / 1000 * _audioSamplePeriodMilliseconds;
                        short[] pcm = new short[count];

                        for (int i = 0; i < count; i++)
                        {
                            double t = _padSampleClock / (double)rate;
                            pcm[i] = (short)(GetPadSample(t) * LINEAR_MAXIMUM);
                            _padSampleClock++;
                        }

                        EncodeAndSend(pcm, rate);
                    }
                }
            }
            catch (Exception e)
            {
                Log.LogError(e, "Exception sending ambient pad sample.");
            }
        }

        /// <summary>
        /// Computes one sample (roughly in the range [-1, 1]) of the ambient pad at time
        /// <paramref name="t"/> seconds. An open A-major chord; each note is two slightly detuned sine
        /// oscillators (for a warm chorus) modulated by a slow, per-note amplitude swell so that the
        /// partials rise and fade independently.
        /// </summary>
        private static double GetPadSample(double t)
        {
            //                       freq (Hz), swell rate (Hz), swell phase, level
            // Deliberately no voice above E4 (~330 Hz): higher partials turn harsh through the 8 kHz
            // codec, especially at peak level, which reads as a disconcerting high-frequency element.
            double v =
                PadVoice(t, 110.00, 0.021, 0.6, 0.6) +   // A2  - sub octave, adds warmth/body
                PadVoice(t, 220.00, 0.024, 0.0, 1.0) +   // A3  - root
                PadVoice(t, 277.18, 0.018, 1.7, 0.85) +  // C#4 - major third
                PadVoice(t, 329.63, 0.030, 3.1, 0.85);   // E4  - fifth (top voice)

            return v * 0.22;
        }

        /// <summary>
        /// A single pad voice: two slightly detuned sine oscillators (gentle chorus) scaled by a slow
        /// amplitude swell.
        /// </summary>
        private static double PadVoice(double t, double freq, double swellRate, double swellPhase, double level)
        {
            const double detune = 1.0015; // ~2.6 cents, for a gentle, slow chorus beat.
            double swell = 0.5 + 0.5 * Math.Sin(2.0 * Math.PI * swellRate * t + swellPhase);
            double osc = 0.5 * (Math.Sin(2.0 * Math.PI * freq * t) + Math.Sin(2.0 * Math.PI * freq * detune * t));
            return level * swell * osc;
        }

        /// <summary>
        /// Sends audio samples read from a file containing 16 bit PCM samples.
        /// </summary>
        private void SendStreamSample()
        {
            if (!_isClosed && _streamSourceReader != null)
            {
                try
                {
                    lock (_streamSourceReader)
                    {
                        if (_streamSourceReader?.BaseStream?.CanRead == true)
                        {
                            var pcm = GetPcmSampleFromReader(_streamSourceReader, _streamSourceRate, out int samplesRead);

                            if (samplesRead > 0)
                            {
                                EncodeAndSend(pcm, (int)_streamSourceRate);

                                if (_streamSourceReader.BaseStream.Position >= _streamSourceReader.BaseStream.Length)
                                {
                                    Log.LogDebug("Send audio from stream completed.");
                                    StopSendFromAudioStream();
                                }
                            }
                            else
                            {
                                Log.LogWarning("Failed to read from audio stream source.");
                                StopSendFromAudioStream();
                            }
                        }
                        else
                        {
                            Log.LogWarning("Failed to read from audio stream source, stream null or closed.");
                            StopSendFromAudioStream();
                        }
                    }

                }
                catch (Exception e)
                {
                    Log.LogWarning(e, "Caught unhandled exception");
                    StopSendFromAudioStream();
                }

                if (!_streamSendInProgress)
                {
                    try
                    {
                        // An error has occurred or a request has been made to stop the stream.
                        if (_streamSourceReader != null)
                        {
                            _streamSourceReader.Close();
                        }
                    }
                    catch (Exception e)
                    {
                        Log.LogWarning(e, "Error occurred whilst trying to close the stream source reader.");
                    }
                }
            }
        }

        private short[] GetPcmSampleFromReader(BinaryReader binaryReader, AudioSamplingRatesEnum inputSampleRate, out int samplesRead)
        {
            samplesRead = 0;

            if (binaryReader?.BaseStream?.CanRead == true)
            {
                int sampleRate = (int)inputSampleRate;
                int sampleSize = sampleRate / 1000 * _audioSamplePeriodMilliseconds;
                short[] pcm = new short[sampleSize];

                for (int i = 0; i < sampleSize && binaryReader.BaseStream.Position < binaryReader.BaseStream.Length; i++)
                {
                    pcm[samplesRead++] = binaryReader.ReadInt16();
                }

                return pcm;
            }

            return null;
        }

        private void EncodeAndSend(short[] pcm, int pcmSampleRate)
        {
            if (pcm.Length > 0)
            {
                int formatRate = _audioFormatManager.SelectedFormat.ClockRate;
                if (pcmSampleRate != formatRate)
                {
                    // One resampler for the whole stream, so that the filter carries across the
                    // frames instead of starting again at the edges of each.
                    lock (_resamplerLock)
                    {
                        if (_resampler == null || _resampler.InputRateHz != pcmSampleRate || _resampler.OutputRateHz != formatRate)
                        {
                            _resampler = new PcmStreamResampler(pcmSampleRate, formatRate, keepBlockLength: true);
                        }
                        pcm = _resampler.Process(pcm);
                    }
                }

                byte[] encodedSample = _audioEncoder.EncodeAudio(pcm, _audioFormatManager.SelectedFormat);

                uint rtpUnits = RtpTimestampExtensions.ToRtpUnits(_audioSamplePeriodMilliseconds, _audioFormatManager.SelectedFormat.RtpClockRate);

                OnAudioSourceEncodedSample?.Invoke(rtpUnits, encodedSample);

                OnAudioSourceEncodedFrameReady?.Invoke(new EncodedAudioFrame(-1, _audioFormatManager.SelectedFormat, (uint)_audioSamplePeriodMilliseconds, encodedSample));
            }
        }

        /// <summary>
        /// Stops a send from audio stream job.
        /// </summary>
        private void StopSendFromAudioStream()
        {
            if (_streamSendInProgress)
            {
                lock (_streamSourcePacer)
                {
                    _streamSourcePacer?.Dispose();
                    _streamSendInProgress = false;

                    OnSendFromAudioStreamComplete?.Invoke();
                }
            }
        }

        public void Close()
        {
            if (_streamSourceReader != null)
            {
                lock (_streamSourceReader)
                {
                    _streamSourceReader.Close();
                }
            }

            CloseMusicStream();
        }

        /// <summary>
        /// Closes the music stream, once any read of it by the pacer's thread is done. The default music is a
        /// resource in the assembly, read straight from the memory it's mapped to: closing it part way through a
        /// read is an access violation, which ends the process.
        /// </summary>
        private void CloseMusicStream()
        {
            var reader = _musicStreamReader;

            if (reader != null)
            {
                lock (reader)
                {
                    reader.Close();
                }
            }
        }
    }
}
