//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A plugin for the SIPSorcery Softphone that answers with video:
// a moving test card, encoded as VP8, VP9 or H.264 (the softphone's iPhone app
// does only H.264), while the caller hears their own voice
// back. It counts the caller's video frames as they arrive. The smallest plugin
// that sends and receives video: the softphone packetises what it's given, so
// the plugin brings its own encoders (here SIPSorcery's managed VP8, VP9 and
// H.264 encoders; the H.264 one is for educational use, see its README).
//
// Run the softphone, turn plugins on in its Settings, run this, and allow it
// there when asked. Then make a video call to the softphone and don't answer.
//
//   dotnet run
//   dotnet run -- --profile b --size 1280x720
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 19 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using SIPSorcery.H264;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.Softphone.Plugins;
using SIPSorcery.VP9;
using SIPSorceryMedia.Abstractions;
using Vpx.Net;

// A keyframe this often, whether asked for or not: some SIP phones never ask (no RTCP feedback).
const int KeyframeSeconds = 3;

string profile = PluginProtocol.DefaultProfile;
int width = VideoTestCardSource.DEFAULT_WIDTH, height = VideoTestCardSource.DEFAULT_HEIGHT;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--profile" when i + 1 < args.Length: profile = args[++i]; break;
        case "--size" when i + 1 < args.Length && TrySize(args[i + 1], out width, out height): i++; break;
        default:
            Console.WriteLine("TestCard [--profile <softphone profile>] [--size <width>x<height>, even, 640x480 by default]");
            return;
    }
}
Console.WriteLine($"Test card for the softphone's {profile} profile: {width}×{height} VP8, VP9 or H.264. Ctrl+C to stop.");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

// Connects, and connects again whenever the softphone goes (closed, or plugins turned off), until Ctrl+C.
while (!stop.IsCancellationRequested)
{
    await using var plugin = new SoftphonePluginClient("Test card", "Answers with a moving test card, and echoes your voice.")
    {
        Profile = profile,
        // What it can send: calls offering video are answered with whichever of these the caller's
        // phone lists first (H.264 for the softphone's iPhone app, which does only that).
        VideoCodecs = [PluginProtocol.VideoCodecs.VP8, PluginProtocol.VideoCodecs.VP9, PluginProtocol.VideoCodecs.H264],
    };
    plugin.ApprovedChanged += () => Console.WriteLine("Allowed: calls you don't answer come here.");
    bool turnedDown = false;
    plugin.Denied += reason => { turnedDown = true; Console.WriteLine($"Turned down: {reason}"); };
    plugin.CallStarted += call => _ = Task.Run(() => AnswerAsync(call));
    try
    {
        await plugin.ConnectAsync(TimeSpan.FromSeconds(5), stop.Token);
    }
    catch (UnauthorizedAccessException ex)
    {
        Console.WriteLine($"Turned down: {ex.Message}");
        return;
    }
    catch (Exception ex) when (ex is TimeoutException or IOException)
    {
        Console.WriteLine("No softphone listening (is it running, with plugins on in its Settings?). Trying again in 5 s.");
        try { await Task.Delay(5000, stop.Token); } catch (OperationCanceledException) { }
        continue;
    }
    catch (OperationCanceledException) { break; }
    Console.WriteLine(plugin.Approved ? "Connected." : "Connected: allow \"Test card\" in the softphone's Settings, under Plugins.");
    await plugin.RunAsync(stop.Token);
    if (turnedDown) return;
    if (!stop.IsCancellationRequested)
    {
        Console.WriteLine("The softphone went. Trying again in 5 s.");
        try { await Task.Delay(5000, stop.Token); } catch (OperationCanceledException) { }
    }
}

