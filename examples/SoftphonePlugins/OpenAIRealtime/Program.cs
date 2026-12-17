//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A plugin for the SIPSorcery Softphone: an OpenAI Realtime voice
// agent answers the calls the softphone gives it (ones you don't answer, by
// default after 20 s). The caller's audio goes to an OpenAI Realtime session
// over a WebSocket, and the model's voice comes back to the caller.
//
// Run the softphone, turn plugins on in its Settings, run this, and allow it
// there when asked. Then call the softphone and don't answer.
//
//   set OPENAI_API_KEY=<your key>
//   dotnet run
//   dotnet run -- --profile b --voice cedar --instructions "You answer the phone for Bob's Bikes."
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 17 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using OpenAIRealtimePlugin;
using SIPSorcery.Softphone.Plugins;

const string PluginName = "OpenAI Realtime";
const string DefaultEndpoint = "wss://api.openai.com/v1/realtime";
const string DefaultModel = "gpt-realtime-2.1";
const string DefaultVoice = "marin";
const string DefaultTranscriptionModel = "gpt-transcribe";
const string DefaultInstructions = "You answer the phone for the person whose softphone this is, who can't come to the phone right now. Be friendly and brief. Find out who's calling and what it's about, answer what you can, and tell them the message will be passed on.";

string profile = PluginProtocol.DefaultProfile;
string endpoint = DefaultEndpoint;
string model = DefaultModel;
string voice = DefaultVoice;
string? transcription = DefaultTranscriptionModel;
string instructions = DefaultInstructions;
int maxMinutes = 10;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--profile" when i + 1 < args.Length: profile = args[++i]; break;
        case "--model" when i + 1 < args.Length: model = args[++i]; break;
        case "--voice" when i + 1 < args.Length: voice = args[++i]; break;
        case "--instructions" when i + 1 < args.Length: instructions = args[++i]; break;
        case "--instructions-file" when i + 1 < args.Length: instructions = File.ReadAllText(args[++i]); break;
        case "--transcription" when i + 1 < args.Length:
            transcription = args[++i];
            if (transcription is "none" or "") transcription = null;
            break;
        case "--max-minutes" when i + 1 < args.Length && int.TryParse(args[i + 1], out int m) && m > 0: maxMinutes = m; i++; break;
        case "--endpoint" when i + 1 < args.Length: endpoint = args[++i]; break;
        default:
            Console.WriteLine("""
                OpenAIRealtime [options]          (the API key comes from OPENAI_API_KEY)
                  --profile <name>                the softphone profile to answer for (default: default)
                  --model <name>                  the Realtime model (default: gpt-realtime-2.1)
                  --voice <name>                  marin, cedar, alloy, ash, ballad, coral, echo, sage, shimmer or verse (default: marin)
                  --instructions <text>           who the agent is and what it does on a call
                  --instructions-file <path>      the same, from a file
                  --transcription <model|none>    writes down the caller's side for the call card (default: gpt-transcribe)
                  --max-minutes <n>               hangs up a call after this long (default: 10)
                  --endpoint <wss url>            a Realtime endpoint other than OpenAI's
                """);
            return;
    }
}

string? apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
if (string.IsNullOrWhiteSpace(apiKey))
{
    Console.WriteLine("Set your OpenAI API key first: set OPENAI_API_KEY=<your key> (PowerShell: $env:OPENAI_API_KEY = \"<your key>\").");
    return;
}
if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri) || endpointUri.Scheme is not ("wss" or "ws"))
{
    Console.WriteLine($"The endpoint must be a ws:// or wss:// URL: {endpoint}");
    return;
}

var options = new RealtimeOptions
{
    Endpoint = endpointUri,
    ApiKey = apiKey.Trim(),
    Model = model,
    Voice = voice,
    Instructions = instructions.Trim(),
    TranscriptionModel = transcription,
    MaxDuration = TimeSpan.FromMinutes(maxMinutes),
};
Console.WriteLine($"{PluginName} for the softphone's {profile} profile: {model}, voice {voice}. Ctrl+C to stop.");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

// Connects, and connects again whenever the softphone goes (closed, or plugins turned off), until Ctrl+C.
while (!stop.IsCancellationRequested)
{
    await using var plugin = new SoftphonePluginClient(PluginName, $"An OpenAI voice agent ({model}) answers the call.") { Profile = profile };
    plugin.ApprovedChanged += () => Console.WriteLine("Allowed: calls you don't answer come here.");
    bool turnedDown = false;
    plugin.Denied += reason =>
    {
        turnedDown = true;
        Console.WriteLine($"Turned down: {reason}");
    };
    void Log(string text)
    {
        Console.WriteLine(text);
        plugin.Log(text);
    }
    plugin.CallStarted += call =>
    {
        string who = call.Name is { Length: > 0 } n ? $"{n} <{call.From}>" : call.From;
        Console.WriteLine($"Answering {who} ({call.Codec}, {call.SampleRate} Hz).");
        // Nothing awaits a call, so a fault (a bug in the plugin) is handled here: say what it
        // was, and hang up rather than leave the caller on a silent line.
        _ = Task.Run(() => new RealtimeCall(call, options, Log).RunAsync()).ContinueWith(t =>
        {
            Log($"Call from {who} failed: {t.Exception!.GetBaseException()}");
            if (call.EndReason == null)
            {
                call.SetNotes("the plugin failed");
                call.Hangup();
            }
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    };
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
        await Task.WhenAny(Task.Delay(5000, stop.Token));   // over early, without throwing, on Ctrl+C
    }
}
