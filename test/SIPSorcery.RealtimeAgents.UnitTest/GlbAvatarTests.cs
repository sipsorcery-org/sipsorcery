//-----------------------------------------------------------------------------
// Filename: GlbAvatarTests.cs
//
// Description: Tests for the CPU glTF avatar: loading, drawing, lip sync and a
// safe Dispose, on a model made in the test (a quad with an "aa" morph target).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.RealtimeAgents.GlbAvatar;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public sealed class GlbAvatarTests : IDisposable
{
    private const int WIDTH = 160;
    private const int HEIGHT = 120;
    private const int AUDIO_RATE = 16000;

    // The renderer's background, as BGRA.
    private static readonly byte[] Background = { 34, 26, 24, 255 };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "glbavatar-" + Guid.NewGuid().ToString("N"));
    private readonly string _modelPath;

    public GlbAvatarTests()
    {
        Directory.CreateDirectory(_folder);
        _modelPath = Path.Combine(_folder, "mouth.gltf");
        File.WriteAllText(_modelPath, TestModel.Gltf());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void LoadsTheModelAndFindsItsMouth()
    {
        var model = GlbAvatarModel.Load(_modelPath);

        Assert.Equal("mouth", model.Name);
        Assert.Equal(2, model.TriangleCount);
        Assert.Equal(new[] { "aa" }, model.LipSyncMorphs);
        Assert.Empty(model.ActionNames);
    }

    [Fact]
    public void MissingModelThrows()
    {
        Assert.Throws<FileNotFoundException>(() => GlbAvatarModel.Load(Path.Combine(_folder, "nothing.glb")));
    }

    [Fact]
    public async Task DrawsBgraFramesOfTheConfiguredSize()
    {
        using var renderer = new GlbAvatarRenderer(GlbAvatarModel.Load(_modelPath), encoder: null, Options());
        var frames = new List<(int Width, int Height, byte[] Sample, VideoPixelFormatsEnum Format)>();
        renderer.OnVideoSourceRawSample += (duration, width, height, sample, format) =>
        {
            lock (frames)
            {
                frames.Add((width, height, sample, format));
            }
        };

        await renderer.StartVideo();
        await TestAudio.WaitUntil(() => { lock (frames) { return frames.Count >= 3; } }, "three frames");

        var frame = frames[0];
        Assert.Equal((WIDTH, HEIGHT, VideoPixelFormatsEnum.Bgra), (frame.Width, frame.Height, frame.Format));
        Assert.Equal(WIDTH * HEIGHT * 4, frame.Sample.Length);
        Assert.InRange(Drawn(frame.Sample), WIDTH * HEIGHT / 20, WIDTH * HEIGHT - 1);
    }

    [Fact]
    public void LoudVoiceOpensTheMouthAndSilenceShutsIt()
    {
        using var renderer = new GlbAvatarRenderer(GlbAvatarModel.Load(_modelPath), encoder: null, Options());
        byte[] latest = Array.Empty<byte>();
        renderer.OnVideoSourceRawSample += (duration, width, height, sample, format) => latest = sample;

        int shut = Drawn(Frames(renderer, () => latest, speak: false));

        renderer.BeginSpeech();
        // Low and loud: an open "aa" rather than a spread "ee".
        var loud = TestAudio.Tone(20, AUDIO_RATE, frequencyHz: 200, amplitude: 16000);
        int open = Drawn(Frames(renderer, () => latest, speak: true, audio: loud));

        renderer.EndSpeech();
        int shutAgain = Drawn(Frames(renderer, () => latest, speak: false));

        Assert.True(open > shut * 1.2, $"The mouth didn't open: {shut} pixels shut, {open} open.");
        Assert.InRange(shutAgain, shut - shut / 50, shut + shut / 50);
    }

    [Fact]
    public void QuietVoiceLeavesTheMouthShut()
    {
        using var renderer = new GlbAvatarRenderer(GlbAvatarModel.Load(_modelPath), encoder: null, Options());
        byte[] latest = Array.Empty<byte>();
        renderer.OnVideoSourceRawSample += (duration, width, height, sample, format) => latest = sample;

        int shut = Drawn(Frames(renderer, () => latest, speak: false));
        renderer.BeginSpeech();
        int whisper = Drawn(Frames(renderer, () => latest, speak: true, audio: TestAudio.Tone(20, AUDIO_RATE, amplitude: 100)));

        Assert.InRange(whisper, shut - shut / 50, shut + shut / 50);
    }

    [Fact]
    public async Task EncodesWithTheNegotiatedCodec()
    {
        var encoder = new FakeVideoEncoder();
        using var renderer = new GlbAvatarRenderer(GlbAvatarModel.Load(_modelPath), encoder, Options());
        int samples = 0;
        renderer.OnVideoSourceEncodedSample += (duration, sample) => Interlocked.Increment(ref samples);

        Assert.Equal(encoder.SupportedFormats, renderer.GetVideoSourceFormats());

        renderer.SetVideoSourceFormat(encoder.SupportedFormats[0]);
        await renderer.StartVideo();
        await TestAudio.WaitUntil(() => Volatile.Read(ref samples) >= 3, "three encoded frames");

        Assert.Equal((WIDTH, HEIGHT, VideoPixelFormatsEnum.Bgra, VideoCodecsEnum.VP8), encoder.LastCall);
    }

    [Fact]
    public async Task DisposeWaitsForTheFrameBeingEncoded()
    {
        var encoder = new FakeVideoEncoder { EncodeTime = TimeSpan.FromMilliseconds(30) };
        var renderer = new GlbAvatarRenderer(GlbAvatarModel.Load(_modelPath), encoder, Options());
        renderer.OnVideoSourceEncodedSample += (duration, sample) => { };
        renderer.SetVideoSourceFormat(encoder.SupportedFormats[0]);
        await renderer.StartVideo();

        await TestAudio.WaitUntil(() => encoder.Encoding, "an encode in progress");
        renderer.Dispose();
        int encodesAtDispose = encoder.Encodes;
        await Task.Delay(150);

        Assert.True(encoder.Disposed);
        Assert.False(encoder.DisposedWhileEncoding, "The encoder was disposed under a frame.");
        Assert.Equal(encodesAtDispose, encoder.Encodes);
    }

    [Fact]
    public void TriggerActionWithNoActionsMatchesNothing()
    {
        using var renderer = new GlbAvatarRenderer(GlbAvatarModel.Load(_modelPath), encoder: null, Options());

        Assert.Empty(renderer.ActionNames);
        Assert.False(renderer.TriggerAction("jump"));
        Assert.False(renderer.TriggerAction(""));
    }

    [Theory]
    [InlineData(161, 120, 25)]
    [InlineData(160, 0, 25)]
    [InlineData(160, 120, 0)]
    [InlineData(160, 120, 61)]
    public void RejectsBadOptions(int width, int height, int frameRate)
    {
        var model = GlbAvatarModel.Load(_modelPath);
        var options = new GlbAvatarRendererOptions { Width = width, Height = height, FrameRate = frameRate };

        Assert.Throws<ArgumentException>(() => new GlbAvatarRenderer(model, null, options));
    }

    private static GlbAvatarRendererOptions Options() => new() { Width = WIDTH, Height = HEIGHT, FrameRate = 25 };

    // Draws a few frames 40 ms apart, as the timer would, feeding audio before each so
    // it's always fresh; the mouth eases, so the last frame has settled.
    private static byte[] Frames(GlbAvatarRenderer renderer, Func<byte[]> latest, bool speak, short[]? audio = null)
    {
        for (int i = 0; i < 10; i++)
        {
            if (speak && audio != null)
            {
                renderer.PushAudio(audio, AUDIO_RATE);
            }
            renderer.RenderFrame();
            Thread.Sleep(40);
        }
        return latest();
    }

    // The pixels the model covers: those that aren't the background.
    private static int Drawn(byte[] bgra)
    {
        int count = 0;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            if (bgra[i] != Background[0] || bgra[i + 1] != Background[1] || bgra[i + 2] != Background[2])
            {
                count++;
            }
        }
        return count;
    }
}

