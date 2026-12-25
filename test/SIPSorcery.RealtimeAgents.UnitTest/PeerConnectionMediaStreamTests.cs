//-----------------------------------------------------------------------------
// Filename: PeerConnectionMediaStreamTests.cs
//
// Description: Tests for the continuous audio clock and the peer connection
// media stream, including a loopback call between two peer connections.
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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents.Internal;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public class AudioFrameClockTests
{
    private readonly List<(short[] Pcm, int Rate)> _sent = new();

    private AudioFrameClock CreateClock(int rateHz) =>
        new(rateHz, (pcm, rate) => _sent.Add((pcm, rate)), NullLogger.Instance);

    [Fact]
    public void SendsSilenceWhenNothingIsQueued()
    {
        using var clock = CreateClock(48000);

        Assert.Equal(1, clock.Pump(TimeSpan.Zero));
        Assert.Equal(0, clock.Pump(TimeSpan.FromMilliseconds(19)));
        Assert.Equal(1, clock.Pump(TimeSpan.FromMilliseconds(20)));

        Assert.Equal(2, _sent.Count);
        Assert.All(_sent, f => Assert.Equal(960, f.Pcm.Length));
        Assert.All(_sent, f => Assert.Equal(48000, f.Rate));
        Assert.All(_sent, f => Assert.All(f.Pcm, s => Assert.Equal(0, s)));
    }

    [Fact]
    public void PadsTheLastSpeechFrameWithSilence()
    {
        using var clock = CreateClock(8000);
        var speech = Enumerable.Range(1, 240).Select(i => (short)i).ToArray(); // 30 ms

        clock.Write(speech);
        clock.Pump(TimeSpan.Zero);
        clock.Pump(TimeSpan.FromMilliseconds(20));

        Assert.Equal(speech.Take(160), _sent[0].Pcm);
        Assert.Equal(speech.Skip(160), _sent[1].Pcm.Take(80));
        Assert.All(_sent[1].Pcm.Skip(80), s => Assert.Equal(0, s));
        Assert.Equal(0, clock.QueuedSamples);
    }

    [Fact]
    public void CatchesUpAfterAStallButNotWithABurst()
    {
        using var clock = CreateClock(8000);

        Assert.Equal(AudioFrameClock.MaxCatchUpFrames, clock.Pump(TimeSpan.FromSeconds(1)));
        Assert.Equal(0, clock.Pump(TimeSpan.FromSeconds(1)));
        Assert.Equal(1, clock.Pump(TimeSpan.FromMilliseconds(1020)));
    }

    [Fact]
    public void DropsTheOldestSpeechBeyondTheCap()
    {
        using var clock = CreateClock(8000);
        var speech = Enumerable.Range(0, 2400).Select(i => (short)(i % 30000)).ToArray(); // 300 ms

        clock.Write(speech);

        int cap = 8000 * AudioFrameClock.MaxQueuedMilliseconds / 1000;
        Assert.Equal(cap, clock.QueuedSamples);
        clock.Pump(TimeSpan.Zero);
        Assert.Equal(speech.Skip(2400 - cap).Take(160), _sent[0].Pcm);
    }

    [Fact]
    public void WrapsAroundTheQueue()
    {
        using var clock = CreateClock(8000);
        var expected = new List<short>();
        short next = 1;

        // Write and drain in uneven steps so reads and writes straddle the ring's end.
        for (int step = 0; step < 40; step++)
        {
            var chunk = Enumerable.Range(0, 150).Select(_ => next++).ToArray();
            expected.AddRange(chunk);
            clock.Write(chunk);
            clock.Pump(TimeSpan.FromMilliseconds(step * 20));
        }

        clock.Pump(TimeSpan.FromMilliseconds(40 * 20));
        var received = _sent.SelectMany(f => f.Pcm).Where(s => s != 0).ToList();
        Assert.Equal(expected, received);
    }

    [Fact]
    public void ChangingTheRateDropsTheQueueAndResizesFrames()
    {
        using var clock = CreateClock(48000);
        clock.Write(TestAudio.Tone(100, 48000));

        clock.SetSampleRate(8000);

        Assert.Equal(0, clock.QueuedSamples);
        clock.Pump(TimeSpan.Zero);
        Assert.Equal(160, _sent[0].Pcm.Length);
        Assert.Equal(8000, _sent[0].Rate);
    }

    [Fact]
    public async Task RunsInRealTimeOnItsOwnThread()
    {
        int frames = 0;
        using var clock = new AudioFrameClock(8000, (_, _) => Interlocked.Increment(ref frames), NullLogger.Instance);

        var running = Stopwatch.StartNew();
        clock.Start();
        await Task.Delay(400);
        clock.Stop();
        running.Stop();
        int atStop = Volatile.Read(ref frames);
        await Task.Delay(100);

        // 20 or 21 at exactly real time. At most a frame at the start and one every 20 ms for as long as it ran: on a
        // busy machine the delay is longer.
        Assert.InRange(atStop, 14, (int)(running.ElapsedMilliseconds / AudioFrameClock.FrameMilliseconds) + 1);
        Assert.Equal(atStop, Volatile.Read(ref frames));
        Assert.False(clock.IsRunning);
    }
}

