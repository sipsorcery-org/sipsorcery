//-----------------------------------------------------------------------------
// Filename: Av1VideoSink.cs
//
// Description: A video sink that decodes with SIPSorcery.AV1's AV1VideoEncoder,
// which is a codec rather than an end point.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using SIPSorcery.AV1;
using SIPSorceryMedia.Abstractions;

namespace demo;

internal sealed class Av1VideoSink : IVideoSink, IDisposable
{
    private readonly AV1VideoEncoder _codec = new();
    private readonly MediaFormatManager<VideoFormat> _formats;

    public Av1VideoSink() => _formats = new MediaFormatManager<VideoFormat>(_codec.SupportedFormats);

    public event VideoSinkSampleDecodedDelegate? OnVideoSinkDecodedSample;

#pragma warning disable CS0067 // This sink doesn't raise it.
    public event VideoSinkSampleDecodedFasterDelegate? OnVideoSinkDecodedSampleFaster;
#pragma warning restore CS0067

    public void GotVideoFrame(IPEndPoint remoteEndPoint, uint timestamp, byte[] payload, VideoFormat format)
    {
        foreach (var picture in _codec.DecodeVideo(payload, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1))
        {
            OnVideoSinkDecodedSample?.Invoke(picture.Sample, picture.Width, picture.Height, picture.Sample.Length / (int)picture.Height, picture.PixelFormat);
        }
    }

    public void GotVideoRtp(IPEndPoint remoteEndPoint, uint ssrc, uint seqnum, uint timestamp, int payloadID, bool marker, byte[] payload) =>
        throw new NotSupportedException("Needs whole frames; use GotVideoFrame.");

    public List<VideoFormat> GetVideoSinkFormats() => _formats.GetSourceFormats();

    public void SetVideoSinkFormat(VideoFormat videoFormat) => _formats.SetSelectedFormat(videoFormat);

    public void RestrictFormats(Func<VideoFormat, bool> filter) => _formats.RestrictFormats(filter);

    public Task PauseVideoSink() => Task.CompletedTask;

    public Task ResumeVideoSink() => Task.CompletedTask;

    public Task StartVideoSink() => Task.CompletedTask;

    public Task CloseVideoSink()
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _codec.Dispose();
}
