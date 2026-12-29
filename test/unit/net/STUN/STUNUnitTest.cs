//-----------------------------------------------------------------------------
// Author(s):
// Aaron Clauson
//
// History:
//
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Linq;
using System.Net;
using System.Text;
using CommunityToolkit.HighPerformance.Buffers;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class STUNUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public STUNUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Parse a STUN request received from the Chrome browser's WebRTC stack.
        /// </summary>
        [Fact]
        public void ParseWebRTCSTUNRequestTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] stunReq = new byte[]{ 0x00, 0x01, 0x00, 0x60, 0x21, 0x12, 0xa4, 0x42, 0x66, 0x55, 0x55, 0x43, 0x4b, 0x48, 0x74, 0x73, 0x68, 0x4e, 0x71, 0x56,
                                         // Att1:
                                         0x00, 0x06, 0x00, 0x21,
                                         0x6d, 0x30, 0x71, 0x47, 0x77, 0x53, 0x71, 0x2f, 0x48, 0x56, 0x48, 0x71, 0x41, 0x62, 0x4b, 0x62, 0x3a, 0x73, 0x64, 0x43,
                                         0x48, 0x59, 0x6b, 0x35, 0x6e, 0x46, 0x34, 0x79, 0x44, 0x77, 0x55, 0x39, 0x53, 0x00, 0x00, 0x00,
                                         // Att2
                                         0x80, 0x2a, 0x00,  0x08,
                                         0xa0, 0x36, 0xc9, 0x6c, 0x30, 0xc6, 0x2f, 0xd2, 0x00, 0x25, 0x00, 0x00, 0x00, 0x24, 0x00, 0x04,
                                         0x6e, 0x7f, 0x1e, 0xff, 0x00, 0x08, 0x00, 0x14, 0x81, 0x4a, 0x4f, 0xaf, 0x3d, 0x99, 0x30, 0x67,
                                         0x66, 0xb9, 0x48, 0x67, 0x83, 0x72, 0xd5, 0xa0, 0x7a, 0x87, 0xb5, 0x3f, 0x80, 0x28, 0x00, 0x04,
                                         0x49, 0x7e, 0x51, 0x17 };

            STUNMessage stunMessage = STUNMessage.ParseSTUNMessage(stunReq, stunReq.Length);
            STUNHeader stunHeader = stunMessage.Header;

            logger.LogDebug("Request type = {MessageType}.", stunHeader.MessageType);
            logger.LogDebug("Length = {MessageLength}.", stunHeader.MessageLength);
            logger.LogDebug("Transaction ID = {TransactionId}.", BitConverter.ToString(stunHeader.TransactionId));

            Assert.Equal(STUNMessageTypesEnum.BindingRequest, stunHeader.MessageType);
            Assert.Equal(96, stunHeader.MessageLength);
            Assert.Equal(6, stunMessage.Attributes.Count);
        }

        /// <summary>
        /// Tests that a binding request with a username attribute is correctly output to a byte array.
        /// </summary>
        [Fact]
        public void BindingRequestWithUsernameToBytesUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            STUNMessage initMessage = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            initMessage.AddUsernameAttribute("someusernamex");
            byte[] stunMessageBytes = initMessage.ToByteBuffer(null, false);

            logger.LogDebug("STUN message bytes: {StunMessageBytes}", BitConverter.ToString(stunMessageBytes));

            Assert.True(stunMessageBytes.Length % 4 == 0);
        }

        /// <summary>
        /// Parse a STUN response received from the Chrome browser's WebRTC stack.
        /// </summary>
        [Fact]
        public void ParseWebRTCSTUNResponseTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] stunResp = new byte[]{ 0x01, 0x01, 0x00, 0x2c, 0x21, 0x12, 0xa4, 0x42, 0x6a, 0x45, 0x38, 0x2b, 0x4e, 0x5a, 0x4b, 0x50,
                    0x64, 0x31, 0x70, 0x38, 0x00, 0x20, 0x00, 0x08, 0x00, 0x01, 0xe0, 0xda, 0xe1, 0xba, 0x85, 0x3f,
                    0x00, 0x08, 0x00, 0x14, 0x24, 0x37, 0x24, 0xa0, 0x05, 0x2d, 0x88, 0x97, 0xce, 0xa6, 0x4e, 0x90,
                    0x69, 0xf6, 0x39, 0x07, 0x7d, 0xb1, 0x6e, 0x71, 0x80, 0x28, 0x00, 0x04, 0xde, 0x6a, 0x05, 0xac};

            STUNMessage stunMessage = STUNMessage.ParseSTUNMessage(stunResp, stunResp.Length);

            STUNHeader stunHeader = stunMessage.Header;

            logger.LogDebug("Request type = {MessageType}.", stunHeader.MessageType);
            logger.LogDebug("Length = {MessageLength}.", stunHeader.MessageLength);
            logger.LogDebug("Transaction ID = {TransactionId}.", BitConverter.ToString(stunHeader.TransactionId));

            foreach (STUNAttribute attribute in stunMessage.Attributes)
            {
                if (attribute.AttributeType == STUNAttributeTypesEnum.Username)
                {
                    logger.LogDebug(" {AttributeType} {AttributeValue}.", attribute.AttributeType, Encoding.UTF8.GetString(attribute.Value.ToArray()));
                }
                else
                {
                    logger.LogDebug(" {AttributeType} {AttributeValue}.", attribute.AttributeType, attribute.Value);
                }
            }

            Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, stunHeader.MessageType);
            Assert.Equal(44, stunHeader.MessageLength);
            Assert.Equal(3, stunMessage.Attributes.Count);
        }

        /// <summary>
        /// Tests that parsing an XOR-MAPPED-ADDRESS attribute correctly extracts the IP Address and Port.
        /// </summary>
        [Fact]
        public void ParseXORMappedAddressAttributeTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] stunAttribute = new byte[] { 0x00, 0x01, 0xe0, 0xda, 0xe1, 0xba, 0x85, 0x3f };

            STUNXORAddressAttribute xorAddressAttribute = new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, stunAttribute, null);

            Assert.Equal(49608, xorAddressAttribute.Port);
            Assert.Equal("192.168.33.125", xorAddressAttribute.Address.ToString());
        }

        /// <summary>
        /// Tests that putting an XOR-MAPPED-ADDRESS attribute to a byte buffer works correctly.
        /// </summary>
        [Fact]
        public void PutXORMappedAddressAttributeToBufferTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            STUNXORAddressAttribute xorAddressAttribute = new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, 49608, IPAddress.Parse("192.168.33.125"), null);

            byte[] buffer = new byte[12];
            xorAddressAttribute.ToByteBuffer(buffer, 0);

            Assert.Equal(0x00, buffer[0]);
            Assert.Equal(0x20, buffer[1]);
            Assert.Equal(0x00, buffer[2]);
            Assert.Equal(0x08, buffer[3]);
            Assert.Equal(0x00, buffer[4]);
            Assert.Equal(0x01, buffer[5]);
            Assert.Equal(0xe0, buffer[6]);
            Assert.Equal(0xda, buffer[7]);
            Assert.Equal(0xe1, buffer[8]);
            Assert.Equal(0xba, buffer[9]);
            Assert.Equal(0x85, buffer[10]);
            Assert.Equal(0x3f, buffer[11]);
        }

        /// <summary>
        /// Tests that putting a STUN response to a byte buffer works correctly.
        /// </summary>
        [Fact]
        public void PutResponseToBufferTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            STUNMessage stunResponse = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
            stunResponse.Header.TransactionId = Guid.NewGuid().ToByteArray().AsSpan(0, 12).ToArray();
            //stunResponse.AddFingerPrintAttribute();
            stunResponse.AddXORMappedAddressAttribute(IPAddress.Parse("127.0.0.1"), 1234);

            byte[] buffer = stunResponse.ToByteBuffer(null, true);
        }

        /// <summary>
        /// Tests that the message integrity attribute is being correctly generated. The original STUN request packet
        /// was capture on the wire from the Google Chrome WebRTC stack.
        /// </summary>
        [Fact]
        public void TestMessageIntegrityAttributeForBindingRequest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] stunReq = new byte[]{
            0x00, 0x01, 0x00, 0x60, 0x21, 0x12, 0xa4, 0x42, 0x69, 0x64, 0x38, 0x2b, 0x4c, 0x45, 0x44, 0x57,
            0x4d, 0x31, 0x64, 0x30, 0x00, 0x06, 0x00, 0x21, 0x75, 0x4f, 0x35, 0x73, 0x69, 0x31, 0x75, 0x61,
            0x37, 0x63, 0x59, 0x34, 0x74, 0x38, 0x4d, 0x4d, 0x3a, 0x4c, 0x77, 0x38, 0x2f, 0x30, 0x43, 0x31,
            0x43, 0x72, 0x76, 0x68, 0x5a, 0x43, 0x31, 0x67, 0x62, 0x00, 0x00, 0x00, 0x80, 0x2a, 0x00, 0x08,
            0xc0, 0x3d, 0xf5, 0x13, 0x40, 0xf4, 0x22, 0x46, 0x00, 0x25, 0x00, 0x00, 0x00, 0x24, 0x00, 0x04,
            0x6e, 0x7f, 0x1e, 0xff, 0x00, 0x08, 0x00, 0x14, 0x55, 0x82, 0x69, 0xde, 0x17, 0x55, 0xcc, 0x66,
            0x29, 0x23, 0xe6, 0x7d, 0xec, 0x87, 0x6c, 0x07, 0x3a, 0xd6, 0x78, 0x15, 0x80, 0x28, 0x00, 0x04,
            0x1c, 0xae, 0x89, 0x2e};

            STUNMessage stunMessage = STUNMessage.ParseSTUNMessage(stunReq, stunReq.Length);
            STUNHeader stunHeader = stunMessage.Header;

            logger.LogDebug("Request type = {MessageType}.", stunHeader.MessageType);
            logger.LogDebug("Length = {MessageLength}.", stunHeader.MessageLength);
            logger.LogDebug("Transaction ID = {TransactionId}.", BitConverter.ToString(stunHeader.TransactionId));

            Assert.Equal(STUNMessageTypesEnum.BindingRequest, stunHeader.MessageType);
            Assert.Equal(96, stunHeader.MessageLength);
            Assert.Equal(6, stunMessage.Attributes.Count);
            Assert.Equal("69-64-38-2B-4C-45-44-57-4D-31-64-30", BitConverter.ToString(stunMessage.Header.TransactionId));

            stunMessage.Attributes.Remove(stunMessage.Attributes.Where(x => x.AttributeType == STUNAttributeTypesEnum.MessageIntegrity).Single());
            stunMessage.Attributes.Remove(stunMessage.Attributes.Where(x => x.AttributeType == STUNAttributeTypesEnum.FingerPrint).Single());

            byte[] buffer = stunMessage.ToByteBufferStringKey("r89XhWC9k2kW4Pns75vmwHIa", true);

            Assert.Equal(BitConverter.ToString(stunReq), BitConverter.ToString(buffer));
        }

        /// <summary>
        /// Parse a STUN response received from the Coturn TURN server.
        /// </summary>
        [Fact]
        public void ParseCoturnSTUNResponseTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] stunResp = new byte[]{ 0x01, 0x01, 0x00, 0x44, 0x21, 0x12, 0xa4, 0x42, 0x6b, 0x4c, 0xf3, 0x18, 0xd0, 0xa7, 0xf5, 0x40,
                    0x97, 0x30, 0x3a, 0x27, 0x00, 0x20, 0x00, 0x08, 0x00, 0x01, 0x9e, 0x90, 0x1a, 0xb5, 0x08, 0xf3,
                    0x00, 0x01, 0x00, 0x08, 0x00, 0x01, 0xbf, 0x82, 0x3b, 0xa7, 0xac, 0xb1, 0x80, 0x2b, 0x00, 0x08,
                    0x00, 0x01, 0x0d, 0x96, 0x67, 0x1d, 0x42, 0xf3, 0x80, 0x22, 0x00, 0x1a, 0x43, 0x6f, 0x74, 0x75,
                    0x72, 0x6e, 0x2d, 0x34, 0x2e, 0x35, 0x2e, 0x30, 0x2e, 0x33, 0x20, 0x27, 0x64, 0x61, 0x6e, 0x20,
                    0x45, 0x69, 0x64, 0x65, 0x72, 0x27, 0x77, 0x75};

            STUNMessage stunMessage = STUNMessage.ParseSTUNMessage(stunResp, stunResp.Length);

            STUNHeader stunHeader = stunMessage.Header;

            logger.LogDebug("Request type = {MessageType}.", stunHeader.MessageType);
            logger.LogDebug("Length = {MessageLength}.", stunHeader.MessageLength);
            logger.LogDebug("Transaction ID = {TransactionId}.", BitConverter.ToString(stunHeader.TransactionId));

            foreach (STUNAttribute attribute in stunMessage.Attributes)
            {
                if (attribute.AttributeType == STUNAttributeTypesEnum.MappedAddress)
                {
                    STUNAddressAttribute addressAttribute = new STUNAddressAttribute(attribute.Value);
                    logger.LogDebug(" {AttributeType} {Address}:{Port}.", attribute.AttributeType, addressAttribute.Address, addressAttribute.Port);

                    Assert.Equal("59.167.172.177", addressAttribute.Address.ToString());
                    Assert.Equal(49026, addressAttribute.Port);
                }
                else if (attribute.AttributeType == STUNAttributeTypesEnum.XORMappedAddress)
                {
                    STUNXORAddressAttribute xorAddressAttribute = new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, attribute.Value, stunHeader.TransactionId);
                    logger.LogDebug(" {AttributeType} {Address}:{Port}.", attribute.AttributeType, xorAddressAttribute.Address, xorAddressAttribute.Port);

                    Assert.Equal("59.167.172.177", xorAddressAttribute.Address.ToString());
                    Assert.Equal(49026, xorAddressAttribute.Port);
                }

                else
                {
                    logger.LogDebug(" {AttributeType} {AttributeValue}.", attribute.AttributeType, attribute.Value);
                }
            }

            Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, stunHeader.MessageType);
        }

        /// <summary>
        /// Tests that the fingerprint and hmac attributes get generated correctly.
        /// </summary>
        [Fact]
        public void GenerateHmacAndFingerprintTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string icePassword = "SKYKPPYLTZOAVCLTGHDUODANRKSPOVQVKXJULOGG";

            STUNMessage msg = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
            msg.Header.TransactionId = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            msg.AddXORMappedAddressAttribute(IPAddress.Loopback, 55477);
            var buffer = msg.ToByteBufferStringKey(icePassword, true);

            string hmac = "HMAC: ";
            for (int i = 36; i < 56; i++)
            {
                hmac += $"{buffer[i]:X2} ";
            }
            logger.LogDebug("{Hmac}", hmac);

            logger.LogDebug("Fingerprint: {Byte1:X2} {Byte2:X2} {Byte3:X2} {Byte4:X2}.", buffer[buffer.Length - 4], buffer[buffer.Length - 3], buffer[buffer.Length - 2], buffer[buffer.Length - 1]);
        }

        /// <summary>
        /// Tests that the STUN header class type is correctly determined from the message type.
        /// </summary>
        [Fact]
        public void CheckCLassForSTUNMessageTypeUnitTest()
        {
            Assert.Equal(STUNClassTypesEnum.Request, (new STUNHeader(STUNMessageTypesEnum.BindingRequest).MessageClass));
            Assert.Equal(STUNClassTypesEnum.Request, (new STUNHeader(STUNMessageTypesEnum.Allocate).MessageClass));
            Assert.Equal(STUNClassTypesEnum.Request, (new STUNHeader(STUNMessageTypesEnum.Refresh).MessageClass));
            Assert.Equal(STUNClassTypesEnum.Request, (new STUNHeader(STUNMessageTypesEnum.Send).MessageClass));
            Assert.Equal(STUNClassTypesEnum.Request, (new STUNHeader(STUNMessageTypesEnum.Data).MessageClass));
            Assert.Equal(STUNClassTypesEnum.Request, (new STUNHeader(STUNMessageTypesEnum.CreatePermission).MessageClass));
            Assert.Equal(STUNClassTypesEnum.Request, (new STUNHeader(STUNMessageTypesEnum.ChannelBind).MessageClass));

            Assert.Equal(STUNClassTypesEnum.SuccessResponse, (new STUNHeader(STUNMessageTypesEnum.BindingSuccessResponse).MessageClass));
            Assert.Equal(STUNClassTypesEnum.SuccessResponse, (new STUNHeader(STUNMessageTypesEnum.AllocateSuccessResponse).MessageClass));
            Assert.Equal(STUNClassTypesEnum.SuccessResponse, (new STUNHeader(STUNMessageTypesEnum.CreatePermissionSuccessResponse).MessageClass));

            Assert.Equal(STUNClassTypesEnum.ErrorResponse, (new STUNHeader(STUNMessageTypesEnum.BindingErrorResponse).MessageClass));
            Assert.Equal(STUNClassTypesEnum.ErrorResponse, (new STUNHeader(STUNMessageTypesEnum.AllocateErrorResponse).MessageClass));
            Assert.Equal(STUNClassTypesEnum.ErrorResponse, (new STUNHeader(STUNMessageTypesEnum.CreatePermissionErrorResponse).MessageClass));

            Assert.Equal(STUNClassTypesEnum.Indication, (new STUNHeader(STUNMessageTypesEnum.DataIndication).MessageClass));
            Assert.Equal(STUNClassTypesEnum.Indication, (new STUNHeader(STUNMessageTypesEnum.SendIndication).MessageClass));
        }

        /// <summary>
        /// Tests that a locally signed STUN request can be verified.
        /// </summary>
        [Fact]
        public void IntegrityCheckUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string icePassword = "SKYKPPYLTZOAVCLTGHDUODANRKSPOVQVKXJULOGG";

            STUNMessage stunRequest = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            stunRequest.Header.TransactionId = Encoding.ASCII.GetBytes(Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH));
            stunRequest.AddUsernameAttribute("xxxx:yyyy");
            stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, BitConverter.GetBytes(1)));

            var buffer = stunRequest.ToByteBufferStringKey(icePassword, true);

            //logger.LogDebug($"HMAC: {buffer.AsSpan(buffer.Length - , 20).ToArray().HexStr()}.");
            //logger.LogDebug($"Fingerprint: {buffer.AsSpan(buffer.Length -4).ToArray().HexStr()}.");

            STUNMessage rndTripReq = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

            Assert.True(rndTripReq.isFingerprintValid);
            Assert.True(rndTripReq.CheckIntegrity(System.Text.Encoding.UTF8.GetBytes(icePassword)));
        }

        /// <summary>
        /// Tests that a known STUN request can be verified.
        /// </summary>
        [Fact]
        public void KnownSTUNBindingRequestIntegrityCheckUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string icePassword = "DVJSBHBUIBFSZFKVECMPRISQ";

            byte[] buffer = TypeExtensions.ParseHexStr(
                $"0001003C2112A4424A5655444B44544753454455000600095A4C45423A4554454F00000000240008CC3A28000000000000080014B295EDA4BC88A0BC885D745644D36E51FE3CBD1880280004EDF60FF7");

            STUNMessage stunRequest = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

            Assert.True(stunRequest.isFingerprintValid);
            Assert.True(stunRequest.CheckIntegrity(System.Text.Encoding.UTF8.GetBytes(icePassword)));
        }

        /// <summary>
        /// Checks that the length of the PRIORITY attribute is correct after round tripping.
        /// </summary>
        [Fact]
        public void CheckPriorityAttributeLengthUnitTest()
        {
            STUNMessage stunRequest = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            stunRequest.AddUsernameAttribute("dummy:dummy");
            stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, BitConverter.GetBytes(1234U)));
            stunRequest.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.UseCandidate, null));
            byte[] stunReqBytes = stunRequest.ToByteBufferStringKey("dummy", true);

            var stunReq = STUNMessage.ParseSTUNMessage(stunReqBytes, stunReqBytes.Length);

            Assert.Equal(4, stunReq.Attributes.Single(x => x.AttributeType == STUNAttributeTypesEnum.Priority).Value.Length);
        }

        /// <summary>
        /// Checks that a STUN binding request with an ICE-CONTROLLED attribute can be
        /// parsed correctly.
        /// </summary>
        [Fact]
        public void ParseBindingRequestWithIceControlledAttribute()
        {
            var buffer = new byte[]
            {
                0x00, 0x01, 0x00, 0x50, 0x21, 0x12, 0xa4, 0x42, 0x0c, 0x66, 0x64, 0x5a, 0xf7, 0xe9, 0xe6, 0x57,
                0x3f, 0x53, 0x2b, 0x33, 0x00, 0x24, 0x00, 0x04, 0x6e, 0x7f, 0xff, 0xff, 0x80, 0x29, 0x00, 0x08,
                0x27, 0xff, 0x2a, 0x17, 0x1b, 0x88, 0x8f, 0xfe, 0x80, 0x22, 0x00, 0x08, 0x6c, 0x69, 0x62, 0x6a,
                0x75, 0x69, 0x63, 0x65, 0x00, 0x06, 0x00, 0x09, 0x4e, 0x4f, 0x43, 0x47, 0x3a, 0x6b, 0x57, 0x55,
                0x48, 0x00, 0x00, 0x00, 0x00, 0x08, 0x00, 0x14, 0x23, 0x7e, 0x24, 0x6c, 0x44, 0x12, 0xbc, 0x43,
                0xfc, 0x63, 0x01, 0xf4, 0xda, 0x36, 0x73, 0xdf, 0x84, 0xb8, 0x23, 0xd6, 0x80, 0x28, 0x00, 0x04,
                0x07, 0x8a, 0x49, 0x2e
            };

            var stunReq = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

            Assert.NotNull(stunReq);
            Assert.Equal(1853882367U,
                NetConvert.ParseUInt32(stunReq.Attributes.Single(x => x.AttributeType == STUNAttributeTypesEnum.Priority).Value.ToArray(), 0));
            Assert.Equal(8, stunReq.Attributes.Single(x => x.AttributeType == STUNAttributeTypesEnum.IceControlled).PaddedLength);
            Assert.Equal(0x27ff2a171b888ffeU,
                NetConvert.ParseUInt64(stunReq.Attributes.Single(x => x.AttributeType == STUNAttributeTypesEnum.IceControlled).Value.ToArray(), 0));
        }

        /// <summary>
        /// Used as an ad-hoc way to parse STUN messages.
        /// </summary>
        [Fact]
        public void ParseStunMessageUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] buffer = TypeExtensions.ParseHexStr(
                "000100542112a4424f585055434d4e54425a4f4a00060015435242617a4d64534248616a494774433a45544d5300000000240004ff200000802a000852c0aba195cf65190025000000080014b05baf6be589d5ab202e9153547457eb1a20244c8028000464f37f6c");

            STUNMessage stunRequest = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

            Assert.True(stunRequest.isFingerprintValid);
            //Assert.True(stunRequest.CheckIntegrity(System.Text.Encoding.UTF8.GetBytes(icePassword)));
        }

        /// <summary>
        /// Regression test for a denial-of-service issue. A STUN message carrying an XOR address attribute
        /// with a value shorter than the minimum required (0 to 7 bytes) used to throw while indexing the
        /// untrusted value bytes (NullReferenceException for a zero-length value, IndexOutOfRange/
        /// ArgumentOutOfRange for 1 to 7 bytes). Such an attribute must now be skipped rather than throw.
        /// </summary>
        [Theory]
        [InlineData(0x0020)] // XOR-MAPPED-ADDRESS
        [InlineData(0x0012)] // XOR-PEER-ADDRESS
        [InlineData(0x0016)] // XOR-RELAYED-ADDRESS
        public void ParseShortXorAddressAttributeDoesNotThrowUnitTest(int attributeType)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            for (int valueLength = 0; valueLength <= 7; valueLength++)
            {
                byte[] stun = BuildStunWithAttribute((ushort)attributeType, valueLength);

                var ex = Record.Exception(() =>
                {
                    var msg = STUNMessage.ParseSTUNMessage(stun, stun.Length);
                    // The malformed attribute should have been skipped, not parsed.
                    Assert.DoesNotContain(msg.Attributes, a => a.AttributeType == STUNAttributeTypes.GetSTUNAttributeTypeForId((ushort)attributeType));
                });

                Assert.Null(ex);
            }
        }

        /// <summary>
        /// Regression test for a denial-of-service issue. A truncated STUN message whose header declares a
        /// non-zero length but whose body is too short for any attributes used to dereference a null
        /// attribute list. ParseSTUNMessage must return a message with an empty attribute list instead.
        /// </summary>
        [Fact]
        public void ParseTruncatedStunMessageDoesNotThrowUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // Valid 20 byte header declaring a message length of 8 but with no attribute bytes following.
            byte[] stun =
            {
                0x00, 0x01,             // Binding Request.
                0x00, 0x08,             // Message length > 0.
                0x21, 0x12, 0xA4, 0x42, // Magic cookie.
                0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 // Transaction id.
            };

            var ex = Record.Exception(() =>
            {
                var msg = STUNMessage.ParseSTUNMessage(stun, stun.Length);
                Assert.NotNull(msg);
                Assert.NotNull(msg.Attributes);
                Assert.Empty(msg.Attributes);
            });

            Assert.Null(ex);
        }

        /// <summary>
        /// Builds a STUN binding request containing a single attribute of the supplied type whose value is
        /// <paramref name="valueLength"/> bytes long, with enough trailing bytes for the attribute parse
        /// loop to enter.
        /// </summary>
        private static byte[] BuildStunWithAttribute(ushort attributeType, int valueLength)
        {
            byte[] header =
            {
                0x00, 0x01,             // Binding Request.
                0x00, 0x10,             // Message length (just needs to be > 0).
                0x21, 0x12, 0xA4, 0x42, // Magic cookie.
                0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 // Transaction id.
            };

            int padding = (valueLength % 4 != 0) ? 4 - (valueLength % 4) : 0;

            byte[] attribute = new byte[4 + valueLength + padding + 4]; // attr header + value + padding + trailing bytes.
            attribute[0] = (byte)(attributeType >> 8);
            attribute[1] = (byte)(attributeType & 0xff);
            attribute[2] = (byte)(valueLength >> 8);
            attribute[3] = (byte)(valueLength & 0xff);

            return header.Concat(attribute).ToArray();
        }

        /// <summary>
        /// A well formed header must parse from a segment that starts part way into its backing
        /// array, which is how IceTcpReceiver frames messages out of its receive buffer.
        /// </summary>
        [Fact]
        public void ParseSTUNHeaderFromOffsetSegmentUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] header = new byte[]
            {
                0x00, 0x01, 0x00, 0x00,                          // Binding request, no attributes.
                0x21, 0x12, 0xa4, 0x42,                          // Magic cookie.
                0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11             // Transaction id.
            };

            byte[] buffer = new byte[] { 0xFF, 0xFF }.Concat(header).ToArray();

            var stunHeader = STUNHeader.ParseSTUNHeader(new ArraySegment<byte>(buffer, 2, header.Length));

            Assert.NotNull(stunHeader);
            Assert.Equal(STUNMessageTypesEnum.BindingRequest, stunHeader.MessageType);
            Assert.Equal(0, stunHeader.MessageLength);
            Assert.Equal(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }, stunHeader.TransactionId);
        }

        /// <summary>
        /// A default ArraySegment has no backing array. The guard for it used to be written as
        /// "bufferSegment != null", which means different things on .NET Framework and .NET Core,
        /// and sat after the first byte had already been read, so this threw a
        /// NullReferenceException instead of returning null.
        /// </summary>
        [Fact]
        public void ParseSTUNHeaderFromDefaultSegmentReturnsNullUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Assert.Null(STUNHeader.ParseSTUNHeader(default(ArraySegment<byte>)));
            Assert.Null(STUNHeader.ParseSTUNHeader(new ArraySegment<byte>(new byte[10], 0, 0)));
        }

        /// <summary>
        /// A buffer too short to hold a header yields null rather than a partly populated header.
        /// </summary>
        [Fact]
        public void ParseSTUNHeaderFromShortSegmentReturnsNullUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var shortBuffer = new byte[STUNHeader.STUN_HEADER_LENGTH - 1];

            Assert.Null(STUNHeader.ParseSTUNHeader(new ArraySegment<byte>(shortBuffer)));
        }

        /// <summary>
        /// Every STUN message begins with two zero bits. A buffer that does not is rejected with
        /// an exception rather than being parsed as a header.
        /// </summary>
        [Fact]
        public void ParseSTUNHeaderWithBadInitialBitsThrowsUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = new byte[STUNHeader.STUN_HEADER_LENGTH];
            buffer[0] = 0xFF;

            Assert.Throws<ApplicationException>(() => STUNHeader.ParseSTUNHeader(new ArraySegment<byte>(buffer)));
        }
        /// <summary>
        /// Tests that a buffer too short to hold a STUN header is reported as unparseable rather than
        /// throwing. STUNHeader.ParseSTUNHeader returns null below the 20 byte header length, and a first
        /// byte of 0x00 or 0x01 clears the initial byte mask so it takes that null return rather than its
        /// "did not begin with 0x00" throw. Dereferencing the null header raised a NullReferenceException,
        /// which on the TURN over TLS read loop ended the loop permanently. See GHSA-6848-qmp4-652w.
        /// </summary>
        [Theory]
        [InlineData(0x00, 1)]
        [InlineData(0x00, 3)]       // The length from the advisory's primitive check.
        [InlineData(0x00, 12)]      // RTPHeader.MIN_HEADER_LEN, the shortest an RTP channel will admit.
        [InlineData(0x00, 19)]      // One short of a STUN header.
        [InlineData(0x01, 3)]
        [InlineData(0x01, 19)]
        public void ParseSTUNMessageTooShortForHeaderReturnsNull(byte firstByte, int length)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] buffer = new byte[length];
            buffer[0] = firstByte;

            for (int i = 1; i < length; i++)
            {
                buffer[i] = (byte)i;
            }

            STUNMessage stunMessage = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

            Assert.Null(stunMessage);
        }

        /// <summary>
        /// Tests that rejecting the buffers too short to hold a header left a buffer that is long enough
        /// parsing as it did before.
        /// </summary>
        [Fact]
        public void ParseSTUNMessageHeaderLengthBufferStillParses()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] buffer = new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false);

            Assert.Equal(STUNHeader.STUN_HEADER_LENGTH, buffer.Length);

            STUNMessage stunMessage = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

            Assert.NotNull(stunMessage);
            Assert.NotNull(stunMessage.Header);
            Assert.Equal(STUNMessageTypesEnum.BindingRequest, stunMessage.Header.MessageType);
        }

        /// <summary>
        /// Tests that serialising a STUN message with a padded value, a MAPPED-ADDRESS and an IPv6 XOR-MAPPED-ADDRESS
        /// attribute zeroes the padding and reserved bytes, and parses back with a valid integrity and fingerprint.
        /// </summary>
        [Fact]
        public void ToByteBufferWithPaddedAndAddressAttributesRoundTrips()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var key = Encoding.UTF8.GetBytes("integrity-key");
            var message = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
            message.AddUsernameAttribute("abcde");
            message.Attributes.Add(new STUNAddressAttribute(STUNAttributeTypesEnum.MappedAddress, 3478, IPAddress.Parse("192.168.0.1")));
            message.AddXORMappedAddressAttribute(IPAddress.Parse("2001:db8::1"), 49608);

            var buffer = message.ToByteBuffer(key, true);

            Assert.Equal(new byte[3], buffer.AsSpan(STUNHeader.STUN_HEADER_LENGTH + 4 + 5, 3).ToArray());
            Assert.Equal(0x00, buffer[STUNHeader.STUN_HEADER_LENGTH + 12 + 4]);

            var parsed = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

            Assert.True(parsed.isFingerprintValid);
            Assert.True(parsed.CheckIntegrity(key));
            Assert.Equal("abcde", Encoding.UTF8.GetString(parsed.GetFirstAttribute(STUNAttributeTypesEnum.Username).Value.ToArray()));
            var mappedAddress = new STUNAddressAttribute(parsed.GetFirstAttribute(STUNAttributeTypesEnum.MappedAddress).Value);
            Assert.Equal(3478, mappedAddress.Port);
            Assert.Equal(IPAddress.Parse("192.168.0.1"), mappedAddress.Address);
            var xorMappedAddress = Assert.IsType<STUNXORAddressAttribute>(parsed.GetFirstAttribute(STUNAttributeTypesEnum.XORMappedAddress));
            Assert.Equal(49608, xorMappedAddress.Port);
            Assert.Equal(IPAddress.Parse("2001:db8::1"), xorMappedAddress.Address);
        }

        /// <summary>
        /// Tests that serialising a STUN message with an attribute that writes fewer bytes than its header and padded
        /// length is refused, rather than misplacing the fingerprint and leaving the end of the message unwritten.
        /// </summary>
        [Fact]
        public void ToByteBufferWithAttributeWritingWrongLengthThrows()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var message = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            message.Attributes.Add(new HeaderOnlyAttribute());

            Assert.Throws<InvalidOperationException>(() => message.ToByteBuffer(null, true));
        }

        /// <summary>
        /// Tests that serialising a STUN message to a buffer writer gives the same bytes as serialising it to a byte
        /// array, whether the key is passed as an array or a span, and that a null or empty key leaves out the
        /// MESSAGE-INTEGRITY attribute.
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("integrity-key")]
        public void WriteToMatchesToByteBuffer(string keyText)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var key = keyText is null ? null : Encoding.UTF8.GetBytes(keyText);
            var message = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            message.AddUsernameAttribute("abcde");
            using var arrayKeyWriter = new ArrayPoolBufferWriter<byte>();
            using var spanKeyWriter = new ArrayPoolBufferWriter<byte>();

            var buffer = message.ToByteBuffer(key, true);
            var arrayKeyLength = message.WriteTo(arrayKeyWriter, key, true);
            var spanKeyLength = message.WriteTo(spanKeyWriter, (ReadOnlySpan<byte>)key, true);

            Assert.Equal(buffer, arrayKeyWriter.WrittenSpan.ToArray());
            Assert.Equal(buffer.Length, arrayKeyLength);
            Assert.Equal(buffer, spanKeyWriter.WrittenSpan.ToArray());
            Assert.Equal(buffer.Length, spanKeyLength);
            var parsed = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);
            Assert.Equal(key is { Length: > 0 }, parsed.GetFirstAttribute(STUNAttributeTypesEnum.MessageIntegrity) is not null);
            Assert.True(key is not { Length: > 0 } || parsed.CheckIntegrity(key));
        }

        /// <summary>
        /// Tests that serialising a STUN message to a buffer writer with a string key gives the same bytes as serialising
        /// it to a byte array, whether the key is passed as a string or as a slice of a longer one. The keys are one short
        /// enough to be encoded on the stack, one only too long for it once encoded, and a blank one of control characters.
        /// </summary>
        [Theory]
        [InlineData('k', 22)]
        [InlineData('\u00e9', 200)]
        [InlineData('\u0001', 2)]
        public void WriteToStringKeyMatchesToByteBufferStringKey(char keyChar, int keyLength)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var key = new string(keyChar, keyLength);
            var message = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            message.AddUsernameAttribute("abcde");
            using var stringKeyWriter = new ArrayPoolBufferWriter<byte>();
            using var spanKeyWriter = new ArrayPoolBufferWriter<byte>();

            var buffer = message.ToByteBufferStringKey(key, true);
            var stringKeyLength = message.WriteToStringKey(stringKeyWriter, key, true);
            var spanKeyLength = message.WriteToStringKey(spanKeyWriter, $"[{key}]".AsSpan(1, keyLength), true);

            Assert.Equal(buffer, stringKeyWriter.WrittenSpan.ToArray());
            Assert.Equal(buffer.Length, stringKeyLength);
            Assert.Equal(buffer, spanKeyWriter.WrittenSpan.ToArray());
            Assert.Equal(buffer.Length, spanKeyLength);
        }

        /// <summary>
        /// Tests that serialising a STUN message whose attributes are too long for the header's 16 bit length field
        /// is refused rather than producing a message with a wrapped length.
        /// </summary>
        [Fact]
        public void ToByteBufferWithAttributesTooLongThrows()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var message = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            message.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, new byte[ushort.MaxValue - 3]));

            Assert.Throws<InvalidOperationException>(() => message.ToByteBuffer(null, false));
        }

        /// <summary>
        /// Tests that putting an attribute to a byte buffer at an index past its start writes only from that index,
        /// with the value padded to a 32 bit boundary with zeros.
        /// </summary>
        [Fact]
        public void PutAttributeToBufferAtIndexPadsValue()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var attribute = new STUNAttribute(STUNAttributeTypesEnum.Username, Encoding.ASCII.GetBytes("abcde"));
            var buffer = Enumerable.Repeat((byte)0xAA, 2 + 12).ToArray();

            var length = attribute.ToByteBuffer(buffer, 2);

            Assert.Equal(12, length);
            Assert.Equal(new byte[] { 0xAA, 0xAA, 0x00, 0x06, 0x00, 0x05, 0x61, 0x62, 0x63, 0x64, 0x65, 0x00, 0x00, 0x00 }, buffer);
        }

        /// <summary>
        /// Tests that putting an attribute whose value is longer than its fixed padded length to a byte buffer writes
        /// only the padded length of the value, with a header that states that length, rather than claiming and
        /// writing over the bytes that follow it.
        /// </summary>
        [Fact]
        public void PutAttributeWithValueLongerThanPaddedLengthWritesOnlyPaddedLength()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var attribute = new STUNChangeRequestAttribute(new byte[] { 0x00, 0x00, 0x00, 0x06, 0x11, 0x22, 0x33, 0x44 });
            var buffer = Enumerable.Repeat((byte)0xAA, 12).ToArray();

            var length = attribute.ToByteBuffer(buffer, 0);

            Assert.Equal(8, length);
            Assert.Equal(new byte[] { 0x00, 0x03, 0x00, 0x04, 0x00, 0x00, 0x00, 0x06, 0xAA, 0xAA, 0xAA, 0xAA }, buffer);
        }

        /// <summary>
        /// Tests that putting a MAPPED-ADDRESS attribute to a byte buffer works correctly, zeroing the reserved byte
        /// rather than leaving what the buffer held.
        /// </summary>
        [Fact]
        public void PutMappedAddressAttributeToBufferTestMethod()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var addressAttribute = new STUNAddressAttribute(STUNAttributeTypesEnum.MappedAddress, 3478, IPAddress.Parse("192.168.0.1"));
            var buffer = Enumerable.Repeat((byte)0xAA, 12).ToArray();

            var length = addressAttribute.ToByteBuffer(buffer, 0);

            Assert.Equal(12, length);
            Assert.Equal(new byte[] { 0x00, 0x01, 0x00, 0x08, 0x00, 0x01, 0x0d, 0x96, 0xc0, 0xa8, 0x00, 0x01 }, buffer);
        }

        /// <summary>
        /// Tests that putting an IPv4 XOR-MAPPED-ADDRESS attribute to a byte buffer XORs the port and address with the
        /// magic cookie, and zeroes the reserved byte rather than leaving what the buffer held.
        /// </summary>
        [Fact]
        public void PutXorMappedAddressAttributeToBufferZeroesReservedByte()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var xorAddressAttribute = new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, 49608, IPAddress.Parse("192.168.33.125"), null);
            var buffer = Enumerable.Repeat((byte)0xAA, 12).ToArray();

            var length = xorAddressAttribute.ToByteBuffer(buffer, 0);

            Assert.Equal(12, length);
            Assert.Equal(new byte[] { 0x00, 0x20, 0x00, 0x08, 0x00, 0x01, 0xe0, 0xda, 0xe1, 0xba, 0x85, 0x3f }, buffer);
        }

        /// <summary>
        /// Tests that putting an IPv6 XOR-MAPPED-ADDRESS attribute without a transaction ID to a byte buffer zeroes the
        /// reserved byte and the last 12 bytes of the address, which can't be XOR'ed, rather than leaving what the
        /// buffer held.
        /// </summary>
        [Fact]
        public void PutIPv6XorMappedAddressAttributeWithoutTransactionIdToBufferZeroesAddressRemainder()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var xorAddressAttribute = new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, 49608, IPAddress.Parse("2001:db8::1"), null);
            var buffer = Enumerable.Repeat((byte)0xAA, 24).ToArray();

            var length = xorAddressAttribute.ToByteBuffer(buffer, 0);

            Assert.Equal(24, length);
            Assert.Equal(0x00, buffer[4]);
            Assert.Equal(new byte[12], buffer.AsSpan(12, 12).ToArray());
        }

        /// <summary>
        /// Tests that putting an attribute to a byte buffer without room for it is refused.
        /// </summary>
        [Fact]
        public void PutAttributeToBufferTooShortThrows()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var attribute = new STUNAttribute(STUNAttributeTypesEnum.Username, Encoding.ASCII.GetBytes("abcde"));
            var addressAttribute = new STUNAddressAttribute(STUNAttributeTypesEnum.MappedAddress, 3478, IPAddress.Parse("192.168.0.1"));
            var xorAddressAttribute = new STUNXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, 49608, IPAddress.Parse("192.168.33.125"), null);

            Assert.ThrowsAny<ArgumentException>(() => attribute.ToByteBuffer(new byte[11], 0));
            Assert.ThrowsAny<ArgumentException>(() => addressAttribute.ToByteBuffer(new byte[12], 1));
            Assert.ThrowsAny<ArgumentException>(() => xorAddressAttribute.ToByteBuffer(new byte[11], 0));
        }

        /// <summary>
        /// An attribute whose padded length counts a 4 byte value, but that writes only its header.
        /// </summary>
        private sealed class HeaderOnlyAttribute : STUNAttribute
        {
            public HeaderOnlyAttribute()
                : base(STUNAttributeTypesEnum.Software, new byte[4])
            {
            }

            public override int WriteTo(IBufferWriter<byte> writer)
            {
                var header = writer.GetSpan(STUNATTRIBUTE_HEADER_LENGTH);
                BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)AttributeType);
                BinaryPrimitives.WriteUInt16BigEndian(header.Slice(2), 4);
                writer.Advance(STUNATTRIBUTE_HEADER_LENGTH);
                return STUNATTRIBUTE_HEADER_LENGTH;
            }
        }
    }
}
