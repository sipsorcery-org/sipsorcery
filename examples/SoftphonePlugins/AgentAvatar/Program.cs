//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A plugin for the SIPSorcery Softphone: a talking avatar answers
// the calls the softphone gives it (ones you don't answer, by default after
// 20 s). Each call is a SIPSorcery.RealtimeAgents AgentSession: it hears the
// caller (speech recognition), answers through a model and speaks the reply,
// and on a video call its avatar, a VRM model drawn on the CPU, moves its
// mouth with the voice. The caller can talk over it to stop it.
//
// Run the softphone, turn plugins on in its Settings, run this, and allow it
// there when asked. Then call the softphone, with video, and don't answer.
//
//   dotnet run -c Release
//   dotnet run -c Release -- --profile b --avatar cartoon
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

using System.Runtime.InteropServices;
using AgentAvatar;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorcery.Softphone.Plugins;

const string PluginName = "Agent avatar";
const string DefaultAvatar = "models/male/Seed-san.vrm";   // WebRTCVrmAvatar's, copied beside the plugin
const string DefaultInstructions =
    "You answer the phone for the person whose softphone this is, who can't come to the phone right now. " +
    "You're an avatar: on a video call the caller sees your face. Be friendly and brief: one or two short " +
    "sentences at a time, in plain words, no lists, stage directions or emojis. Find out who's calling and " +
    "what it's about, answer what you can, and tell them the message will be passed on.";
const string DefaultGreeting =
    "Hello! I'm an A-I assistant answering this phone, as its owner can't come to it just now. Who's calling?";
const string Goodbye = "I'm sorry, I have to go now. Thanks for calling. Goodbye!";
const int NoteLength = 160;   // characters of what the caller said, in the call's note
var HangupGrace = TimeSpan.FromMilliseconds(400);   // after the goodbye, for the softphone to play the end of it

string profile = PluginProtocol.DefaultProfile;
string avatarName = Path.Combine(AppContext.BaseDirectory, DefaultAvatar);
string? voice = null;
string instructions = DefaultInstructions;
string greeting = DefaultGreeting;
int width = 640, height = 480, frameRate = 25;
int maxMinutes = 10;
IReadOnlyList<string> codecs = [PluginProtocol.VideoCodecs.VP8, PluginProtocol.VideoCodecs.VP9, PluginProtocol.VideoCodecs.H264];
bool verbose = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--profile" when i + 1 < args.Length: profile = args[++i]; break;
        case "--avatar" when i + 1 < args.Length: avatarName = args[++i]; break;
        case "--voice" when i + 1 < args.Length: voice = args[++i]; break;
        case "--instructions" when i + 1 < args.Length: instructions = args[++i]; break;
        case "--instructions-file" when i + 1 < args.Length: instructions = File.ReadAllText(args[++i]); break;
        case "--greeting" when i + 1 < args.Length: greeting = args[++i]; break;
        case "--size" when i + 1 < args.Length && TrySize(args[i + 1], out width, out height): i++; break;
        case "--fps" when i + 1 < args.Length && int.TryParse(args[i + 1], out frameRate) && frameRate is >= 1 and <= 30: i++; break;
        case "--codecs" when i + 1 < args.Length && PluginProtocol.VideoCodecs.Known(args[i + 1].Split(',')) is { Count: > 0 } named: codecs = named; i++; break;
        case "--max-minutes" when i + 1 < args.Length && int.TryParse(args[i + 1], out int m) && m > 0: maxMinutes = m; i++; break;
        case "--verbose": verbose = true; break;
        default:
            Console.WriteLine("""
                AgentAvatar [options]
                  --profile <name>              the softphone profile to answer for (default: default)
                  --avatar <file|cartoon|meter> a .vrm, .glb or .gltf model, or a drawn face (default: Seed-san)
                  --voice <name>                a sherpa voice folder (or the end of its name), or with ElevenLabs a voice id
                  --instructions <text>         who the agent is and what it does on a call
                  --instructions-file <path>    the same, from a file
                  --greeting <text>             what it says when it answers
                  --size <width>x<height>       the video's size, multiples of 16 (default: 640x480)
                  --fps <n>                     frames a second, 1 to 30 (default: 25)
                  --codecs <list>               the video codecs it sends, of VP8, VP9 and H264 (default: VP8,VP9,H264)
                  --max-minutes <n>             says goodbye and hangs up after this long (default: 10)
                  --verbose                     the agent library's own logging
                """);
            return;
    }
}

