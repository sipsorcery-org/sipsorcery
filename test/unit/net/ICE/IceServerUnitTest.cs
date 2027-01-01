//-----------------------------------------------------------------------------
// Filename: IceServerUnitTest.cs
//
// Description: Characterization tests for the IceServer per-server state machine
// (STUN/TURN client). These pin the transaction-ID correlation, the Allocate/
// Binding/Refresh response handling (including the 401/438 authentication retry
// path) and candidate generation, so the upcoming extraction of the ICE-server /
// TURN client out of RtpIceChannel can be verified to preserve behaviour.
//
// IceServer's internals are exercised directly (InternalsVisibleTo
// SIPSorcery.UnitTests). The response handling is a pure function of the supplied
// STUN message and the server's state - no network is involved.
//
// Author(s):
// Aaron Clauson
//
// History:
// 09 Jun 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Linq;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class IceServerUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public IceServerUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static IceServer CreateTurnServer(int id = 1)
        {
            STUNUri.TryParse("turn:turn.example.com:3478", out var uri);
            return new IceServer(uri, id, "user", "pass");
        }

        // Builds a STUN response carrying the server's current transaction id so GotStunResponse accepts it.
        private static STUNMessage ResponseFor(IceServer server, STUNMessageTypesEnum type)
        {
            var resp = new STUNMessage(type);
            resp.Header.TransactionId = Encoding.ASCII.GetBytes(server.TransactionID);
            return resp;
        }

        private static STUNAttribute Lifetime(uint seconds)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, seconds);
            return new STUNAttribute(STUNAttributeTypesEnum.Lifetime, bytes);
        }

        // ---- ParseIceServer ----

        [Fact]
        public void ParseIceServer_BasicStunUrl()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = IceServer.ParseIceServer("stun:stun.example.com:3478");

            Assert.Equal(System.Net.Sockets.ProtocolType.Udp, server.Protocol);
            Assert.Equal(STUNSchemesEnum.stun, server.Uri.Scheme);
            Assert.Null(server._username);
            Assert.Null(server._password);
        }

        [Fact]
        public void ParseIceServer_TurnUrlWithCredentials()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = IceServer.ParseIceServer("turn:turn.example.com?transport=tcp;user1;pass1");

            Assert.Equal(STUNSchemesEnum.turn, server.Uri.Scheme);
            Assert.Equal(System.Net.Sockets.ProtocolType.Tcp, server.Protocol);
            Assert.Equal("user1", server._username);
            Assert.Equal("pass1", server._password);
        }

        [Fact]
        public void ParseIceServer_SchemelessUrlGetsStunPrefix()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = IceServer.ParseIceServer("stun.example.com:3478");

            Assert.Equal(STUNSchemesEnum.stun, server.Uri.Scheme);
        }

        [Theory]
        [InlineData("stun:stun.example.com", STUNSchemesEnum.stun)]
        [InlineData("stuns:stun.example.com", STUNSchemesEnum.stuns)]
        [InlineData("turn:turn.example.com", STUNSchemesEnum.turn)]
        [InlineData("turns:turn.example.com", STUNSchemesEnum.turns)]
        public void ParseIceServer_AllSupportedSchemesArePreserved(string value, STUNSchemesEnum expectedScheme)
        {
            var server = IceServer.ParseIceServer(value);

            Assert.Equal(expectedScheme, server.Uri.Scheme);
        }

        [Fact]
        public void ParseIceServer_MultipleUrlsTakesFirst()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = IceServer.ParseIceServer("stun:stun1.example.com, stun:stun2.example.com");

            Assert.Contains("stun1", server.Uri.ToString());
        }

        [Fact]
        public void ParseIceServer_QuotedFieldsAreUnquoted()
        {
            var server = IceServer.ParseIceServer("\"turn:turn.example.com\";\"user1\";'pass1'");

            Assert.Equal(STUNSchemesEnum.turn, server.Uri.Scheme);
            Assert.Equal("user1", server._username);
            Assert.Equal("pass1", server._password);
        }

        [Fact]
        public void ParseIceServer_UnmatchedQuotesArePreserved()
        {
            var server = IceServer.ParseIceServer("stun:stun.example.com;'user\";\"pass'");

            Assert.Equal("'user\"", server._username);
            Assert.Equal("\"pass'", server._password);
        }

        [Fact]
        public void ParseIceServer_WhiteSpaceCredentialsBecomeNull()
        {
            var server = IceServer.ParseIceServer("stun:stun.example.com; ; ");

            Assert.Null(server._username);
            Assert.Null(server._password);
        }

        [Fact]
        public void ParseIceServer_NullThrowsArgumentNull()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            Assert.Throws<ArgumentNullException>(() => IceServer.ParseIceServer(null));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(";user;pass")]
        public void ParseIceServer_InvalidOrMissingUrlThrowsArgument(string value)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            Assert.Throws<ArgumentException>(() => IceServer.ParseIceServer(value));
        }

        [Fact]
        public void ParseIceServer_SeparatorOnlyUrlUsesRawValue()
        {
            var server = IceServer.ParseIceServer(", ,;user;pass");

            Assert.Equal(", ,", server.Uri.Host);
            Assert.Equal("user", server._username);
            Assert.Equal("pass", server._password);
        }

        // ---- Transaction id ----

        [Fact]
        public void TransactionId_HasNoFixedPartAndCorrectLength()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer(id: 3);

            // RFC 8489 Section 5: the whole of it is random.
            var others = Enumerable.Range(0, 20).Select(_ => CreateTurnServer(id: 3).TransactionID).ToList();
            Assert.All(Enumerable.Range(0, server.TransactionID.Length), i => Assert.Contains(others, x => x[i] != server.TransactionID[i]));
            Assert.Equal(STUNHeader.TRANSACTION_ID_LENGTH, server.TransactionID.Length);
        }

        [Fact]
        public void GenerateNewTransactionID_ProducesADifferentId()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            var first = server.TransactionID;
            server.GenerateNewTransactionID();

            Assert.NotEqual(first, server.TransactionID);
        }

        [Fact]
        public void IsTransactionIDMatch_MatchesTheCurrentAndPreviousRequest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer(id: 2);

            Assert.True(server.IsTransactionIDMatch(server.TransactionID));
            Assert.False(server.IsTransactionIDMatch(CreateTurnServer(id: 2).TransactionID));

            var first = server.TransactionID;
            server.GenerateNewTransactionID();
            Assert.True(server.IsTransactionIDMatch(first));
            Assert.True(server.IsTransactionIDMatch(server.TransactionID));

            server.GenerateNewTransactionID();
            Assert.False(server.IsTransactionIDMatch(first));
        }

        // ---- SetAuthenticationFields ----

        [Fact]
        public void SetAuthenticationFields_ExtractsNonceAndRealm()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            var resp = new STUNMessage(STUNMessageTypesEnum.AllocateErrorResponse);
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.UTF8.GetBytes("the-nonce")));
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm, Encoding.UTF8.GetBytes("the-realm")));

            server.SetAuthenticationFields(resp);

            Assert.Equal("the-nonce", Encoding.UTF8.GetString(server.Nonce));
            Assert.Equal("the-realm", Encoding.UTF8.GetString(server.Realm));
        }

        [Fact]
        public void SetAuthenticationFields_ResponseWithoutNonceOrRealm_KeepsTheHeldOnes()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            var challenge = new STUNMessage(STUNMessageTypesEnum.AllocateErrorResponse);
            challenge.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.UTF8.GetBytes("the-nonce")));
            challenge.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm, Encoding.UTF8.GetBytes("the-realm")));
            server.SetAuthenticationFields(challenge);

            // A bare 401 (no NONCE or REALM) must not wipe them: the next request would go out
            // without credentials and its challenge would be taken for the first one.
            var bare401 = new STUNMessage(STUNMessageTypesEnum.AllocateErrorResponse);
            bare401.Attributes.Add(new STUNErrorCodeAttribute(IceServer.STUN_UNAUTHORISED_ERROR_CODE, "Unauthorized"));
            server.SetAuthenticationFields(bare401);

            Assert.Equal("the-nonce", Encoding.UTF8.GetString(server.Nonce));
            Assert.Equal("the-realm", Encoding.UTF8.GetString(server.Realm));
        }

        // ---- GotStunResponse ----

        [Fact]
        public void GotStunResponse_TransactionIdMismatch_IsIgnored()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            server.OutstandingRequestsSent = 5;

            var resp = new STUNMessage(STUNMessageTypesEnum.AllocateSuccessResponse);
            resp.Header.TransactionId = Encoding.ASCII.GetBytes("99999900wxyz"); // wrong prefix/id, 12 chars.

            bool candidates = server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.False(candidates);
            Assert.Equal(5, server.OutstandingRequestsSent);   // untouched - response ignored.
            Assert.Null(server.RelayEndPoint);
        }

        [Fact]
        public void GotStunResponse_AllocateSuccess_SetsRelayReflexiveAndExpiry()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            server.OutstandingRequestsSent = 4;
            server.ErrorResponseCount = 2;

            var resp = ResponseFor(server, STUNMessageTypesEnum.AllocateSuccessResponse);
            resp.AddXORMappedAddressAttribute(IPAddress.Parse("203.0.113.10"), 50000);
            resp.AddXORAddressAttribute(STUNAttributeTypesEnum.XORRelayedAddress, IPAddress.Parse("198.51.100.20"), 60000);
            resp.Attributes.Add(Lifetime(600));

            bool candidates = server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.True(candidates);
            Assert.Equal(new IPEndPoint(IPAddress.Parse("203.0.113.10"), 50000), server.ServerReflexiveEndPoint);
            Assert.Equal(new IPEndPoint(IPAddress.Parse("198.51.100.20"), 60000), server.RelayEndPoint);
            Assert.Equal(0, server.OutstandingRequestsSent);
            Assert.Equal(0, server.ErrorResponseCount);
            Assert.True(server.TurnTimeToExpiry > DateTime.UtcNow.AddSeconds(590) && server.TurnTimeToExpiry < DateTime.UtcNow.AddSeconds(610));
        }

        [Fact]
        public void GotStunResponse_AllocateUnauthorised_SetsAuthAndRotatesTransactionId()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            var originalTxId = server.TransactionID;

            var resp = ResponseFor(server, STUNMessageTypesEnum.AllocateErrorResponse);
            resp.Attributes.Add(new STUNErrorCodeAttribute(IceServer.STUN_UNAUTHORISED_ERROR_CODE, "Unauthorized"));
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.UTF8.GetBytes("n1")));
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm, Encoding.UTF8.GetBytes("r1")));

            bool candidates = server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.False(candidates);
            Assert.Equal("n1", Encoding.UTF8.GetString(server.Nonce));
            Assert.Equal("r1", Encoding.UTF8.GetString(server.Realm));
            Assert.NotEqual(originalTxId, server.TransactionID);  // rotated for the authenticated retry.
            Assert.Equal(1, server.ErrorResponseCount);
        }

        [Fact]
        public void GotStunResponse_AllocateUnauthorisedAfterCredentials_KeepsCountingTowardsMaxErrors()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Regression test: a TURN server (e.g. Cloudflare) that returns 401 to the AUTHENTICATED
            // Allocate retry as well as the initial unauthenticated one must not loop forever. Each
            // 401 used to reset ErrorResponseCount to 1, so the MAX_ERRORS guard never tripped.
            var server = CreateTurnServer();

            // First Allocate is sent without credentials and is challenged with a 401. This is the
            // expected authentication trigger and is discounted (count resets to 1).
            server.GotStunResponse(Build401(server, "n0"), new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));
            Assert.Equal(1, server.ErrorResponseCount);
            Assert.NotNull(server.Nonce);   // credentials will now be attached to subsequent Allocates.

            // Every further 401 comes back DESPITE credentials being sent, so the count must keep
            // climbing rather than being pinned at 1.
            server.GotStunResponse(Build401(server, "n1"), new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));
            Assert.Equal(2, server.ErrorResponseCount);

            server.GotStunResponse(Build401(server, "n2"), new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));
            Assert.Equal(3, server.ErrorResponseCount);

            // The error budget is now reached, which is what lets RtpIceChannel abandon the server
            // (ErrorResponseCount >= IceServer.MAX_ERRORS) instead of retrying the Allocate forever.
            Assert.True(server.ErrorResponseCount >= IceServer.MAX_ERRORS);
        }

        // Builds a 401 Unauthorized Allocate error response carrying the server's current
        // transaction id and a nonce/realm, as a TURN server sends to trigger authentication.
        private static STUNMessage Build401(IceServer server, string nonce)
        {
            var resp = ResponseFor(server, STUNMessageTypesEnum.AllocateErrorResponse);
            resp.Attributes.Add(new STUNErrorCodeAttribute(IceServer.STUN_UNAUTHORISED_ERROR_CODE, "Unauthorized"));
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.UTF8.GetBytes(nonce)));
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Realm, Encoding.UTF8.GetBytes("r1")));
            return resp;
        }

        [Fact]
        public void GotStunResponse_AllocateBare401AfterCredentials_KeepsCountingTowardsMaxErrors()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Regression test: a TURN server that answers a failed integrity check (a wrong or expired
            // credential) with a 401 carrying no NONCE used to wipe the held nonce. The next Allocate
            // then went without credentials, its challenge looked like the first one and reset the
            // count to 1, so the Allocate alternated between the two forever.
            var server = CreateTurnServer();
            var remote = new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478);

            server.GotStunResponse(Build401(server, "n0"), remote);
            Assert.Equal(1, server.ErrorResponseCount);

            for (int expected = 2; expected <= IceServer.MAX_ERRORS; expected++)
            {
                var bare401 = ResponseFor(server, STUNMessageTypesEnum.AllocateErrorResponse);
                bare401.Attributes.Add(new STUNErrorCodeAttribute(IceServer.STUN_UNAUTHORISED_ERROR_CODE, "Unauthorized"));

                server.GotStunResponse(bare401, remote);

                Assert.Equal("n0", Encoding.UTF8.GetString(server.Nonce));   // still sending credentials.
                Assert.Equal(expected, server.ErrorResponseCount);
            }

            Assert.True(server.ErrorResponseCount >= IceServer.MAX_ERRORS);
        }

        [Fact]
        public void GotStunResponse_AllocateOtherError_IncrementsErrorCountOnly()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            var originalTxId = server.TransactionID;

            var resp = ResponseFor(server, STUNMessageTypesEnum.AllocateErrorResponse);
            resp.Attributes.Add(new STUNErrorCodeAttribute(486, "Allocation Quota Reached"));

            server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.Equal(1, server.ErrorResponseCount);
            Assert.Equal(originalTxId, server.TransactionID);  // not an auth error, no rotation.
            Assert.Null(server.Nonce);
        }

        [Fact]
        public void GotStunResponse_BindingSuccess_SetsServerReflexive()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();

            var resp = ResponseFor(server, STUNMessageTypesEnum.BindingSuccessResponse);
            resp.AddXORMappedAddressAttribute(IPAddress.Parse("203.0.113.55"), 40000);

            bool candidates = server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.True(candidates);
            Assert.Equal(new IPEndPoint(IPAddress.Parse("203.0.113.55"), 40000), server.ServerReflexiveEndPoint);
        }

        [Fact]
        public void GotStunResponse_BindingUnauthorised_SetsAuthAndRotatesTransactionId()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            var originalTxId = server.TransactionID;

            var resp = ResponseFor(server, STUNMessageTypesEnum.BindingErrorResponse);
            resp.Attributes.Add(new STUNErrorCodeAttribute(IceServer.STUN_STALE_NONCE_ERROR_CODE, "Stale Nonce"));
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.UTF8.GetBytes("n2")));

            server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.Equal("n2", Encoding.UTF8.GetString(server.Nonce));
            Assert.NotEqual(originalTxId, server.TransactionID);
        }

        [Fact]
        public void GotStunResponse_RefreshSuccess_UpdatesExpiry()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            server.TurnTimeToExpiry = DateTime.MinValue;

            var resp = ResponseFor(server, STUNMessageTypesEnum.RefreshSuccessResponse);
            resp.Attributes.Add(Lifetime(300));

            server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.True(server.TurnTimeToExpiry > DateTime.UtcNow.AddSeconds(290) && server.TurnTimeToExpiry < DateTime.UtcNow.AddSeconds(310));
        }

        /// <summary>
        /// A response ends its transaction, so the next request to the server has an ID of its own (RFC 8489
        /// Section 5): the allocation's Refresh doesn't go out with the Allocate's. A second answer to the
        /// Allocate, to the request sent again, is ignored.
        /// </summary>
        [Fact]
        public void GotStunResponse_AllocateSuccess_TheNextRequestHasANewTransactionId()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            var allocateTxID = server.TransactionID;
            var remote = new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478);

            STUNMessage AllocateSuccess()
            {
                var resp = ResponseFor(server, STUNMessageTypesEnum.AllocateSuccessResponse);
                resp.AddXORMappedAddressAttribute(IPAddress.Parse("203.0.113.10"), 50000);
                resp.AddXORAddressAttribute(STUNAttributeTypesEnum.XORRelayedAddress, IPAddress.Parse("198.51.100.20"), 60000);
                resp.Attributes.Add(Lifetime(600));
                return resp;
            }

            var first = AllocateSuccess();
            var second = AllocateSuccess();

            Assert.True(server.GotStunResponse(first, remote));
            Assert.NotEqual(allocateTxID, server.TransactionID);
            Assert.True(server.IsTransactionIDMatch(server.TransactionID));

            server.OutstandingRequestsSent = 1;
            Assert.False(server.GotStunResponse(second, remote));
            Assert.Equal(1, server.OutstandingRequestsSent);
        }

        [Fact]
        public void GotStunResponse_RefreshStaleNonceAfterCredentials_KeepsCountingTowardsMaxErrors()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Consistency with the Allocate path: a Refresh is only ever sent after the allocation
            // has authenticated, so a repeated 438 Stale Nonce must keep counting towards MAX_ERRORS
            // rather than resetting the budget and refreshing forever.
            var server = CreateTurnServer();
            server.Nonce = Encoding.UTF8.GetBytes("n0");   // credentials already established by the Allocate.

            server.GotStunResponse(BuildRefresh438(server, "n1"), new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));
            Assert.Equal(1, server.ErrorResponseCount);

            server.GotStunResponse(BuildRefresh438(server, "n2"), new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));
            Assert.Equal(2, server.ErrorResponseCount);

            server.GotStunResponse(BuildRefresh438(server, "n3"), new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));
            Assert.Equal(3, server.ErrorResponseCount);
            Assert.True(server.ErrorResponseCount >= IceServer.MAX_ERRORS);
        }

        // Builds a 438 Stale Nonce Refresh error response carrying the server's current transaction id.
        private static STUNMessage BuildRefresh438(IceServer server, string nonce)
        {
            var resp = ResponseFor(server, STUNMessageTypesEnum.RefreshErrorResponse);
            resp.Attributes.Add(new STUNErrorCodeAttribute(IceServer.STUN_STALE_NONCE_ERROR_CODE, "Stale Nonce"));
            resp.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, Encoding.UTF8.GetBytes(nonce)));
            return resp;
        }

        // Builds a 437 Allocation Mismatch Refresh error response carrying the server's current transaction id.
        private static STUNMessage BuildRefresh437(IceServer server)
        {
            var resp = ResponseFor(server, STUNMessageTypesEnum.RefreshErrorResponse);
            resp.Attributes.Add(new STUNErrorCodeAttribute(IceServer.TURN_ALLOCATION_MISMATCH_ERROR_CODE, "Allocation Mismatch"));
            return resp;
        }

        // A TURN server with an allocation, as an Allocate success response leaves it.
        private static IceServer CreateAllocatedTurnServer()
        {
            var server = CreateTurnServer();
            server.ServerEndPoint = new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478);
            server.ServerReflexiveEndPoint = new IPEndPoint(IPAddress.Parse("203.0.113.10"), 50000);
            server.RelayEndPoint = new IPEndPoint(IPAddress.Parse("198.51.100.20"), 60000);
            server.TurnTimeToExpiry = DateTime.UtcNow.AddSeconds(600);
            server.Nonce = Encoding.UTF8.GetBytes("n0");
            server.LastResponseReceivedAt = DateTime.UtcNow;
            return server;
        }

        /// <summary>
        /// An ICE restart keeps a TURN allocation and confirms it with a Refresh. Its success gives the
        /// allocation's candidates again, for the restart; a later one, from the periodic refreshes,
        /// doesn't.
        /// </summary>
        [Fact]
        public void GotStunResponse_RefreshSuccessConfirmingAllocation_GivesItsCandidatesAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateAllocatedTurnServer();
            var relay = server.RelayEndPoint;
            var txID = server.TransactionID;

            server.Allocation.StartConfirming();

            Assert.True(server.Allocation.Confirming);
            Assert.NotEqual(txID, server.TransactionID);
            Assert.Equal(DateTime.MinValue, server.LastResponseReceivedAt);

            var resp = ResponseFor(server, STUNMessageTypesEnum.RefreshSuccessResponse);
            resp.Attributes.Add(Lifetime(600));

            Assert.True(server.GotStunResponse(resp, server.ServerEndPoint));
            Assert.False(server.Allocation.Confirming);
            Assert.Equal(relay, server.RelayEndPoint);

            var later = ResponseFor(server, STUNMessageTypesEnum.RefreshSuccessResponse);
            later.Attributes.Add(Lifetime(600));
            Assert.False(server.GotStunResponse(later, server.ServerEndPoint));
        }

        /// <summary>
        /// A 437 to the Refresh confirming an allocation says the server no longer has it (RFC 8656
        /// Section 8.3). It's forgotten, so that the next gathering step allocates again, with the
        /// credentials already held.
        /// </summary>
        [Fact]
        public void GotStunResponse_Refresh437ConfirmingAllocation_ForgetsIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateAllocatedTurnServer();
            server.Allocation.StartConfirming();
            var txID = server.TransactionID;

            Assert.False(server.GotStunResponse(BuildRefresh437(server), server.ServerEndPoint));

            Assert.False(server.Allocation.Confirming);
            Assert.Null(server.RelayEndPoint);
            Assert.Null(server.ServerReflexiveEndPoint);
            Assert.Equal(DateTime.MinValue, server.TurnTimeToExpiry);
            Assert.Equal(DateTime.MinValue, server.LastResponseReceivedAt);
            Assert.Equal(0, server.ErrorResponseCount);
            Assert.NotEqual(txID, server.TransactionID);
            Assert.NotNull(server.Nonce);
        }

        /// <summary>
        /// A 437 to a periodic Refresh, with no ICE restart confirming the allocation, is counted as an
        /// error as before and leaves the allocation as it is.
        /// </summary>
        [Fact]
        public void GotStunResponse_Refresh437NotConfirmingAllocation_IsCountedAsAnError()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateAllocatedTurnServer();
            var relay = server.RelayEndPoint;

            Assert.False(server.GotStunResponse(BuildRefresh437(server), server.ServerEndPoint));

            Assert.Equal(relay, server.RelayEndPoint);
            Assert.Equal(1, server.ErrorResponseCount);
        }

        [Fact]
        public void GotStunResponse_UnrecognisedType_IncrementsErrorCount()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();

            // A request type (not a response) is unexpected here and should be counted as an error.
            var resp = ResponseFor(server, STUNMessageTypesEnum.BindingRequest);

            server.GotStunResponse(resp, new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3478));

            Assert.Equal(1, server.ErrorResponseCount);
        }

        // ---- GetAuthenticatedStunRequest ----

        /// <summary>
        /// A request goes without credentials until the server has asked for them, then with the server's
        /// nonce and realm, the username, and a MESSAGE-INTEGRITY made with the long-term key (RFC 8489
        /// Section 9.2.2).
        /// </summary>
        [Fact]
        public void GetAuthenticatedStunRequest_AddsCredentialsOnceChallenged()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();

            var before = STUNMessage.ParseSTUNMessage(Request(), Request().Length);
            Assert.Empty(before.Attributes);

            server.Nonce = Encoding.UTF8.GetBytes("nonce");
            server.Realm = Encoding.UTF8.GetBytes("realm");

            var bytes = Request();
            var after = STUNMessage.ParseSTUNMessage(bytes, bytes.Length);
            Assert.Equal("nonce", Encoding.UTF8.GetString(after.GetFirstAttribute(STUNAttributeTypesEnum.Nonce).Value));
            Assert.Equal("realm", Encoding.UTF8.GetString(after.GetFirstAttribute(STUNAttributeTypesEnum.Realm).Value));
            Assert.Equal("user", Encoding.UTF8.GetString(after.GetFirstAttribute(STUNAttributeTypesEnum.Username).Value));

            using var md5 = System.Security.Cryptography.MD5.Create();
            Assert.True(after.CheckIntegrity(md5.ComputeHash(Encoding.UTF8.GetBytes("user:realm:pass"))));

            byte[] Request()
            {
                var request = new STUNMessage(STUNMessageTypesEnum.Refresh);
                request.Header.TransactionId = Encoding.ASCII.GetBytes(server.TransactionID);
                return server.GetAuthenticatedStunRequest(request);
            }
        }

        // ---- GetCandidate ----

        [Fact]
        public void GetCandidate_ServerReflexive_WhenReflexiveEndPointSet()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            server.ServerReflexiveEndPoint = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 12345);

            var candidate = server.GetCandidate(new RTCIceCandidateInit(), RTCIceCandidateType.srflx);

            Assert.NotNull(candidate);
            Assert.Equal(RTCIceCandidateType.srflx, candidate.type);
            Assert.Equal("203.0.113.7", candidate.address);
            Assert.Equal(12345, candidate.port);
        }

        [Fact]
        public void GetCandidate_Relay_WhenRelayEndPointSet()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();
            server.RelayEndPoint = new IPEndPoint(IPAddress.Parse("198.51.100.8"), 23456);

            var candidate = server.GetCandidate(new RTCIceCandidateInit(), RTCIceCandidateType.relay);

            Assert.NotNull(candidate);
            Assert.Equal(RTCIceCandidateType.relay, candidate.type);
            Assert.Equal("198.51.100.8", candidate.address);
            Assert.Equal(23456, candidate.port);
        }

        [Fact]
        public void GetCandidate_ReturnsNull_WhenEndPointNotAvailable()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var server = CreateTurnServer();

            Assert.Null(server.GetCandidate(new RTCIceCandidateInit(), RTCIceCandidateType.srflx));
            Assert.Null(server.GetCandidate(new RTCIceCandidateInit(), RTCIceCandidateType.relay));
        }
    }
}
