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
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;
using Concentus.Structs;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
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

        /// <summary>
        /// The least maxaveragebitrate a far end can ask for (RFC 7587 section 6.1).
        /// </summary>
        private const int OPUS_MINIMUM_BITRATE = 6000;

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
        private string _opusEncoderParameters;   // The fmtp the OPUS encoder was last set from.
        private int _opusMaxBitrate;             // The far end's maxaveragebitrate, 0 without one.
        private int _opusUncappedBitrate;        // What the OPUS encoder had before it was kept to that, 0 if it wasn't.
        private int _opusLossPercent = -1;       // The loss the OPUS encoder was last told to expect.
        private readonly OpusLossEstimator _opusLoss = new OpusLossEstimator();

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

        /// <summary>
        /// Creates the OPUS encoder, given its sample rate and its number of channels (one, as the PCM here is mono). Null,
        /// the default, for Concentus's own: <c>OpusCodecFactory.CreateEncoder</c> for VoIP. Set it to choose the encoder's
        /// settings, or for another implementation of <see cref="IOpusEncoder"/>:
        /// <code>
        /// audioEncoder.OpusEncoderFactory = (sampleRate, channels) =&gt;
        /// {
        ///     var encoder = OpusCodecFactory.CreateEncoder(sampleRate, channels, OpusApplication.OPUS_APPLICATION_VOIP);
        ///     encoder.Bitrate = 24000;
        ///     encoder.UseDTX = true;
        ///     return encoder;
        /// };
        /// </code>
        /// It's called once, for the first OPUS frame, and the encoder is disposed of with this object. MaxBandwidth,
        /// ForceMode and UseInbandFEC are set after it, from the far end's fmtp, and Bitrate is lowered to its
        /// maxaveragebitrate. PacketLossPercent is set once the far end reports, see <see cref="OnReceiveReport"/>.
        /// </summary>
        public Func<int, int, IOpusEncoder> OpusEncoderFactory { get; set; }

        /// <summary>
        /// Creates the OPUS decoder, as <see cref="OpusEncoderFactory"/> does the encoder. It's called once, for the first
        /// OPUS packet received or lost.
        /// </summary>
        public Func<int, int, IOpusDecoder> OpusDecoderFactory { get; set; }

        /// <summary>
        /// Takes an RTCP report of the far end's, so that OPUS's in-band FEC follows the loss on the stream encoded here:
        /// with loss, each packet also carries the one before it at a lower bitrate, if the far end takes that
        /// (<c>useinbandfec=1</c>); without, there's no FEC and it costs nothing. If it's never called there's no FEC.
        /// <code>
        /// rtpSession.OnReceiveReport += (_, media, report) =&gt;
        /// {
        ///     if (media == SDPMediaTypesEnum.audio)
        ///     {
        ///         audioEncoder.OnReceiveReport(report, rtpSession.AudioLocalTrack.Ssrc);
        ///     }
        /// };
        /// </code>
        /// It can be called while another thread encodes.
        /// </summary>
        /// <param name="report">What the far end sent.</param>
        /// <param name="ssrc">The SSRC of the stream encoded here. What's reported on others is left out.</param>
        public void OnReceiveReport(RTCPCompoundPacket report, uint ssrc)
        {
            var receptionReports = (report?.ReceiverReport?.ReceptionReports ?? [])
                .Concat(report?.SenderReport?.ReceptionReports ?? []);
            foreach (var receptionReport in receptionReports.Where(x => x.SSRC == ssrc))
            {
                _opusLoss.OnReport(receptionReport.FractionLost * 100.0 / 256, Stopwatch.GetTimestamp());
            }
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
                ALawEncoder.LinearToALaw(pcm, encoded);
                return encoded;
            }
            else if (format.Codec == AudioCodecsEnum.PCMU)
            {
                var encoded = new byte[pcm.Length];
                MuLawEncoder.LinearToMuLaw(pcm, encoded);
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
                    _opusEncoder = OpusEncoderFactory?.Invoke(format.ClockRate, OPUS_STREAM_CHANNELS) ??
                        OpusCodecFactory.CreateEncoder(format.ClockRate, OPUS_STREAM_CHANNELS, OpusApplication.OPUS_APPLICATION_VOIP);
                    SetOpusEncoderFor(format.Parameters);
                }
                else if (!string.Equals(format.Parameters, _opusEncoderParameters, StringComparison.Ordinal))
                {
                    // The far end's fmtp changed (a re-INVITE, a new remote description).
                    SetOpusEncoderFor(format.Parameters);
                }

                int lossPercent = _opusLoss.LossPercent;
                if (lossPercent != _opusLossPercent)
                {
                    _opusEncoder.PacketLossPercent = lossPercent;
                    _opusLossPercent = lossPercent;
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
                    if (_opusMaxBitrate > 0 && _opusEncoder.Bitrate > _opusMaxBitrate)
                    {
                        // Not before the first frame: the bitrate the encoder picks for itself depends on how long they are.
                        _opusUncappedBitrate = _opusEncoder.Bitrate;
                        _opusEncoder.Bitrate = _opusMaxBitrate;
                    }
                    return encodedSample.Slice(0, encodedLength).ToArray();
                }
            }
            else
            {
                throw new ApplicationException($"Audio format {format.Codec} cannot be encoded.");
            }
        }

        /// <summary>
        /// Sets the OPUS encoder for what the far end's fmtp says it takes (RFC 7587 section 6.1): maxplaybackrate,
        /// maxaveragebitrate and useinbandfec.
        /// </summary>
        private void SetOpusEncoderFor(string fmtp)
        {
            SetOpusMaxBandwidth(_opusEncoder, fmtp);
            _opusEncoder.UseInbandFEC = GetFmtpValue(fmtp, "useinbandfec") == 1;

            if (_opusUncappedBitrate > 0)
            {
                _opusEncoder.Bitrate = _opusUncappedBitrate;
                _opusUncappedBitrate = 0;
            }
            int maxBitrate = GetFmtpValue(fmtp, "maxaveragebitrate");
            _opusMaxBitrate = maxBitrate == 0 ? 0 : Math.Max(maxBitrate, OPUS_MINIMUM_BITRATE);

            _opusEncoderParameters = fmtp;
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
            int maxPlaybackRate = GetFmtpValue(fmtp, "maxplaybackrate");
            return maxPlaybackRate == 0 ? OpusBandwidth.OPUS_BANDWIDTH_FULLBAND
                : maxPlaybackRate <= 8000 ? OpusBandwidth.OPUS_BANDWIDTH_NARROWBAND
                : maxPlaybackRate <= 12000 ? OpusBandwidth.OPUS_BANDWIDTH_MEDIUMBAND
                : maxPlaybackRate <= 16000 ? OpusBandwidth.OPUS_BANDWIDTH_WIDEBAND
                : maxPlaybackRate <= 24000 ? OpusBandwidth.OPUS_BANDWIDTH_SUPERWIDEBAND
                : OpusBandwidth.OPUS_BANDWIDTH_FULLBAND;
        }

        /// <summary>
        /// The value of a parameter of an fmtp, such as "minptime=10;useinbandfec=1", or 0 when it isn't there or isn't
        /// a number above 0.
        /// </summary>
        private static int GetFmtpValue(string fmtp, string name)
        {
            int value = 0;
            foreach (var parameter in (fmtp ?? string.Empty).Split(';'))
            {
                int equals = parameter.IndexOf('=');
                if (equals > 0 &&
                    parameter.Substring(0, equals).Trim().Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(parameter.Substring(equals + 1).Trim(), out int number) && number > 0)
                {
                    value = number;
                }
            }
            return value;
        }

        /// <summary>
        /// Event handler for receiving RTP packets from the remote party.
        /// </summary>
        /// <param name="encodedSample">Data received from an RTP socket.</param>
        /// <param name="format">The audio format of the encoded packets.</param>
        public short[] DecodeAudio(byte[] encodedSample, AudioFormat format)
        {
            var pcm = new short[DecodedSampleCount(encodedSample, format)];
            int written = DecodeAudio(encodedSample, format, pcm);
            return written == pcm.Length ? pcm : pcm.AsSpan(0, written).ToArray();
        }

        /// <summary>
        /// Decodes a received packet into a buffer of the caller's, so that nothing is allocated for it.
        /// </summary>
        /// <param name="encodedSample">The packet's payload.</param>
        /// <param name="format">The audio format of the encoded packets.</param>
        /// <param name="output">Where to put the decoded samples. Room for 120 ms at the format's clock
        /// rate is always enough.</param>
        /// <returns>How many samples were put in <paramref name="output"/>.</returns>
        /// <exception cref="ArgumentException">The output has no room for the packet. Nothing was decoded,
        /// so the decoder's state is as it was.</exception>
        public int DecodeAudio(ReadOnlySpan<byte> encodedSample, AudioFormat format, Span<short> output)
        {
            int count = DecodedSampleCount(encodedSample, format);
            if (count > output.Length)
            {
                throw new ArgumentException($"The output has room for {output.Length} samples, the packet decodes to {count}.", nameof(output));
            }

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

                return g722Decoder.Decode(g722DecoderState, output, encodedSample);
            }
            if (format.Codec == AudioCodecsEnum.G729)
            {
                if (_g729Decoder == null)
                {
                    _g729Decoder = new G729Decoder();
                }

                return _g729Decoder.Decode(encodedSample, output);
            }
            else if (format.Codec == AudioCodecsEnum.PCMA)
            {
                ALawDecoder.ALawToLinear(encodedSample, output);
                return count;
            }
            else if (format.Codec == AudioCodecsEnum.PCMU)
            {
                MuLawDecoder.MuLawToLinear(encodedSample, output);
                return count;
            }
            else if (format.Codec == AudioCodecsEnum.L16 || format.Codec == AudioCodecsEnum.PCM_S16LE)
            {
                // The cast leaves out half a sample at the end.
                CopyLinearSamples(MemoryMarshal.Cast<byte, short>(encodedSample), output, format.Codec);
                return count;
            }
            else if (format.Codec == AudioCodecsEnum.OPUS)
            {
                _opusDecoder ??= CreateOpusDecoder(format);

                if (encodedSample.IsEmpty)
                {
                    return 0;   // No audio: TryConcealAudio is what makes up a lost packet.
                }

                // A mono decoder: as many samples as the packet has per channel, up to 120 ms. One that
                // isn't valid counts none, and the decoder turns it down.
                Span<float> floatBuf = stackalloc float[count];
                int decoded = _opusDecoder.Decode(encodedSample, floatBuf, count, false);

                for (int i = 0; i < decoded; i++)
                {
                    var f = ClampToFloat(floatBuf[i], -1.0f, 1.0f);
                    output[i] = (short)(f * 32767);
                }

                return decoded;
            }
            else
            {
                throw new ApplicationException($"Audio format {format.Codec} cannot be decoded.");
            }
        }

        /// <summary>
        /// The samples a packet decodes to, as <see cref="DecodeAudio(ReadOnlySpan{byte}, AudioFormat, Span{short})"/>
        /// gives them out: none for an OPUS packet that isn't valid.
        /// </summary>
        internal static int DecodedSampleCount(ReadOnlySpan<byte> encodedSample, AudioFormat format)
        {
            switch (format.Codec)
            {
                case AudioCodecsEnum.G722:
                    return encodedSample.Length * 2;    // At 64 kbit/s each byte is two samples.
                case AudioCodecsEnum.G729:
                    return G729Decoder.DecodedSamples(encodedSample.Length);
                case AudioCodecsEnum.PCMA:
                case AudioCodecsEnum.PCMU:
                    return encodedSample.Length;
                case AudioCodecsEnum.L16:
                case AudioCodecsEnum.PCM_S16LE:
                    return encodedSample.Length / 2;
                case AudioCodecsEnum.OPUS:
                    return encodedSample.IsEmpty ? 0 : Math.Max(0, OpusPacketInfo.GetNumSamples(encodedSample, format.ClockRate));
                default:
                    throw new ApplicationException($"Audio format {format.Codec} cannot be decoded.");
            }
        }

        /// <summary>
        /// Makes up the audio of lost packets with the codec's own concealment, where it has one:
        /// G.729's frame erasure concealment and OPUS's packet loss concealment. Both carry on from
        /// the decoder's state and keep it in step, so call this in the lost packets' place, between
        /// the <see cref="DecodeAudio(byte[], AudioFormat)"/> calls of the packets around them. For the codecs without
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

                _opusDecoder ??= CreateOpusDecoder(format);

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

        /// <summary>
        /// Recovers the audio of a lost packet from the redundancy that the packet after it carries:
        /// OPUS's in-band FEC, which a sender adds when it is told of loss (<c>useinbandfec=1</c>, as
        /// browsers ask for). Call it in the lost packet's place, before decoding the packet after it.
        /// </summary>
        /// <param name="format">The audio format of the packets.</param>
        /// <param name="nextPacket">The packet after the lost one.</param>
        /// <param name="output">Where to put the audio, as many samples as were lost: whole 10 ms frames,
        /// no more than 120 ms. The audio the next packet carries again goes at the end of it, and any time
        /// before that is concealed.</param>
        /// <returns>True if the audio was recovered; false if the codec has no such redundancy, or the next
        /// packet doesn't carry it or carries it malformed, in which case the gap is to be concealed.</returns>
        public bool TryRecoverAudio(AudioFormat format, ReadOnlySpan<byte> nextPacket, Span<short> output)
        {
            int recoverable = RecoverableSampleCount(nextPacket, format);
            if (recoverable == 0 || output.Length < recoverable)
            {
                return false;
            }

            int tenMilliseconds = format.ClockRate / 100;
            if (output.Length % tenMilliseconds != 0 || output.Length > 12 * tenMilliseconds)
            {
                throw new ArgumentException($"OPUS recovers whole 10 ms frames ({tenMilliseconds} samples), up to 120 ms.", nameof(output));
            }

            _opusDecoder ??= CreateOpusDecoder(format);

            try
            {
                _opusDecoder.Decode(nextPacket, output, output.Length, true);
                return true;
            }
            catch (Exception)
            {
                // A packet sent malformed, by a broken or hostile sender: it throws in its own turn, as any other.
                return false;
            }
        }

        /// <summary>
        /// How many samples of the lost packet before it a packet carries again: those of one of its frames
        /// for an OPUS packet with in-band FEC (LBRR) data, as libopus's <c>opus_packet_has_lbrr</c> finds it;
        /// otherwise none.
        /// </summary>
        internal static int RecoverableSampleCount(ReadOnlySpan<byte> packet, AudioFormat format)
        {
            if (format.Codec != AudioCodecsEnum.OPUS || packet.IsEmpty ||
                OpusPacketInfo.GetEncoderMode(packet) == OpusMode.MODE_CELT_ONLY)
            {
                return 0;
            }

            byte[] first;
            try
            {
                var frames = OpusPacketInfo.ParseOpusPacket(packet).Frames;
                first = frames.Count > 0 ? frames[0] : null;
            }
            catch (Exception)
            {
                // A malformed packet carries nothing to recover; it throws in its own turn, as any other.
                return 0;
            }
            if (first == null || first.Length == 0)
            {
                return 0;
            }

            // SILK starts a frame with a voice activity bit for each of its 20 ms frames, then the LBRR bit,
            // and the same again for the side channel of a stereo packet.
            int frameSize = OpusPacketInfo.GetNumSamplesPerFrame(packet, 48000);
            int silkFrames = frameSize > 960 ? frameSize / 960 : 1;
            bool lbrr = ((first[0] >> (7 - silkFrames)) & 1) != 0;
            if (OpusPacketInfo.GetNumEncodedChannels(packet) == 2)
            {
                lbrr |= ((first[0] >> (6 - 2 * silkFrames)) & 1) != 0;
            }
            return lbrr ? OpusPacketInfo.GetNumSamplesPerFrame(packet, format.ClockRate) : 0;
        }

        /// <summary>
        /// See the comment in <see cref="EncodeAudio"/>: the library PCM convention is mono and the SDP channel count for
        /// OPUS does not describe the stream. A mono decoder downmixes any stereo stream, whereas a stereo decoder would
        /// upmix mono streams to interleaved stereo and feed double-length samples into a pipeline (resampler, sinks)
        /// that assumes mono.
        /// </summary>
        private IOpusDecoder CreateOpusDecoder(AudioFormat format) =>
            OpusDecoderFactory?.Invoke(format.ClockRate, OPUS_STREAM_CHANNELS) ??
                OpusCodecFactory.CreateDecoder(format.ClockRate, OPUS_STREAM_CHANNELS);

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

#if NET8_0_OR_GREATER
            // Swaps the bytes of whole vectors at a time.
            BinaryPrimitives.ReverseEndianness(source, destination);
#else
            for (int i = 0; i < source.Length; i++)
            {
                destination[i] = BinaryPrimitives.ReverseEndianness(source[i]);
            }
#endif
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