// Windows timers default to ~15.6 ms resolution, which stretches the avatar's 40 ms frame
// timer to ~47 ms and makes the voice's 20 ms pacing lumpy. Ask for 1 ms.
if (OperatingSystem.IsWindows()) _ = TimeBeginPeriod(1);

using var loggerFactory = LoggerFactory.Create(b => b
    .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; })
    .SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Warning));

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

// The face and the engines load before the plugin connects, so a call it takes is answered at once.
var rendererOptions = new AvatarRendererOptions { Width = width, Height = height, FrameRate = frameRate, LoggerFactory = loggerFactory };
AvatarFace face;
try
{
    face = AvatarFace.Load(avatarName, rendererOptions, loggerFactory);
}
catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or InvalidDataException)
{
    Console.WriteLine($"Couldn't load the avatar {avatarName}: {ex.Message}");
    return;
}
Console.WriteLine($"Avatar: {face.Name}, {width}x{height} at {frameRate} fps in {string.Join(", ", codecs)}{(face.Actions.Count > 0 ? $", {face.Actions.Count} actions" : "")}.");
Console.WriteLine("Loading the speech and AI engines...");
var engines = await AgentEngines.LoadAsync(voice, face.Female, loggerFactory, Console.WriteLine);
if (engines == null) return;   // no voice, and it said why
Console.WriteLine($"Voice: {engines.VoiceName}.");
Console.WriteLine($"Listening: {engines.ListeningName}.");
Console.WriteLine($"Model: {engines.ModelName}.");
Console.WriteLine($"{PluginName} for the softphone's {profile} profile. Ctrl+C to stop.");

// Connects, and connects again whenever the softphone goes (closed, or plugins turned off), until Ctrl+C.
while (!stop.IsCancellationRequested)
{
    await using var plugin = new SoftphonePluginClient(PluginName, $"A talking avatar ({face.Name}) answers, by voice and on video.")
    {
        Profile = profile,
        // What it can send: video calls are answered with whichever of these the caller's phone
        // lists first (H.264 for the softphone's iPhone app, which does only that).
        VideoCodecs = codecs,
    };
    plugin.ApprovedChanged += () => Console.WriteLine("Allowed: calls you don't answer come here.");
    bool turnedDown = false;
    plugin.Denied += reason => { turnedDown = true; Console.WriteLine($"Turned down: {reason}"); };
    plugin.CallStarted += call => _ = Task.Run(() => AnswerAsync(call, plugin));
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
        await Task.WhenAny(Task.Delay(5000, stop.Token));   // over early, without throwing, on Ctrl+C
        continue;
    }
    catch (OperationCanceledException) { break; }
    Console.WriteLine(plugin.Approved ? "Connected." : $"Connected: allow \"{PluginName}\" in the softphone's Settings, under Plugins.");
    await plugin.RunAsync(stop.Token);
    if (turnedDown) return;
    if (!stop.IsCancellationRequested)
    {
        Console.WriteLine("The softphone went. Trying again in 5 s.");
        await Task.WhenAny(Task.Delay(5000, stop.Token));
    }
}

