//-----------------------------------------------------------------------------
// Filename: Lines.cs
//
// Description: The bench's canned lines: the script (lines.txt), the WAVs
// spoken from it (lines/), the local voice that speaks them, and a synthetic
// babble for when there's no voice, so a mouth always has something to do.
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

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;
using SherpaOnnx;

namespace AvatarBench;

/// <summary>A line the bench can play: 16-bit mono PCM and what's said in it.</summary>
public sealed record CannedLine(string Id, string Label, string Text, short[] Pcm, int RateHz, string Source)
{
    public int DurationMs => (int)((long)Pcm.Length * 1000 / RateHz);
}

/// <summary>
/// A local sherpa-onnx VITS voice (the same one WebRTCMaxHeadroom speaks with).
/// Not thread safe on its own, so calls are serialised.
/// </summary>
public sealed class SherpaVoice : IDisposable
{
    public const string DEFAULT_MODEL_DIR = @"C:\tools\sherpa-tts\vits-piper-en_US-ryan-high";

    private readonly OfflineTts _tts;

    private SherpaVoice(OfflineTts tts, string name)
    {
        _tts = tts;
        Name = name;
    }

    public string Name { get; }

    /// <summary>Loads the voice in <paramref name="modelDir"/>, or returns null (and why) when it can't.</summary>
    public static SherpaVoice? TryLoad(string? modelDir, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
        {
            logger.LogInformation("No local voice at {Dir}; lines without a WAV play as synthetic babble. Pass --voice <dir> for a sherpa-onnx VITS voice.", modelDir);
            return null;
        }

        try
        {
            var model = Directory.EnumerateFiles(modelDir, "*.onnx").FirstOrDefault()
                ?? throw new FileNotFoundException($"No .onnx voice model in {modelDir}.");
            var config = new OfflineTtsConfig();
            config.Model.Vits.Model = model;
            config.Model.Vits.Tokens = Path.Combine(modelDir, "tokens.txt");
            config.Model.Vits.DataDir = Path.Combine(modelDir, "espeak-ng-data");
            config.Model.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            config.Model.Provider = "cpu";

            var voice = new SherpaVoice(new OfflineTts(config), Path.GetFileNameWithoutExtension(model));
            logger.LogInformation("Loaded the voice {Voice} ({Rate} Hz).", voice.Name, voice._tts.SampleRate);
            return voice;
        }
        catch (Exception excp)
        {
            logger.LogWarning("Couldn't load the voice in {Dir}: {Error}", modelDir, excp.Message);
            return null;
        }
    }

    public (short[] Pcm, int RateHz) Speak(string text)
    {
        OfflineTtsGeneratedAudio audio;
        lock (_tts)
        {
            audio = _tts.Generate(text, 1.0f, 0);
        }

        var floats = audio.Samples;
        var pcm = new short[floats.Length];
        for (int i = 0; i < floats.Length; i++)
        {
            pcm[i] = (short)Math.Clamp(floats[i] * 32767f, short.MinValue, short.MaxValue);
        }
        return (pcm, audio.SampleRate);
    }

    public void Dispose() => _tts.Dispose();
}

public static class LineLibrary
{
    /// <summary>
    /// The script's lines from their WAVs in <paramref name="dir"/>, speaking any that
    /// are missing (or all, with <paramref name="remake"/>) when there's a voice, as
    /// babble when there isn't; then any other WAV in the folder with a .txt beside it.
    /// </summary>
    public static List<CannedLine> Load(string scriptPath, string dir, SherpaVoice? voice, bool remake, ILogger logger)
    {
        var lines = new List<CannedLine>();
        var scripted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(dir);

        var script = File.Exists(scriptPath) ? ReadScript(scriptPath) : new List<(string, string)>();
        int made = 0;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < script.Count; i++)
        {
            var (label, text) = script[i];
            string id = $"{i + 1:00}-{Slug(label)}";
            string wav = Path.Combine(dir, id + ".wav");
            scripted.Add(wav);

            if (voice != null && (remake || !File.Exists(wav)))
            {
                var (pcm, rate) = voice.Speak(text);
                WavFile.Write(wav, pcm, rate);
                File.WriteAllText(Path.ChangeExtension(wav, ".txt"), text);
                made++;
            }

            if (File.Exists(wav))
            {
                var (pcm, rate) = WavFile.Read(wav);
                lines.Add(new CannedLine(id, label, text, pcm, rate, "wav"));
            }
            else
            {
                var (pcm, rate) = Babble.Make(text);
                lines.Add(new CannedLine(id, label, text, pcm, rate, "babble"));
            }
        }

        if (made > 0)
        {
            logger.LogInformation("Spoke {Count} lines into {Dir} in {Seconds:0.0} s.", made, dir, sw.Elapsed.TotalSeconds);
        }

        foreach (var wav in Directory.EnumerateFiles(dir, "*.wav").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string txt = Path.ChangeExtension(wav, ".txt");
            if (scripted.Contains(wav) || !File.Exists(txt))
            {
                continue;
            }

            try
            {
                var (pcm, rate) = WavFile.Read(wav);
                string id = Path.GetFileNameWithoutExtension(wav);
                lines.Add(new CannedLine(id, id, File.ReadAllText(txt).Trim(), pcm, rate, "wav"));
            }
            catch (Exception excp)
            {
                logger.LogWarning("Skipped {Wav}: {Error}", wav, excp.Message);
            }
        }

