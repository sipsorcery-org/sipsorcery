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

using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPParametersUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPParametersUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void RouteParamExtractTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string routeParam = ";lr;server=hippo";
            SIPParameters serverParam = new SIPParameters(routeParam, ';');
            string serverParamValue = serverParam.Get("server");

            logger.LogDebug("Parameter string={ParameterString}.", serverParam.ToString());
            logger.LogDebug("The server parameter is={serverParamValue}.", serverParamValue);

            Assert.True(serverParamValue == "hippo", "The server parameter was not correctly extracted.");
        }

        [Fact]
        public void QuotedStringParamExtractTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string methodsParam = ";methods=\"INVITE, MESSAGE, INFO, SUBSCRIBE, OPTIONS, BYE, CANCEL, NOTIFY, ACK, REFER\"";
            SIPParameters serverParam = new SIPParameters(methodsParam, ';');
            string methodsParamValue = serverParam.Get("methods");

            logger.LogDebug("Parameter string={ParameterString}.", serverParam.ToString());
            logger.LogDebug("The methods parameter is={methodsParamValue}.", methodsParamValue);

            Assert.True(methodsParamValue == "\"INVITE, MESSAGE, INFO, SUBSCRIBE, OPTIONS, BYE, CANCEL, NOTIFY, ACK, REFER\"", "The method parameter was not correctly extracted.");
        }

        [Fact]
        public void UserFieldWithNamesExtractTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string userField = "\"Joe Bloggs\" <sip:joe@bloggs.com>;allow=\"options, invite, cancel\"";
            string[] keyValuePairs = SIPParameters.GetKeyValuePairsFromQuoted(userField, ',');

            logger.LogDebug("KeyValuePair count={KeyValuePairCount}.", keyValuePairs.Length);
            logger.LogDebug("First KetValuePair={FirstKeyValuePair}.", keyValuePairs[0]);

            Assert.True(keyValuePairs.Length == 1, "An incorrect number of key value pairs was extracted");
        }

        [Fact]
        public void MultipleUserFieldWithNamesExtractTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string userField = "\"Joe Bloggs\" <sip:joe@bloggs.com>;allow=\"options, invite, cancel\" , \"Jane Doe\" <sip:jabe@doe.com>";
            string[] keyValuePairs = SIPParameters.GetKeyValuePairsFromQuoted(userField, ',');

            logger.LogDebug("KeyValuePair count={KeyValuePairCount}.", keyValuePairs.Length);
            logger.LogDebug("First KetValuePair={FirstKeyValuePair}.", keyValuePairs[0]);
            logger.LogDebug("Second KetValuePair={SecondKeyValuePair}.", keyValuePairs[1]);

            Assert.True(keyValuePairs.Length == 2, "An incorrect number of key value pairs was extracted");
        }

        [Fact]
        public void MultipleUserFieldWithNamesExtraWhitespaceExtractTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string userField = "  \"Joe Bloggs\"   <sip:joe@bloggs.com>;allow=\"options, invite, cancel\" \t,   \"Jane Doe\" <sip:jabe@doe.com>";
            string[] keyValuePairs = SIPParameters.GetKeyValuePairsFromQuoted(userField, ',');

            logger.LogDebug("KeyValuePair count={KeyValuePairCount}.", keyValuePairs.Length);
            logger.LogDebug("First KetValuePair={FirstKeyValuePair}.", keyValuePairs[0]);
            logger.LogDebug("Second KetValuePair={SecondKeyValuePair}.", keyValuePairs[1]);

            Assert.True(keyValuePairs.Length == 2, "An incorrect number of key value pairs was extracted");
        }

        /// <summary>
        /// A name-addr list is split only at commas outside quoted strings and angle brackets (issue #2046).
        /// </summary>
        [Theory]
        [InlineData("<sip:Ch666,S2,N1@192.168.1.107:5060;transport=UDP>",
            new[] { "<sip:Ch666,S2,N1@192.168.1.107:5060;transport=UDP>" })]
        [InlineData("<sip:a,b@x>,<sip:c@y>", new[] { "<sip:a,b@x>", "<sip:c@y>" })]
        [InlineData("\"Bloggs, Joe\" <sip:a,b@x>;methods=\"INVITE, BYE\" , sip:c@y",
            new[] { "\"Bloggs, Joe\" <sip:a,b@x>;methods=\"INVITE, BYE\" ", " sip:c@y" })]
        [InlineData("\"<0123>, x\" <sip:0123@x>, <sip:d@y>", new[] { "\"<0123>, x\" <sip:0123@x>", " <sip:d@y>" })]
        [InlineData("\"a \\\", b\" <sip:a@x>, <sip:b@y>", new[] { "\"a \\\", b\" <sip:a@x>", " <sip:b@y>" })]
        [InlineData("\"a\\\\\" <sip:a@x>, <sip:b@y>", new[] { "\"a\\\\\" <sip:a@x>", " <sip:b@y>" })]
        [InlineData("<sip:u@x>;+sip.instance=\"<urn:uuid:1,2>\", <sip:v@y>", new[] { "<sip:u@x>;+sip.instance=\"<urn:uuid:1,2>\"", " <sip:v@y>" })]
        [InlineData(",<sip:a@x>,,<sip:b@y>,", new[] { "<sip:a@x>", "<sip:b@y>" })]
        [InlineData("sip:a@x", new[] { "sip:a@x" })]
        public void GetNameAddrListTest(string headerValue, string[] expected)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Assert.Equal(expected, SIPParameters.GetNameAddrList(headerValue));
        }

        [Fact]
        public void GetNameAddrListEmptyTest()
        {
            Assert.Null(SIPParameters.GetNameAddrList(null));
            Assert.Null(SIPParameters.GetNameAddrList(" "));
        }

        [Fact]
        public void GetHashCodeDiffOrderEqualityUnittest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string testParamStr1 = ";lr;server=hippo;ftag=12345";
            SIPParameters testParam1 = new SIPParameters(testParamStr1, ';');

            string testParamStr2 = ";lr;server=hippo;ftag=12345";
            SIPParameters testParam2 = new SIPParameters(testParamStr2, ';');

            Assert.Equal(testParam1, testParam2);
        }

        [Fact]
        public void GetHashCodeDiffOrderEqualityReorderedUnittest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string testParamStr1 = ";lr;server=hippo;ftag=12345";
            SIPParameters testParam1 = new SIPParameters(testParamStr1, ';');

            string testParamStr2 = "ftag=12345;lr;server=hippo;";
            SIPParameters testParam2 = new SIPParameters(testParamStr2, ';');

            Assert.Equal(testParam1, testParam2);
        }

        [Fact]
        public void CheckEqualWithDiffCaseEqualityUnittest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string testParamStr1 = ";LR;Server=hippo;FTag=12345";
            SIPParameters testParam1 = new SIPParameters(testParamStr1, ';');
            logger.LogDebug("Parameter 1={Parameter1}.", testParam1.ToString());

            string testParamStr2 = "ftag=12345;lr;server=hippo;";
            SIPParameters testParam2 = new SIPParameters(testParamStr2, ';');
            logger.LogDebug("Parameter 2={Parameter2}.", testParam2.ToString());

            Assert.Equal(testParam1, testParam2);
        }

        [Fact]
        public void GetHashCodeDiffValueCaseEqualityUnittest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string testParamStr1 = ";LR;Server=hippo;FTag=12345";
            SIPParameters testParam1 = new SIPParameters(testParamStr1, ';');
            logger.LogDebug("Parameter 1={Parameter1}.", testParam1.ToString());

            string testParamStr2 = "ftag=12345;lr;server=HiPPo;";
            SIPParameters testParam2 = new SIPParameters(testParamStr2, ';');
            logger.LogDebug("Parameter 2={Parameter2}.", testParam2.ToString());

            Assert.True(testParam1.GetHashCode() != testParam2.GetHashCode(), "The parameters had different hashcode values.");
        }

        [Fact]
        public void EmptyValueParametersUnittest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string testParamStr1 = ";emptykey;Server=hippo;FTag=12345";
            SIPParameters testParam1 = new SIPParameters(testParamStr1, ';');
            logger.LogDebug("Parameter 1={Parameter1}.", testParam1.ToString());

            Assert.True(testParam1.Has("emptykey"), "The empty parameter \"emptykey\" was not correctly extracted from the parameter string.");
            Assert.True(testParam1.ToString().Contains("emptykey"), "The emptykey name was not in the output parameter string.");
        }

        /// <summary>
        /// Guards the span based Initialise rewrite. A quoted parameter value that contains the
        /// parameter delimiter must not be split at the embedded delimiter.
        /// </summary>
        [Fact]
        public void QuotedValueWithEmbeddedDelimiterTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string paramStr = ";text=\"a;b;c\";lr";
            SIPParameters parameters = new SIPParameters(paramStr, ';');

            logger.LogDebug("Parameter string={ParameterString}.", parameters.ToString());

            Assert.Equal("\"a;b;c\"", parameters.Get("text"));
            Assert.True(parameters.Has("lr"), "The lr flag parameter was not extracted.");
            Assert.Equal(2, parameters.GetKeys().Length);
        }

        /// <summary>
        /// A quoted parameter value that contains the name/value separator ('=') must keep the
        /// embedded '=' as part of the value rather than splitting on it.
        /// </summary>
        [Fact]
        public void QuotedValueWithEmbeddedSeparatorTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string paramStr = ";data=\"key=value\";lr";
            SIPParameters parameters = new SIPParameters(paramStr, ';');

            logger.LogDebug("Parameter string={ParameterString}.", parameters.ToString());

            Assert.Equal("\"key=value\"", parameters.Get("data"));
            Assert.True(parameters.Has("lr"), "The lr flag parameter was not extracted.");
        }

        /// <summary>
        /// A parameter string with a single key and no delimiter must parse to a single flag parameter.
        /// Exercises the no-delimiter early-out branch in the Initialise rewrite.
        /// </summary>
        [Fact]
        public void SingleFlagParameterNoDelimiterTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPParameters parameters = new SIPParameters("lr", ';');

            Assert.True(parameters.Has("lr"), "The lr flag parameter was not extracted.");
            Assert.Null(parameters.Get("lr"));
            Assert.Single(parameters.GetKeys());
        }

        /// <summary>
        /// Empty and whitespace only parameter strings must produce an empty parameter collection
        /// and a null ToString output.
        /// </summary>
        [Fact]
        public void EmptyAndWhitespaceParametersTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // GetKeys() returns null (not an empty array) when no parameters are present.
            SIPParameters empty = new SIPParameters("", ';');
            Assert.Null(empty.GetKeys());
            Assert.Null(empty.ToString());

            SIPParameters whitespace = new SIPParameters("   ", ';');
            Assert.Null(whitespace.GetKeys());
            Assert.Null(whitespace.ToString());
        }

        /// <summary>
        /// Round-trip: a parameter set serialised via ToString() must re-parse into an equivalent
        /// collection (covers the StringBuilder based ToString rewrite).
        /// </summary>
        [Fact]
        public void ParameterRoundTripTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string paramStr = ";lr;server=hippo;ftag=12345";
            SIPParameters original = new SIPParameters(paramStr, ';');

            string serialised = original.ToString();
            logger.LogDebug("Serialised parameters={Serialised}.", serialised);

            SIPParameters reparsed = new SIPParameters(serialised, ';');

            Assert.Equal(original.GetKeys().Length, reparsed.GetKeys().Length);
            Assert.True(reparsed.Has("lr"), "The lr flag parameter did not survive the round-trip.");
            Assert.Equal("hippo", reparsed.Get("server"));
            Assert.Equal("12345", reparsed.Get("ftag"));
        }

        /// <summary>
        /// A parameter set that never had a parameter behaves as one whose parameters were all removed.
        /// </summary>
        [Fact]
        public void EmptyParametersTest()
        {
            SIPParameters never = new SIPParameters(null, ';');
            SIPParameters removed = new SIPParameters(";lr", ';');
            removed.Remove("LR");

            foreach (SIPParameters empty in new[] { never, removed, never.CopyOf() })
            {
                Assert.Equal(0, empty.Count);
                Assert.False(empty.Has("lr"));
                Assert.Null(empty.Get("lr"));
                Assert.Null(empty.GetKeys());
                Assert.Null(empty.ToString());
                Assert.True(empty == never);
                Assert.False(empty == new SIPParameters(";lr", ';'));
                empty.Remove("lr");
                empty.RemoveAll();
            }

            never.Set("a", "1");
            never.Set("A", "2");
            Assert.Equal("2", never.Get("a"));
            Assert.Equal(1, never.Count);
        }

        /// <summary>
        /// The first parameters can be set from several threads at once.
        /// </summary>
        [Fact]
        public void SetParametersConcurrentlyTest()
        {
            for (int round = 0; round < 200; round++)
            {
                SIPParameters parameters = new SIPParameters(null, ';');
                System.Threading.Tasks.Parallel.For(0, 8, i => parameters.Set("p" + i, "v"));
                Assert.Equal(8, parameters.Count);
            }
        }

        /// <summary>
        /// The parameters stay in the order they came in, also in a copy: the digest of an authenticated request is made
        /// from its URI and has to match the one sent, which is a copy. A copy can be changed on its own.
        /// </summary>
        [Fact]
        public void OrderIsKeptTest()
        {
            string text = string.Concat(System.Linq.Enumerable.Range(0, 20).Select(i => $";{(char)('t' - i)}{i}=v{i}"));
            SIPParameters parameters = new SIPParameters(text, ';');
            Assert.Equal(text, parameters.ToString());

            SIPParameters copy = parameters.CopyOf();
            Assert.Equal(text, copy.ToString());

            copy.Set("T0", "changed");
            copy.Set("last", null);
            Assert.Equal(text.Replace("=v0", "=changed") + ";last", copy.ToString());
            Assert.Equal(text, parameters.ToString());

            SIPURI uri = SIPURI.ParseSIPURI("sip:100@host;user=phone;transport=tcp");
            Assert.Equal("sip:100@host;user=phone;transport=tcp", uri.CopyOf().ToString());
        }

        /// <summary>
        /// Two sets with many parameters are equal whatever their order, and differ in a single value.
        /// </summary>
        [Fact]
        public void ManyParametersEqualityTest()
        {
            string Parameters(System.Collections.Generic.IEnumerable<int> order, int changed = -1) =>
                string.Concat(order.Select(i => $";P{i}={(i == changed ? "other" : "v" + i)}"));

            var forward = new SIPParameters(Parameters(Enumerable.Range(0, 100)), ';');
            var backward = new SIPParameters(Parameters(Enumerable.Range(0, 100).Reverse()).ToLowerInvariant(), ';');
            var changed = new SIPParameters(Parameters(Enumerable.Range(0, 100), changed: 50), ';');

            Assert.Equal(100, forward.Count);
            Assert.True(forward == backward);
            Assert.False(forward == changed);

            // The first value of a repeated name is kept, also once there are enough names to go in a set.
            var repeated = new SIPParameters(Parameters(Enumerable.Range(0, 100)) + Parameters(Enumerable.Range(0, 100), changed: 7), ';');
            Assert.Equal(forward.ToString(), repeated.ToString());
        }

