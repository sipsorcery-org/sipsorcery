//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A plugin for the SIPSorcery Softphone: an answering machine.
// It connects to the softphone, and the calls the softphone gives it (ones you
// don't answer, by default after 20 s) hear a spoken greeting and a beep, and
// can leave a message, saved as a WAV file.
//
// Run the softphone, turn plugins on in its Settings, run this, and allow it
// there when asked. Then call the softphone and don't answer.
//
//   dotnet run
//   dotnet run -- --profile b --greeting "You've reached Bob. Leave a message."
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 09 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using SIPSorcery.Softphone.Plugins;

const string DefaultGreeting = "Hello. I can't take your call right now. Please leave a message after the tone, and press the hash key or hang up when you're done.";
const int MaxMessageSeconds = 120;

string profile = PluginProtocol.DefaultProfile;
string greeting = DefaultGreeting;
string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Softphone messages");
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--profile" when i + 1 < args.Length: profile = args[++i]; break;
        case "--greeting" when i + 1 < args.Length: greeting = args[++i]; break;
        case "--folder" when i + 1 < args.Length: folder = args[++i]; break;
        default:
            Console.WriteLine("AnsweringMachine [--profile <softphone profile>] [--greeting <text>] [--folder <where messages go>]");
            return;
    }
}
Directory.CreateDirectory(folder);
Console.WriteLine($"Answering machine for the softphone's {profile} profile. Messages go to {folder}. Ctrl+C to stop.");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

// Connects, and connects again whenever the softphone goes (closed, or plugins turned off), until Ctrl+C.
while (!stop.IsCancellationRequested)
{
    await using var plugin = new SoftphonePluginClient("Answering machine", "Plays a greeting and records a message.") { Profile = profile };
    plugin.ApprovedChanged += () => Console.WriteLine("Allowed: calls you don't answer come here.");
    plugin.Denied += reason => Console.WriteLine($"Turned down: {reason}");
    bool turnedDown = false;
    plugin.Denied += _ => turnedDown = true;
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
    Console.WriteLine(plugin.Approved ? "Connected." : "Connected: allow \"Answering machine\" in the softphone's Settings, under Plugins.");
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
    Console.WriteLine($"Answering {who} ({call.Codec}, {call.SampleRate} Hz).");
    var message = new List<short>();
    bool recording = false, done = false;
    var finished = new TaskCompletionSource();
    call.AudioReceived += (pcm, _) =>
    {
        if (!recording) return;
        lock (message) message.AddRange(pcm);
    };
    call.DtmfReceived += digit => { if (digit == '#' && recording) finished.TrySetResult(); };
    call.Ended += reason => { finished.TrySetResult(); Console.WriteLine($"Call from {who} over ({reason})."); };
    try
    {
        call.SetStatus("Playing the greeting");
        call.AddTranscript(false, greeting);
        await call.PlayAsync(Speak(greeting, call.SampleRate));
        await call.PlayAsync(Tone(880, 400, call.SampleRate));
        if (call.EndReason != null) return;
        recording = true;
        call.SetStatus("Recording a message");
        await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(MaxMessageSeconds)));
        recording = false;
        done = true;
        if (call.EndReason == null)
        {
            call.SetStatus("Saying goodbye");
            await call.PlayAsync(Speak("Thank you. Goodbye.", call.SampleRate));
            call.Hangup();
        }
    }
    finally
    {
        short[] pcm;
        lock (message) pcm = message.ToArray();
        double seconds = (double)pcm.Length / call.SampleRate;
        if (seconds >= 1)
        {
            string file = Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd HHmmss} {Safe(call.Name ?? call.From)}.wav");
            WriteWav(file, pcm, call.SampleRate);
            call.SetNotes($"left a {seconds:0} s message");
            Console.WriteLine($"Message from {who}: {seconds:0} s, saved to {file}");
        }
        else
        {
            call.SetNotes(done || recording ? "hung up without leaving a message" : "hung up during the greeting");
        }
    }
}

// The greeting in one of Windows' voices: synthesised at 16 kHz, then at the call's rate.
static short[] Speak(string text, int rate)
{
    const int TtsRate = 16000;
    using var synth = new SpeechSynthesizer();
    using var wav = new MemoryStream();
    synth.SetOutputToAudioStream(wav, new SpeechAudioFormatInfo(TtsRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
    synth.Speak(text);
    synth.SetOutputToNull();
    var bytes = wav.ToArray();
    var pcm = new short[bytes.Length / 2];
    Buffer.BlockCopy(bytes, 0, pcm, 0, pcm.Length * 2);
    return Resample(pcm, TtsRate, rate);
}

static short[] Tone(double hz, int ms, int rate)
{
    var pcm = new short[rate * ms / 1000];
    for (int i = 0; i < pcm.Length; i++)
    {
        double fade = Math.Min(1, Math.Min(i, pcm.Length - i) / (rate * 0.01));
        pcm[i] = (short)(Math.Sin(2 * Math.PI * hz * i / rate) * 8000 * fade);
    }
    return pcm;
}

// Linear interpolation: plenty for a spoken greeting.
static short[] Resample(short[] pcm, int from, int to)
{
    if (from == to || pcm.Length == 0) return pcm;
    var output = new short[(int)((long)pcm.Length * to / from)];
    for (int i = 0; i < output.Length; i++)
    {
        double pos = (double)i * from / to;
        int j = (int)pos;
        double frac = pos - j;
        short a = pcm[Math.Min(j, pcm.Length - 1)], b = pcm[Math.Min(j + 1, pcm.Length - 1)];
        output[i] = (short)(a + (b - a) * frac);
    }
    return output;
}

static void WriteWav(string path, short[] pcm, int rate)
{
    using var w = new BinaryWriter(File.Create(path));
    int data = pcm.Length * 2;
    w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
    w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
    w.Write("data"u8); w.Write(data);
    foreach (var s in pcm) w.Write(s);
}

static string Safe(string name)
{
    var bad = Path.GetInvalidFileNameChars();
    var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
    return s.Length > 60 ? s[..60] : s;
}
