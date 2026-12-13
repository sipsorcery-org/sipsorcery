//-----------------------------------------------------------------------------
// Filename: FakeIcePeer.cs
//
// Description: One of a remote ICE agent's sockets for RtpIceChannel unit tests:
// a loopback UDP socket with the agent's ICE credentials that answers the
// channel's connectivity checks as the test tells it to, records them, and can
// send the channel binding requests claiming either role.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 12 Dec 2026  Claude          Created.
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

        /// <summary>The checks received with this socket's credentials, in order.</summary>
        public ConcurrentQueue<STUNMessage> Checks { get; } = new ConcurrentQueue<STUNMessage>();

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
        public async Task<STUNMessage> SendRequest(bool claimControlling, ulong tiebreaker, bool useCandidate = false)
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
            _udp.Send(bytes, bytes.Length, _channel.RTPLocalEndPoint);

            var done = await Task.WhenAny(answer.Task, Task.Delay(5000));
            Assert.True(done == answer.Task, "No answer to the binding request within 5 s.");
            return await answer.Task;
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
                x.AttributeType == STUNAttributeTypesEnum.IceControlled).Value);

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

                var message = STUNMessage.ParseSTUNMessage(received.Buffer, received.Buffer.Length);
                if (message == null)
                {
                    continue;
                }

                if (message.Header.MessageType != STUNMessageTypesEnum.BindingRequest)
                {
                    if (_transactions.TryRemove(Encoding.ASCII.GetString(message.Header.TransactionId), out var answer))
                    {
                        answer.TrySetResult(message);
                    }
                    continue;
                }

                var username = message.Attributes.FirstOrDefault(x => x.AttributeType == STUNAttributeTypesEnum.Username);
                bool valid = username != null &&
                    Encoding.UTF8.GetString(username.Value) == $"{User}:{_channel.LocalIceUser}" &&
                    message.CheckIntegrity(Encoding.UTF8.GetBytes(Password));

                if (!valid)
                {
                    Interlocked.Increment(ref _invalidChecks);
                    continue;
                }

                Checks.Enqueue(message);

                int errorCode = Answer(message);
                STUNMessage response;
                if (errorCode == 0)
                {
                    response = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
                    response.AddXORMappedAddressAttribute(received.RemoteEndPoint.Address, received.RemoteEndPoint.Port);
                }
                else
                {
                    response = new STUNMessage(STUNMessageTypesEnum.BindingErrorResponse);
                    response.Attributes.Add(new STUNErrorCodeAttribute(errorCode, errorCode == 487 ? "Role Conflict" : "Error"));
                }
                response.Header.TransactionId = message.Header.TransactionId;

                var bytes = response.ToByteBufferStringKey(Password, true);
                try
                {
                    _udp.Send(bytes, bytes.Length, received.RemoteEndPoint);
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