#if NET
        /// <summary>
        /// A request near the largest datagram, whose Via holds thousands of parameters, is parsed in time and memory in
        /// proportion to its length.
        /// </summary>
        [Fact]
        public void ManyParametersParseInProportionTest()
        {
            var via = new System.Text.StringBuilder("SIP/2.0/UDP 127.0.0.1:5060;branch=z9hG4bK1");
            for (int i = 0; via.Length < SIPConstants.SIP_MAXIMUM_RECEIVE_LENGTH - 1000; i++)
            {
                via.Append(";p").Append(i);
            }

            string request =
                "INVITE sip:dummy@127.0.0.1:12014 SIP/2.0\r\n" +
                $"Via: {via}\r\n" +
                "To: <sip:dummy@127.0.0.1:12014>\r\n" +
                "From: <sip:unittest@sipsorcery.com>;tag=2062917371\r\n" +
                "Call-ID: 8ae45c15425040179a4285d774ccbaf6\r\n" +
                "CSeq: 1 INVITE\r\n" +
                "Max-Forwards: 70\r\n" +
                "Content-Length: 0\r\n\r\n";
            var endPoint = new SIPEndPoint(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 5060));

            SIPRequest Parse() => SIPRequest.ParseSIPRequest(SIPMessageBuffer.ParseSIPMessage(request, endPoint, endPoint));

            Parse();
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            SIPRequest parsed = Parse();
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.True(parsed.Header.Vias.TopViaHeader.ViaParameters.Count > 10_000);
            Assert.True(parsed.Header.Vias.TopViaHeader.ViaParameters.Has("p10000"));
            // Strings of the parameters, the array that holds them and the set of their names: tens of bytes for each
            // byte of the request, where copying the array for each parameter took tens of thousands.
            Assert.True(allocated < 64L * request.Length, $"{allocated} bytes allocated to parse {request.Length}.");
        }
#endif
    }
}