/// <summary>
/// A glTF made by hand: a 20 cm red square facing the camera with one morph target,
/// "aa", that pulls its bottom edge down 10 cm, a mouth opening.
/// </summary>
internal static class TestModel
{
    public static string Gltf()
    {
        var bytes = new List<byte>();
        void Floats(params float[] values)
        {
            foreach (var value in values)
            {
                bytes.AddRange(BitConverter.GetBytes(value));
            }
        }

        Floats(-0.1f, -0.1f, 0, 0.1f, -0.1f, 0, 0.1f, 0.1f, 0, -0.1f, 0.1f, 0);   // Positions, 0..48.
        Floats(0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1);                                // Normals, 48..96.
        Floats(0, -0.1f, 0, 0, -0.1f, 0, 0, 0, 0, 0, 0, 0);                         // "aa", 96..144.
        foreach (ushort index in new ushort[] { 0, 1, 2, 0, 2, 3 })                // Indices, 144..156.
        {
            bytes.AddRange(BitConverter.GetBytes(index));
        }

        string data = Convert.ToBase64String(bytes.ToArray());
        return $$"""
        {
          "asset": { "version": "2.0" },
          "scene": 0,
          "scenes": [ { "nodes": [ 0 ] } ],
          "nodes": [ { "mesh": 0, "translation": [ 0, 1.5, 0 ] } ],
          "meshes": [ {
            "name": "face",
            "primitives": [ {
              "attributes": { "POSITION": 0, "NORMAL": 1 },
              "indices": 3,
              "material": 0,
              "targets": [ { "POSITION": 2 } ]
            } ],
            "weights": [ 0 ],
            "extras": { "targetNames": [ "aa" ] }
          } ],
          "materials": [ { "pbrMetallicRoughness": { "baseColorFactor": [ 0.9, 0.2, 0.2, 1 ] }, "doubleSided": true } ],
          "buffers": [ { "byteLength": {{bytes.Count}}, "uri": "data:application/octet-stream;base64,{{data}}" } ],
          "bufferViews": [
            { "buffer": 0, "byteOffset": 0, "byteLength": 48, "target": 34962 },
            { "buffer": 0, "byteOffset": 48, "byteLength": 48, "target": 34962 },
            { "buffer": 0, "byteOffset": 96, "byteLength": 48, "target": 34962 },
            { "buffer": 0, "byteOffset": 144, "byteLength": 12, "target": 34963 }
          ],
          "accessors": [
            { "bufferView": 0, "componentType": 5126, "count": 4, "type": "VEC3", "min": [ -0.1, -0.1, 0 ], "max": [ 0.1, 0.1, 0 ] },
            { "bufferView": 1, "componentType": 5126, "count": 4, "type": "VEC3" },
            { "bufferView": 2, "componentType": 5126, "count": 4, "type": "VEC3", "min": [ 0, -0.1, 0 ], "max": [ 0, 0, 0 ] },
            { "bufferView": 3, "componentType": 5123, "count": 6, "type": "SCALAR" }
          ]
        }
        """;
    }
}

