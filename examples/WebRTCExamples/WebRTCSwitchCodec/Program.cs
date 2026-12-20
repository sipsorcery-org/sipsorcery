//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A demo WebRTC application that shows how the video codec selection
// can be adjusted using SDP renegotiation on an established peer connection.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 18 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using SIPSorcery.H264;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.VP9;
using SIPSorceryMedia.Abstractions;

public class Program
{
    private static Microsoft.Extensions.Logging.ILogger _logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var config = builder.Configuration;

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .CreateLogger();
        builder.Host.UseSerilog();

        var factory = new SerilogLoggerFactory(Log.Logger);
        SIPSorcery.LogFactory.Set(factory);
        _logger = factory.CreateLogger<Program>();

        var app = builder.Build();

        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseWebSockets();

        // Keep the web socket open for subseqeuent offers from the browser to allow the codec switch to occur.
        app.MapWebRTC("/ws", CreatePeerConnection, options => options.KeepOpen = true);

        app.Run();
    }

    private static Task<RTCPeerConnection> CreatePeerConnection()
    {
        var vp9Codec = new VP9Codec();
        var h264Codec = new H264Codec();
        IVideoEncoder preferredCodec = vp9Codec;

        var pc = new RTCPeerConnection(new RTCConfiguration { X_ICEIncludeAllInterfaceAddresses = true });
        var testPatternSource = new VideoTestCardSource(new IVideoEncoder[] { vp9Codec, h264Codec});
        var audioSource = new AudioExtrasSource(new AudioEncoder(), new AudioSourceOptions { AudioSource = AudioSourcesEnum.Music });

        MediaStreamTrack videoTrack = new MediaStreamTrack(testPatternSource.GetVideoSourceFormats(), MediaStreamStatusEnum.SendRecv);
        pc.addTrack(videoTrack);
        MediaStreamTrack audioTrack = new MediaStreamTrack(audioSource.GetAudioSourceFormats(), MediaStreamStatusEnum.SendRecv);
        pc.addTrack(audioTrack);

        testPatternSource.OnVideoSourceEncodedSample += pc.SendVideo;
        // The remote party asks for a key frame (an RTCP PLI or FIR) when it joins late or loses packets it can't get again.
        pc.OnKeyFrameRequested += _ => testPatternSource.ForceKeyFrame();
        audioSource.OnAudioSourceEncodedSample += pc.SendAudio;

        pc.OnVideoFormatsNegotiated += (formats) => testPatternSource.SetVideoSourceFormat(formats.First());
        pc.OnAudioFormatsNegotiated += (formats) => audioSource.SetAudioSourceFormat(formats.First());
        pc.onsignalingstatechange += () =>
        {
            _logger.LogDebug($"Signalling state change to {pc.signalingState}.");

            if (pc.signalingState == RTCSignalingState.have_local_offer)
            {
                _logger.LogDebug($"Local SDP offer:\n{pc.localDescription.sdp}");
            }
            else if (pc.signalingState == RTCSignalingState.have_remote_offer)
            {
                _logger.LogDebug($"Remote SDP offer:\n{pc.remoteDescription.sdp}");

                var video = pc.getTransceivers().First(t => t.kind == SDPMediaTypesEnum.video);

                if(video != null)
                {
                    preferredCodec = preferredCodec == vp9Codec ? h264Codec : vp9Codec;
                    video.setCodecPreferences(preferredCodec.SupportedFormats.Select(format => new RTCRtpCodec(format)));
                }
            }
        };

        pc.onconnectionstatechange += async (state) =>
        {
            _logger.LogDebug($"Peer connection state change to {state}.");

            if (state == RTCPeerConnectionState.connected)
            {
                await audioSource.StartAudio();
                await testPatternSource.StartVideo();
            }
            else if (state == RTCPeerConnectionState.failed)
            {
                pc.Close("ice failed");
            }
            else if (state == RTCPeerConnectionState.closed)
            {
                await testPatternSource.CloseVideo();
                await audioSource.CloseAudio();
            }
        };

        return Task.FromResult(pc);
    }
}
