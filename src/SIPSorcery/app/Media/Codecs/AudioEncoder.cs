//-----------------------------------------------------------------------------
// Filename: AudioEncoder.cs
//
// Description: Audio codecs for the simpler codecs.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Sep 2020	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Media
{
    public class AudioEncoder : IAudioEncoder, IDisposable
    {
        private const int G722_BIT_RATE = 64000;              // G722 sampling rate is 16KHz with bits per sample of 16.
        private const int OPUS_SAMPLE_RATE = 48000;           // Opus codec sampling rate, 48KHz.
        private const int OPUS_CHANNELS = 2;                  // Opus SDP channel count, fixed at 2 by RFC 7587. Does NOT describe the encoded stream.
        private const int OPUS_STREAM_CHANNELS = 1;           // The encoded stream is mono, matching the library's PCM convention.

        /// <summary>
        /// The max frame size that the OPUS encoder will accept is 2880 bytes (see IOpusEncoder.Encode).
        /// 2880 corresponds to a sample size of 30ms for a single channel at 48Khz with 16 bit PCM. Therefore
        /// the max sample size supported by OPUS is 30ms.
        /// </summary>
        private const int OPUS_MAXIMUM_INPUT_SAMPLES_PER_CHANNEL = 2880; 

        /// <summary>
        /// OPUS max encode size (see IOpusEncoder.Encode).
        /// </summary>
        private const int OPUS_MAXIMUM_ENCODED_FRAME_SIZE = 1275;

        private static readonly ILogger logger = LogFactory.CreateLogger<AudioEncoder>();

        private bool _disposedValue = false;

        private G722Codec _g722Codec;
        private G722CodecState _g722CodecState;
        private G722Codec _g722Decoder;
        private G722CodecState _g722DecoderState;

        // Guards the lazy initialisation of the G722 codec/state pairs above. The pairs are two
        // separate fields, so without this an unlucky caller could observe the codec already set
        // while its state is still null and pass that null into Encode/Decode (a sporadic
        // NullReferenceException on the first G722 frame when two audio source timers encode at once).
        private readonly object _g722Lock = new object();

        private G729Encoder _g729Encoder;
        private G729Decoder _g729Decoder;

        private IOpusDecoder _opusDecoder;
        private IOpusEncoder _opusEncoder;
        private string _opusEncoderParameters;   // The fmtp the OPUS encoder's bandwidth was last set from.

        private List<AudioFormat> _linearFormats = new List<AudioFormat>
        {
            new AudioFormat(AudioCodecsEnum.L16, 117, 16000),
            new AudioFormat(AudioCodecsEnum.L16, 118, 8000),

            // Not recommended due to very, very crude up-sampling in AudioEncoder class. PR's welcome :).
            //new AudioFormat(121, "L16", "L16/48000", null),
        };

        private List<AudioFormat> _supportedFormats = new List<AudioFormat>
        {
            new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA),
            new AudioFormat(SDPWellKnownMediaFormatsEnum.G722),
            new AudioFormat(SDPWellKnownMediaFormatsEnum.G729),

            // Need more testing before adding OPUS by default. 24 Dec 2024 AC.
            //new AudioFormat(111, AudioCodecsEnum.OPUS.ToString(), OPUS_SAMPLE_RATE, OPUS_CHANNELS, "useinbandfec=1")
            // AudioCommonlyUsedFormats.OpusWebRTC
        };

        public List<AudioFormat> SupportedFormats
        {
            get => _supportedFormats;
        }

        /// <summary>
        /// Creates a new audio encoder instance.
        /// </summary>
        /// <param name="includeLinearFormats">If set to true the linear audio formats will be added
        /// to the list of supported formats. The reason they are only included if explicitly requested
        /// is they are not very popular for other VoIP systems and therefore needlessly pollute the SDP.</param>
        public AudioEncoder(bool includeLinearFormats = false, bool includeOpus = false)
        {
            if (includeLinearFormats)
            {
                _supportedFormats.AddRange(_linearFormats);
            }

            if(includeOpus)
            {
                _supportedFormats.Add(AudioCommonlyUsedFormats.OpusWebRTC);
            }
        }

        public AudioEncoder(params AudioFormat[] supportedFormats)
        {
            _supportedFormats = supportedFormats.ToList();
        }

        public byte[] EncodeAudio(short[] pcm, AudioFormat format)
        {
            if (format.Codec == AudioCodecsEnum.G722)
            {
                // Read both fields into locals and only encode through the locals, so a concurrent
                // caller can never hand a null state to Encode (the codec field may be published
                // before the state field). Initialise under a lock with the state assigned first.
                var g722Codec = _g722Codec;
                var g722State = _g722CodecState;
                if (g722Codec == null || g722State == null)
                {
                    lock (_g722Lock)
                    {
                        _g722CodecState ??= new G722CodecState(G722_BIT_RATE, G722Flags.None);
                        _g722Codec ??= new G722Codec();
                        g722Codec = _g722Codec;
                        g722State = _g722CodecState;
                    }
                }

                int outputBufferSize = pcm.Length / 2;
                byte[] encodedSample = new byte[outputBufferSize];
                g722Codec.Encode(g722State, encodedSample, pcm, pcm.Length);

                return encodedSample;
            }
            else if (format.Codec == AudioCodecsEnum.G729)
            {
                if (_g729Encoder == null)
                {
                    _g729Encoder = new G729Encoder();
                }

                return _g729Encoder.Process(MemoryMarshal.AsBytes(pcm.AsSpan()));
            }
            else if (format.Codec == AudioCodecsEnum.PCMA)
            {
                var encoded = new byte[pcm.Length];
                for (int i = 0; i < pcm.Length; i++)
                {
                    encoded[i] = ALawEncoder.LinearToALawSample(pcm[i]);
                }
                return encoded;
            }
            else if (format.Codec == AudioCodecsEnum.PCMU)
            {
                var encoded = new byte[pcm.Length];
                for (int i = 0; i < pcm.Length; i++)
                {
                    encoded[i] = MuLawEncoder.LinearToMuLawSample(pcm[i]);
                }
                return encoded;
            }
            else if (format.Codec == AudioCodecsEnum.L16 || format.Codec == AudioCodecsEnum.PCM_S16LE)
            {
                var encoded = new byte[pcm.Length * sizeof(short)];
                CopyLinearSamples(pcm, MemoryMarshal.Cast<byte, short>(encoded.AsSpan()), format.Codec);
                return encoded;
            }
            else if (format.Codec == AudioCodecsEnum.OPUS)
            {
                if (_opusEncoder == null)
                {
                    // The PCM convention throughout this library is mono. The OPUS SDP format is
                    // always "opus/48000/2" (RFC 7587) but that is a fixed wire-format declaration,
                    // NOT the stream channel count, which is signalled in-band in each OPUS packet.
                    // Creating the encoder from the format's channel count and feeding it mono PCM
                    // makes it consume every two mono samples as one stereo frame, halving the
                    // duration and doubling the pitch of the audio.
                    _opusEncoder = OpusCodecFactory.CreateEncoder(format.ClockRate, OPUS_STREAM_CHANNELS, OpusApplication.OPUS_APPLICATION_VOIP);
                    SetOpusMaxBandwidth(_opusEncoder, format.Parameters);
                    _opusEncoderParameters = format.Parameters;
                }
                else if (!string.Equals(format.Parameters, _opusEncoderParameters, StringComparison.Ordinal))
                {
                    // The far end's fmtp changed (a re-INVITE, a new remote description).
                    SetOpusMaxBandwidth(_opusEncoder, format.Parameters);
                    _opusEncoderParameters = format.Parameters;
                }

                if (pcm.Length > _opusEncoder.NumChannels * OPUS_MAXIMUM_INPUT_SAMPLES_PER_CHANNEL)
                {
                    logger.LogWarning("{audioEncoder} input sample of length {inputSize} supplied to OPUS encoder exceeded maximum limit of {maxLimit}. Reduce sampling period.", nameof(AudioEncoder), pcm.Length, _opusEncoder.NumChannels * OPUS_MAXIMUM_INPUT_SAMPLES_PER_CHANNEL);
                    return [];
                }
                else
                {
                    Span<byte> encodedSample = stackalloc byte[OPUS_MAXIMUM_ENCODED_FRAME_SIZE];
                    int encodedLength = _opusEncoder.Encode(pcm, pcm.Length / _opusEncoder.NumChannels, encodedSample, encodedSample.Length);
                    return encodedSample.Slice(0, encodedLength).ToArray();
                }
            }
            else
            {
                throw new ApplicationException($"Audio format {format.Codec} cannot be encoded.");
            }
        }

        /// <summary>
        /// Keeps <paramref name="encoder"/> within the bandwidth the far end renders, see
        /// <see cref="GetOpusMaxBandwidth"/>. CELT has no mediumband: an encoder that goes to CELT-only takes
        /// mediumband up to wideband, 8 kHz of audio for a far end that renders 6. libopus does so after a few frames
        /// of some signals, and Concentus uses the system's libopus where it finds one. So for mediumband the encoder
        /// is kept to SILK, which has it; otherwise it picks its mode itself.
        /// </summary>
        internal static void SetOpusMaxBandwidth(IOpusEncoder encoder, string fmtp)
        {
            var maxBandwidth = GetOpusMaxBandwidth(fmtp);
            encoder.MaxBandwidth = maxBandwidth;
            encoder.ForceMode = maxBandwidth == OpusBandwidth.OPUS_BANDWIDTH_MEDIUMBAND ? OpusMode.MODE_SILK_ONLY : OpusMode.MODE_AUTO;
        }

        /// <summary>
        /// The widest audio bandwidth to encode OPUS with for a far end whose fmtp is
        /// <paramref name="fmtp"/>. Its maxplaybackrate is the highest sample rate it renders at
        /// (RFC 7587 section 6.1), so what's sent is kept within half of it: anything wider is
        /// thrown away at their end. A decoder running at a low rate may not cope with the wider
        /// modes at all: Concentus up to 2.2.2, decoding below 48 kHz, turns hybrid packets (the
        /// super-wideband and fullband modes speech gets at 48 kHz) into silence (Concentus issue
        /// 67, fixed in 2.2.3), and phones built with it, such as the softphone's iPhone app,
        /// decode at 16 kHz. Without a maxplaybackrate the far end takes fullband.
        /// </summary>
        /// <param name="fmtp">The far end's OPUS format parameters, such as
        /// "minptime=10;useinbandfec=1;maxplaybackrate=16000"; may be null.</param>
        internal static OpusBandwidth GetOpusMaxBandwidth(string fmtp)
        {
            int maxPlaybackRate = 0;
            foreach (var parameter in (fmtp ?? string.Empty).Split(';'))
            {
                int equals = parameter.IndexOf('=');
                if (equals > 0 &&
                    parameter.Substring(0, equals).Trim().Equals("maxplaybackrate", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(parameter.Substring(equals + 1).Trim(), out int rate) && rate > 0)
                {
                    maxPlaybackRate = rate;
                }
            }

            return maxPlaybackRate == 0 ? OpusBandwidth.OPUS_BANDWIDTH_FULLBAND
                : maxPlaybackRate <= 8000 ? OpusBandwidth.OPUS_BANDWIDTH_NARROWBAND
                : maxPlaybackRate <= 12000 ? OpusBandwidth.OPUS_BANDWIDTH_MEDIUMBAND
                : maxPlaybackRate <= 16000 ? OpusBandwidth.OPUS_BANDWIDTH_WIDEBAND
                : maxPlaybackRate <= 24000 ? OpusBandwidth.OPUS_BANDWIDTH_SUPERWIDEBAND
                : OpusBandwidth.OPUS_BANDWIDTH_FULLBAND;
        }

        /// <summary>
        /// Event handler for receiving RTP packets from the remote party.
        /// </summary>
        /// <param name="encodedSample">Data received from an RTP socket.</param>
        /// <param name="format">The audio format of the encoded packets.</param>
        public short[] DecodeAudio(byte[] encodedSample, AudioFormat format)
        {
            if (format.Codec == AudioCodecsEnum.G722)
            {
                // Same ordered, double-checked init as EncodeAudio: never pass a null state to Decode.
                var g722Decoder = _g722Decoder;
                var g722DecoderState = _g722DecoderState;
                if (g722Decoder == null || g722DecoderState == null)
                {
                    lock (_g722Lock)
                    {
                        _g722DecoderState ??= new G722CodecState(G722_BIT_RATE, G722Flags.None);
                        _g722Decoder ??= new G722Codec();
                        g722Decoder = _g722Decoder;
                        g722DecoderState = _g722DecoderState;
                    }
                }

                short[] decodedPcm = new short[encodedSample.Length * 2];
                int decodedSampleCount = g722Decoder.Decode(g722DecoderState, decodedPcm, encodedSample, encodedSample.Length);

                // At 64 kbit/s each byte is two samples, so the array is full.
                return decodedSampleCount == decodedPcm.Length ? decodedPcm : decodedPcm.AsSpan(0, decodedSampleCount).ToArray();
            }
            if (format.Codec == AudioCodecsEnum.G729)
            {
                if (_g729Decoder == null)
                {
                    _g729Decoder = new G729Decoder();
                }

                return _g729Decoder.Decode(encodedSample);
            }
            else if (format.Codec == AudioCodecsEnum.PCMA)
            {
                var decodedPcm = new short[encodedSample.Length];
                for (int i = 0; i < encodedSample.Length; i++)
                {
                    decodedPcm[i] = ALawDecoder.ALawToLinearSample(encodedSample[i]);
                }
                return decodedPcm;
            }
            else if (format.Codec == AudioCodecsEnum.PCMU)
            {
                var decodedPcm = new short[encodedSample.Length];
                for (int i = 0; i < encodedSample.Length; i++)
                {
                    decodedPcm[i] = MuLawDecoder.MuLawToLinearSample(encodedSample[i]);
                }
                return decodedPcm;
            }
            else if (format.Codec == AudioCodecsEnum.L16 || format.Codec == AudioCodecsEnum.PCM_S16LE)
            {
                // The cast leaves out half a sample at the end.
                var samples = MemoryMarshal.Cast<byte, short>(encodedSample.AsSpan());
                var decodedPcm = new short[samples.Length];
                CopyLinearSamples(samples, decodedPcm, format.Codec);
                return decodedPcm;
            }
            else if (format.Codec == AudioCodecsEnum.OPUS)
            {
                if (_opusDecoder == null)
                {
                    // See the comment in EncodeAudio: the library PCM convention is mono and the
                    // SDP channel count for OPUS does not describe the stream. A mono decoder
                    // downmixes any stereo stream, whereas a stereo decoder would upmix mono
                    // streams to interleaved stereo and feed double-length samples into a
                    // pipeline (resampler, sinks) that assumes mono.
                    _opusDecoder = OpusCodecFactory.CreateDecoder(format.ClockRate, OPUS_STREAM_CHANNELS);
                }

                int maxSamples = OPUS_MAXIMUM_INPUT_SAMPLES_PER_CHANNEL * _opusDecoder.NumChannels;
                Span<float> floatBuf = stackalloc float[maxSamples];

                // Decode returns the number of samples per channel.
                int samplesPerChannel = _opusDecoder.Decode(
                    encodedSample,
                    floatBuf,
                    floatBuf.Length,
                    false);

                int totalFloats = samplesPerChannel * _opusDecoder.NumChannels;

                // Convert to 16-bit interleaved PCM.
                short[] pcm16 = new short[totalFloats];
                for (int i = 0; i < totalFloats; i++)
                {
                    var f = ClampToFloat(floatBuf[i], -1.0f, 1.0f);
                    pcm16[i] = (short)(f * 32767);
                }

                return pcm16;
            }
            else
            {
                throw new ApplicationException($"Audio format {format.Codec} cannot be decoded.");
            }
        }

        /// <summary>
        /// Makes up the audio of lost packets with the codec's own concealment, where it has one:
        /// G.729's frame erasure concealment and OPUS's packet loss concealment. Both carry on from
        /// the decoder's state and keep it in step, so call this in the lost packets' place, between
        /// the <see cref="DecodeAudio"/> calls of the packets around them. For the codecs without
        /// one, conceal the decoded audio instead, as <c>PcmLossConcealer</c> does.
        /// </summary>
        /// <param name="format">The audio format of the lost packets.</param>
        /// <param name="output">Where to put the audio, as many samples as were lost: whole 10 ms
        /// frames for both G.729 and OPUS.</param>
        /// <returns>True if the codec made up the audio, false if it has no concealment of its own.</returns>
        public bool TryConcealAudio(AudioFormat format, Span<short> output)
        {
            if (format.Codec == AudioCodecsEnum.G729)
            {
                if (_g729Decoder == null)
                {
                    _g729Decoder = new G729Decoder();
                }

                _g729Decoder.Conceal(output);
                return true;
            }
            else if (format.Codec == AudioCodecsEnum.OPUS)
            {
                int tenMilliseconds = format.ClockRate / 100;
                if (output.Length % tenMilliseconds != 0)
                {
                    throw new ArgumentException($"OPUS conceals whole 10 ms frames ({tenMilliseconds} samples).", nameof(output));
                }

                if (_opusDecoder == null)
                {
                    _opusDecoder = OpusCodecFactory.CreateDecoder(format.ClockRate, OPUS_STREAM_CHANNELS);
                }

                // An empty packet asks the decoder for exactly frame_size samples of concealment,
                // which is at most 120 ms at a time.
                for (int done = 0; done < output.Length;)
                {
                    int count = Math.Min(output.Length - done, 12 * tenMilliseconds);
                    _opusDecoder.Decode(ReadOnlySpan<byte>.Empty, output.Slice(done, count), count, false);
                    done += count;
                }
                return true;
            }

            return false;
        }

        [Obsolete("No longer used. Use SIPSorcery.Media.PcmResampler.Resample instead.")]
        public short[] Resample(short[] pcm, int inRate, int outRate)
        {
            return PcmResampler.Resample(pcm, inRate, outRate);
        }

        /// <summary>
        /// Copies linear samples to or from the wire. L16 is in network byte order (big endian).
        /// PCM_S16LE is little endian: unlikely to be on the wire, but it's what arrives from
        /// somewhere like the SkypeBot SDK.
        /// </summary>
        private static void CopyLinearSamples(ReadOnlySpan<short> source, Span<short> destination, AudioCodecsEnum codec)
        {
            if ((codec == AudioCodecsEnum.PCM_S16LE) == BitConverter.IsLittleEndian)
            {
                source.CopyTo(destination);
                return;
            }

            for (int i = 0; i < source.Length; i++)
            {
                destination[i] = BinaryPrimitives.ReverseEndianness(source[i]);
            }
        }

        private float ClampToFloat(float value, float min, float max)
        {
            if (value < min) { return min; }
            if (value > max) { return max; }
            return value;
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposedValue)
            {
                if (disposing)
                {
                    (_opusEncoder as IDisposable)?.Dispose();
                    (_opusDecoder as IDisposable)?.Dispose();
                    (_g729Encoder as IDisposable)?.Dispose();
                    (_g729Decoder as IDisposable)?.Dispose();
                }

                _disposedValue = true;
            }
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }
    }
}
