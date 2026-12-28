//-----------------------------------------------------------------------------
// Filename: SipPeer.cs
//
// Description: The SIPSorcery RTCPeerConnection under test, with the media,
// candidate and data channel bookkeeping the tests check.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
// 20 Dec 2026	Claude Code - Opus 5.5	Records track events.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// A SIPSorcery peer connection as an application would use it, plus what the tests look at:
    /// the RTP it receives, its local candidates, its data channel messages and its events. While
    /// it's connected it sends media on every stream with a local track, 50 audio packets and about
    /// 15 video frames a second, and leaves it to the library to drop what the negotiated directions
    /// don't allow.
    /// </summary>
    /// <remarks>
    /// The media is placeholder payload in the negotiated format: the browser counts the packets
    /// but isn't expected to decode them. These tests are about SDP and ICE.
    /// </remarks>
    public sealed class SipPeer : IDisposable
    {
        // A 20 ms Opus frame of silence (RFC 6716 TOC 0xF8: CELT fullband 20 ms, mono, one frame).
        private static readonly byte[] OpusSilence = { 0xF8, 0xFF, 0xFE };
        private static readonly byte[] PcmuSilence = Enumerable.Repeat((byte)0xFF, 160).ToArray();
        private static readonly byte[] PcmaSilence = Enumerable.Repeat((byte)0xD5, 160).ToArray();

        // A VP8 key frame header for 320x240 (RFC 6386 section 9.1) with a body that won't decode.
        private static readonly byte[] Vp8Frame = new byte[] { 0x50, 0x09, 0x00, 0x9D, 0x01, 0x2A, 0x40, 0x01, 0xF0, 0x00 }
            .Concat(Enumerable.Repeat((byte)0x55, 300)).ToArray();

        // An H264 IDR slice NAL unit, Annex B, with a body that won't decode.
        private static readonly byte[] H264Frame = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65, 0x88, 0x84 }
            .Concat(Enumerable.Repeat((byte)0x55, 300)).ToArray();

        private readonly ILogger _logger;
        private readonly Timer _mediaTimer;
        private readonly ConcurrentQueue<RTCIceCandidate?> _candidates = new ConcurrentQueue<RTCIceCandidate?>();
        private readonly ConcurrentDictionary<SDPMediaTypesEnum, int> _rtpReceived = new ConcurrentDictionary<SDPMediaTypesEnum, int>();
        private readonly ConcurrentQueue<RTCTrackEvent> _trackEvents = new ConcurrentQueue<RTCTrackEvent>();
        private readonly ConcurrentDictionary<string, RTCDataChannel> _channels = new ConcurrentDictionary<string, RTCDataChannel>();
        private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _messages = new ConcurrentDictionary<string, ConcurrentQueue<string>>();
        private readonly ConcurrentQueue<string> _events = new ConcurrentQueue<string>();
        private int _tick;
        private int _negotiationNeeded;
        private int _sendErrorsReported;

        public RTCPeerConnection Pc { get; }

        /// <summary>False to send no placeholder video, for a test that sends real frames itself.</summary>
        public bool SendPlaceholderVideo { get; set; } = true;

        public int NegotiationNeeded => Volatile.Read(ref _negotiationNeeded);

        public IEnumerable<string> Events => _events;

        public static List<SDPAudioVideoMediaFormat> DefaultAudioFormats() => new List<SDPAudioVideoMediaFormat>
        {
            new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 111, "opus", 48000, 2, "minptime=10;useinbandfec=1"),
            new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA)
        };

        public static List<SDPAudioVideoMediaFormat> DefaultVideoFormats() => new List<SDPAudioVideoMediaFormat>
        {
            new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000),
            new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264", 90000, 1,
                "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f")
        };

        public SipPeer(RTCConfiguration? configuration, ILogger logger)
        {
            _logger = logger;
            Pc = new RTCPeerConnection(configuration);

            Pc.onicecandidate += candidate => _candidates.Enqueue(candidate);
            Pc.onicegatheringstatechange += state =>
            {
                Log($"icegatheringstate {state}");
                if (state == RTCIceGatheringState.complete)
                {
                    // SIPSorcery has no null candidate event; complete gathering is the end-of-candidates.
                    _candidates.Enqueue(null);
                }
            };
            Pc.onnegotiationneeded += () =>
            {
                Interlocked.Increment(ref _negotiationNeeded);
                Log("negotiationneeded");
            };
            Pc.onsignalingstatechange += () => Log($"signalingstate {Pc.signalingState}");
            Pc.oniceconnectionstatechange += state => Log($"iceconnectionstate {state}");
            Pc.onconnectionstatechange += state => Log($"connectionstate {state}");
            Pc.onicecandidateerror += (candidate, error) => Log($"icecandidateerror {candidate} {error}");
            // The code of each error the browser answers a connectivity check with, which SIPSorcery's
            // own log leaves out, and the role SIPSorcery held: a 487 is a role conflict (RFC 8445
            // section 7.2.5.1).
            var iceChannel = Pc.GetRtpChannel();
            iceChannel.OnStunMessageReceived += (message, endPoint, wasRelayed) =>
            {
                if (message.Header.MessageType == STUNMessageTypesEnum.BindingErrorResponse)
                {
                    var error = message.Attributes.OfType<STUNErrorCodeAttribute>().FirstOrDefault();
                    Log($"stun {message.Header.MessageType} {error?.ErrorCode} {error?.ReasonPhrase} from {endPoint}, SIPSorcery {(iceChannel.IsController ? "controlling" : "controlled")}");
                }
            };
            Pc.ondatachannel += channel =>
            {
                Log($"datachannel {channel.label}");
                Wire(channel);
            };
            Pc.OnRtpPacketReceived += (endPoint, kind, packet) => _rtpReceived.AddOrUpdate(kind, 1, (_, n) => n + 1);
            Pc.ontrack += e =>
            {
                Log($"track {e.transceiver.kind} mid {e.transceiver.mid}");
                _trackEvents.Enqueue(e);
            };

            _mediaTimer = new Timer(SendMedia, null, 20, 20);
        }

        private void Log(string message)
        {
            _events.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {message}");
            _logger.LogDebug("SipPeer: {Message}", message);
        }

        private void Wire(RTCDataChannel channel)
        {
            _channels[channel.label] = channel;
            var received = _messages.GetOrAdd(channel.label, _ => new ConcurrentQueue<string>());
            channel.onmessage += (dc, protocol, data) => received.Enqueue(Encoding.UTF8.GetString(data));
            channel.onopen += () => Log($"datachannel-open {channel.label}");
        }

        public MediaStreamTrack AddAudio(List<SDPAudioVideoMediaFormat>? formats = null, MediaStreamStatusEnum status = MediaStreamStatusEnum.SendRecv)
        {
            var track = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats ?? DefaultAudioFormats(), status);
            Pc.addTrack(track);
            return track;
        }

        public MediaStreamTrack AddVideo(List<SDPAudioVideoMediaFormat>? formats = null, MediaStreamStatusEnum status = MediaStreamStatusEnum.SendRecv)
        {
            var track = new MediaStreamTrack(SDPMediaTypesEnum.video, false, formats ?? DefaultVideoFormats(), status);
            Pc.addTrack(track);
            return track;
        }

        public async Task<RTCDataChannel> CreateDataChannelAsync(string label, RTCDataChannelInit? init = null)
        {
            var channel = await Pc.createDataChannel(label, init).ConfigureAwait(false);
            Wire(channel);
            return channel;
        }

        public RTCSessionDescriptionInit CreateOffer(bool trickleOnly = false, bool waitForGathering = false) =>
            Pc.createOffer(new RTCOfferOptions { X_ExcludeIceCandidates = trickleOnly, X_WaitForIceGatheringToComplete = waitForGathering })
            ?? throw new InvalidOperationException("SIPSorcery createOffer returned null.");

        public RTCSessionDescriptionInit CreateAnswer(bool trickleOnly = false, bool waitForGathering = false) =>
            Pc.createAnswer(new RTCAnswerOptions { X_ExcludeIceCandidates = trickleOnly, X_WaitForIceGatheringToComplete = waitForGathering })
            ?? throw new InvalidOperationException("SIPSorcery createAnswer returned null.");

        public async Task SetLocalAsync(RTCSessionDescriptionInit description)
        {
            var result = await Pc.setLocalDescription(description).ConfigureAwait(false);
            if (result != SetDescriptionResultEnum.OK)
            {
                throw new InvalidOperationException($"SIPSorcery setLocalDescription({description.type}) failed: {result}.");
            }
        }

        public void SetRemote(RTCSessionDescriptionInit description)
        {
            var result = Pc.setRemoteDescription(description);
            if (result != SetDescriptionResultEnum.OK)
            {
                throw new InvalidOperationException($"SIPSorcery setRemoteDescription({description.type}) failed: {result}.\n{description.sdp}");
            }
        }

        public int RtpReceived(SDPMediaTypesEnum kind) => _rtpReceived.TryGetValue(kind, out int n) ? n : 0;

        /// <summary>The track events the peer connection has raised, in order.</summary>
        public IReadOnlyList<RTCTrackEvent> TrackEvents => _trackEvents.ToList();

        public IReadOnlyList<RTCIceCandidate?> TakeCandidates()
        {
            var taken = new List<RTCIceCandidate?>();
            while (_candidates.TryDequeue(out var candidate))
            {
                taken.Add(candidate);
            }
            return taken;
        }

        public RTCDataChannel? Channel(string label) => _channels.TryGetValue(label, out var channel) ? channel : null;

        public IReadOnlyList<string> Messages(string label) =>
            _messages.TryGetValue(label, out var received) ? received.ToList() : new List<string>();

        private void SendMedia(object? state)
        {
            if (Pc.connectionState != RTCPeerConnectionState.connected)
            {
                return;
            }

            bool videoTick = Interlocked.Increment(ref _tick) % 3 == 0;

            foreach (var stream in Pc.AudioStreamList.ToList())
            {
                if (stream.LocalTrack == null || stream.IsClosed)
                {
                    continue;
                }
                TrySend(() =>
                {
                    switch (stream.GetSendingFormat().Name()?.ToUpperInvariant())
                    {
                        case "OPUS":
                            stream.SendAudio(960, OpusSilence);
                            break;
                        case "PCMA":
                            stream.SendAudio(160, PcmaSilence);
                            break;
                        default:
                            stream.SendAudio(160, PcmuSilence);
                            break;
                    }
                });
            }

            if (videoTick && SendPlaceholderVideo)
            {
                foreach (var stream in Pc.VideoStreamList.ToList())
                {
                    if (stream.LocalTrack == null || stream.IsClosed)
                    {
                        continue;
                    }
                    TrySend(() => stream.SendVideo(6000,
                        string.Equals(stream.GetSendingFormat().Name(), "H264", StringComparison.OrdinalIgnoreCase) ? H264Frame : Vp8Frame));
                }
            }
        }

        private void TrySend(Action send)
        {
            try
            {
                send();
            }
            catch (Exception excp)
            {
                // A stream with no format both sides agreed (a rejected one, say) can't send. Note the
                // first of these in the log, not every 20 ms.
                if (Interlocked.Exchange(ref _sendErrorsReported, 1) == 0)
                {
                    Log($"media send error {excp.GetType().Name}: {excp.Message}");
                }
            }
        }

        public void Dispose()
        {
            _mediaTimer.Dispose();
            Pc.close();
        }
    }
}