async Task AnswerAsync(PluginCall call)
{
    string who = call.Name is { Length: > 0 } n ? $"{n} <{call.From}>" : call.From;
    string video = call.VideoCodec is { } v ? $"video {v}"
        : call.Offer.Video ? "no video: their phone takes none of VP8, VP9 and H.264"
        : "no video: they didn't offer any";
    Console.WriteLine($"Answering {who} ({call.Codec}, {call.SampleRate} Hz, {video}).");
    call.Ended += reason => Console.WriteLine($"Call from {who} over ({reason}).");

    // Their voice straight back, 20 ms at a time as it comes: an echo, to hear the call both ways.
    call.AudioReceived += (pcm, _) => call.SendAudio(pcm);

    // Their video, encoded: counted here. A plugin that wants the pictures decodes it (or hands it
    // to a vision model), and asks for a keyframe when it can't.
    long framesIn = 0, keyframesIn = 0;
    call.VideoReceived += (_, frame) =>
    {
        Interlocked.Increment(ref framesIn);
        if (IsKeyframe(call.VideoCodec, frame)) Interlocked.Increment(ref keyframesIn);
    };

    // Ours: the test card, encoded in the codec agreed, each frame sent as it's made, stamped on a 90 kHz clock.
    VideoTestCardSource? card = null;
    long framesOut = 0;
    (IVideoEncoder Encoder, VideoCodecsEnum Codec)? encoder = call.VideoCodec switch
    {
        PluginProtocol.VideoCodecs.VP8 => (new VP8Codec(), VideoCodecsEnum.VP8),
        PluginProtocol.VideoCodecs.VP9 => (new VP9Codec(), VideoCodecsEnum.VP9),
        PluginProtocol.VideoCodecs.H264 => (new H264Codec(), VideoCodecsEnum.H264),
        _ => null,
    };
    if (encoder is { } e)
    {
        card = new VideoTestCardSource(e.Encoder, width, height);
        card.SetVideoSourceFormat(card.GetVideoSourceFormats().First(f => f.Codec == e.Codec));
        uint ts = 0;
        card.OnVideoSourceEncodedSample += (duration, frame) =>
        {
            if (call.SendVideo(frame, ts)) Interlocked.Increment(ref framesOut);
            else card.ForceKeyFrame();   // not sent (the softphone's behind): the next must be a keyframe
            ts += duration;
        };
        // Their phone lost some of our video, or is just starting on it.
        call.KeyframeRequested += card.ForceKeyFrame;
        await card.StartVideo();
    }
    call.SetStatus(card != null ? "Sending the test card, echoing your voice" : "Echoing your voice (no video)");
    call.AddTranscript(false, card != null ? $"Test card, {width}×{height} {call.VideoCodec}, and your voice back." : "Your voice back.");

    var started = DateTime.Now;
    try
    {
        // Until they hang up: a keyframe every few seconds, and what's flowing, for the call's card.
        using var tick = new PeriodicTimer(TimeSpan.FromSeconds(KeyframeSeconds));
        while (await tick.WaitForNextTickAsync(call.EndedToken))
        {
            card?.ForceKeyFrame();
            if (card != null) call.SetStatus($"Test card out: {Interlocked.Read(ref framesOut)} frames. Your video in: {Interlocked.Read(ref framesIn)} frames");
        }
    }
    catch (OperationCanceledException) { }
    finally
    {
        if (card != null)
        {
            await card.CloseVideo();
            card.Dispose();   // and its encoder
        }
        double seconds = (DateTime.Now - started).TotalSeconds;
        string notes = card != null
            ? $"test card for {seconds:0} s: {framesOut} frames out, {framesIn} of theirs in ({keyframesIn} keyframes)"
            : $"echo for {seconds:0} s, no video";
        call.SetNotes(notes);
        Console.WriteLine($"{who}: {notes}.");
    }
}

// A frame that decodes on its own: a VP8 keyframe has its frame tag's first bit clear; a VP9 one
// says so in its uncompressed header; an H.264 access unit (Annex B, NAL units after start codes)
// has an IDR slice, NAL unit type 5.
static bool IsKeyframe(string? codec, byte[] frame)
{
    if (frame.Length == 0) return false;
    if (codec == PluginProtocol.VideoCodecs.VP8) return (frame[0] & 1) == 0;
    if (codec == PluginProtocol.VideoCodecs.VP9) return Vp9Packetiser.IsKeyFrame(frame);
    for (int i = 2; i + 1 < frame.Length; i++)
    {
        if (frame[i] == 1 && frame[i - 1] == 0 && frame[i - 2] == 0 && (frame[i + 1] & 0x1f) == 5) return true;
    }
    return false;
}

static bool TrySize(string text, out int width, out int height)
{
    width = height = 0;
    var parts = text.ToLowerInvariant().Split('x');
    return parts.Length == 2 && int.TryParse(parts[0], out width) && int.TryParse(parts[1], out height) &&
        width >= VideoTestCardSource.MINIMUM_DIMENSION && height >= VideoTestCardSource.MINIMUM_DIMENSION && width % 2 == 0 && height % 2 == 0;
}
