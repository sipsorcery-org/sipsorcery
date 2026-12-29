//-----------------------------------------------------------------------------
// Filename: WebRtcEchoCommand.cs
//
// Description: The "sipsorcery webrtc echo" verb. Acts as a WebRTC echo test
// client per the webrtc-echoes interoperability specification: it builds a peer
// connection with an audio track and a data channel, POSTs the SDP offer as JSON
// to an echo server's /offer endpoint, applies the answer, and verifies the data
// channel round trips a message back. The equivalent of the webrtccmdline
// "--echoclient" option.
//
// Once connected it reports the candidate pair ICE nominated and the socket
// that carries it: the local and remote candidates, the transport and the two
// ends of that socket (the TURN server's address when the pair is relayed), so
// a run shows whether the connection went direct, via STUN or through TURN.
//
// Optionally it also sends media and checks the echo server sends it back:
// --send-audio sends a PCMU tone over the audio track, --send-video adds a VP8
// video track and sends a test pattern, both for --duration seconds. Both are
// off by default: the interop echo servers (webrtc-interop) only have to
// complete the DTLS handshake and echo the data channel, and the default offer
// must stay the one they are all tested with (an audio track and a data channel).
//
// See: https://github.com/sipsorcery/webrtc-interop
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 13 Jun 2026	Aaron Clauson	Created, Wexford, Ireland.
// 12 Dec 2026	Aaron Clauson	Report the nominated candidate pair and its socket.
// 12 Dec 2026	Aaron Clauson	Optionally send audio and video and count what is echoed back.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;
using Vpx.Net;

namespace SIPSorcery.Cli.Commands;

public sealed class WebRtcEchoCommand : CommandBase
{
    private const int DEFAULT_TIMEOUT_SECONDS = 15;
    private const int DEFAULT_MEDIA_SECONDS = 5;
    private const int VP8_PAYLOAD_ID = 96;
    private const int VIDEO_FPS = 15;
    private const string DATA_CHANNEL_LABEL = "dcx";

    // Let the echo server install its SRTP context before the first media packet, so the opening
    // VP8 key frame isn't dropped ("packet received before secure context ready").
    private const int MEDIA_SETTLE_MS = 200;

    // After the sources stop, how long to wait for the packets still on their way back.
    private const int MEDIA_DRAIN_MS = 500;

    /// <summary>
    /// The result shape written to stdout with --json. Stable field names; additive changes only.
    /// SelectedCandidatePair is present once ICE has nominated a pair, even if the connection
    /// went on to fail (DTLS, SCTP or the echo itself). The packet counts are RTP packets:
    /// sent is non-zero only with --send-audio/--send-video, echoed is whatever the server sent.
    /// </summary>
    private sealed record EchoResult(
        bool Success,
        string Url,
        string ConnectionState,
        long? ConnectTimeMs,
        bool DataChannelEcho,
        int AudioPacketsEchoed,
        int VideoPacketsEchoed,
        string? Error,
        SelectedPairResult? SelectedCandidatePair = null,
        int AudioPacketsSent = 0,
        int VideoPacketsSent = 0);

    /// <summary>One ICE candidate, as it appears in the SDP.</summary>
    private sealed record CandidateResult(
        string Type,
        string Protocol,
        string Address,
        ushort Port,
        string? RelatedAddress,
        ushort? RelatedPort);

    /// <summary>
    /// The socket that carries the nominated pair. Transport is udp, or tcp/tls when the pair is
    /// relayed by a TURN server reached over TCP or TLS. RemoteEndPoint is the address this socket
    /// sends to: the TURN server when the pair is relayed, otherwise the remote candidate.
    /// LocalEndPoint is where the packets leave from: for a socket bound to every address, the
    /// address the OS routes to RemoteEndPoint from, with the socket's port.
    /// </summary>
    private sealed record SocketResult(
        string Transport,
        string? LocalEndPoint,
        string? RemoteEndPoint);

    /// <summary>
    /// The candidate pair ICE nominated: the path the data channel and media take. TurnServer is
    /// the TURN server's URI when the local candidate is a relay.
    /// </summary>
    private sealed record SelectedPairResult(
        CandidateResult Local,
        CandidateResult Remote,
        SocketResult Socket,
        string? TurnServer);

    public WebRtcEchoCommand() : base(DEFAULT_TIMEOUT_SECONDS)
    { }