public class PeerConnectionMediaStreamTests
{
    private static readonly VideoFormat Vp8 = new(VideoCodecsEnum.VP8, 96);

    [Theory]
    [InlineData('0', 0)]
    [InlineData('9', 9)]
    [InlineData('*', 10)]
    [InlineData('#', 11)]
    [InlineData('A', 12)]
    [InlineData('D', 15)]
    public void MapsTonesToEvents(char tone, byte eventId)
    {
        Assert.Equal(eventId, PeerConnectionMediaStream.ToneToEvent(tone));
        Assert.Equal(tone, PeerConnectionMediaStream.EventToTone(eventId));
    }

    [Fact]
    public void RejectsWhatIsNotATone()
    {
        Assert.Null(PeerConnectionMediaStream.ToneToEvent('x'));
        Assert.Null(PeerConnectionMediaStream.EventToTone(16));
        Assert.Equal((byte)12, PeerConnectionMediaStream.ToneToEvent('a'));
    }

    [Fact]
    public void AdvertisesVideoOnlyWhenItHasATrack()
    {
        using var audioOnlyPc = new RTCPeerConnection();
        using var audioOnly = new PeerConnectionMediaStream(audioOnlyPc);
        using var withVideoPc = new RTCPeerConnection();
        using var withVideo = new PeerConnectionMediaStream(withVideoPc, new PeerConnectionMediaStreamOptions { VideoFormats = [Vp8] });

        Assert.Equal(AgentMediaCapabilities.Dtmf, audioOnly.Capabilities);
        Assert.False(audioOnly.SetVideoSource(new FakeAvatarRenderer()));
        Assert.Equal(AgentMediaCapabilities.Dtmf | AgentMediaCapabilities.Video, withVideo.Capabilities);
        Assert.Equal(48000, audioOnly.OutputSampleRateHz); // Opus is offered first.
    }