// One call: an agent session on the pipe's media, with the avatar on the video if there is any.
async Task AnswerAsync(PluginCall call, SoftphonePluginClient plugin)
{
    string who = call.Name is { Length: > 0 } n ? $"{n} <{call.From}>" : call.From;
    void Log(string text)
    {
        Console.WriteLine(text);
        plugin.Log(text);
    }

    using var media = new PluginCallMediaStream(call);
    var renderer = media.VideoCodec is { } codec ? face.CreateRenderer(codec) : null;
    string video = media.VideoCodec is { } c ? $"{face.Name} on {c}"
        : call.Offer.Video ? $"no video: their phone takes none of {string.Join(", ", codecs)}"
        : "no video: they didn't offer any";
    Log($"Answering {who} ({call.Codec}, {call.SampleRate} Hz, {video}).");

    // The recogniser and the renderer are this call's: the session disposes them when it detaches.
    // The voice and the model are shared by every call, and stay.
    var session = new AgentSession(new AgentSessionOptions
    {
        Instructions = instructions.Trim(),
        Recognizer = engines.CreateRecognizer?.Invoke(),
        ChatClient = engines.ChatClient,
        Synthesizer = engines.Voice,
        Avatar = renderer,
        Greeting = greeting,
        LoggerFactory = loggerFactory,
    });
    int heard = 0, said = 0;
    var theySaid = new System.Text.StringBuilder();   // for the call's note in Recent
    session.OnTranscript += line =>
    {
        bool caller = line.Speaker == TranscriptSpeaker.Caller;
        if (caller)
        {
            Interlocked.Increment(ref heard);
            lock (theySaid) theySaid.Append(theySaid.Length > 0 ? " " : "").Append(line.Text.Trim());
        }
        else Interlocked.Increment(ref said);
        string text = line.Interrupted ? $"{line.Text}…" : line.Text;
        call.AddTranscript(caller, text);
        Console.WriteLine($"  {(caller ? "Caller" : "Avatar")}: {text}");
    };
    string detail = renderer != null ? $" · {face.Name}, {media.VideoCodec}" : " · voice only";
    session.OnStateChanged += state =>
    {
        string? status = state switch
        {
            AgentState.Listening => "Listening",
            AgentState.Thinking => "Thinking",
            AgentState.Speaking => "Talking",
            AgentState.Paused => "Paused",
            _ => null,
        };
        if (status != null) call.SetStatus(status + detail);
    };
    var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    session.OnFailed += ex => failed.TrySetResult(ex);

    var started = DateTime.Now;
    string? outcome = null;
    try
    {
        await session.StartAsync(media, call.EndedToken);
        // A wave as it says hello, if the model has the action.
        if (renderer is GlbAvatarRenderer glb) glb.TriggerAction("greet");

        // Until they hang up, the agent fails, or it's gone on too long.
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var onEnded = call.EndedToken.Register(() => ended.TrySetResult());
        using var tooLong = new CancellationTokenSource(TimeSpan.FromMinutes(maxMinutes));
        var timeUp = Task.Delay(Timeout.Infinite, tooLong.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        var first = await Task.WhenAny(ended.Task, failed.Task, timeUp);
        if (first == failed.Task)
        {
            outcome = "the agent failed";
            Log($"The agent on the call from {who} failed: {failed.Task.Result.Message}");
            call.Hangup();
        }
        else if (first == timeUp && call.EndReason == null)
        {
            outcome = $"hung up after {maxMinutes} min";
            session.Interrupt();
            if (renderer is GlbAvatarRenderer bye) bye.TriggerAction("Goodbye");
            call.SetStatus("Saying goodbye" + detail);
            await session.SayAsync(Goodbye, call.EndedToken);
            await Task.Delay(HangupGrace, call.EndedToken);   // the softphone's still playing the end of it
            call.Hangup();
        }
    }
    catch (OperationCanceledException) when (call.EndedToken.IsCancellationRequested)
    {
        // They hung up (or you took over) while it was starting or saying goodbye.
    }
    catch (Exception ex)
    {
        // A bug in the plugin, or an engine that wouldn't start: say what, and hang up rather
        // than leave the caller on a silent line.
        outcome = "the plugin failed";
        Log($"The call from {who} failed: {ex}");
        call.Hangup();
    }
    finally
    {
        // What it came to, for Recent: how long, and the start of what they said. Sent before the
        // session stops, which can take seconds when the model is part way through a reply: the
        // softphone waits only a couple of seconds after the call for a note.
        var length = DateTime.Now - started;
        string took = call.EndReason == PluginProtocol.EndReasons.TakenOver ? ", then you took over" : "";
        string words;
        lock (theySaid) words = theySaid.Length == 0 ? "they said nothing" : $"\u201c{Shorten(theySaid.ToString(), NoteLength)}\u201d";
        call.SetNotes($"{(int)length.TotalMinutes}:{length.Seconds:00}{took}{(outcome != null ? $", {outcome}" : "")}: {words}");

        await session.DisposeAsync();   // off the call: stops listening and talking, and disposes the renderer
        Log($"Call from {who} over ({call.EndReason ?? outcome}): {length.TotalSeconds:0} s, {heard} heard, {said} said" +
            (renderer != null ? $", {media.FramesSent} video frames." : "."));
    }
}

// The start of a long text, cut at a word, for a note.
static string Shorten(string text, int length)
{
    if (text.Length <= length) return text;
    int cut = text.LastIndexOf(' ', length);
    return text[..(cut > length / 2 ? cut : length)].TrimEnd(',', '.', ' ') + "\u2026";
}

static bool TrySize(string text, out int width, out int height)
{
    width = height = 0;
    var parts = text.ToLowerInvariant().Split('x');
    return parts.Length == 2 && int.TryParse(parts[0], out width) && int.TryParse(parts[1], out height) &&
        width >= 160 && height >= 112 && width <= 1920 && height <= 1088 && width % 16 == 0 && height % 16 == 0;
}

[DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
static extern uint TimeBeginPeriod(uint milliseconds);