        return lines;
    }

    public static List<(string Label, string Text)> ReadScript(string path)
    {
        var entries = new List<(string, string)>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            int colon = line.IndexOf(':');
            entries.Add(colon > 0
                ? (line[..colon].Trim(), line[(colon + 1)..].Trim())
                : (line.Length > 24 ? line[..24] : line, line));
        }
        return entries;
    }

    private static string Slug(string label)
    {
        var sb = new StringBuilder();
        foreach (char c in label.ToLowerInvariant())
        {
            sb.Append(char.IsLetterOrDigit(c) ? c : '-');
        }
        return sb.ToString().Trim('-');
    }
}

/// <summary>
/// Speech-shaped noise for when there's no voice: a syllable-rate buzz with
/// pitch movement, word gaps and longer pauses at punctuation, so a mouth opens
/// and closes about as often as it would for the words.
/// </summary>
public static class Babble
{
    public const int RATE_HZ = 16000;

    public static (short[] Pcm, int RateHz) Make(string text)
    {
        var pcm = new List<short>();
        var rng = new Random(StableHash(text)); // The same babble for the same text, run to run.
        double phase = 0;

        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int syllables = Math.Max(1, CountVowelGroups(word));
            for (int s = 0; s < syllables; s++)
            {
                int ms = 140 + rng.Next(80);
                int n = RATE_HZ * ms / 1000;
                double f0 = 105 + rng.Next(40);
                for (int i = 0; i < n; i++)
                {
                    double t = (double)i / n;
                    double envelope = Math.Sin(Math.PI * t);
                    double pitch = f0 * (1 + 0.08 * Math.Sin(2 * Math.PI * t));
                    phase += 2 * Math.PI * pitch / RATE_HZ;
                    double buzz = 0.6 * Math.Sin(phase) + 0.3 * Math.Sin(2 * phase) + 0.2 * Math.Sin(3 * phase) + 0.1 * Math.Sin(5 * phase);
                    pcm.Add((short)(9000 * envelope * envelope * buzz));
                }
            }

            char last = word[^1];
            int gapMs = last is '.' or '?' or '!' ? 380 : last is ',' or ';' or ':' ? 200 : 50;
            pcm.AddRange(new short[RATE_HZ * gapMs / 1000]);
        }

        return (pcm.ToArray(), RATE_HZ);
    }

    private static int StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text)
        {
            hash = (hash ^ c) * 16777619;
        }
        return (int)(hash & 0x7FFFFFFF);
    }

    private static int CountVowelGroups(string word)
    {
        int groups = 0;
        bool inVowel = false;
        foreach (char c in word.ToLowerInvariant())
        {
            bool vowel = "aeiouy".Contains(c);
            if (vowel && !inVowel)
            {
                groups++;
            }
            inVowel = vowel;
        }
        return groups;
    }
}

/// <summary>Just enough WAV: 16-bit PCM in, mono 16-bit PCM out (stereo is mixed down).</summary>
public static class WavFile
{
    public static void Write(string path, short[] pcm, int rateHz)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = pcm.Length * 2;
        w.Write("RIFF"u8);
        w.Write(36 + bytes);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);       // PCM
        w.Write((short)1);       // mono
        w.Write(rateHz);
        w.Write(rateHz * 2);     // byte rate
        w.Write((short)2);       // block align
        w.Write((short)16);      // bits
        w.Write("data"u8);
        w.Write(bytes);
        foreach (var s in pcm)
        {
            w.Write(s);
        }
    }

    public static (short[] Pcm, int RateHz) Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "RIFF")
        {
            throw new InvalidDataException("Not a RIFF file.");
        }
        r.ReadInt32();
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "WAVE")
        {
            throw new InvalidDataException("Not a WAVE file.");
        }

        int channels = 0, rate = 0, bits = 0;
        while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
        {
            string id = Encoding.ASCII.GetString(r.ReadBytes(4));
            int size = r.ReadInt32();
            long next = r.BaseStream.Position + size + (size & 1);
            if (id == "fmt ")
            {
                short format = r.ReadInt16();
                channels = r.ReadInt16();
                rate = r.ReadInt32();
                r.ReadInt32();
                r.ReadInt16();
                bits = r.ReadInt16();
                if (format != 1 && format != unchecked((short)0xFFFE))
                {
                    throw new InvalidDataException($"WAV format {format} isn't PCM.");
                }
            }
            else if (id == "data")
            {
                if (bits != 16 || channels < 1)
                {
                    throw new InvalidDataException($"Only 16-bit PCM is read ({bits}-bit, {channels} channels).");
                }

                size = (int)Math.Min(size, r.BaseStream.Length - r.BaseStream.Position);
                var bytes = r.ReadBytes(size);
                int frames = bytes.Length / (2 * channels);
                var pcm = new short[frames];
                for (int f = 0; f < frames; f++)
                {
                    int sum = 0;
                    for (int c = 0; c < channels; c++)
                    {
                        sum += BitConverter.ToInt16(bytes, (f * channels + c) * 2);
                    }
                    pcm[f] = (short)(sum / channels);
                }
                return (pcm, rate);
            }
            r.BaseStream.Position = next;
        }

        throw new InvalidDataException("No data chunk.");
    }
}