    [Fact]
    public async Task TakesTheNegotiatedFormats()
    {
        using var caller = new RTCPeerConnection();
        caller.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));
        caller.addTrack(new MediaStreamTrack(new List<VideoFormat> { Vp8 }, MediaStreamStatusEnum.RecvOnly));
        using var agentPc = new RTCPeerConnection();
        using var stream = new PeerConnectionMediaStream(agentPc, new PeerConnectionMediaStreamOptions { VideoFormats = [Vp8] });
        var avatar = new FakeAvatarRenderer();
        Assert.True(stream.SetVideoSource(avatar));
        Assert.Null(avatar.SelectedFormat);

        var offer = caller.createOffer();
        await caller.setLocalDescription(offer);
        Assert.Equal(SetDescriptionResultEnum.OK, agentPc.setRemoteDescription(offer));

        Assert.Equal(8000, stream.OutputSampleRateHz);
        Assert.Equal(AudioCodecsEnum.PCMU, stream.SendFormat.Codec);
        Assert.Equal(VideoCodecsEnum.VP8, stream.VideoFormat?.Codec);
        Assert.Equal(VideoCodecsEnum.VP8, avatar.SelectedFormat?.Codec);
        Assert.True(avatar.HasEncodedVideoSubscribers());

        Assert.True(stream.SetVideoSource(null));
        Assert.False(avatar.HasEncodedVideoSubscribers());
    }

    [Fact]
    public void DropsSpeechBeforeTheCallConnects()
    {
        using var pc = new RTCPeerConnection();
        using var stream = new PeerConnectionMediaStream(pc);

        stream.SendAudio(new AudioSegment(TestAudio.Tone(100, 48000), 48000));

        Assert.Equal(0, stream.QueuedMilliseconds);
    }

    /// <summary>
    /// A real call between two peer connections over loopback: silence flows as
    /// soon as it connects, agent speech reaches the caller, caller audio
    /// reaches the agent decoded at 48 kHz, and DTMF crosses both ways.
    /// </summary>
    [Fact]
    public async Task CarriesAudioAndDtmfOverALoopbackCall()
    {
        var callerConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agentConnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var caller = new RTCPeerConnection();
        caller.addTrack(new MediaStreamTrack(new List<AudioFormat> { AudioCommonlyUsedFormats.OpusWebRTC }, MediaStreamStatusEnum.SendRecv));
        caller.onconnectionstatechange += s => { if (s == RTCPeerConnectionState.connected) { callerConnected.TrySetResult(); } };

        using var agentPc = new RTCPeerConnection();
        using var stream = new PeerConnectionMediaStream(agentPc);
        agentPc.onconnectionstatechange += s => { if (s == RTCPeerConnectionState.connected) { agentConnected.TrySetResult(); } };

        // What the caller hears, decoded.
        var callerDecoder = new AudioEncoder(includeOpus: true);
        int framesHeard = 0, loudSamplesHeard = 0;
        caller.OnAudioFrameReceived += frame =>
        {
            var pcm = callerDecoder.DecodeAudio(frame.EncodedAudio, frame.AudioFormat);
            Interlocked.Increment(ref framesHeard);
            Interlocked.Add(ref loudSamplesHeard, pcm.Count(s => Math.Abs((int)s) > 2000));
        };
        var callerTones = new ConcurrentQueue<byte>();
        caller.OnRtpEvent += (_, evt, _) => callerTones.Enqueue(evt.EventID);

        // What the agent hears.
        int agentLoudSamples = 0, agentWrongRate = 0;
        stream.OnAudioReceived += segment =>
        {
            if (segment.SampleRateHz != 48000)
            {
                Interlocked.Increment(ref agentWrongRate);
            }
            int loud = 0;
            foreach (var s in segment.Pcm16.Span)
            {
                if (Math.Abs((int)s) > 2000)
                {
                    loud++;
                }
            }
            Interlocked.Add(ref agentLoudSamples, loud);
        };
        var agentTones = new ConcurrentQueue<char>();
        stream.OnDtmfReceived += agentTones.Enqueue;

        var offer = caller.createOffer();
        await caller.setLocalDescription(offer);
        Assert.Equal(SetDescriptionResultEnum.OK, agentPc.setRemoteDescription(offer));
        var answer = agentPc.createAnswer();
        await agentPc.setLocalDescription(answer);
        Assert.Equal(SetDescriptionResultEnum.OK, caller.setRemoteDescription(answer));

        await Task.WhenAll(callerConnected.Task, agentConnected.Task).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(48000, stream.OutputSampleRateHz);

        // Silence flows with no speech queued.
        await TestAudio.WaitUntil(() => Volatile.Read(ref framesHeard) >= 5, "silence frames");
        Assert.Equal(0, Volatile.Read(ref loudSamplesHeard));

        // Agent speech, written the way the session writes it: 20 ms frames in real time.
        var tone = TestAudio.Tone(400, 48000, amplitude: 12000);
        var started = TestAudio.Clock.Elapsed;
        for (int offset = 0, n = 0; offset < tone.Length; offset += 960, n++)
        {
            stream.SendAudio(new AudioSegment(tone.AsMemory(offset, 960), 48000));
            var due = started + TimeSpan.FromMilliseconds((n + 1) * 20) - TestAudio.Clock.Elapsed;
            if (due > TimeSpan.Zero)
            {
                await Task.Delay(due);
            }
        }
        await TestAudio.WaitUntil(() => Volatile.Read(ref loudSamplesHeard) > 48000 * 300 / 1000, "the caller to hear the agent");
        Assert.InRange(stream.QueuedMilliseconds, 0, 100);

        // Caller audio.
        var callerEncoder = new AudioEncoder(includeOpus: true);
        var callerTone = TestAudio.Tone(200, 48000, amplitude: 12000);
        for (int offset = 0; offset < callerTone.Length; offset += 960)
        {
            caller.SendAudio(960, callerEncoder.EncodeAudio(callerTone.AsSpan(offset, 960).ToArray(), AudioCommonlyUsedFormats.OpusWebRTC));
            await Task.Delay(20);
        }
        await TestAudio.WaitUntil(() => Volatile.Read(ref agentLoudSamples) > 48000 * 100 / 1000, "the agent to hear the caller");
        Assert.Equal(0, Volatile.Read(ref agentWrongRate));

        // DTMF both ways.
        await caller.SendDtmf(5, CancellationToken.None);
        await TestAudio.WaitUntil(() => agentTones.Count > 0, "the agent to hear a key press");
        await stream.SendDtmfAsync('#');
        await TestAudio.WaitUntil(() => callerTones.Contains((byte)11), "the caller to hear a key press");
        await Task.Delay(100);
        Assert.Equal(new[] { '5' }, agentTones.ToArray());

        stream.Dispose();
        // What was sent, not what the caller hears: frames sent before the dispose can still be on their way.
        ushort lastSent = agentPc.AudioStream.RtcpSession.LastSeqNum;
        await Task.Delay(200);
        Assert.Equal(lastSent, agentPc.AudioStream.RtcpSession.LastSeqNum);

        agentPc.close();
        caller.close();
    }
}
