//-----------------------------------------------------------------------------
// Filename: FakeIcePeer.cs
//
// Description: One of a remote ICE agent's sockets for RtpIceChannel unit tests:
// a loopback UDP socket with the agent's ICE credentials that answers the
// channel's connectivity checks as the test tells it to, records them, and can
// send the channel binding requests claiming either role. It also records the
// other datagrams it gets, as media, and can send them.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 12 Dec 2026  Claude          Created.
// 13 Dec 2026  Claude          Media datagrams, where checks and answers came from, requests
//                              sent through a relay.
// 21 Dec 2026  Claude          Answer delays by check, and checks answered when the test chooses.
// 21 Dec 2026  Claude          The STUN messages sent and received, for the ICE golden transcripts.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.Sys;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    /// <summary>
    /// One of a remote ICE agent's sockets. Checks from the channel that carry its credentials are
    /// answered as <see cref="Answer"/> says and recorded; others are counted as invalid and not answered.
    /// </summary>
    internal sealed class FakeIcePeer : IDisposable
    {
        private readonly RtpIceChannel _channel;
        private readonly UdpClient _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly ConcurrentDictionary<string, TaskCompletionSource<STUNMessage>> _transactions =
            new ConcurrentDictionary<string, TaskCompletionSource<STUNMessage>>();

        private int _invalidChecks;

        public string User { get; }
        public string Password { get; }

        /// <summary>
        /// The STUN error code to answer a check with, or 0 to answer it with a success response.
        /// </summary>
        public Func<STUNMessage, int> Answer { get; set; } = _ => 0;

        /// <summary>
        /// How long to wait before answering a check, in milliseconds, by the check and where it came from
        /// (as one of the channel's relay addresses), or a negative number not to answer it at all. Answered
        /// at once if 0.
        /// </summary>
        public Func<STUNMessage, IPEndPoint, int> AnswerDelay { get; set; } = (_, _) => 0;

        /// <summary>The checks received with this socket's credentials, in order.</summary>
        public ConcurrentQueue<STUNMessage> Checks { get; } = new ConcurrentQueue<STUNMessage>();

        /// <summary>Where each of <see cref="Checks"/> came from, in the same order.</summary>
        public ConcurrentQueue<IPEndPoint> CheckSources { get; } = new ConcurrentQueue<IPEndPoint>();

        /// <summary>Where the answers to <see cref="SendRequest"/> came from, in order.</summary>
        public ConcurrentQueue<IPEndPoint> ResponseSources { get; } = new ConcurrentQueue<IPEndPoint>();

        /// <summary>The datagrams received that aren't STUN, as media, with where they came from.</summary>
        public ConcurrentQueue<(IPEndPoint From, byte[] Data)> Datagrams { get; } = new ConcurrentQueue<(IPEndPoint From, byte[] Data)>();

        /// <summary>
        /// Called with each STUN message the socket sends, or receives with its credentials: true if it
        /// sent it, the message, and where it went to or came from.
        /// </summary>
        public Action<bool, STUNMessage, IPEndPoint> OnStunMessage { get; set; }

        public int InvalidChecksReceived => _invalidChecks;

        public int NominationsReceived => Checks.Count(x => x.Attributes.Any(a => a.AttributeType == STUNAttributeTypesEnum.UseCandidate));

        public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint).Port;

        public FakeIcePeer(RtpIceChannel channel, string user, string password)
        {
            _channel = channel;
            User = user;
            Password = password;
            _ = Task.Run(Receive);
        }

        /// <summary>A host candidate for this socket, to give the channel as a remote candidate.</summary>
        public RTCIceCandidate Candidate()
        {
            var candidate = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, (ushort)Port, RTCIceCandidateType.host);
            candidate.SetDestinationEndPoint(new IPEndPoint(IPAddress.Loopback, Port));
            return candidate;
        }

        /// <summary>
        /// Sends the channel a binding request with its current credentials, claiming a role with a
        /// tiebreaker, and waits for the answer.
        /// </summary>
        /// <param name="to">Where to send it, the channel's socket if null, or one of its relay addresses.</param>
        public async Task<STUNMessage> SendRequest(bool claimControlling, ulong tiebreaker, bool useCandidate = false, IPEndPoint to = null)
        {
            var request = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            request.Header.TransactionId = Encoding.ASCII.GetBytes(Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH));
            request.AddUsernameAttribute($"{_channel.LocalIceUser}:{User}");
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, BitConverter.GetBytes(1_000_000u)));
            request.Attributes.Add(new STUNAttribute(
                claimControlling ? STUNAttributeTypesEnum.IceControlling : STUNAttributeTypesEnum.IceControlled,
                NetConvert.GetBytes(tiebreaker)));
            if (useCandidate)
            {
                request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.UseCandidate, null));
            }

            var answer = new TaskCompletionSource<STUNMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            _transactions[Encoding.ASCII.GetString(request.Header.TransactionId)] = answer;

            var bytes = request.ToByteBufferStringKey(_channel.LocalIcePassword, true);
            OnStunMessage?.Invoke(true, request, to ?? _channel.RTPLocalEndPoint);
            _udp.Send(bytes, bytes.Length, to ?? _channel.RTPLocalEndPoint);

            var done = await Task.WhenAny(answer.Task, Task.Delay(5000));
            Assert.True(done == answer.Task, "No answer to the binding request within 5 s.");
            return await answer.Task;
        }

        /// <summary>Sends a datagram, as media.</summary>
        public void Send(byte[] data, IPEndPoint to) => _udp.Send(data, data.Length, to);

        /// <summary>
        /// Answers one of <see cref="Checks"/>, as one <see cref="AnswerDelay"/> held back, when the test
        /// chooses: an answer that arrives late, after the channel has sent other checks.
        /// </summary>
        /// <param name="check">The check to answer.</param>
        /// <param name="from">Where it came from, its entry in <see cref="CheckSources"/>.</param>
        /// <param name="errorCode">The STUN error code to answer with, or 0 for a success response.</param>
        public void AnswerCheck(STUNMessage check, IPEndPoint from, int errorCode)
        {
            SendAnswer(AnswerMessage(check, from, errorCode), from);
        }

        private void SendAnswer(STUNMessage response, IPEndPoint to)
        {
            var bytes = response.ToByteBufferStringKey(Password, true);
            OnStunMessage?.Invoke(true, response, to);
            _udp.Send(bytes, bytes.Length, to);
        }

        /// <summary>The answer to a check: a success response, or an error response with the error code.</summary>
        private STUNMessage AnswerMessage(STUNMessage check, IPEndPoint from, int errorCode)
        {
            STUNMessage response;
            if (errorCode == 0)
            {
                response = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
                response.AddXORMappedAddressAttribute(from.Address, from.Port);
            }
            else
            {
                response = new STUNMessage(STUNMessageTypesEnum.BindingErrorResponse);
                response.Attributes.Add(new STUNErrorCodeAttribute(errorCode, errorCode == 487 ? "Role Conflict" : "Error"));
            }
            response.Header.TransactionId = check.Header.TransactionId;

            return response;
        }

        /// <summary>The role a check claimed: true controlling, false controlled, null neither.</summary>
        public static bool? ClaimedRole(STUNMessage check) =>
            check.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.IceControlling) ? true :
            check.Attributes.Any(x => x.AttributeType == STUNAttributeTypesEnum.IceControlled) ? false :
            (bool?)null;

        /// <summary>The tiebreaker a check claimed its role with.</summary>
        public static ulong Tiebreaker(STUNMessage check) =>
            BinaryPrimitives.ReadUInt64BigEndian(check.Attributes.First(x =>
                x.AttributeType == STUNAttributeTypesEnum.IceControlling ||
                x.AttributeType == STUNAttributeTypesEnum.IceControlled).Value.Span);

        /// <summary>The error code of an error response, or 0 for any other message.</summary>
        public static int ErrorCode(STUNMessage response) =>
            response.Attributes.OfType<STUNErrorCodeAttribute>().FirstOrDefault()?.ErrorCode ?? 0;

        private async Task Receive()
        {
            while (true)
            {
                UdpReceiveResult received;
                try
                {
                    received = await _udp.ReceiveAsync();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    continue;
                }

                if (received.Buffer.Length > 0 && received.Buffer[0] > 0x03)
                {
                    // STUN messages begin with two zero bits (RFC 8489 Section 5), which tells them from media.
                    Datagrams.Enqueue((received.RemoteEndPoint, received.Buffer));
                    continue;
                }

                var message = STUNMessage.ParseSTUNMessage(received.Buffer, received.Buffer.Length);
                if (message == null)
                {
                    continue;
                }

                if (message.Header.MessageType != STUNMessageTypesEnum.BindingRequest)
                {
                    if (_transactions.TryRemove(Encoding.ASCII.GetString(message.Header.TransactionId), out var answer))
                    {
                        OnStunMessage?.Invoke(false, message, received.RemoteEndPoint);
                        ResponseSources.Enqueue(received.RemoteEndPoint);
                        answer.TrySetResult(message);
                    }
                    continue;
                }

                var username = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Username);
                bool valid = username != null &&
                    Encoding.UTF8.GetString(username.Value.ToArray()) == $"{User}:{_channel.LocalIceUser}" &&
                    message.CheckIntegrity(Encoding.UTF8.GetBytes(Password));

                if (!valid)
                {
                    Interlocked.Increment(ref _invalidChecks);
                    continue;
                }

                OnStunMessage?.Invoke(false, message, received.RemoteEndPoint);
                CheckSources.Enqueue(received.RemoteEndPoint);
                Checks.Enqueue(message);

                int delay = AnswerDelay(message, received.RemoteEndPoint);
                if (delay < 0)
                {
                    continue;
                }

                var response = AnswerMessage(message, received.RemoteEndPoint, Answer(message));
                if (delay > 0)
                {
                    var to = received.RemoteEndPoint;
                    _ = Task.Delay(delay).ContinueWith(_ =>
                    {
                        try { SendAnswer(response, to); } catch (ObjectDisposedException) { }
                    });
                    continue;
                }

                try
                {
                    SendAnswer(response, received.RemoteEndPoint);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        public void Dispose()
        {
            _udp.Dispose();
        }
    }
}