/// <summary>An encoder that records its calls, optionally slowly, and whether it was disposed mid-encode.</summary>
internal sealed class FakeVideoEncoder : IVideoEncoder
{
    private int _encoding;
    private int _encodes;

    public TimeSpan EncodeTime { get; init; }

    public List<VideoFormat> SupportedFormats { get; } = new() { new VideoFormat(VideoCodecsEnum.VP8, 96) };

    public (int Width, int Height, VideoPixelFormatsEnum Format, VideoCodecsEnum Codec) LastCall { get; private set; }

    public bool Encoding => Volatile.Read(ref _encoding) == 1;

    public int Encodes => Volatile.Read(ref _encodes);

    public bool Disposed { get; private set; }

    public bool DisposedWhileEncoding { get; private set; }

    public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
    {
        Volatile.Write(ref _encoding, 1);
        try
        {
            if (Disposed)
            {
                throw new ObjectDisposedException(nameof(FakeVideoEncoder));
            }
            Interlocked.Increment(ref _encodes);
            LastCall = (width, height, pixelFormat, codec);
            if (EncodeTime > TimeSpan.Zero)
            {
                Thread.Sleep(EncodeTime);
            }
            return new byte[] { 1, 2, 3 };
        }
        finally
        {
            Volatile.Write(ref _encoding, 0);
        }
    }

    public void Dispose()
    {
        DisposedWhileEncoding |= Encoding;
        Disposed = true;
    }

    public byte[] EncodeVideoFaster(RawImage rawImage, VideoCodecsEnum codec) => throw new NotSupportedException();

    public void ForceKeyFrame()
    {
    }

    public IEnumerable<VideoSample> DecodeVideo(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) =>
        throw new NotSupportedException();

    public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) =>
        throw new NotSupportedException();
}