    public override Command Build()
    {
        var urlArg = new Argument<string>("url")
        {
            Description = "The echo server's offer endpoint, e.g. http://localhost:8080/offer."
        };

        var stunOption = new Option<string?>("--stun")
        {
            Description = "A STUN or TURN server for the peer connection, format \"(stun|turn):host[:port][;username;password]\"."
        };

        var relayOnlyOption = new Option<bool>("--relay-only")
        {
            Description = "Only use relay (TURN) candidates (sets the ICE transport policy to relay)."
        };

        var noAudioOption = new Option<bool>("--no-audio")
        {
            Description = "Do not include an audio track in the offer."
        };

        var noDataOption = new Option<bool>("--no-data")
        {
            Description = "Do not include a data channel (then the connection state is the only success signal)."
        };

        // Off by default: the interop echo servers only have to echo the data channel, and the
        // default offer (audio track + data channel) must stay the one they are tested with.
        var sendAudioOption = new Option<bool>("--send-audio")
        {
            Description = "Send a PCMU tone over the audio track for --duration seconds and require the echo server to send audio back."
        };

        var sendVideoOption = new Option<bool>("--send-video")
        {
            Description = "Add a VP8 video track to the offer, send a test pattern over it for --duration seconds and require the echo server to send video back."
        };

        var durationOption = new Option<int>("--duration", "-d")
        {
            Description = "Seconds to send media for with --send-audio/--send-video.",
            DefaultValueFactory = _ => DEFAULT_MEDIA_SECONDS
        };

        // Cloudflare TURN options (same as the "cloudflare turn" verb). When a key ID and token are
        // supplied, short lived TURN credentials are fetched and added as an ICE server before the
        // connection is offered.
        var keyIdOption = CloudflareTurn.CreateKeyIdOption();
        var tokenOption = CloudflareTurn.CreateTokenOption();
        var ttlOption = CloudflareTurn.CreateTtlOption();
        var transportOption = CloudflareTurn.CreateTransportOption();
        var insecureOption = IceServerTls.CreateInsecureOption();

        var command = new Command("echo", "Run a WebRTC echo test against an echo server: verify the data channel round trips (webrtccmdline --echoclient) " +
            "and, with --send-audio/--send-video, that media is echoed back.");
        command.Arguments.Add(urlArg);
        command.Options.Add(stunOption);
        command.Options.Add(relayOnlyOption);
        command.Options.Add(noAudioOption);
        command.Options.Add(noDataOption);
        command.Options.Add(sendAudioOption);
        command.Options.Add(sendVideoOption);
        command.Options.Add(durationOption);
        command.Options.Add(keyIdOption);
        command.Options.Add(tokenOption);
        command.Options.Add(ttlOption);
        command.Options.Add(transportOption);
        command.Options.Add(insecureOption);
        AddCommonOptions(command);

        command.SetAction((parseResult, cancellationToken) => RunAsync(
            parseResult.GetValue(urlArg)!,
            parseResult.GetValue(stunOption),
            parseResult.GetValue(relayOnlyOption),
            parseResult.GetValue(noAudioOption),
            parseResult.GetValue(noDataOption),
            parseResult.GetValue(sendAudioOption),
            parseResult.GetValue(sendVideoOption),
            parseResult.GetValue(durationOption),
            parseResult.GetValue(keyIdOption),
            parseResult.GetValue(tokenOption),
            parseResult.GetValue(ttlOption),
            parseResult.GetValue(transportOption)!,
            parseResult.GetValue(insecureOption),
            parseResult.GetValue(TimeoutOption),
            parseResult.GetValue(JsonOption),
            parseResult.GetValue(VerboseOption),
            cancellationToken));

        return command;
    }

