using SIPSorcery.Net;
using SIPSorcery.Softphone.Plugins;
using Xunit;

namespace SIPSorcery.Softphone.UnitTest;

/// <summary>
/// Video on the plugin pipe (PLUGINS.md, Video): which calls a plugin gets video on, its frames
/// and keyframe requests both ways between the softphone's host and the plugin client, and the
/// pipe dropping video for a side that stops reading. Over a real named pipe, without SIP.
/// </summary>
public class PluginVideoTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>A softphone's plugin host and a plugin connected to it, on a pipe of their own.</summary>
    private sealed class Connected : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _run;
        private readonly TaskCompletionSource<PluginCall> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PluginHost Host { get; }
        public SoftphonePluginClient Client { get; }

        private Connected(PluginHost host, SoftphonePluginClient client)
        {
            Host = host;
            Client = client;
            client.CallStarted += call => _started.TrySetResult(call);
            _run = client.RunAsync(_stop.Token);
        }

        public static async Task<Connected> StartAsync(IReadOnlyList<string> videoCodecs)
        {
            string profile = $"unittest-{Guid.NewGuid():N}";
            // Test mode (a ring time given): any plugin's allowed without asking, and nothing's saved.
            var host = new PluginHost(profile, testRingSeconds: 3);
            host.Start();
            var client = new SoftphonePluginClient("Video test") { Profile = profile, VideoCodecs = videoCodecs };
            await client.ConnectAsync(Wait);
            Assert.True(client.Approved);
            return new Connected(host, client);
        }

        /// <summary>Offers a call, and starts it if the plugin takes it: what each end then has.</summary>
        public async Task<(PluginCallLink Link, PluginCall Call)> CallAsync(bool video, string? videoCodecAgreed)
        {
            var link = await Host.OfferAsync(7, "sip:alice@example.com", "Alice", null, null, PluginProtocol.OfferReasons.Sent, video);
            Assert.NotNull(link);
            link.Start(48000, "OPUS", videoCodecAgreed);
            var call = await _started.Task.WaitAsync(Wait);
            Assert.Equal(video, call.Offer.Video);
            return (link, call);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try { await _run.WaitAsync(Wait); } catch (OperationCanceledException) { }
            await Client.DisposeAsync();
            Host.Dispose();
        }
    }

    [Fact]
    public async Task VideoFramesAndKeyframeRequestsGoBothWays()
    {
        // Codecs it doesn't know (AV1) are left out, and a name given twice counts once.
        await using var both = await Connected.StartAsync(["vp8", "AV1", "VP8"]);
        var (link, call) = await both.CallAsync(video: true, videoCodecAgreed: PluginProtocol.VideoCodecs.VP8);
        Assert.Equal([PluginProtocol.VideoCodecs.VP8], link.VideoCodecs);
        Assert.Equal(PluginProtocol.VideoCodecs.VP8, call.VideoCodec);

        // The plugin's frame reaches the softphone as it was sent, with the plugin's timestamp.
        var fromPlugin = new TaskCompletionSource<(uint Ts, byte[] Frame)>(TaskCreationOptions.RunContinuationsAsynchronously);
        link.Video += (ts, frame) => fromPlugin.TrySetResult((ts, frame));
        Assert.True(call.SendVideo(new byte[] { 0x10, 0x02, 0x00, 0x9d }, 123456u));
        var sent = await fromPlugin.Task.WaitAsync(Wait);
        Assert.Equal(123456u, sent.Ts);
        Assert.Equal(new byte[] { 0x10, 0x02, 0x00, 0x9d }, sent.Frame);

        // The caller's frame reaches the plugin, with its RTP timestamp.
        var toPlugin = new TaskCompletionSource<(uint Ts, byte[] Frame)>(TaskCreationOptions.RunContinuationsAsynchronously);
        call.VideoReceived += (ts, frame) => toPlugin.TrySetResult((ts, frame));
        Assert.True(link.SendVideo(uint.MaxValue, [0x31, 0x32]));
        var received = await toPlugin.Task.WaitAsync(Wait);
        Assert.Equal(uint.MaxValue, received.Ts);
        Assert.Equal(new byte[] { 0x31, 0x32 }, received.Frame);

        // The caller's phone wants a keyframe of the plugin's video...
        var wanted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        call.KeyframeRequested += () => wanted.TrySetResult();
        link.KeyframeWanted();
        await wanted.Task.WaitAsync(Wait);

        // ...and the plugin wants one of the caller's.
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        link.KeyframeAsked += () => asked.TrySetResult();
        call.RequestKeyframe();
        await asked.Task.WaitAsync(Wait);
    }

    /// <summary>
    /// No video unless both want it: a plugin that sends none (as every version 1 plugin) gets
    /// none on a video call, and one that does gets none on an audio call. Either way it can't
    /// send any.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task NoVideoUnlessThePluginSendsItAndTheCallerOfferedIt(bool pluginSendsVideo, bool callerOfferedVideo)
    {
        await using var both = await Connected.StartAsync(pluginSendsVideo ? [PluginProtocol.VideoCodecs.H264] : []);
        var (link, call) = await both.CallAsync(callerOfferedVideo, videoCodecAgreed: null);
        Assert.Empty(link.VideoCodecs);
        Assert.Null(call.VideoCodec);
        Assert.False(call.SendVideo(new byte[] { 1, 2, 3 }));
    }

    [Fact]
    public void VideoBodiesReadBackAsWritten()
    {
        var body = PluginProtocol.VideoBody(42, 0xfedcba98, new byte[] { 0, 0, 0, 1, 0x67 });
        Assert.True(PluginProtocol.TryReadVideo(body, out int id, out uint ts, out var frame));
        Assert.Equal(42, id);
        Assert.Equal(0xfedcba98, ts);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x67 }, frame);

        // A call id and timestamp with no frame isn't a video frame.
        Assert.False(PluginProtocol.TryReadVideo(PluginProtocol.VideoBody(42, 1, []), out _, out _, out _));
    }

    [Fact]
    public void KnownVideoCodecsKeepTheirOrderAndSpelling()
    {
        Assert.Equal(["VP8", "H264", "VP9"], PluginProtocol.VideoCodecs.Known(["vp8", null, "AV1", " h264 ", "VP8", "vp9"]));
        Assert.Empty(PluginProtocol.VideoCodecs.Known(null));
    }

    /// <summary>A stream whose writes never finish: the other side has stopped reading.</summary>
    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => Thread.Sleep(Timeout.Infinite);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(Task.Delay(Timeout.Infinite, cancellationToken));
    }

    [Fact]
    public void VideoIsDroppedForASideThatStopsReading()
    {
        var frames = new PluginFrameStream(new StalledStream());
        int sent = 0;
        for (int i = 0; i < PluginFrameStream.MaxQueuedVideoFrames + 10; i++)
        {
            if (frames.SendVideo(1, (uint)i * 3000, new byte[100])) sent++;
        }
        // The writer may have taken the first off the queue before it stalled.
        Assert.InRange(sent, PluginFrameStream.MaxQueuedVideoFrames, PluginFrameStream.MaxQueuedVideoFrames + 1);
        Assert.Equal(PluginFrameStream.MaxQueuedVideoFrames + 10 - sent, frames.DroppedVideoFrames);
        // Audio has a queue of its own: video waiting doesn't stop it.
        Assert.True(frames.SendAudio(1, 8000, new short[160]));
    }

    /// <summary>
    /// A plugin's call offers only the video codecs the plugin sends, in its order, VP9 among them;
    /// none of ours, no video. Our own calls keep to H.264 and VP8.
    /// </summary>
    [Fact]
    public void AVideoTrackCanBeLimitedToAPluginsCodecs()
    {
        var rtp = new RTPSession(new RtpSessionConfig());
        var none = new RTPSession(new RtpSessionConfig());
        var ours = new RTPSession(new RtpSessionConfig());
        var vp9 = new RTPSession(new RtpSessionConfig());
        try
        {
            MediaRelay.AddVideoTrack(rtp, ["VP8", "H264"]);
            Assert.Equal(["VP8", "H264"], rtp.VideoLocalTrack.Capabilities.Select(f => f.Name()));

            MediaRelay.AddVideoTrack(vp9, ["VP9", "VP8"]);
            Assert.Equal(["VP9", "VP8"], vp9.VideoLocalTrack.Capabilities.Select(f => f.Name()));
            // Not 98: the softphone's real-time text has that.
            Assert.Equal(104, vp9.VideoLocalTrack.Capabilities[0].ID);

            MediaRelay.AddVideoTrack(none, ["AV1"]);
            Assert.False(none.HasVideo);

            MediaRelay.AddVideoTrack(ours);
            Assert.Equal(["H264", "VP8"], ours.VideoLocalTrack.Capabilities.Select(f => f.Name()));
        }
        finally
        {
            rtp.Close(null);
            none.Close(null);
            ours.Close(null);
            vp9.Close(null);
        }
    }
}
