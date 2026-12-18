//-----------------------------------------------------------------------------
// Filename: SignallingTestClient.cs
//
// Description: The remote party's end of a signalling web socket, for the
// tests of WebRTCWebSocketPeerAspNet and MapWebRTC.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.IntegrationTests
{
    /// <summary>
    /// The remote party's end of a signalling web socket. It collects whole messages as they arrive,
    /// and answers and sends offers for a peer connection of its own.
    /// </summary>
    internal sealed class SignallingTestClient
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private readonly WebSocket _socket;
        private readonly Channel<string> _messages = Channel.CreateUnbounded<string>();

        /// <summary>
        /// Completes when the web socket closes or is dropped.
        /// </summary>
        public Task Closed { get; }

        public SignallingTestClient(WebSocket socket)
        {
            _socket = socket;
            Closed = Task.Run(ReceiveAsync);
        }

        /// <summary>
        /// Answers the server's offer from Bob and waits for Bob to connect. The offer and answer
        /// carry the candidates, so none are exchanged separately.
        /// </summary>
        public async Task AnswerAndConnectAsync(RTCPeerConnection bob)
        {
            var bobConnected = ConnectedAsync(bob);

            var offer = await WithTimeout(NextDescriptionAsync());
            Assert.Equal(RTCSdpType.offer, offer.type);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            await bob.setLocalDescription(answer);
            await SendAsync(answer.toJSON());

            await WithTimeout(bobConnected);
        }

        /// <summary>
        /// Sends an offer from Bob, in two frames, and sets the answer that comes back.
        /// </summary>
        public async Task RenegotiateAsync(RTCPeerConnection bob)
        {
            var offer = bob.createOffer();
            await bob.setLocalDescription(offer);
            await SendInTwoFramesAsync(offer.toJSON());

            var answer = await WithTimeout(NextDescriptionAsync());
            Assert.Equal(RTCSdpType.answer, answer.type);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(answer));
        }

        public Task SendAsync(string message) =>
            _socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(message)), WebSocketMessageType.Text, true, CancellationToken.None);

        public async Task SendInTwoFramesAsync(string message)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            var half = bytes.Length / 2;
            await _socket.SendAsync(new ArraySegment<byte>(bytes, 0, half), WebSocketMessageType.Text, false, CancellationToken.None);
            await _socket.SendAsync(new ArraySegment<byte>(bytes, half, bytes.Length - half), WebSocketMessageType.Text, true, CancellationToken.None);
        }

        /// <summary>
        /// The next message that matches, skipping the others.
        /// </summary>
        public async Task<string> NextAsync(Func<string, bool> match)
        {
            await foreach (var message in _messages.Reader.ReadAllAsync())
            {
                if (match(message))
                {
                    return message;
                }
            }

            throw new InvalidOperationException("The web socket closed before the expected message arrived.");
        }

        public async Task<RTCSessionDescriptionInit> NextDescriptionAsync()
        {
            var message = await NextAsync(m => RTCSessionDescriptionInit.TryParse(m, out _));
            RTCSessionDescriptionInit.TryParse(message, out var description);
            return description;
        }

        /// <summary>
        /// A peer connection with one audio track, for either end.
        /// </summary>
        public static RTCPeerConnection CreatePeerConnection()
        {
            var pc = new RTCPeerConnection();
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            return pc;
        }

        /// <summary>
        /// Completes when the peer connection is connected.
        /// </summary>
        public static Task ConnectedAsync(RTCPeerConnection pc)
        {
            var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.onconnectionstatechange += state =>
            {
                if (state == RTCPeerConnectionState.connected)
                {
                    connected.TrySetResult(true);
                }
            };
            return connected.Task;
        }

        public static async Task WithTimeout(Task task)
        {
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(Timeout)));
            await task;
        }

        public static async Task<T> WithTimeout<T>(Task<T> task)
        {
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(Timeout)));
            return await task;
        }

        private async Task ReceiveAsync()
        {
            var buffer = new byte[4096];
            var message = new List<byte>();

            try
            {
                while (true)
                {
                    var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    message.AddRange(new ArraySegment<byte>(buffer, 0, result.Count));

                    if (result.EndOfMessage)
                    {
                        _messages.Writer.TryWrite(Encoding.UTF8.GetString(message.ToArray()));
                        message.Clear();
                    }
                }
            }
            catch (Exception)
            {
                // The server dropped the web socket, or the test disposed of it.
            }
            finally
            {
                _messages.Writer.TryComplete();
            }
        }
    }
}