    private static async Task<int> RunAsync(string url, string? stun, bool relayOnly, bool noAudio, bool noData,
        bool sendAudio, bool sendVideo, int mediaSeconds,
        string? turnKeyId, string? turnToken, int turnTtl, string turnTransport, bool insecure,
        int timeoutSeconds, bool asJson, bool verbose, CancellationToken ct)
    {
        using var loggerFactory = InitLogging(verbose);
        var logger = loggerFactory.CreateLogger(nameof(WebRtcEchoCommand));

        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpointUri) ||
            (endpointUri.Scheme != Uri.UriSchemeHttp && endpointUri.Scheme != Uri.UriSchemeHttps))
        {
            return WriteResult(asJson,
                new EchoResult(false, url, "new", null, false, 0, 0, $"Could not parse \"{url}\" as an HTTP or HTTPS URL."),
                ExitCodes.InvalidArgument);
        }

        if (sendAudio && noAudio)
        {
            return WriteResult(asJson,
                new EchoResult(false, url, "new", null, false, 0, 0, "--send-audio needs the audio track that --no-audio leaves out."),
                ExitCodes.InvalidArgument);
        }

        bool sendMedia = sendAudio || sendVideo;
        if (sendMedia && mediaSeconds <= 0)
        {
            return WriteResult(asJson,
                new EchoResult(false, url, "new", null, false, 0, 0, $"--duration must be at least 1 second to send media, not {mediaSeconds}."),
                ExitCodes.InvalidArgument);
        }

        // createOffer below waits for ICE gathering to complete, so bound that wait by --timeout too:
        // a STUN/TURN server that never answers must not hold the verb up for the library default.
        var config = new RTCConfiguration
        {
            iceServers = new List<RTCIceServer>(),
            X_GatherTimeoutMs = timeoutSeconds * 1000,
            X_IceServerCertificateValidation = IceServerTls.CertificateValidation(insecure)
        };
        if (!string.IsNullOrWhiteSpace(stun))
        {
            string[] fields = stun.Split(';');
            config.iceServers.Add(new RTCIceServer
            {
                urls = fields[0],
                username = fields.Length > 1 ? fields[1] : null,
                credential = fields.Length > 2 ? fields[2] : null,
                credentialType = RTCIceCredentialType.password
            });
        }

        // If Cloudflare TURN is requested, fetch credentials first and add the TURN server to the
        // peer connection's ICE servers.
        CloudflareTurn.ResolveCredentials(ref turnKeyId, ref turnToken);
        bool turnRequested = !string.IsNullOrWhiteSpace(turnKeyId) || !string.IsNullOrWhiteSpace(turnToken);
        if (turnRequested)
        {
            if (string.IsNullOrWhiteSpace(turnKeyId) || string.IsNullOrWhiteSpace(turnToken))
            {
                return WriteResult(asJson,
                    new EchoResult(false, url, "new", null, false, 0, 0,
                        "Both a Cloudflare TURN key ID and token are required (--key-id/--token or CLOUDFLARE_TURN_KEY_ID/CLOUDFLARE_API_TOKEN)."),
                    ExitCodes.InvalidArgument);
            }

            if (!CloudflareTurn.TryResolveTurnUrl(turnTransport, out string turnUrl, out string? urlError))
            {
                return WriteResult(asJson,
                    new EchoResult(false, url, "new", null, false, 0, 0, urlError),
                    ExitCodes.InvalidArgument);
            }

            var fetch = await CloudflareTurn.FetchIceServerAsync(turnKeyId, turnToken, turnTtl, turnUrl, timeoutSeconds, logger, ct).ConfigureAwait(false);
            if (fetch.Error != null)
            {
                return WriteResult(asJson,
                    new EchoResult(false, url, "new", null, false, 0, 0, $"Could not obtain Cloudflare TURN credentials: {fetch.Error}"),
                    ExitCodes.Failed);
            }

            logger.LogDebug("Added Cloudflare TURN server {TurnUrl};{TurnUsername};{TurnCredential} to the peer connection.", turnUrl, fetch.IceServer?.username, fetch.IceServer?.credential);
            config.iceServers.Add(fetch.IceServer!);
        }

        if (relayOnly)
        {
            config.iceTransportPolicy = RTCIceTransportPolicy.relay;
        }

        var pc = new RTCPeerConnection(config);
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };

        int audioEchoed = 0;
        int videoEchoed = 0;
        var dataChannelEcho = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        AudioExtrasSource? audioSource = null;
        VideoTestPatternSource? videoSource = null;

        // Adds the RTP packets sent on each stream, as its RTCP session counted them, to a result.
        EchoResult WithSentCounts(EchoResult result) => result with
        {
            AudioPacketsSent = (int)(pc.AudioStream?.RtcpSession?.PacketsSentCount ?? 0),
            VideoPacketsSent = (int)(pc.VideoStream?.RtcpSession?.PacketsSentCount ?? 0)
        };

        try
        {
            if (!noAudio)
            {
                pc.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));
            }

            if (sendVideo)
            {
                pc.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, VP8_PAYLOAD_ID)));

                // Answer the echo server's key frame requests: one that decodes and re-encodes the
                // video (aiortc) has nothing to send back until it has a key frame.
                pc.OnReceiveReport += (remoteEndPoint, mediaType, report) =>
                {
                    if (mediaType == SDPMediaTypesEnum.video &&
                        report.FeedbackMessages.Any(f =>
                            f.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                            f.Header.PayloadFeedbackMessageType is PSFBFeedbackTypesEnum.PLI or PSFBFeedbackTypesEnum.FIR))
                    {
                        logger.LogDebug("The echo server asked for a key frame.");
                        videoSource?.ForceKeyFrame();
                    }
                };
            }

            // Count the media the echo server sends back. Without --send-audio/--send-video nothing is
            // sent, so these stay zero unless the server sends media of its own.
            pc.OnRtpPacketReceived += (remoteEndPoint, mediaType, rtpPacket) =>
            {
                if (mediaType == SDPMediaTypesEnum.audio) { Interlocked.Increment(ref audioEchoed); }
                else if (mediaType == SDPMediaTypesEnum.video) { Interlocked.Increment(ref videoEchoed); }
            };

            string pseudo = Guid.NewGuid().ToString("N")[..8];

            if (!noData)
            {
                var dc = await pc.createDataChannel(DATA_CHANNEL_LABEL).ConfigureAwait(false);
                dc.onopen += () =>
                {
                    logger.LogDebug("Data channel open, sending echo probe \"{Probe}\".", pseudo);
                    dc.send(pseudo);
                };
                dc.onmessage += (rdc, proto, data) =>
                {
                    string echoed = Encoding.UTF8.GetString(data);
                    logger.LogDebug("Data channel received \"{Echoed}\".", echoed);
                    dataChannelEcho.TrySetResult(echoed == pseudo);
                };
            }

            var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.onconnectionstatechange += (state) =>
            {
                logger.LogDebug("Peer connection state changed to {State}.", state);
                if (state == RTCPeerConnectionState.connected) { connected.TrySetResult(true); }
                else if (state == RTCPeerConnectionState.failed || state == RTCPeerConnectionState.closed) { connected.TrySetResult(false); }
            };

            var offer = pc.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true });
            await pc.setLocalDescription(offer).ConfigureAwait(false);

            // Short circuit here if no ICE candidates were gathered. This is only likely to happen if a relay only policy was requested and
            // the TURN server was not valid or the credentials failed.
            if(pc.GetRtpChannel().Candidates.Count == 0)
            {
                logger.LogWarning("No ICE candidates were gathered. Check the STUN/TURN server configuration.");

                return WriteResult(asJson,
                    new EchoResult(false, url, pc.connectionState.ToString(), null, false, 0, 0,
                        "No ICE candidates were gathered. Check the STUN/TURN server configuration."),
                    ExitCodes.Failed);
            }

            var stopwatch = Stopwatch.StartNew();

            using var content = new StringContent(offer.toJSON(), Encoding.UTF8, "application/json");
            using var response = await httpClient.PostAsync(endpointUri, content, ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return WriteResult(asJson,
                    new EchoResult(false, url, pc.connectionState.ToString(), null, false, 0, 0,
                        $"The echo server returned HTTP {(int)response.StatusCode}."),
                    ExitCodes.Failed);
            }

            string answerStr = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!RTCSessionDescriptionInit.TryParse(answerStr, out var answerInit))
            {
                return WriteResult(asJson,
                    new EchoResult(false, url, pc.connectionState.ToString(), null, false, 0, 0,
                        "The echo server's answer could not be parsed as an SDP answer."),
                    ExitCodes.Failed);
            }

            var setAnswerResult = pc.setRemoteDescription(answerInit);
            if (setAnswerResult != SetDescriptionResultEnum.OK)
            {
                return WriteResult(asJson,
                    new EchoResult(false, url, pc.connectionState.ToString(), null, false, 0, 0,
                        $"The SDP answer could not be applied: {setAnswerResult}."),
                    ExitCodes.Failed);
            }

            // With --relay-only every candidate pair routes through the (public) TURN relay. If the
            // remote peer only offered private/loopback candidates the relay cannot create a
            // permission for them and the connection will fail, so warn up front rather than after a
            // timeout.
            if (relayOnly)
            {
                WarnIfRemoteCandidatesAllPrivate(answerInit.sdp, logger);
            }

            var connectCompleted = await Task.WhenAny(connected.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), ct)).ConfigureAwait(false);

            if (connectCompleted != connected.Task || !await connected.Task.ConfigureAwait(false))
            {
                return WriteResult(asJson,
                    new EchoResult(false, url, pc.connectionState.ToString(), stopwatch.ElapsedMilliseconds, false, audioEchoed, videoEchoed,
                        connectCompleted == connected.Task
                            ? $"The peer connection failed (state {pc.connectionState})."
                            : $"The peer connection did not reach connected within {timeoutSeconds}s.",
                        GetSelectedPair(pc)),
                    ExitCodes.Timeout);
            }

            long connectTimeMs = stopwatch.ElapsedMilliseconds;

            // Media runs alongside the data channel check, for --duration seconds from here.
            Task? mediaWindow = null;
            if (sendMedia)
            {
                await Task.Delay(MEDIA_SETTLE_MS, ct).ConfigureAwait(false);

                if (sendAudio)
                {
                    audioSource = new AudioExtrasSource(new AudioEncoder(), new AudioSourceOptions { AudioSource = AudioSourcesEnum.SineWave });
                    audioSource.RestrictFormats(f => f.Codec == AudioCodecsEnum.PCMU);
                    audioSource.OnAudioSourceEncodedSample += pc.SendAudio;
                    audioSource.SetAudioSourceFormat(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU));
                    await audioSource.StartAudio().ConfigureAwait(false);
                }

                if (sendVideo)
                {
                    videoSource = new VideoTestPatternSource(new VP8Codec());
                    videoSource.RestrictFormats(f => f.Codec == VideoCodecsEnum.VP8);
                    videoSource.SetFrameRate(VIDEO_FPS);
                    videoSource.OnVideoSourceEncodedSample += pc.SendVideo;
                    videoSource.SetVideoSourceFormat(new VideoFormat(VideoCodecsEnum.VP8, VP8_PAYLOAD_ID));
                    await videoSource.StartVideo().ConfigureAwait(false);
                }

                logger.LogDebug("Sending {Audio}{Video} for {Seconds}s.", sendAudio ? "a PCMU tone " : "",
                    sendVideo ? $"a VP8 test pattern at {VIDEO_FPS}fps " : "", mediaSeconds);

                // Stops the sources after --duration, even if the data channel check is still waiting.
                mediaWindow = StopMediaAfterAsync(TimeSpan.FromSeconds(mediaSeconds), pc, audioSource, videoSource, ct);
            }

            bool echoOk = noData;
            if (!noData)
            {
                var echoCompleted = await Task.WhenAny(dataChannelEcho.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), ct)).ConfigureAwait(false);
                echoOk = echoCompleted == dataChannelEcho.Task && await dataChannelEcho.Task.ConfigureAwait(false);
            }

            if (mediaWindow != null)
            {
                await mediaWindow.ConfigureAwait(false);
                await Task.Delay(MEDIA_DRAIN_MS, ct).ConfigureAwait(false);
            }

            var problems = new List<string>();
            if (!echoOk) { problems.Add("the data channel did not echo the probe message"); }
            if (sendAudio && audioEchoed == 0) { problems.Add("no audio was echoed back"); }
            if (sendVideo && videoEchoed == 0) { problems.Add("no video was echoed back"); }
            bool success = problems.Count == 0;

            return WriteResult(asJson,
                WithSentCounts(new EchoResult(success, url, pc.connectionState.ToString(), connectTimeMs, !noData && echoOk, audioEchoed, videoEchoed,
                    success ? null : $"The connection succeeded but {string.Join(", and ", problems)}.",
                    GetSelectedPair(pc))),
                success ? ExitCodes.Ok : ExitCodes.Failed);
        }
        catch (OperationCanceledException)
        {
            return WriteResult(asJson,
                WithSentCounts(new EchoResult(false, url, pc.connectionState.ToString(), null, false, audioEchoed, videoEchoed, "Cancelled or the request timed out.",
                    GetSelectedPair(pc))),
                ExitCodes.Timeout);
        }
        catch (Exception excp)
        {
            return WriteResult(asJson,
                WithSentCounts(new EchoResult(false, url, pc.connectionState.ToString(), null, false, audioEchoed, videoEchoed, excp.Message,
                    GetSelectedPair(pc))),
                ExitCodes.TransportError);
        }
        finally
        {
            await StopMediaAsync(pc, audioSource, videoSource).ConfigureAwait(false);
            videoSource?.Dispose();
            pc.Close("echo test complete");
        }
    }

    /// <summary>Waits for the media window to pass, or the run to be cancelled, then stops the media sources.</summary>
    private static async Task StopMediaAfterAsync(TimeSpan window, RTCPeerConnection pc,
        AudioExtrasSource? audioSource, VideoTestPatternSource? videoSource, CancellationToken ct)
    {
        try
        {
            await Task.Delay(window, ct).ConfigureAwait(false);
        }
        finally
        {
            await StopMediaAsync(pc, audioSource, videoSource).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Stops the media sources so nothing more is sent. Safe to call more than once, and with
    /// sources that were never created.
    /// </summary>
    private static async Task StopMediaAsync(RTCPeerConnection pc, AudioExtrasSource? audioSource, VideoTestPatternSource? videoSource)
    {
        if (audioSource != null)
        {
            audioSource.OnAudioSourceEncodedSample -= pc.SendAudio;
            try { await audioSource.CloseAudio().ConfigureAwait(false); } catch { /* best effort */ }
        }

        if (videoSource != null)
        {
            videoSource.OnVideoSourceEncodedSample -= pc.SendVideo;
            try { await videoSource.CloseVideo().ConfigureAwait(false); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Reads the candidate pair ICE nominated and the socket that carries it. Null until a pair
    /// has been nominated. A relayed pair is carried by the socket to its TURN server: the RTP
    /// channel's UDP socket, or the TCP socket opened for a turn:?transport=tcp or turns: server.
    /// </summary>
    private static SelectedPairResult? GetSelectedPair(RTCPeerConnection pc)
    {
        try
        {
            return ReadSelectedPair(pc);
        }
        catch (Exception)
        {
            // Diagnostic only: a socket closed under us must not replace the result being reported.
            return null;
        }
    }

    private static SelectedPairResult? ReadSelectedPair(RTCPeerConnection pc)
    {
        var iceChannel = pc.GetRtpChannel();
        var nominated = iceChannel?.NominatedEntry;
        var local = nominated?.LocalCandidate;
        var remote = nominated?.RemoteCandidate;

        if (iceChannel == null || local == null || remote == null)
        {
            return null;
        }

        var turnServer = local.type == RTCIceCandidateType.relay ? local.IceServer : null;

        IPEndPoint? remoteEndPoint = turnServer != null
            ? turnServer.ServerEndPoint
            : remote.DestinationEndPoint ?? (IPAddress.TryParse(remote.address, out var remoteAddress) ? new IPEndPoint(remoteAddress, remote.port) : null);

        string transport = "udp";
        IPEndPoint? localEndPoint = iceChannel.RTPLocalEndPoint;

        if (turnServer?.Uri != null && turnServer.Protocol == ProtocolType.Tcp)
        {
            transport = turnServer.Uri.Scheme == STUNSchemesEnum.turns ? "tls" : "tcp";
            // A connection that has been lost has a closed socket until an ICE restart makes a new one.
            localEndPoint = iceChannel.RtpTcpSocketByUri.TryGetValue(turnServer.Uri, out var tcpSocket) && tcpSocket.Connected
                ? tcpSocket.LocalEndPoint as IPEndPoint
                : null;
        }
        else if (localEndPoint != null && remoteEndPoint != null &&
            (localEndPoint.Address.Equals(IPAddress.Any) || localEndPoint.Address.Equals(IPAddress.IPv6Any)))
        {
            // The RTP socket is bound to every address (and so is the host candidate ICE holds for
            // it). Report the address the OS routes to the remote end from instead.
            var sourceAddress = NetServices.GetLocalAddressForRemote(remoteEndPoint.Address);
            if (sourceAddress != null)
            {
                localEndPoint = new IPEndPoint(sourceAddress, localEndPoint.Port);
            }
        }

        return new SelectedPairResult(
            ToCandidateResult(local),
            ToCandidateResult(remote),
            new SocketResult(transport, Unmap(localEndPoint)?.ToString(), Unmap(remoteEndPoint)?.ToString()),
            turnServer?.Uri?.ToString());
    }

    /// <summary>Shows an IPv4 address a dual mode socket reports as ::ffff:a.b.c.d in its IPv4 form.</summary>
    private static IPEndPoint? Unmap(IPEndPoint? endPoint) =>
        endPoint != null && endPoint.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port) : endPoint;

    private static CandidateResult ToCandidateResult(RTCIceCandidate candidate) =>
        new(candidate.type.ToString(),
            candidate.protocol.ToString(),
            candidate.address,
            candidate.port,
            string.IsNullOrWhiteSpace(candidate.relatedAddress) ? null : candidate.relatedAddress,
            candidate.relatedPort > 0 ? candidate.relatedPort : null);

    private static string FormatEndPoint(string address, int port) =>
        IPAddress.TryParse(address, out var ip) ? new IPEndPoint(ip, port).ToString() : $"{address}:{port}";

    /// <summary>
    /// Parses the candidate addresses out of the remote answer SDP and, if every one is a
    /// private/loopback address, warns that a public TURN relay cannot reach them under --relay-only.
    /// mDNS (.local) candidates are not IP literals so they are ignored.
    /// </summary>
    private static void WarnIfRemoteCandidatesAllPrivate(string? answerSdp, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(answerSdp))
        {
            return;
        }

        var addresses = new List<IPAddress>();
        foreach (var line in answerSdp.Split('\n'))
        {
            // a=candidate:<foundation> <component> <transport> <priority> <address> <port> typ <type> ...
            int idx = line.IndexOf("candidate:", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                continue;
            }

            var parts = line[idx..].Trim().Split(' ');
            if (parts.Length >= 5 && IPAddress.TryParse(parts[4], out var addr))
            {
                addresses.Add(addr);
            }
        }

        if (addresses.Count > 0 && addresses.TrueForAll(IsPrivateAddress))
        {
            logger.LogWarning("--relay-only is set but the remote peer's {Count} candidate(s) are all private/loopback addresses ({Addresses}). " +
                "A public TURN relay (e.g. Cloudflare) cannot create permissions for private addresses, so the connection will likely fail. " +
                "Use a publicly reachable peer, or drop --relay-only.",
                addresses.Count, string.Join(", ", addresses));
        }
    }

    private static bool IsPrivateAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);   // link-local
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Link-local (fe80::/10), site-local (deprecated) or unique-local (fc00::/7).
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    private static int WriteResult(bool asJson, EchoResult result, int exitCode)
    {
        if (asJson)
        {
            WriteJson(result);
        }
        else if (result.Success)
        {
            string echo = result.DataChannelEcho ? "data channel echo OK" : "connected (no data channel)";
            Console.WriteLine($"WebRTC echo test to {result.Url} succeeded in {result.ConnectTimeMs}ms: {echo}.");
            WritePair(Console.Out, result.SelectedCandidatePair);
            WriteMedia(Console.Out, result);
        }
        else
        {
            Console.Error.WriteLine($"WebRTC echo test to {result.Url} failed (state {result.ConnectionState}): {result.Error}");
            WritePair(Console.Error, result.SelectedCandidatePair);
            WriteMedia(Console.Error, result);
        }

        return exitCode;
    }

    /// <summary>Writes the RTP packet counts, when any media was sent or came back.</summary>
    private static void WriteMedia(TextWriter writer, EchoResult result)
    {
        if (result.AudioPacketsSent == 0 && result.AudioPacketsEchoed == 0 &&
            result.VideoPacketsSent == 0 && result.VideoPacketsEchoed == 0)
        {
            return;
        }

        writer.WriteLine($"  Media:    audio {result.AudioPacketsSent} RTP packets sent, {result.AudioPacketsEchoed} echoed; " +
            $"video {result.VideoPacketsSent} sent, {result.VideoPacketsEchoed} echoed.");
    }

    private static void WritePair(TextWriter writer, SelectedPairResult? pair)
    {
        if (pair == null)
        {
            return;
        }

        string turn = pair.TurnServer != null ? $" (TURN server {pair.TurnServer})" : string.Empty;
        writer.WriteLine($"  ICE pair: local {pair.Local.Type} {FormatEndPoint(pair.Local.Address, pair.Local.Port)} -> " +
            $"remote {pair.Remote.Type} {FormatEndPoint(pair.Remote.Address, pair.Remote.Port)}.");
        writer.WriteLine($"  Socket:   {pair.Socket.Transport} {pair.Socket.LocalEndPoint ?? "?"} -> {pair.Socket.RemoteEndPoint ?? "?"}{turn}.");
    }
}
