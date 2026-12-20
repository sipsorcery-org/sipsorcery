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
using System.Collections.Generic;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Ocsp;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    // TODO: When .NET Standard and Framework support are deprecated these pragmas can be removed.
#pragma warning disable SYSLIB0021

    [Trait("Category", "unit")]
    public class SIPResponseUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPResponseUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static string m_CRLF = SIPConstants.CRLF;

        [Fact]
        public void ParseAsteriskTRYINGUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"SIP/2.0 100 Trying{m_CRLF}Via: SIP/2.0/UDP 213.168.225.135:5060;branch=z9hG4bKD+ta2mJ+C+VV/L50aPO1lFJnrag={m_CRLF}Via: SIP/2.0/UDP 192.168.1.2:5065;received=220.240.255.198:64193;branch=z9hG4bKB86FC8D2431F49E9862D1EE439C78AD8{m_CRLF}From: bluesipd <sip:bluesipd@bluesipd:5065>;tag=3272744142{m_CRLF}To: <sip:303@bluesipd>{m_CRLF}Call-ID: FE63F90D-4339-4AD0-9D44-59F44A1935E7@192.168.1.2{m_CRLF}CSeq: 45560 INVITE{m_CRLF}User-Agent: asterisk{m_CRLF}Allow: INVITE, ACK, CANCEL, OPTIONS, BYE, REFER, NOTIFY{m_CRLF}Contact: <sip:303@213.168.225.133>{m_CRLF}Content-Length: 0{m_CRLF}{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse tryingResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            Assert.True(tryingResp.Status == SIPResponseStatusCodesEnum.Trying, "The SIP response status was not parsed correctly.");

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseAsteriskOKUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"SIP/2.0 200 OK{m_CRLF}Via: SIP/2.0/UDP 213.168.225.135:5060;branch=z9hG4bKT36BdhXPlT5cqPFQQr81yMmZ37U={m_CRLF}Via: SIP/2.0/UDP 192.168.1.2:5065;received=220.240.255.198:64216;branch=z9hG4bK7D8B6549580844AEA104BD4A837049DD{m_CRLF}From: bluesipd <sip:bluesipd@bluesipd:5065>;tag=630217013{m_CRLF}To: <sip:303@bluesipd>;tag=as46f418e9{m_CRLF}Call-ID: 9AA41C8F-D691-49F3-B346-2538B5FD962F@192.168.1.2{m_CRLF}CSeq: 27481 INVITE{m_CRLF}User-Agent: asterisk{m_CRLF}Allow: INVITE, ACK, CANCEL, OPTIONS, BYE, REFER, NOTIFY{m_CRLF}Contact: <sip:303@213.168.225.133>{m_CRLF}Content-Type: application/sdp{m_CRLF}Content-Length: 352{m_CRLF}{m_CRLF}v=0{m_CRLF}o=root 24710 24712 IN IP4 213.168.225.133{m_CRLF}s=session{m_CRLF}c=IN IP4 213.168.225.133{m_CRLF}t=0 0{m_CRLF}m=audio 18656 RTP/AVP 0 8 18 3 97 111 101{m_CRLF}a=rtpmap:0 PCMU/8000{m_CRLF}a=rtpmap:8 PCMA/8000{m_CRLF}a=rtpmap:18 G729/8000{m_CRLF}a=rtpmap:3 GSM/8000{m_CRLF}a=rtpmap:97 iLBC/8000{m_CRLF}a=rtpmap:111 G726-32/8000{m_CRLF}a=rtpmap:101 telephone-event/8000{m_CRLF}a=fmtp:101 0-16{m_CRLF}a=silenceSupp:off - - - -{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            Assert.True(okResp.Status == SIPResponseStatusCodesEnum.Ok, "The SIP response status was not parsed correctly.");
            Assert.True(okResp.Body.Length == 352, "The SIP response body length was not correct.");

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// A 200 OK whose Contact URI has commas in the user part, as a pjsip-based device sent in
        /// issue #2046, parses. The commas are inside the angle brackets, so they do not separate contacts,
        /// and the response was dropped when they were taken to.
        /// </summary>
        [Fact]
        public void ParseOKWithCommaInContactUserUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                "SIP/2.0 200 OK" + m_CRLF +
                "Via: SIP/2.0/UDP 192.168.1.10:5060;rport=5060;received=192.168.1.10;branch=z9hG4bK1234567890" + m_CRLF +
                "From: <sip:caller@192.168.1.10>;tag=abcdef" + m_CRLF +
                "To: <sip:Ch666@192.168.1.107>;tag=123456" + m_CRLF +
                "Call-ID: 0123456789abcdef@192.168.1.10" + m_CRLF +
                "CSeq: 1 INVITE" + m_CRLF +
                "Contact: <sip:Ch666,S2,N1@192.168.1.107:5060;transport=UDP>" + m_CRLF +
                "Content-Length: 0" + m_CRLF + m_CRLF;

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            Assert.Equal(SIPResponseStatusCodesEnum.Ok, okResp.Status);
            Assert.Single(okResp.Header.Contact);
            Assert.Equal("sip:Ch666,S2,N1@192.168.1.107:5060;transport=UDP", okResp.Header.Contact[0].ContactURI.ToString());
        }

        [Fact]
        public void ParseOptionsBodyResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg = $"SIP/2.0 200 OK{m_CRLF}Via: SIP/2.0/UDP 213.168.225.133:5060;branch=z9hG4bK10a1fab0{m_CRLF}From: \"Unknown\" <sip:Unknown@213.168.225.133>;tag=as18338373{m_CRLF}To: <sip:unknown@194.46.240.216>;tag=OLg-20481{m_CRLF}Call-ID: 675be0e1060ec5785593b125441ff9ac@213.168.225.133{m_CRLF}CSeq: 102 OPTIONS{m_CRLF}content-type: application/sdp{m_CRLF}Allow: INVITE, ACK, CANCEL, OPTIONS, BYE, INFO, REFER, NOTIFY{m_CRLF}Content-Length: 217{m_CRLF}{m_CRLF}v=0{m_CRLF}o=0 5972727 56415 IN IP4 0.0.0.0{m_CRLF}s=SIP Call{m_CRLF}c=IN IP4 0.0.0.0{m_CRLF}t=0 0{m_CRLF}m=audio 0 RTP/AVP 18 0 8 4 2{m_CRLF}a=rtpmap:18 G729/8000{m_CRLF}a=rtpmap:0 pcmu/8000{m_CRLF}a=rtpmap:8 pcma/8000{m_CRLF}a=rtpmap:4 g723/8000{m_CRLF}a=rtpmap:2 g726/8000{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            Assert.True(okResp.Status == SIPResponseStatusCodesEnum.Ok, "The SIP response status was not parsed correctly.");
            Assert.True(okResp.Body.Length == 217, "The SIP response body length was not correct.");

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseForbiddenResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg = $"SIP/2.0 403 Forbidden{m_CRLF}Via: SIP/2.0/UDP 192.168.1.1;branch=z9hG4bKbcb78f72d221beec{m_CRLF}From: <sip:sip.blueface.ie>;tag=9a4c86234adcc297{m_CRLF}To: <sip:sip.blueface.ie>;tag=as6900b876{m_CRLF}Call-ID: 5b7207d13137dfcc@192.168.1.1{m_CRLF}CSeq: 100 REGISTER{m_CRLF}User-Agent: asterisk{m_CRLF}Allow: INVITE, ACK, CANCEL, OPTIONS, BYE, REFER, NOTIFY{m_CRLF}Contact: <sip:sip.blueface.ie@213.168.225.133>{m_CRLF}Content-Length: 0{m_CRLF}{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse forbiddenResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            Assert.True(forbiddenResp.Status == SIPResponseStatusCodesEnum.Forbidden, "The SIP response status was not parsed correctly.");

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseOptionsResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
            $"SIP/2.0 200 OK{m_CRLF}Via: SIP/2.0/UDP 194.213.29.11:5060;branch=z9hG4bK330f55c874{m_CRLF}From: Anonymous <sip:194.213.29.11:5060>;tag=6859154930{m_CRLF}To: <sip:sip2@86.9.88.23:10062>;tag=0013c339acec0fe007b80bbf-30071da3{m_CRLF}Call-ID: 2501749a99424950b141bc994e48702d@194.213.29.11{m_CRLF}Date: Mon, 01 May 2006 13:47:24 GMT{m_CRLF}CSeq: 915 OPTIONS{m_CRLF}Server: CSCO/7{m_CRLF}Content-Type: application/sdp{m_CRLF}Content-Length: 247{m_CRLF}Allow: OPTIONS,INVITE,BYE,CANCEL,REGISTER,ACK,NOTIFY,REFER{m_CRLF}{m_CRLF}v=0{m_CRLF}o=Cisco-SIPUA (null) (null) IN IP4 192.168.1.100{m_CRLF}s=SIP Call{m_CRLF}c=IN IP4 192.168.1.100{m_CRLF}t=0 0{m_CRLF}m=audio 1 RTP/AVP 0 8 18 101{m_CRLF}a=rtpmap:0 PCMU/8000{m_CRLF}a=rtpmap:8 PCMA/8000{m_CRLF}a=rtpmap:18 G729/8000{m_CRLF}a=rtpmap:101 telephone-event/8000{m_CRLF}a=fmtp:101 0-15{m_CRLF}{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse optionsResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            Assert.True(optionsResp.Status == SIPResponseStatusCodesEnum.Ok, "The SIP response status was not parsed correctly.");

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseMissingCSeqOptionsResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"SIP/2.0 200 OK{m_CRLF}To: <sip:user@1.2.3.4:5060>;tag=eba877fbb8dd284bi0{m_CRLF}From: <sip:213.168.225.133:5060>;tag=5880003940{m_CRLF}Call-ID: 1192348132@213.168.225.133{m_CRLF}Via: SIP/2.0/UDP 213.168.225.133:5060;branch=z9hG4bK1702000048{m_CRLF}Server: Linksys/RT31P2-2.0.10(LIc){m_CRLF}Content-Length: 0{m_CRLF}Allow: ACK, BYE, CANCEL, INFO, INVITE, NOTIFY, OPTIONS, REFER{m_CRLF}Supported: x-sipura{m_CRLF}{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse optionsResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            logger.LogDebug("CSeq={CSeq}.", optionsResp.Header.CSeq);
            logger.LogDebug("CSeq Method={CSeqMethod}.", optionsResp.Header.CSeqMethod);

            Assert.True(optionsResp.Header.CSeq == -1, "Response CSeq was incorrect.");
            Assert.True(optionsResp.Header.CSeqMethod == SIPMethodsEnum.NONE, "Response CSeq method was incorrect.");

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseMSCOkResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"SIP/2.0 200 OK{m_CRLF}From: Blue Face<sip:3000@127.0.0.1>;tag=as5fd53de7{m_CRLF}To: sip:xxx@127.0.0.1;tag=MTHf2-ol1Yn0{m_CRLF}Call-ID: 3e7df9d805ac596f3f091510164115e2@212.159.110.30:5061{m_CRLF}CSeq: 102 INVITE{m_CRLF}Via: SIP/2.0/UDP 213.168.225.133:5060;branch=z9hG4bKG+WGOVwLyT6vOW9s{m_CRLF}Via: SIP/2.0/UDP 213.168.225.133:5061;branch=z9hG4bK09db9c73{m_CRLF}Contact: +3535xxx<sip:xxx@127.0.0.1:5061>{m_CRLF}User-Agent: MSC/VC510  Build-Date Nov  7 2005{m_CRLF}Allow: INVITE,BYE,CANCEL,OPTIONS,PRACK,NOTIFY,UPDATE,REFER{m_CRLF}Supported: timer,replaces{m_CRLF}Record-Route: <sip:213.168.225.133:5060;lr>,<sip:213.168.225.133:5061;lr>{m_CRLF}Content-Type: application/sdp{m_CRLF}Content-Length: 182{m_CRLF}{m_CRLF}v=0{m_CRLF}o=xxxxxxxxx 75160 1 IN IP4 127.127.127.30{m_CRLF}s=-{m_CRLF}c=IN IP4 127.127.127.30{m_CRLF}t=0 0{m_CRLF}m=audio 8002 RTP/AVP 0 101{m_CRLF}a=rtpmap:0 PCMU/8000{m_CRLF}a=rtpmap:101 telephone-event/8000{m_CRLF}a=ptime:20";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            logger.LogDebug("To: {ToHeader}", okResp.Header.To.ToString());

            Assert.True(SIPResponseStatusCodesEnum.Ok == okResp.Status, "Response should have been ok.");
            Assert.True("127.0.0.1" == okResp.Header.To.ToURI.Host, "To URI host was not parsed correctly.");

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseMultipleContactsResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"SIP/2.0 200 OK{m_CRLF}Via: SIP/2.0/UDP 192.168.1.32:64226;branch=z9hG4bK-d87543-ac7a6a75bc519655-1--d87543-;rport=64226;received=89.100.104.191{m_CRLF}To: \"253989\"<sip:253989@fwd.pulver.com>;tag=cb2000b247d89723001a836145f3b053.5b6c{m_CRLF}From: \"253989\"<sip:253989@fwd.pulver.com>;tag=9812dd2f{m_CRLF}Call-ID: ODllYWY1NDJiNGMwYmQ1MjVmZmViMmEyMDViMGM0Y2Y.{m_CRLF}CSeq: 2 REGISTER{m_CRLF}Date: Fri, 17 Nov 2006 17:15:35 GMT{m_CRLF}Contact: <sip:303@sip.blueface.ie>;q=0.1;expires=3298, \"Joe Bloggs\"<sip:253989@89.100.104.191:64226;rinstance=5720c5fed8cbcd34>;q=0.1;expires=3600{m_CRLF}Content-Length: 0{m_CRLF}{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            logger.LogDebug("To: {ToHeader}", okResp.Header.To.ToString());

            Assert.True(SIPResponseStatusCodesEnum.Ok == okResp.Status, "Response should have been ok.");
            Assert.True(okResp.Header.Contact.Count == 2, "Response should have had two contacts.");
            Assert.True(okResp.Header.Contact[0].ContactURI.ToString() == "sip:303@sip.blueface.ie", "The contact URI for the first contact header was incorrect.");
            Assert.True(okResp.Header.Contact[0].Expires == 3298, "The expires value for the first contact header was incorrect.");
            Assert.True(okResp.Header.Contact[0].Q == "0.1", "The q value for the first contact header was incorrect.");
            Assert.True(okResp.Header.Contact[1].ContactName == "Joe Bloggs", "The contact name for the first contact header was incorrect.");
            Assert.True(okResp.Header.Contact[1].ContactURI.ToString() == "sip:253989@89.100.104.191:64226;rinstance=5720c5fed8cbcd34", "The contact URI for the first contact header was incorrect.");
            Assert.True(okResp.Header.Contact[1].Expires == 3600, "The expires value for the second contact header was incorrect.");
            Assert.True(okResp.Header.Contact[1].Q == "0.1", "The q value for the second contact header was incorrect.");
            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseMultiLineRecordRouteResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"SIP/2.0 200 OK{m_CRLF}Via: SIP/2.0/UDP 10.0.0.100:5060;rport=61540;branch=z9hG4bK40661a8b4a2d4973ae75fa52f1940383{m_CRLF}From: <sip:xxxxx0@proxy.localphone.com>;tag=1014391101{m_CRLF}To: <sip:0015619092899@proxy.localphone.com>;tag=gj-2k5-490f768a-00005cf1-00002e1aR2f0f2383.b{m_CRLF}Call-ID: 1960514b216a465fb900e2966d30e9bb{m_CRLF}CSeq: 2 INVITE{m_CRLF}Record-Route: <sip:77.75.25.44:5060;lr=on>{m_CRLF}Record-Route: <sip:77.75.25.45:5060;lr=on;ftag=1014391101>{m_CRLF}Accept: application/sdp, application/isup, application/dtmf, application/dtmf-relay,  multipart/mixed{m_CRLF}Contact: <sip:15619092899@64.152.60.78:5060>{m_CRLF}Allow: INVITE,ACK,CANCEL,BYE,REGISTER,REFER,INFO,SUBSCRIBE,NOTIFY,PRACK,UPDATE,OPTIONS{m_CRLF}Supported: timer{m_CRLF}Session-Expires: 600;refresher=uas{m_CRLF}Content-Length:  232{m_CRLF}Content-Disposition: session; handling=required{m_CRLF}Content-Type: application/sdp{m_CRLF}{m_CRLF}v=0{m_CRLF}o=Sonus_UAC 4125 3983 IN IP4 64.152.60.78{m_CRLF}s=SIP Media Capabilities{m_CRLF}c=IN IP4 64.152.60.164{m_CRLF}t=0 0{m_CRLF}m=audio 19144 RTP/AVP 0 101{m_CRLF}a=rtpmap:0 PCMU/8000{m_CRLF}a=rtpmap:101 telephone-event/8000{m_CRLF}a=fmtp:101 0-15{m_CRLF}a=sendrecv{m_CRLF}a=ptime:20{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            logger.LogDebug("{ToResp}", okResp.ToString());

            Assert.True(okResp.Header.RecordRoutes.Length == 2, "The wrong number of Record-Route headers were present in the parsed response.");
            SIPRoute topRoute = okResp.Header.RecordRoutes.PopRoute();
            Assert.True(topRoute.Host == "77.75.25.44:5060", "The top Record-Route host was incorrect.");
            Assert.True(topRoute.URI.Parameters.Get("lr") == "on", "The top Record-Route lr parameter was incorrect.");
            SIPRoute nextRoute = okResp.Header.RecordRoutes.PopRoute();
            Assert.True(nextRoute.Host == "77.75.25.45:5060", "The second Record-Route host was incorrect.");
            Assert.True(nextRoute.URI.Parameters.Get("lr") == "on", "The second Record-Route lr parameter was incorrect.");
            Assert.True(nextRoute.URI.Parameters.Get("ftag") == "1014391101", "The second Record-Route ftag parameter was incorrect.");

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void ParseMultiLineViaResponse()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"SIP/2.0 200 OK{m_CRLF}Via: SIP/2.0/UDP 194.213.29.100:5060;branch=z9hG4bK5feb18267ce40fb05969b4ba843681dbfc9ffcff, SIP/2.0/UDP 127.0.0.1:5061;branch=z9hG4bK52b6a8b7{m_CRLF}Record-Route: <sip:194.213.29.100:5060;lr>{m_CRLF}From: Unknown <sip:Unknown@127.0.0.1:5061>;tag=as58cbdbd1{m_CRLF}To: <sip:designersink01@10.10.49.155:5060>;tag=1144090013{m_CRLF}Call-ID: 40741a72794b85ed197e1e020bf42bb9@127.0.0.1{m_CRLF}CSeq: 102 INVITE{m_CRLF}Contact: <sip:xxxxxxx1@10.10.49.155:5060>{m_CRLF}Server: Patton SN4634 3BIS 00A0BA04469B R5.3 2009-01-15 H323 SIP BRI M5T SIP Stack/4.0.28.28{m_CRLF}Supported: replaces{m_CRLF}Content-Type: application/sdp{m_CRLF}Content-Length: 298{m_CRLF}{m_CRLF}v=0{m_CRLF}o=MxSIP 0 56 IN IP4 10.10.10.155{m_CRLF}s=SIP Call{m_CRLF}c=IN IP4 10.10.10.155{m_CRLF}t=0 0{m_CRLF}m=audio 4974 RTP/AVP 0 18 8 101{m_CRLF}a=rtpmap:0 PCMU/8000{m_CRLF}a=rtpmap:18 G729/8000{m_CRLF}a=rtpmap:8 PCMA/8000{m_CRLF}a=rtpmap:101 telephone-event/8000{m_CRLF}a=fmtp:18 annexb=no{m_CRLF}a=fmtp:101 0-16{m_CRLF}a=sendrecv{m_CRLF}m=video 0 RTP/AVP 31 34 103 99";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            Assert.True(okResp.Header.Vias.Length == 2, "The wrong number of Record-Route headers were present in the parsed response.");
            Assert.True(okResp.Header.Vias.TopViaHeader.ContactAddress == "194.213.29.100:5060", "The top via contact address was not correctly parsed.");

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that a SIP response with a binary payload gets round-tripped correctly.
        /// </summary>
        [Fact]
        public void BinarySerialisationRoundTripTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPURI uri = new SIPURI("dummy", "dummy", null, SIPSchemesEnum.sip, SIPProtocolsEnum.udp);
            SIPRequest req = SIPRequest.GetRequest(SIPMethodsEnum.MESSAGE, uri);

            SIPResponse resp = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);
            resp.Header.ContentType = "application/octet-stream";
            resp.BodyBuffer = new byte[100];
            Crypto.GetRandomBytes(resp.BodyBuffer);

            string bodyHash = null;
            using (var sha256 = new SHA256Managed())
            {
                bodyHash = sha256.ComputeHash(resp.BodyBuffer).HexStr();
            }

            logger.LogDebug("{Resp}", resp.ToString());
            logger.LogDebug("Body sha256: {bodyHash}.", bodyHash);

            SIPMessageBuffer msgBuffer = SIPMessageBuffer.ParseSIPMessage(resp.GetBytes(), SIPEndPoint.Empty, SIPEndPoint.Empty);
            SIPResponse rndTripResp = SIPResponse.ParseSIPResponse(msgBuffer, Encoding.UTF8, Encoding.ASCII);

            string rndTripBodyHash = null;
            using (var sha256 = new SHA256Managed())
            {
                rndTripBodyHash = sha256.ComputeHash(rndTripResp.BodyBuffer).HexStr();
            }

            logger.LogDebug("{RndTripResp}", rndTripResp.ToString());
            logger.LogDebug("Round Trip Body sha256: {rndTripBodyHash}.", rndTripBodyHash);

            Assert.Equal(bodyHash, rndTripBodyHash);
        }

        /// <summary>
        /// Tests that a response is correctly generated for a request with a Cseq of 0.
        /// </summary>
        [Fact]
        public void ZeroCseqGetResponseUnitTest()
        {
            SIPURI uri = new SIPURI("dummy", "dummy", null, SIPSchemesEnum.sip, SIPProtocolsEnum.udp);
            SIPRequest req = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, uri);
            req.Header.CSeq = 0;

            logger.LogDebug("{Req}", req.ToString());

            var resp = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);

            logger.LogDebug("{Resp}", resp.ToString());

            Assert.Equal(0, resp.Header.CSeq);
            Assert.Contains("CSeq: 0 OPTIONS", resp.ToString());
        }

        /// <summary>
        /// A request with no header, as new SIPRequest(method, uri) makes, gets a response built from
        /// the fallback values rather than a NullReferenceException (issue #2076). Without the end points
        /// a received request has, the From and To fall back to the request URI and there is no Via.
        /// </summary>
        [Fact]
        public void GetResponseForRequestWithoutHeaderTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var req = new SIPRequest(SIPMethodsEnum.OPTIONS, SIPURI.ParseSIPURI("sip:bob@127.0.0.1:5060"));
            Assert.Null(req.Header);

            var resp = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);

            logger.LogDebug("{Resp}", resp.ToString());

            Assert.Equal("sip:bob@127.0.0.1:5060", resp.Header.From.FromURI.ToString());
            Assert.Equal("sip:bob@127.0.0.1:5060", resp.Header.To.ToURI.ToString());
            Assert.False(string.IsNullOrWhiteSpace(resp.Header.CallId));
            Assert.Equal(1, resp.Header.CSeq);
            Assert.Equal(SIPMethodsEnum.OPTIONS, resp.Header.CSeqMethod);
            Assert.Equal(0, resp.Header.Vias.Length);
            Assert.Contains("CSeq: 1 OPTIONS", resp.ToString());
        }

        /// <summary>
        /// A received request that has lost its header gets a response whose From and To are the local
        /// end point the request arrived on and whose Via is the end point it came from (issue #2076).
        /// </summary>
        [Fact]
        public void GetResponseForReceivedRequestWithoutHeaderTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                $"OPTIONS sip:bob@127.0.0.1:5060 SIP/2.0{m_CRLF}Via: SIP/2.0/UDP 127.0.0.1:5070;branch=z9hG4bK1234{m_CRLF}From: <sip:alice@127.0.0.1:5070>;tag=1234{m_CRLF}To: <sip:bob@127.0.0.1:5060>{m_CRLF}Call-ID: 1234@127.0.0.1{m_CRLF}CSeq: 7 OPTIONS{m_CRLF}Content-Length: 0{m_CRLF}{m_CRLF}";

            var localEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, System.Net.IPAddress.Loopback, 5060);
            var remoteEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, System.Net.IPAddress.Loopback, 5070);
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), localEndPoint, remoteEndPoint);
            SIPRequest req = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            // Control: the request as it was received.
            var controlResp = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);
            Assert.Equal("1234@127.0.0.1", controlResp.Header.CallId);
            Assert.Equal(7, controlResp.Header.CSeq);

            req.Header = null;

            var resp = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);

            logger.LogDebug("{Resp}", resp.ToString());

            Assert.Equal("127.0.0.1:5060", resp.Header.From.FromURI.Host);
            Assert.Equal("127.0.0.1:5060", resp.Header.To.ToURI.Host);
            Assert.False(string.IsNullOrWhiteSpace(resp.Header.CallId));
            Assert.NotEqual("1234@127.0.0.1", resp.Header.CallId);
            Assert.Equal(1, resp.Header.CSeq);
            Assert.Equal(SIPMethodsEnum.OPTIONS, resp.Header.CSeqMethod);
            Assert.Equal(1, resp.Header.Vias.Length);
            Assert.Equal("127.0.0.1", resp.Header.Vias.TopViaHeader.Host);
            Assert.Equal(5070, resp.Header.Vias.TopViaHeader.Port);
        }

        /// <summary>
        /// A null request is rejected with an ArgumentNullException (issue #2076).
        /// </summary>
        [Fact]
        public void GetResponseForNullRequestTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var excp = Assert.Throws<ArgumentNullException>(() => SIPResponse.GetResponse(null, SIPResponseStatusCodesEnum.Ok, null));

            Assert.Equal("sipRequest", excp.ParamName);
        }

        [Fact]
        public void SipResponseCopy()
        {
            SIPURI uri = new SIPURI("dummy", "dummy", null, SIPSchemesEnum.sip, SIPProtocolsEnum.udp);
            SIPRequest req = SIPRequest.GetRequest(SIPMethodsEnum.INVITE, uri);

            var resp = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.Ok, null);

            resp.Body = "test";

            var copy = resp.Copy();

            Assert.Equal(resp.SIPVersion, copy.SIPVersion);
            Assert.Equal(resp.Status, copy.Status);
            Assert.Equal(resp.StatusCode, copy.StatusCode);
            Assert.Equal(resp.ReasonPhrase, copy.ReasonPhrase);
            // SIP parameters within a single header line are unordered (RFC 3261 §7.3.1):
            // "param1=v1;param2=v2" and "param2=v2;param1=v1" are semantically equivalent.
            // Compare header lines as multi-sets of parameters rather than as raw strings.
            AssertHeadersEquivalent(resp.Header?.ToString(), copy.Header?.ToString());
            Assert.Equal(resp.SIPEncoding, copy.SIPEncoding);
            Assert.Equal(resp.SIPBodyEncoding, copy.SIPBodyEncoding);
            Assert.Equal(resp.BodyBuffer, copy.BodyBuffer);
            Assert.Equal(resp.Created, copy.Created);
            Assert.Equal(resp.LocalSIPEndPoint, copy.LocalSIPEndPoint);
            Assert.Equal(resp.RemoteSIPEndPoint, copy.RemoteSIPEndPoint);
            Assert.Equal(resp.SendFromHintChannelID, copy.SendFromHintChannelID);
            Assert.Equal(resp.SendFromHintConnectionID, copy.SendFromHintConnectionID);
        }

        /// <summary>
        /// Compares two serialised SIP header blocks for semantic equivalence: the same
        /// set of header lines, each with the same set of parameters (parameter order is
        /// not significant per RFC 3261 §7.3.1). Use this in copy/round-trip tests where
        /// strict string equality would be over-specified.
        /// </summary>
        private static void AssertHeadersEquivalent(string expected, string actual)
        {
            if (expected == null || actual == null)
            {
                Assert.Equal(expected, actual);
                return;
            }

            string[] expectedLines = expected.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            string[] actualLines = actual.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            Assert.Equal(expectedLines.Length, actualLines.Length);

            for (int i = 0; i < expectedLines.Length; i++)
            {
                string e = expectedLines[i];
                string a = actualLines[i];

                if (e == a)
                {
                    continue;
                }

                // Lines differ. The only acceptable difference is the parameter order
                // after the first ';'. Split on the first ';' into <prefix>;<params>.
                int eSemi = e.IndexOf(';');
                int aSemi = a.IndexOf(';');
                Assert.True(eSemi >= 0 && aSemi >= 0,
                    $"Header line {i} differs and has no parameters; expected={e} actual={a}");
                Assert.Equal(e.Substring(0, eSemi), a.Substring(0, aSemi));

                var eParams = new HashSet<string>(e.Substring(eSemi + 1).Split(';'));
                var aParams = new HashSet<string>(a.Substring(aSemi + 1).Split(';'));
                Assert.True(eParams.SetEquals(aParams),
                    $"Header line {i} parameter sets differ; expected=[{string.Join(";", eParams)}] actual=[{string.Join(";", aParams)}]");
            }
        }


        /// <summary>
        /// Tests that a SIP response with Chinese characters can be successfully parsed. See #848.
        /// </summary>
        [Fact]
        public void ChineseCharactersParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipResponse =
                $"SIP/2.0 200 Ok{m_CRLF}Via: SIP/2.0/UDP 172.17.3.2:5060; branch=z9hG4bKd9a520e54fca43438806fbdaf46e2532; rport=5060; received=172.17.3.2{m_CRLF}To: \"被叫方名字\" <sip:5030003202@172.17.2.2;CallScope=2;CallPriority=1;tag=ENVNTODUZJ>{m_CRLF}From: \"呼叫方名字\" <sip:57660000@172.17.2.2;tag=FLYTRWSZOS>{m_CRLF}Call-ID: f99d53b50a254d9194381082b21af2cc{m_CRLF}CSeq: 1 INVITE{m_CRLF}Contact: sip: 172.17.2.2:5060{m_CRLF}User-Agent: SCT_DSS V1.0{m_CRLF}Server: sipsorcery_v6.0.6.5{m_CRLF}Supported: replaces, norefersub, 100rel{m_CRLF}Content-Type: application/sdp{m_CRLF}Content-Length: 250{m_CRLF}{m_CRLF}v=0{m_CRLF}o=-1307081803 2 IN IP4 172.17.2.10{m_CRLF}s=Asterisk{m_CRLF}c=IN IP4 172.17.2.10{m_CRLF}t=0 0{m_CRLF}m=audio 19722 RTP/AVP 0 8 101{m_CRLF}a=rtpmap:0 PCMU/8000{m_CRLF}a=rtpmap:8 PCMA/8000{m_CRLF}a=rtpmap:101 telephone-event/8000{m_CRLF}a=fmtp:101 0-16{m_CRLF}a=ptime:20{m_CRLF}a=maxptime:150{m_CRLF}a=sendrecv{m_CRLF}";

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipResponse), null, null);
            SIPResponse okResp = SIPResponse.ParseSIPResponse(sipMessageBuffer);

            logger.LogDebug("{OkResp}", okResp.ToString());

            Assert.Equal("呼叫方名字", okResp.Header.From.FromName);
            Assert.Equal("被叫方名字", okResp.Header.To.ToName);
            Assert.StartsWith("v=", okResp.Body);
        }
    }

#pragma warning restore SYSLIB0021
}
