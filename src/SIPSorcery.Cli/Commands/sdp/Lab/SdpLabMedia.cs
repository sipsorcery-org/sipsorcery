//-----------------------------------------------------------------------------
// Filename: SdpLabMedia.cs
//
// Description: What an sdp lab session sends, so that there are packets to hold
// against what was negotiated: a quiet 440 Hz tone on each audio stream, and
// the library's test card on each video one, in whatever format the stream
// sends. It's an application like any other here: it goes on giving the
// session its media when a stream is on hold, and what leaves is the library's
// doing.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for SDP inspector step 6.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Diagnostics;
using SIPSorcery.AV1;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.VP9;
using SIPSorceryMedia.Abstractions;
using Vpx.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpLabMedia : IDisposable
{
    private const int TONE_HZ = 440;
    private const int TONE_PEAK = 3277;             // 20 dB under full scale: somebody may be listening to it.
    private const int TONE_FRAME_MILLISECONDS = 20;
    private const int TONE_MOST_FRAMES_BEHIND = 10;

    private const int CARD_WIDTH = 320;
    private const int CARD_HEIGHT = 240;
    private const int CARD_FRAMES_PER_SECOND = 10;

    private readonly RTPSession _session;
    private readonly Action<string> _failed;
    private readonly object _lock = new();
    private readonly Dictionary<MediaStream, Tone> _tones = new();
    private readonly Dictionary<MediaStream, Card> _cards = new();
    private readonly HashSet<string> _failures = new();
    private readonly Stopwatch _toneClock = Stopwatch.StartNew();
    private readonly Timer _toneTimer;
    private long _toneFrames;
    private bool _disposed;

    /// <param name="failed">Told, once for each reason, when a stream's media couldn't be made or sent.</param>
    public SdpLabMedia(RTPSession session, Action<string> failed)
    {
        _session = session;
        _failed = failed;
        _toneTimer = new Timer(_ => SendTones(), null, TONE_FRAME_MILLISECONDS, TONE_FRAME_MILLISECONDS);
        session.OnKeyFrameRequestedByIndex += OnKeyFrameRequested;
    }

    /// <summary>Whether there's an encoder here for the format a stream sends: null if it has none to send.</summary>
    public static bool? HasEncoder(MediaStream stream)
    {
        if (!TryGetFormat(stream, out var format))
        {
            return null;
        }

        return stream.MediaType == SDPMediaTypesEnum.audio
            ? new AudioEncoder(includeLinearFormats: true, includeOpus: true).SupportedFormats.Any(x => x.Codec == format.ToAudioFormat().Codec)
            : format.ToVideoFormat().Codec is VideoCodecsEnum.VP8 or VideoCodecsEnum.VP9 or VideoCodecsEnum.AV1;
    }

    private static bool TryGetFormat(MediaStream stream, out SDPAudioVideoMediaFormat format)
    {
        format = SDPAudioVideoMediaFormat.Empty;

        if ((stream.MediaType != SDPMediaTypesEnum.audio && stream.MediaType != SDPMediaTypesEnum.video) || stream.LocalTrack == null)
        {
            return false;
        }

        try
        {
            format = stream.GetSendingFormat();
            return !format.IsEmpty();
        }
        catch (ApplicationException)
        {
            // No format in common: there's nothing it can send.
            return false;
        }
    }

    /// <summary>
    /// Starts and stops each stream's media as the session's connected, and takes up a format that's changed. Called
    /// once a second, and after a description.
    /// </summary>
    public void Update()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var snapshot = _session.GetMediaSnapshot();

            foreach (var stream in _session.AudioStreamList.Cast<MediaStream>().Concat(_session.VideoStreamList).ToList())
            {
                var shown = snapshot.Streams.FirstOrDefault(x => x.Kind == stream.MediaType && x.Index == stream.Index);
                var isUp = shown?.RemoteStatus != null && SdpPacketWatch.IsUp(_session, shown);
                var format = isUp && HasEncoder(stream) == true && TryGetFormat(stream, out var found) ? found : SDPAudioVideoMediaFormat.Empty;

                if (stream.MediaType == SDPMediaTypesEnum.audio)
                {
                    UpdateTone(stream, format);
                }
                else
                {
                    UpdateCard(stream, format);
                }
            }
        }
    }

    private void UpdateTone(MediaStream stream, SDPAudioVideoMediaFormat format)
    {
        if (!_tones.TryGetValue(stream, out var tone))
        {
            if (format.IsEmpty())
            {
                return;
            }

            _tones.Add(stream, tone = new Tone((AudioStream)stream));
        }

        tone.Format = format.IsEmpty() ? null : format.ToAudioFormat();
    }

    private void UpdateCard(MediaStream stream, SDPAudioVideoMediaFormat format)
    {
        if (!_cards.TryGetValue(stream, out var card))
        {
            if (format.IsEmpty())
            {
                return;
            }

            _cards.Add(stream, card = new Card((VideoStream)stream, x => Failed(stream, x)));
        }

        card.SetFormat(format.IsEmpty() ? null : format.ToVideoFormat());
    }

    /// <summary>The frames of tone that are due, on every audio stream that's sending one.</summary>
    private void SendTones()
    {
        // A tick that comes while the last is still encoding leaves its frames for the next.
        if (!Monitor.TryEnter(_lock))
        {
            return;
        }

        try
        {
            if (_disposed)
            {
                return;
            }

            var due = _toneClock.ElapsedMilliseconds / TONE_FRAME_MILLISECONDS;
            _toneFrames = Math.Max(_toneFrames, due - TONE_MOST_FRAMES_BEHIND);

            for (; _toneFrames < due; _toneFrames++)
            {
                foreach (var (stream, tone) in _tones)
                {
                    try
                    {
                        tone.Send();
                    }
                    catch (Exception excp)
                    {
                        tone.Format = null;
                        Failed(stream, excp.Message);
                    }
                }
            }
        }
        finally
        {
            Monitor.Exit(_lock);
        }
    }

    private void Failed(MediaStream stream, string why)
    {
        var text = $"The lab couldn't send its {stream.MediaType}: {why}";

        lock (_failures)
        {
            if (!_failures.Add(text))
            {
                return;
            }
        }

        // Not on this thread, which has the lock that a watch holding the trace's may be waiting for.
        ThreadPool.QueueUserWorkItem(_ => _failed(text));
    }

    private void OnKeyFrameRequested(int index, SDPMediaTypesEnum kind)
    {
        Card? card;

        lock (_lock)
        {
            card = _cards.FirstOrDefault(x => x.Key.MediaType == kind && x.Key.Index == index).Value;
        }

        card?.ForceKeyFrame();
    }

    public void Dispose()
    {
        List<Card> cards;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            cards = _cards.Values.ToList();
        }

        _session.OnKeyFrameRequestedByIndex -= OnKeyFrameRequested;
        _toneTimer.Dispose();

        // Outside the lock: a card finishes the frame it's on first.
        foreach (var card in cards)
        {
            card.Dispose();
        }
    }

    /// <summary>A stream's tone, a frame at a time.</summary>
    private sealed class Tone
    {
        private readonly AudioStream _stream;
        private readonly AudioEncoder _encoder = new(includeLinearFormats: true, includeOpus: true);
        private double _phase;

        public Tone(AudioStream stream)
        {
            _stream = stream;
        }

        /// <summary>What to send it in, or null for none.</summary>
        public AudioFormat? Format { get; set; }

        public void Send()
        {
            if (Format is not AudioFormat format)
            {
                return;
            }

            var pcm = new short[format.ClockRate * TONE_FRAME_MILLISECONDS / 1000];

            for (int i = 0; i < pcm.Length; i++)
            {
                pcm[i] = (short)(TONE_PEAK * Math.Sin(_phase));
                _phase = (_phase + 2 * Math.PI * TONE_HZ / format.ClockRate) % (2 * Math.PI);
            }

            var encoded = _encoder.EncodeAudio(pcm, format);

            if (encoded?.Length > 0)
            {
                _stream.SendAudio((uint)(format.RtpClockRate * TONE_FRAME_MILLISECONDS / 1000), encoded);
            }
        }
    }

    /// <summary>A stream's test card, on the card's own timer.</summary>
    private sealed class Card : IDisposable
    {
        private readonly VideoTestCardSource _source;
        private VideoFormat? _format;
        private bool _started;

        public Card(VideoStream stream, Action<string> failed)
        {
            _source = new VideoTestCardSource(new IVideoEncoder[] { new VP8Codec(), new VP9Codec(), new AV1VideoEncoder() }, CARD_WIDTH, CARD_HEIGHT);
            _source.SetFrameRate(CARD_FRAMES_PER_SECOND);
            _source.OnVideoSourceEncodedSample += (duration, sample) => stream.SendVideo(duration, sample);
            _source.OnVideoSourceError += x => failed(x);
        }

        /// <summary>What to send it in, or null for none. Whatever it starts with is a key frame.</summary>
        public void SetFormat(VideoFormat? format)
        {
            if (format is not VideoFormat next)
            {
                if (_format != null)
                {
                    _format = null;
                    _ = _source.PauseVideo();
                }

                return;
            }

            if (_format is VideoFormat now && now.Codec == next.Codec && now.FormatID == next.FormatID)
            {
                return;
            }

            var wasPaused = _format == null;
            _format = next;
            _source.SetVideoSourceFormat(next);
            _source.ForceKeyFrame();

            if (!_started)
            {
                _started = true;
                _ = _source.StartVideo();
            }
            else if (wasPaused)
            {
                _ = _source.ResumeVideo();
            }
        }

        public void ForceKeyFrame() => _source.ForceKeyFrame();

        public void Dispose() => _source.Dispose();
    }
}
