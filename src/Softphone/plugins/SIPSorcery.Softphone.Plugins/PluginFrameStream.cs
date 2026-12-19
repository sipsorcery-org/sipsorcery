//-----------------------------------------------------------------------------
// Filename: PluginFrameStream.cs
//
// Description: Frames on the plugin pipe, both ways: JSON messages and call
// audio and video. One writer loop, so media sent from a media thread never
// waits on the pipe, and a plugin that stops reading can't stall the call's media.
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

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace SIPSorcery.Softphone.Plugins;

/// <summary>A frame read from the pipe: its kind (<see cref="PluginProtocol.JsonFrame"/>, <see cref="PluginProtocol.AudioFrame"/> or <see cref="PluginProtocol.VideoFrame"/>) and body.</summary>
public readonly record struct PluginFrame(byte Kind, byte[] Body)
{
    /// <summary>A JSON frame's message, or null if it isn't one (or isn't a JSON object).</summary>
    public JsonObject? Json
    {
        get
        {
            if (Kind != PluginProtocol.JsonFrame) return null;
            try { return JsonNode.Parse(Body) as JsonObject; }
            catch (JsonException) { return null; }
        }
    }
}

/// <summary>
/// Reads and writes plugin frames on a stream (the pipe). Sending never blocks: frames queue for
/// one writer loop. Audio and video are dropped rather than queued without end when the other
/// side isn't reading (more than <see cref="MaxQueuedAudioFrames"/> or <see cref="MaxQueuedVideoFrames"/>
/// waiting); messages always queue.
/// </summary>
public sealed class PluginFrameStream : IAsyncDisposable
{
    /// <summary>Audio frames that may wait to be written (a second of 20 ms frames) before more are dropped.</summary>
    public const int MaxQueuedAudioFrames = 50;

    /// <summary>Video frames that may wait to be written (a second at 30 frames a second) before more are dropped.</summary>
    public const int MaxQueuedVideoFrames = 30;

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Stream _stream;
    private readonly Channel<(byte[] Frame, byte Kind)> _out = Channel.CreateUnbounded<(byte[], byte)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writer;
    private readonly byte[] _header = new byte[5];
    private int _queuedAudio, _queuedVideo;
    private long _droppedAudio, _droppedVideo;
    private volatile bool _closed;

    public PluginFrameStream(Stream stream)
    {
        _stream = stream;
        _writer = Task.Run(WriteLoop);
    }

    /// <summary>The stream has failed or been closed: nothing more goes out.</summary>
    public bool IsClosed => _closed;

    /// <summary>Audio frames dropped because the other side wasn't reading.</summary>
    public long DroppedAudioFrames => Interlocked.Read(ref _droppedAudio);

    /// <summary>Video frames dropped because the other side wasn't reading.</summary>
    public long DroppedVideoFrames => Interlocked.Read(ref _droppedVideo);

    /// <summary>Queues a JSON message: an object serialised camelCase, or a <see cref="JsonObject"/> as it is.</summary>
    public void Send(object message)
    {
        if (_closed) return;
        byte[] json = message is JsonNode node ? Encoding.UTF8.GetBytes(node.ToJsonString()) : JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), JsonOpts);
        _out.Writer.TryWrite((Frame(PluginProtocol.JsonFrame, json), PluginProtocol.JsonFrame));
    }

    /// <summary>Queues a call's audio. False if it was dropped (the other side is behind, or the stream is closed).</summary>
    public bool SendAudio(int callId, int sampleRate, ReadOnlySpan<short> pcm)
    {
        if (_closed) return false;
        if (Interlocked.Increment(ref _queuedAudio) > MaxQueuedAudioFrames)
        {
            Interlocked.Decrement(ref _queuedAudio);
            Interlocked.Increment(ref _droppedAudio);
            return false;
        }
        _out.Writer.TryWrite((Frame(PluginProtocol.AudioFrame, PluginProtocol.AudioBody(callId, sampleRate, pcm)), PluginProtocol.AudioFrame));
        return true;
    }

    /// <summary>
    /// Queues one of a call's encoded video frames. False if it was dropped (the other side is
    /// behind, or the stream is closed): then the frames after it can't be decoded until the next
    /// keyframe.
    /// </summary>
    public bool SendVideo(int callId, uint timestamp, ReadOnlySpan<byte> frame)
    {
        if (_closed || frame.IsEmpty) return false;
        if (Interlocked.Increment(ref _queuedVideo) > MaxQueuedVideoFrames)
        {
            Interlocked.Decrement(ref _queuedVideo);
            Interlocked.Increment(ref _droppedVideo);
            return false;
        }
        _out.Writer.TryWrite((Frame(PluginProtocol.VideoFrame, PluginProtocol.VideoBody(callId, timestamp, frame)), PluginProtocol.VideoFrame));
        return true;
    }

    /// <summary>Reads the next frame; null when the other side has gone. Throws on a malformed frame.</summary>
    public async Task<PluginFrame?> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!await ReadExactlyAsync(_header, 4, cancellationToken).ConfigureAwait(false)) return null;
        int length = BinaryPrimitives.ReadInt32LittleEndian(_header.AsSpan(0, 4));
        if (length < 1 || length > PluginProtocol.MaxFrameBytes) throw new InvalidDataException($"A plugin frame of {length} bytes: not a frame of this protocol.");
        var rest = new byte[length];
        if (!await ReadExactlyAsync(rest, length, cancellationToken).ConfigureAwait(false)) return null;
        return new PluginFrame(rest[0], rest.AsSpan(1).ToArray());
    }

    private async Task<bool> ReadExactlyAsync(byte[] buffer, int count, CancellationToken cancellationToken)
    {
        int read = 0;
        while (read < count)
        {
            int n = await _stream.ReadAsync(buffer.AsMemory(read, count - read), cancellationToken).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    private static byte[] Frame(byte kind, byte[] body)
    {
        var frame = new byte[5 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, 4), body.Length + 1);
        frame[4] = kind;
        body.CopyTo(frame.AsSpan(5));
        return frame;
    }

    private async Task WriteLoop()
    {
        try
        {
            await foreach (var (frame, kind) in _out.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (kind == PluginProtocol.AudioFrame) Interlocked.Decrement(ref _queuedAudio);
                else if (kind == PluginProtocol.VideoFrame) Interlocked.Decrement(ref _queuedVideo);
                await _stream.WriteAsync(frame).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The pipe broke: the reader sees it too, and ends the connection.
        }
        finally
        {
            _closed = true;
        }
    }

    /// <summary>Stops the writer once what's queued has gone (or the stream has failed), then closes the stream.</summary>
    public async ValueTask DisposeAsync()
    {
        _out.Writer.TryComplete();
        try { await _writer.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        _closed = true;
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}
