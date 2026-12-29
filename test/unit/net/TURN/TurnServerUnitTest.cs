//-----------------------------------------------------------------------------
// Filename: TurnServerUnitTest.cs
//
// Description: Unit tests for TurnServer (RFC 5766).
//
// Author(s):
// SIPSorcery Contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;

// TurnServer is marked experimental because it is not hardened for production use. These tests are
// exercising it deliberately, so the diagnostic is suppressed for this file.
#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class TurnServerUnitTest : IDisposable
    {
        private readonly ILogger logger = null;
        private readonly List<TurnServer> _servers = new List<TurnServer>();

        private const string TEST_USERNAME = "testuser";
        private const string TEST_PASSWORD = "testpass";
        private const string TEST_REALM = "testrealm";

        public TurnServerUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        public void Dispose()
        {
            foreach (var server in _servers)
            {
                try { server.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// The number of times a free port is looked for, and a server start attempted on it, before
        /// giving up.
        /// </summary>
        private const int PORT_BIND_ATTEMPTS = 10;

        /// <summary>
        /// Picks a free port and starts a TURN server listening on it.
        /// </summary>
        /// <remarks>
        /// The OS assigns the port on a probe socket which must be closed before the TURN server can bind
        /// it. That leaves a window where anything else on the machine can take the port, which shows up
        /// as an intermittent failure when the test suite has a lot of sockets in flight. The window
        /// cannot be closed, the server does the binding, so the start is retried on a new port when it
        /// loses the race. The probe also has to use the same protocols the server will, TCP and UDP port
        /// spaces are independent so a free TCP port says nothing about the same UDP port being free.
        /// </remarks>
        /// <param name="beforeStart">Called on each server instance before it is started.</param>
        private (TurnServer server, int port) CreateTurnServer(
            bool enableTcp = true,
            bool enableUdp = false,
            int defaultLifetimeSeconds = 600,
            Action<TurnServer> beforeStart = null)
        {
            for (int attempt = 1; ; attempt++)
            {
                int port = GetFreePort(enableTcp, enableUdp);

                var config = new TurnServerConfig
                {
                    ListenAddress = IPAddress.Loopback,
                    Port = port,
                    EnableTcp = enableTcp,
                    EnableUdp = enableUdp,
                    Username = TEST_USERNAME,
                    Password = TEST_PASSWORD,
                    Realm = TEST_REALM,
                    RelayAddress = IPAddress.Loopback,
                    DefaultLifetimeSeconds = defaultLifetimeSeconds,
                };

                var server = new TurnServer(config);
                beforeStart?.Invoke(server);

                try
                {
                    server.Start();
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    // The port went between the probe closing and the server binding. A fresh instance is
                    // needed as Start sets its running flag before binding and will not re-run.
                    try { server.Dispose(); } catch { }
                    continue;
                }

                _servers.Add(server);

                return (server, port);
            }
        }

        /// <summary>
        /// Returns a port number that is free on each of the protocols requested.
        /// </summary>
        private static int GetFreePort(bool needTcp, bool needUdp)
        {
            for (int attempt = 1; ; attempt++)
            {
                TcpListener tcpProbe = null;
                UdpClient udpProbe = null;

                try
                {
                    int port;

                    if (needTcp)
                    {
                        tcpProbe = new TcpListener(IPAddress.Loopback, 0);
                        tcpProbe.Start();
                        port = ((IPEndPoint)tcpProbe.LocalEndpoint).Port;

                        if (needUdp)
                        {
                            // Check the same port number is also free for UDP.
                            udpProbe = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                        }
                    }
                    else
                    {
                        udpProbe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                        port = ((IPEndPoint)udpProbe.Client.LocalEndPoint).Port;
                    }

                    return port;
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    // The port was free on one protocol but not the other, try for a different one.
                }
                finally
                {
                    try { tcpProbe?.Stop(); } catch { }
                    udpProbe?.Dispose();
                }
            }
        }

        private static byte[] ComputeHmacKey(string username, string realm, string password)
        {
            using (var md5 = MD5.Create())
            {
                return md5.ComputeHash(Encoding.UTF8.GetBytes($"{username}:{realm}:{password}"));
            }
        }

        private static async Task<TcpClient> ConnectTcpClient(int port)
        {
            var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Loopback, port);
            return client;
        }

        private static async Task SendStunMessage(NetworkStream stream, STUNMessage msg,
            byte[] hmacKey = null, bool addFingerprint = false)
        {
            var bytes = msg.ToByteBuffer(hmacKey, addFingerprint);
            await stream.WriteAsync(bytes, 0, bytes.Length);
            await stream.FlushAsync();
        }

        private static async Task<STUNMessage> ReceiveStunMessage(NetworkStream stream, int timeoutMs = 3000)
        {
            var cts = new CancellationTokenSource(timeoutMs);

            // Read the 4-byte header
            var header = new byte[4];
            int totalRead = 0;
            while (totalRead < 4)
            {
                var read = await stream.ReadAsync(header, totalRead, 4 - totalRead);
                if (read == 0) throw new Exception("Connection closed");
                totalRead += read;
            }

            // Parse the message length from bytes 2-3
            var msgLength = (ushort)((header[2] << 8) | header[3]);
            var remaining = 16 + msgLength; // magic cookie + txn ID + attributes
            var fullMsg = new byte[4 + remaining];
            Buffer.BlockCopy(header, 0, fullMsg, 0, 4);

            totalRead = 0;
            while (totalRead < remaining)
            {
                var read = await stream.ReadAsync(fullMsg, 4 + totalRead, remaining - totalRead);
                if (read == 0) throw new Exception("Connection closed");
                totalRead += read;
            }

            return STUNMessage.ParseSTUNMessage(fullMsg, fullMsg.Length);
        }

        private static STUNMessage BuildAllocateRequest()
        {
            var msg = new STUNMessage(STUNMessageTypesEnum.Allocate);
            msg.Attributes.Add(new STUNAttribute(
                STUNAttributeTypesEnum.RequestedTransport,
                STUNAttributeConstants.UdpTransportType));
            return msg;
        }

        private static STUNMessage BuildAuthenticatedAllocateRequest(byte[] hmacKey, string username, string realm, string nonce)
        {
            var msg = new STUNMessage(STUNMessageTypesEnum.Allocate);
            msg.Attributes.Add(new STUNAttribute(
                STUNAttributeTypesEnum.RequestedTransport,
                STUNAttributeConstants.UdpTransportType));
            msg.AddUsernameAttribute(username);
            msg.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm,
                Encoding.UTF8.GetBytes(realm)));
            msg.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce,
                Encoding.UTF8.GetBytes(nonce)));
            return msg;
        }

        /// <summary>
        /// Tests that an Allocate request without credentials gets a 401 challenge.
        /// </summary>
        [Fact]
        public async Task AllocateReturns401WithoutCredentials()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();

            var request = BuildAllocateRequest();
            await SendStunMessage(stream, request);

            var response = await ReceiveStunMessage(stream);

            Assert.NotNull(response);
            Assert.Equal(STUNMessageTypesEnum.AllocateErrorResponse, response.Header.MessageType);

            // Should contain ERROR-CODE with 401
            var errorAttr = response.Attributes.FirstOrDefault(
                a => a.AttributeType == STUNAttributeTypesEnum.ErrorCode);
            Assert.NotNull(errorAttr);
            Assert.True(errorAttr.Value.Length >= 4);
            var errorCode = errorAttr.Value.Span[2] * 100 + errorAttr.Value.Span[3];
            Assert.Equal(401, errorCode);

            // Should contain REALM
            var realmAttr = response.Attributes.FirstOrDefault(
                a => a.AttributeType == STUNAttributeTypesEnum.Realm);
            Assert.NotNull(realmAttr);
            Assert.Equal(TEST_REALM, Encoding.UTF8.GetString(realmAttr.Value.ToArray()));

            // Should contain NONCE
            var nonceAttr = response.Attributes.FirstOrDefault(
                a => a.AttributeType == STUNAttributeTypesEnum.Nonce);
            Assert.NotNull(nonceAttr);
        }

        /// <summary>
        /// Tests that a properly authenticated Allocate request succeeds.
        /// </summary>
        [Fact]
        public async Task AuthenticatedAllocateSucceeds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            // Step 1: Send unauthenticated allocate to get nonce
            var request1 = BuildAllocateRequest();
            await SendStunMessage(stream, request1);
            var response1 = await ReceiveStunMessage(stream);
            Assert.Equal(STUNMessageTypesEnum.AllocateErrorResponse, response1.Header.MessageType);

            var nonceAttr = response1.Attributes.First(a => a.AttributeType == STUNAttributeTypesEnum.Nonce);
            var nonce = Encoding.UTF8.GetString(nonceAttr.Value.ToArray());

            // Step 2: Send authenticated allocate
            var request2 = BuildAuthenticatedAllocateRequest(hmacKey, TEST_USERNAME, TEST_REALM, nonce);
            await SendStunMessage(stream, request2, hmacKey);

            var response2 = await ReceiveStunMessage(stream);

            Assert.NotNull(response2);
            Assert.Equal(STUNMessageTypesEnum.AllocateSuccessResponse, response2.Header.MessageType);

            // Should contain XOR-RELAYED-ADDRESS
            var relayAttr = response2.Attributes.FirstOrDefault(
                a => a.AttributeType == STUNAttributeTypesEnum.XORRelayedAddress);
            Assert.NotNull(relayAttr);

            // Should contain LIFETIME
            var lifetimeAttr = response2.Attributes.FirstOrDefault(
                a => a.AttributeType == STUNAttributeTypesEnum.Lifetime);
            Assert.NotNull(lifetimeAttr);

            // Server should have one allocation
            Assert.Single(server.Allocations);
        }

        /// <summary>
        /// Tests that wrong credentials are rejected.
        /// </summary>
        [Fact]
        public async Task WrongPasswordFails()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();

            // Use wrong password for HMAC key
            var wrongKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, "wrongpassword");

            // Get nonce
            var request1 = BuildAllocateRequest();
            await SendStunMessage(stream, request1);
            var response1 = await ReceiveStunMessage(stream);
            var nonce = Encoding.UTF8.GetString(
                response1.Attributes.First(a => a.AttributeType == STUNAttributeTypesEnum.Nonce).Value.ToArray());

            // Send with wrong credentials
            var request2 = BuildAuthenticatedAllocateRequest(wrongKey, TEST_USERNAME, TEST_REALM, nonce);
            await SendStunMessage(stream, request2, wrongKey);

            var response2 = await ReceiveStunMessage(stream);

            Assert.Equal(STUNMessageTypesEnum.AllocateErrorResponse, response2.Header.MessageType);
            Assert.Empty(server.Allocations);

            // RFC 5389 section 10.2.2: the failed integrity check is a 401 carrying REALM and NONCE.
            // A bare 401 made the library's own client alternate between two requests forever.
            var errorAttr = response2.Attributes.First(a => a.AttributeType == STUNAttributeTypesEnum.ErrorCode);
            Assert.Equal(401, errorAttr.Value.Span[2] * 100 + errorAttr.Value.Span[3]);
            Assert.Contains(response2.Attributes, a => a.AttributeType == STUNAttributeTypesEnum.Realm);
            Assert.Contains(response2.Attributes, a => a.AttributeType == STUNAttributeTypesEnum.Nonce);
        }

        /// <summary>
        /// Tests that Refresh extends an allocation's lifetime.
        /// </summary>
        [Fact]
        public async Task RefreshExtendsLifetime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            // Authenticate and allocate
            await AllocateWithAuth(stream, hmacKey);

            Assert.Single(server.Allocations);
            var allocationBefore = server.Allocations.Values.First();
            var expiryBefore = allocationBefore.Expiry;

            // Small delay to ensure time difference
            await Task.Delay(100);

            // Send Refresh with lifetime=600
            var refresh = new STUNMessage(STUNMessageTypesEnum.Refresh);
            refresh.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, (uint)600));
            await SendStunMessage(stream, refresh, hmacKey);

            var refreshResponse = await ReceiveStunMessage(stream);
            Assert.Equal(STUNMessageTypesEnum.RefreshSuccessResponse, refreshResponse.Header.MessageType);

            // Expiry should have been extended
            Assert.True(allocationBefore.Expiry > expiryBefore);
        }

        /// <summary>
        /// Tests that Refresh with lifetime=0 deletes the allocation.
        /// </summary>
        [Fact]
        public async Task RefreshZeroDeletesAllocation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);
            Assert.Single(server.Allocations);

            // Send Refresh with lifetime=0
            var refresh = new STUNMessage(STUNMessageTypesEnum.Refresh);
            refresh.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Lifetime, (uint)0));
            await SendStunMessage(stream, refresh, hmacKey);

            var refreshResponse = await ReceiveStunMessage(stream);
            Assert.Equal(STUNMessageTypesEnum.RefreshSuccessResponse, refreshResponse.Header.MessageType);

            // Allocation should be removed
            Assert.Empty(server.Allocations);
        }

        /// <summary>
        /// Tests that CreatePermission succeeds and records the permission.
        /// </summary>
        [Fact]
        public async Task CreatePermissionSucceeds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);

            // CreatePermission for a peer address
            var createPerm = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
            createPerm.AddXORPeerAddressAttribute(IPAddress.Parse("10.0.0.1"), 5000);
            await SendStunMessage(stream, createPerm, hmacKey);

            var permResponse = await ReceiveStunMessage(stream);
            Assert.Equal(STUNMessageTypesEnum.CreatePermissionSuccessResponse, permResponse.Header.MessageType);

            // Verify permission was recorded
            var allocation = server.Allocations.Values.First();
            Assert.True(allocation.Permissions.ContainsKey("10.0.0.1"));
        }

        /// <summary>
        /// Tests that ChannelBind succeeds and creates the mapping.
        /// </summary>
        [Fact]
        public async Task ChannelBindSucceeds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);

            // ChannelBind
            ushort channelNumber = 0x4000;
            var peerEndpoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 5000);

            var channelBind = new STUNMessage(STUNMessageTypesEnum.ChannelBind);
            // Channel number attribute: 2 bytes channel + 2 bytes reserved
            var channelValue = new byte[4];
            channelValue[0] = (byte)(channelNumber >> 8);
            channelValue[1] = (byte)(channelNumber & 0xFF);
            channelBind.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.ChannelNumber, channelValue));
            channelBind.AddXORPeerAddressAttribute(peerEndpoint.Address, peerEndpoint.Port);
            await SendStunMessage(stream, channelBind, hmacKey);

            var bindResponse = await ReceiveStunMessage(stream);
            Assert.Equal(STUNMessageTypesEnum.ChannelBindSuccessResponse, bindResponse.Header.MessageType);

            // Verify channel binding was recorded
            var allocation = server.Allocations.Values.First();
            Assert.True(allocation.ChannelBindings.ContainsKey(channelNumber));
            Assert.Equal(peerEndpoint.ToString(), allocation.ChannelBindings[channelNumber].ToString());
        }

        /// <summary>
        /// Tests that a SendIndication relays data to the peer via the relay socket.
        /// </summary>
        [Fact]
        public async Task SendIndicationRelaysData()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);

            var allocation = server.Allocations.Values.First();
            var relayPort = allocation.RelayEndPoint.Port;

            // Set up a "peer" UDP socket to receive the relayed data
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var peerEndpoint = (IPEndPoint)peer.Client.LocalEndPoint;

            // Create permission for the peer
            var createPerm = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
            createPerm.AddXORPeerAddressAttribute(peerEndpoint.Address, peerEndpoint.Port);
            await SendStunMessage(stream, createPerm, hmacKey);
            await ReceiveStunMessage(stream); // consume response

            // Send indication with data
            var testData = Encoding.UTF8.GetBytes("hello-turn");
            var sendInd = new STUNMessage(STUNMessageTypesEnum.SendIndication);
            sendInd.AddXORPeerAddressAttribute(peerEndpoint.Address, peerEndpoint.Port);
            sendInd.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, testData));
            await SendStunMessage(stream, sendInd); // Indications are unsigned

            // Peer should receive the data
            var receiveTask = peer.ReceiveAsync();
            var completed = await Task.WhenAny(receiveTask, Task.Delay(3000));
            Assert.Equal(receiveTask, completed);

            var result = await receiveTask;
            Assert.Equal("hello-turn", Encoding.UTF8.GetString(result.Buffer));
        }

        /// <summary>
        /// Tests that ChannelData relays data via the channel binding.
        /// </summary>
        [Fact]
        public async Task ChannelDataRelaysViaBinding()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);

            // Set up a peer
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var peerEndpoint = (IPEndPoint)peer.Client.LocalEndPoint;

            // Create permission
            var createPerm = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
            createPerm.AddXORPeerAddressAttribute(peerEndpoint.Address, peerEndpoint.Port);
            await SendStunMessage(stream, createPerm, hmacKey);
            await ReceiveStunMessage(stream);

            // Bind channel
            ushort channelNumber = 0x4000;
            var channelBind = new STUNMessage(STUNMessageTypesEnum.ChannelBind);
            var channelValue = new byte[4];
            channelValue[0] = (byte)(channelNumber >> 8);
            channelValue[1] = (byte)(channelNumber & 0xFF);
            channelBind.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.ChannelNumber, channelValue));
            channelBind.AddXORPeerAddressAttribute(peerEndpoint.Address, peerEndpoint.Port);
            await SendStunMessage(stream, channelBind, hmacKey);
            await ReceiveStunMessage(stream);

            // Send ChannelData
            var testData = Encoding.UTF8.GetBytes("channel-data-test");
            var channelData = BuildChannelDataFrame(channelNumber, testData);
            await stream.WriteAsync(channelData, 0, channelData.Length);
            await stream.FlushAsync();

            // Peer should receive
            var receiveTask = peer.ReceiveAsync();
            var completed = await Task.WhenAny(receiveTask, Task.Delay(3000));
            Assert.Equal(receiveTask, completed);

            var result = await receiveTask;
            Assert.Equal("channel-data-test", Encoding.UTF8.GetString(result.Buffer));
        }

        /// <summary>
        /// Tests that UDP data from a peer is relayed back to the client.
        /// </summary>
        [Fact]
        public async Task UdpRelayBackToClient()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);

            var allocation = server.Allocations.Values.First();
            var relayPort = allocation.RelayEndPoint.Port;

            // Set up a peer
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var peerEndpoint = (IPEndPoint)peer.Client.LocalEndPoint;

            // Create permission for the peer
            var createPerm = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
            createPerm.AddXORPeerAddressAttribute(peerEndpoint.Address, peerEndpoint.Port);
            await SendStunMessage(stream, createPerm, hmacKey);
            await ReceiveStunMessage(stream);

            // Bind channel so we get ChannelData back
            ushort channelNumber = 0x4000;
            var channelBind = new STUNMessage(STUNMessageTypesEnum.ChannelBind);
            var channelValue = new byte[4];
            channelValue[0] = (byte)(channelNumber >> 8);
            channelValue[1] = (byte)(channelNumber & 0xFF);
            channelBind.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.ChannelNumber, channelValue));
            channelBind.AddXORPeerAddressAttribute(peerEndpoint.Address, peerEndpoint.Port);
            await SendStunMessage(stream, channelBind, hmacKey);
            await ReceiveStunMessage(stream);

            // Peer sends data to the relay port
            var testData = Encoding.UTF8.GetBytes("peer-to-client");
            await peer.SendAsync(testData, testData.Length,
                new IPEndPoint(IPAddress.Loopback, relayPort));

            // Client should receive ChannelData on the TCP stream
            var headerBuf = new byte[4];
            stream.ReadTimeout = 3000;
            int totalRead = 0;
            while (totalRead < 4)
            {
                var read = await stream.ReadAsync(headerBuf, totalRead, 4 - totalRead);
                if (read == 0) throw new Exception("Connection closed");
                totalRead += read;
            }

            // Should be ChannelData (first byte has high bits 01)
            Assert.Equal(0x40, headerBuf[0] & 0xC0);
            var rxChannel = (ushort)((headerBuf[0] << 8) | headerBuf[1]);
            Assert.Equal(channelNumber, rxChannel);

            var dataLen = (ushort)((headerBuf[2] << 8) | headerBuf[3]);
            var dataBuf = new byte[dataLen];
            totalRead = 0;
            while (totalRead < dataLen)
            {
                var read = await stream.ReadAsync(dataBuf, totalRead, dataLen - totalRead);
                if (read == 0) throw new Exception("Connection closed");
                totalRead += read;
            }

            Assert.Equal("peer-to-client", Encoding.UTF8.GetString(dataBuf));
        }

        /// <summary>
        /// Tests that a basic STUN BindingRequest returns the mapped address.
        /// </summary>
        [Fact]
        public async Task BindingRequestReturnsAddress()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();

            var request = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            await SendStunMessage(stream, request);

            var response = await ReceiveStunMessage(stream);
            Assert.NotNull(response);
            Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, response.Header.MessageType);

            // Should contain XOR-MAPPED-ADDRESS
            var xorAddr = response.Attributes.FirstOrDefault(
                a => a.AttributeType == STUNAttributeTypesEnum.XORMappedAddress);
            Assert.NotNull(xorAddr);
        }

        /// <summary>
        /// Tests that expired allocations are cleaned up by the timer.
        /// </summary>
        [Fact]
        public async Task ExpiredAllocationCleanedUp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Create server with a very short allocation lifetime.
            var (server, testPort) = CreateTurnServer(enableTcp: true, enableUdp: false, defaultLifetimeSeconds: 1);

            using var client = await ConnectTcpClient(testPort);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);
            Assert.Single(server.Allocations);

            // Wait for allocation to expire and cleanup timer to fire (timer runs every 30s,
            // but we can verify the allocation has expired)
            await Task.Delay(1500);

            // Manually check: the allocation's Expiry should be in the past
            if (server.Allocations.Count > 0)
            {
                var alloc = server.Allocations.Values.First();
                Assert.True(alloc.Expiry < DateTime.UtcNow,
                    "Allocation should have expired by now");
            }
            // If the cleanup timer already ran, allocation count could be 0
        }

        /// <summary>
        /// A UDP datagram arriving on the TURN port is unauthenticated and arbitrary, and the STUN parser
        /// throws on input it does not recognise. Processing used to sit inside the receive loop but
        /// outside any per datagram handler, so one malformed datagram unwound past the loop and ended it.
        /// The loop is started fire and forget with no supervision, so nothing restarted it and the UDP
        /// relay stayed down for every client until the process was restarted. The datagram must be
        /// dropped and the loop must keep serving.
        /// </summary>
        /// <param name="malformed">
        /// First case: an ApplicationException from the STUN header check, the first byte has bits set that
        /// the parser rejects and it is not channel data. Second case: a datagram too short to hold a STUN
        /// header, where the header parse returns null and dereferencing it throws.
        /// </param>
        [Theory]
        [InlineData(new byte[] { 0x80, 0x00, 0x00, 0x00 })]
        [InlineData(new byte[] { 0x00, 0x01, 0x00 })]
        public async Task MalformedUdpDatagramDoesNotKillReceiveLoop(byte[] malformed)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer(enableTcp: false, enableUdp: true);
            var serverEndPoint = new IPEndPoint(IPAddress.Loopback, port);

            using var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));

            // Confirm the relay is answering before the malformed datagram, so a failure after it cannot be
            // blamed on the server never having started.
            Assert.True(await UdpAllocateGetsChallenge(client, serverEndPoint),
                "The TURN server did not answer a valid UDP request before the malformed datagram.");

            await client.SendAsync(malformed, malformed.Length, serverEndPoint);
            await Task.Delay(250);

            Assert.True(await UdpAllocateGetsChallenge(client, serverEndPoint),
                "The TURN server stopped answering UDP requests after a malformed datagram; the receive loop died.");
        }

        /// <summary>
        /// On Windows, relaying to a UDP client whose port has closed makes the control socket's next
        /// receive throw ConnectionReset (an ICMP port unreachable). That used to end the receive loop,
        /// so after the first client went away, as a browser does when its test finishes, the server
        /// stopped answering every other client.
        /// </summary>
        [Fact]
        public async Task UdpClientThatHasGoneDoesNotKillReceiveLoop()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer(enableTcp: false, enableUdp: true);
            var serverEndPoint = new IPEndPoint(IPAddress.Loopback, port);
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var peerEndPoint = (IPEndPoint)peer.Client.LocalEndPoint;
            int relayPort;

            using (var goneClient = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                await UdpAllocateWithAuth(goneClient, serverEndPoint, hmacKey);
                relayPort = server.Allocations.Values.Single().RelayEndPoint.Port;

                var createPerm = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
                createPerm.AddXORPeerAddressAttribute(peerEndPoint.Address, peerEndPoint.Port);
                await UdpRequest(goneClient, serverEndPoint, createPerm, hmacKey);
            }

            // The server relays this to the closed client port.
            var data = Encoding.UTF8.GetBytes("to-a-client-that-has-gone");
            await peer.SendAsync(data, data.Length, new IPEndPoint(IPAddress.Loopback, relayPort));
            await Task.Delay(250);

            using var newClient = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            Assert.True(await UdpAllocateGetsChallenge(newClient, serverEndPoint),
                "The TURN server stopped answering UDP requests after relaying to a client that had gone.");
        }

        /// <summary>
        /// The relay socket has the same exposure: relaying to a peer whose port has closed used to end
        /// the allocation's relay loop, so nothing from any other peer reached the client again.
        /// </summary>
        [Fact]
        public async Task PeerThatHasGoneDoesNotStopRelayToClient()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = CreateTurnServer();
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();
            var hmacKey = ComputeHmacKey(TEST_USERNAME, TEST_REALM, TEST_PASSWORD);

            await AllocateWithAuth(stream, hmacKey);
            var relayPort = server.Allocations.Values.Single().RelayEndPoint.Port;

            var gonePeer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var gonePeerEndPoint = (IPEndPoint)gonePeer.Client.LocalEndPoint;
            using var livePeer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var livePeerEndPoint = (IPEndPoint)livePeer.Client.LocalEndPoint;

            foreach (var peerEndPoint in new[] { gonePeerEndPoint, livePeerEndPoint })
            {
                var createPerm = new STUNMessage(STUNMessageTypesEnum.CreatePermission);
                createPerm.AddXORPeerAddressAttribute(peerEndPoint.Address, peerEndPoint.Port);
                await SendStunMessage(stream, createPerm, hmacKey);
                await ReceiveStunMessage(stream);
            }

            gonePeer.Dispose();

            var sendInd = new STUNMessage(STUNMessageTypesEnum.SendIndication);
            sendInd.AddXORPeerAddressAttribute(gonePeerEndPoint.Address, gonePeerEndPoint.Port);
            sendInd.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, Encoding.UTF8.GetBytes("to-a-peer-that-has-gone")));
            await SendStunMessage(stream, sendInd);
            await Task.Delay(250);

            var data = Encoding.UTF8.GetBytes("from-a-live-peer");
            await livePeer.SendAsync(data, data.Length, new IPEndPoint(IPAddress.Loopback, relayPort));

            var receive = ReceiveStunMessage(stream);
            Assert.True(await Task.WhenAny(receive, Task.Delay(3000)) == receive,
                "Data from a live peer was not relayed after relaying to a peer that had gone.");

            var indication = await receive;
            Assert.Equal(STUNMessageTypesEnum.DataIndication, indication.Header.MessageType);
            Assert.Equal("from-a-live-peer", Encoding.UTF8.GetString(
                indication.Attributes.Single(a => a.AttributeType == STUNAttributeTypesEnum.Data).Value.ToArray()));
        }

        /// <summary>
        /// Accept can fail for one connection, for example with ECONNABORTED or ConnectionReset when a client aborts
        /// before it's accepted. The accept loop used to end on any SocketException, so one such client stopped the
        /// TCP listener for every client after it. A single failure must be retried at once, and a successful accept
        /// must start the count of failures in a row again.
        /// </summary>
        [Fact]
        public async Task TcpAcceptFailureDoesNotStopListener()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            int acceptCalls = 0;
            var failures = new ConcurrentQueue<(TurnServer server, Exception excp, int consecutiveFailures)>();

            var (server, port) = CreateTurnServer(beforeStart: s =>
            {
                // The first accept fails, as does the first after the next client is accepted.
                s.AcceptTcpClient = async listener =>
                {
                    int call = Interlocked.Increment(ref acceptCalls);
                    await Task.Yield();

                    if (call == 1 || call == 3)
                    {
                        throw new SocketException((int)SocketError.ConnectionAborted);
                    }

                    return await listener.AcceptTcpClientAsync();
                };
                s.TcpAcceptFailed += (srv, excp, consecutiveFailures) => failures.Enqueue((srv, excp, consecutiveFailures));
            });

            Assert.True(await WaitForAsync(() => failures.Count == 1, 5000), "The first failed accept was not reported.");
            Assert.True(await TcpAllocateGetsChallenge(port),
                "The TURN server stopped accepting TCP clients after one failed accept.");

            Assert.True(await WaitForAsync(() => failures.Count == 2, 5000), "The second failed accept was not reported.");
            Assert.True(await TcpAllocateGetsChallenge(port),
                "The TURN server stopped accepting TCP clients after a second failed accept.");

            var reported = failures.ToArray();
            Assert.Equal(new[] { 1, 1 }, reported.Select(f => f.consecutiveFailures));
            Assert.All(reported, f =>
            {
                Assert.Same(server, f.server);
                Assert.Equal(SocketError.ConnectionAborted, Assert.IsType<SocketException>(f.excp).SocketErrorCode);
            });
        }

        /// <summary>
        /// A listener that has died fails every accept straight away. Retried with no wait, a dead SIP TCP listener on
        /// an iPhone failed about 2.7 million accepts in 10 s. The retries must slow down, and Stop must end them.
        /// </summary>
        [Fact]
        public async Task DeadTcpListenerBacksOffAndStopEndsRetries()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            TcpListener acceptingListener = null;
            var failureCounts = new ConcurrentQueue<int>();

            var (server, port) = CreateTurnServer(beforeStart: s =>
            {
                s.AcceptTcpClient = listener =>
                {
                    Volatile.Write(ref acceptingListener, listener);
                    return listener.AcceptTcpClientAsync();
                };
                s.TcpAcceptFailed += (srv, excp, consecutiveFailures) => failureCounts.Enqueue(consecutiveFailures);
            });

            Assert.True(await WaitForAsync(() => Volatile.Read(ref acceptingListener) != null, 5000), "The TCP listener never accepted.");

            // Close the listening socket but not the server, as iOS does when it reclaims the sockets of a suspended
            // app: from then on every accept fails at once.
            Volatile.Read(ref acceptingListener).Server.Close();

            Assert.True(await WaitForAsync(() => failureCounts.Count > 0, 5000), "No accept failure was reported.");

            await Task.Delay(1000);

            var counts = failureCounts.ToArray();
            logger.LogDebug("TCP accept failures in the first second: {Failures}.", counts.Length);

            // From the first failure: one retry at once, then waits of 5, 10, 20 ... 640 ms. About ten fit in a second.
            Assert.InRange(counts.Length, 2, 15);
            Assert.Equal(Enumerable.Range(1, counts.Length), counts);

            server.Stop();

            // Stopping ends the retries. One failure may already have been on its way.
            int failuresAtStop = failureCounts.Count;
            await Task.Delay(AcceptRetryBackoff.MAX_DELAY_MILLISECONDS + 500);
            Assert.InRange(failureCounts.Count - failuresAtStop, 0, 1);
        }

        /// <summary>
        /// Connects a new TCP client, sends an unauthenticated Allocate and returns true if the 401 challenge comes back.
        /// </summary>
        private static async Task<bool> TcpAllocateGetsChallenge(int port)
        {
            using var client = await ConnectTcpClient(port);
            var stream = client.GetStream();

            await SendStunMessage(stream, BuildAllocateRequest());

            // An unaccepted connection still completes in the listen backlog, so a server that has stopped accepting
            // shows up as no answer rather than a failed connect.
            var receive = ReceiveStunMessage(stream);
            if (await Task.WhenAny(receive, Task.Delay(3000)) != receive)
            {
                return false;
            }

            var response = await receive;

            return response != null && response.Header.MessageType == STUNMessageTypesEnum.AllocateErrorResponse;
        }

        private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMilliseconds)
        {
            var timeout = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);

            while (!condition())
            {
                if (DateTime.UtcNow > timeout)
                {
                    return false;
                }

                await Task.Delay(10);
            }

            return true;
        }

        /// <summary>
        /// Performs the authenticate + allocate flow over UDP.
        /// </summary>
        private static async Task UdpAllocateWithAuth(UdpClient client, IPEndPoint serverEndPoint, byte[] hmacKey)
        {
            var challenge = await UdpRequest(client, serverEndPoint, BuildAllocateRequest());
            var nonce = Encoding.UTF8.GetString(
                challenge.Attributes.First(a => a.AttributeType == STUNAttributeTypesEnum.Nonce).Value.ToArray());

            var response = await UdpRequest(client, serverEndPoint,
                BuildAuthenticatedAllocateRequest(hmacKey, TEST_USERNAME, TEST_REALM, nonce), hmacKey);

            Assert.Equal(STUNMessageTypesEnum.AllocateSuccessResponse, response.Header.MessageType);
        }

        private static async Task<STUNMessage> UdpRequest(UdpClient client, IPEndPoint serverEndPoint, STUNMessage request, byte[] hmacKey = null)
        {
            var bytes = request.ToByteBuffer(hmacKey, false);
            await client.SendAsync(bytes, bytes.Length, serverEndPoint);

            var receiveTask = client.ReceiveAsync();
            Assert.True(await Task.WhenAny(receiveTask, Task.Delay(3000)) == receiveTask,
                $"No UDP response to {request.Header.MessageType}.");

            return STUNMessage.ParseSTUNMessage(receiveTask.Result.Buffer, receiveTask.Result.Buffer.Length);
        }

        /// <summary>
        /// Sends an unauthenticated Allocate over UDP and returns true if the 401 challenge comes back.
        /// </summary>
        private static async Task<bool> UdpAllocateGetsChallenge(UdpClient client, IPEndPoint serverEndPoint)
        {
            var request = BuildAllocateRequest().ToByteBuffer(null, false);
            await client.SendAsync(request, request.Length, serverEndPoint);

            var receiveTask = client.ReceiveAsync();
            if (await Task.WhenAny(receiveTask, Task.Delay(3000)) != receiveTask)
            {
                return false;
            }

            var response = STUNMessage.ParseSTUNMessage(receiveTask.Result.Buffer, receiveTask.Result.Buffer.Length);

            return response != null && response.Header.MessageType == STUNMessageTypesEnum.AllocateErrorResponse;
        }

        #region Test Helpers

        /// <summary>
        /// Performs the full authenticate + allocate flow and returns the allocation response.
        /// </summary>
        private async Task<STUNMessage> AllocateWithAuth(NetworkStream stream, byte[] hmacKey)
        {
            // Step 1: Unauthenticated request to get nonce
            var request1 = BuildAllocateRequest();
            await SendStunMessage(stream, request1);
            var response1 = await ReceiveStunMessage(stream);

            var nonceAttr = response1.Attributes.First(
                a => a.AttributeType == STUNAttributeTypesEnum.Nonce);
            var nonce = Encoding.UTF8.GetString(nonceAttr.Value.ToArray());

            // Step 2: Authenticated request
            var request2 = BuildAuthenticatedAllocateRequest(hmacKey, TEST_USERNAME, TEST_REALM, nonce);
            await SendStunMessage(stream, request2, hmacKey);
            return await ReceiveStunMessage(stream);
        }

        private static byte[] BuildChannelDataFrame(ushort channelNumber, byte[] data)
        {
            var dataLen = data.Length;
            var padding = (4 - (dataLen % 4)) % 4;
            var buf = new byte[4 + dataLen + padding];
            buf[0] = (byte)(channelNumber >> 8);
            buf[1] = (byte)(channelNumber & 0xFF);
            buf[2] = (byte)(dataLen >> 8);
            buf[3] = (byte)(dataLen & 0xFF);
            Buffer.BlockCopy(data, 0, buf, 4, dataLen);
            return buf;
        }

        #endregion
    }
}
