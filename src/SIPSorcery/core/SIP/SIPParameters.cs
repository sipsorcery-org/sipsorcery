//-----------------------------------------------------------------------------
// Filename: SIPParameters.cs
//
// Description: SIP parameters as used in Contact, To, From and Via SIP headers.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 06 May 2006	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using Polyfills;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP
{
    /// <summary>
    /// Represents a series of name value pairs that are optionally included in SIP URIs and also as an additional
    /// optional setting on some SIP Headers (Contact, To, From, Via).
    /// This class also treats the header value of a SIP URI as a special case of a SIP parameter. The difference between
    /// a parameter and a SIP URI header is the start and delimiter characters used.
    /// </summary>
    /// <code>
    /// <![CDATA[
    /// SIP URI with parameters:
    /// sip:1234@sip.com;key1=value1;key2=value2
    /// 
    /// SIP URI with headers:
    /// sip:1234@sip.com?key1=value1&key2=value2
    /// 
    /// SIP URI with parameters and headers (parameters always come first):
    /// sip:1234@sip.com;key1=value1;key2=value2?key1=value1&key2=value2
    /// ]]>
    /// </code>
    [DataContract]
    public class SIPParameters
    {
        private const char TAG_NAME_VALUE_SEPERATOR = '=';
        private const char QUOTE = '"';
        private const char BACK_SLASH = '\\';
        private const char DEFAULT_PARAMETER_DELIMITER = ';';

        private static readonly ILogger logger = LogFactory.CreateLogger<SIPParameters>();

        [DataMember]
        public char TagDelimiter = DEFAULT_PARAMETER_DELIMITER;

        // The parameters in the order they were added, null if there are none. A change replaces the array, so threads
        // can read while another one makes it and copies can share it. A SIP message holds dozens of these objects and
        // most have no parameter or one, which takes less to go through than a dictionary takes to look up.
        private KeyValuePair<string, string>[] m_parameters;

        private KeyValuePair<string, string>[] Parameters => Volatile.Read(ref m_parameters) ?? Array.Empty<KeyValuePair<string, string>>();

        [IgnoreDataMember]
        public int Count
        {
            get { return Parameters.Length; }
        }

        internal SIPParameters()
        {
        }

        /// <summary>
        /// Parses the name value pairs from a SIP parameter or header string.
        /// </summary>
        public SIPParameters(string sipString, char delimiter) :
            this()
        {
            if (!String.IsNullOrEmpty(sipString))
            {
                Initialise(sipString, delimiter);
            }
        }

        private void Initialise(string sipString, char delimiter)
        {
            TagDelimiter = delimiter;

            void AddKeyValuePair(ReadOnlySpan<char> keyValuePair, Span<Range> keyValueRange)
            {
                if (keyValuePair.Trim().Length > 0)
                {
                    if (keyValuePair.Split(keyValueRange, TAG_NAME_VALUE_SEPERATOR) == 2)
                    {
                        // The first value of a repeated key is the one kept.
                        Add(keyValuePair[keyValueRange[0]].Trim().ToString(), keyValuePair[keyValueRange[1]].Trim().ToString(), replace: false);
                    }
                    else
                    {
                        // Keys with no values are valid in SIP so they get added to the collection with a null value.
                        Add(keyValuePair.ToString(), null, replace: false);
                    }
                }
            }

            static int IndexOfDelimiterOrQuote(ReadOnlySpan<char> value, int startIndex, char delimiter)
            {
                var remaining = value.Slice(startIndex);
                var delimiterIndex = remaining.IndexOf(delimiter);
                var quoteIndex = remaining.IndexOf(QUOTE);

                if (delimiterIndex == -1)
                {
                    return quoteIndex == -1 ? -1 : startIndex + quoteIndex;
                }

                if (quoteIndex == -1)
                {
                    return startIndex + delimiterIndex;
                }

                return startIndex + Math.Min(delimiterIndex, quoteIndex);
            }

            var sipParameters = sipString.AsSpan();
            if (sipParameters.Trim().Length == 0)
            {
                return;
            }

            Span<Range> keyValueRange = stackalloc Range[2];
            if (sipParameters.IndexOf(delimiter) == -1)
            {
                AddKeyValuePair(sipParameters, keyValueRange);
                return;
            }

            var startParameterPosn = 0;
            var inParameterPosn = 0;
            var inQuotedStr = false;

            while (inParameterPosn != -1 && inParameterPosn < sipParameters.Length)
            {
                inParameterPosn = IndexOfDelimiterOrQuote(sipParameters, inParameterPosn, delimiter);

                // Determine if the delimiter position represents the end of the parameter or is in a quoted string.
                if (inParameterPosn != -1)
                {
                    if (inParameterPosn <= startParameterPosn && sipParameters[inParameterPosn] == delimiter)
                    {
                        // Initial or doubled up Parameter delimiter character, ignore and move on.
                        inQuotedStr = false;
                        inParameterPosn++;
                        startParameterPosn = inParameterPosn;
                    }
                    else if (sipParameters[inParameterPosn] == QUOTE)
                    {
                        if (inQuotedStr && inParameterPosn > 0 && sipParameters[inParameterPosn - 1] != BACK_SLASH)
                        {
                            // If in a quoted string and this quote has not been escaped close the quoted string.
                            inQuotedStr = false;
                        }
                        else if (inQuotedStr && inParameterPosn > 0 && sipParameters[inParameterPosn - 1] == BACK_SLASH)
                        {
                            // Do nothing, quote has been escaped in a quoted string.
                        }
                        else if (!inQuotedStr)
                        {
                            // Start quoted string.
                            inQuotedStr = true;
                        }

                        inParameterPosn++;
                    }
                    else
                    {
                        if (!inQuotedStr)
                        {
                            // Parameter delimiter found and not in quoted string therefore this is a parameter separator.
                            AddKeyValuePair(sipParameters.Slice(startParameterPosn, inParameterPosn - startParameterPosn), keyValueRange);

                            inParameterPosn++;
                            startParameterPosn = inParameterPosn;
                        }
                        else
                        {
                            // Do nothing, separator character is within a quoted string.
                            inParameterPosn++;
                        }
                    }
                }
            }

            // Add the last parameter.
            if (startParameterPosn < sipParameters.Length)
            {
                // Parameter delimiter found and not in quoted string therefore this is a parameter separator.
                AddKeyValuePair(sipParameters.Slice(startParameterPosn), keyValueRange);
            }
        }

        public static string[] GetKeyValuePairsFromQuoted(string quotedString, char delimiter)
        {
            try
            {
                List<string> keyValuePairList = new List<string>();

                if (string.IsNullOrWhiteSpace(quotedString))
                {
                    return null;
                }
                else if (quotedString.IndexOf(delimiter) == -1)
                {
                    return new string[] { quotedString };
                }
                else
                {
                    static int IndexOfDelimiterOrQuote(ReadOnlySpan<char> value, int startIndex, char delimiter)
                    {
                        var remaining = value.Slice(startIndex);
                        var delimiterIndex = remaining.IndexOf(delimiter);
                        var quoteIndex = remaining.IndexOf(QUOTE);

                        if (delimiterIndex == -1)
                        {
                            return quoteIndex == -1 ? -1 : startIndex + quoteIndex;
                        }

                        if (quoteIndex == -1)
                        {
                            return startIndex + delimiterIndex;
                        }

                        return startIndex + Math.Min(delimiterIndex, quoteIndex);
                    }

                    int startParameterPosn = 0;
                    int inParameterPosn = 0;
                    bool inQuotedStr = false;

                    while (inParameterPosn != -1 && inParameterPosn < quotedString.Length)
                    {
                        inParameterPosn = IndexOfDelimiterOrQuote(quotedString.AsSpan(), inParameterPosn, delimiter);

                        // Determine if the delimiter position represents the end of the parameter or is in a quoted string.
                        if (inParameterPosn != -1)
                        {
                            if (inParameterPosn <= startParameterPosn && quotedString[inParameterPosn] == delimiter)
                            {
                                // Initial or doubled up Parameter delimiter character, ignore and move on.
                                inQuotedStr = false;
                                inParameterPosn++;
                                startParameterPosn = inParameterPosn;
                            }
                            else if (quotedString[inParameterPosn] == QUOTE)
                            {
                                if (inQuotedStr && inParameterPosn > 0 && quotedString[inParameterPosn - 1] != BACK_SLASH)
                                {
                                    // If in a quoted string and this quote has not been escaped close the quoted string.
                                    inQuotedStr = false;
                                }
                                else if (inQuotedStr && inParameterPosn > 0 && quotedString[inParameterPosn - 1] == BACK_SLASH)
                                {
                                    // Do nothing, quote has been escaped in a quoted string.
                                }
                                else if (!inQuotedStr)
                                {
                                    // Start quoted string.
                                    inQuotedStr = true;
                                }

                                inParameterPosn++;
                            }
                            else
                            {
                                if (!inQuotedStr)
                                {
                                    // Parameter delimiter found and not in quoted string therefore this is a parameter separator.
                                    string keyValuePair = quotedString.Substring(startParameterPosn, inParameterPosn - startParameterPosn);

                                    keyValuePairList.Add(keyValuePair);

                                    inParameterPosn++;
                                    startParameterPosn = inParameterPosn;
                                }
                                else
                                {
                                    // Do nothing, separator character is within a quoted string.
                                    inParameterPosn++;
                                }
                            }
                        }
                    }

                    // Add the last parameter.
                    if (startParameterPosn < quotedString.Length)
                    {
                        // Parameter delimiter found and not in quoted string therefore this is a parameter separator.
                        keyValuePairList.Add(quotedString.Substring(startParameterPosn));
                    }
                }

                return keyValuePairList.ToArray();
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception GetKeyValuePairsFromQuoted. {ErrorMessage}", excp.Message);
                throw;
            }
        }

        /// <summary>
        /// Splits the value of a header that holds a comma separated list of name-addr or addr-spec values,
        /// such as Contact, Route and Record-Route. A comma separates two values only when it is outside both
        /// quoted strings and angle brackets: a comma is allowed in the user part of a SIP URI (RFC 3261 §25.1,
        /// user-unreserved), and a URI with one has to be put in angle brackets (RFC 3261 §20, RFC 8217) so that
        /// the comma is not taken for a list separator.
        /// </summary>
        /// <param name="headerValue">The header value to split.</param>
        /// <returns>The values, as they were in the header (not trimmed), without empty ones. Null if the
        /// header value was empty.</returns>
        internal static string[] GetNameAddrList(string headerValue)
        {
            if (string.IsNullOrWhiteSpace(headerValue))
            {
                return null;
            }

            var values = new List<string>();
            int start = 0;
            bool inQuotedStr = false;
            bool inAngleBrackets = false;

            for (int i = 0; i < headerValue.Length; i++)
            {
                char c = headerValue[i];

                if (inQuotedStr)
                {
                    if (c == BACK_SLASH)
                    {
                        // A quoted-pair, the next character is part of the quoted string whatever it is.
                        i++;
                    }
                    else if (c == QUOTE)
                    {
                        inQuotedStr = false;
                    }
                }
                else if (inAngleBrackets)
                {
                    // Quotes are not allowed in a URI, so only the closing bracket matters here.
                    if (c == '>')
                    {
                        inAngleBrackets = false;
                    }
                }
                else if (c == QUOTE)
                {
                    inQuotedStr = true;
                }
                else if (c == '<')
                {
                    inAngleBrackets = true;
                }
                else if (c == ',')
                {
                    if (i > start)
                    {
                        values.Add(headerValue.Substring(start, i - start));
                    }

                    start = i + 1;
                }
            }

            if (start < headerValue.Length)
            {
                values.Add(headerValue.Substring(start));
            }

            return values.ToArray();
        }

        public void Set(string name, string value)
        {
            Add(name ?? throw new ArgumentNullException(nameof(name)), value, replace: true);
        }

        /// <param name="replace">Whether the value replaces that of a parameter already there with this name.</param>
        private void Add(string name, string value, bool replace)
        {
            KeyValuePair<string, string>[] current, updated;
            do
            {
                current = Volatile.Read(ref m_parameters);
                int index = IndexOf(current, name);

                if (index == -1)
                {
                    updated = [.. current ?? [], new KeyValuePair<string, string>(name, value)];
                }
                else if (replace)
                {
                    updated = [.. current];
                    updated[index] = new KeyValuePair<string, string>(current[index].Key, value);
                }
                else
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref m_parameters, updated, current) != current);
        }

        private static int IndexOf(KeyValuePair<string, string>[] parameters, string name)
        {
            for (int i = 0; i < parameters?.Length; i++)
            {
                if (string.Equals(parameters[i].Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        public string Get(string name)
        {
            var parameters = Parameters;
            int index = IndexOf(parameters, name);
            return index == -1 ? null : SIPEscape.SIPURIParameterUnescape(parameters[index].Value);
        }

        public bool Has(string name)
        {
            return IndexOf(Parameters, name) != -1;
        }

        public void Remove(string name)
        {
            KeyValuePair<string, string>[] current, updated;
            do
            {
                current = Volatile.Read(ref m_parameters);
                int index = IndexOf(current, name);
                if (index == -1)
                {
                    return;
                }
                updated = current.Where((_, i) => i != index).ToArray();
            }
            while (Interlocked.CompareExchange(ref m_parameters, updated, current) != current);
        }

        public void RemoveAll()
        {
            Volatile.Write(ref m_parameters, null);
        }

        public string[] GetKeys()
        {
            var parameters = Parameters;
            return parameters.Length == 0 ? null : Array.ConvertAll(parameters, x => x.Key);
        }

        public override string ToString()
        {
            var paramStr = default(StringBuilder);

            foreach (KeyValuePair<string, string> param in Parameters)
            {
                paramStr ??= new StringBuilder();
                paramStr.Append(TagDelimiter).Append(param.Key);

                if (!string.IsNullOrWhiteSpace(param.Value))
                {
                    paramStr.Append(TAG_NAME_VALUE_SEPERATOR).Append(SIPEscape.SIPURIParameterEscape(param.Value));
                }
            }

            return paramStr?.ToString();
        }

        public override int GetHashCode()
        {
            // Each set its own, as the dictionary's hash was before.
            return base.GetHashCode();
        }

        public SIPParameters CopyOf()
        {
            SIPParameters copy = new SIPParameters();
            copy.TagDelimiter = this.TagDelimiter;
            copy.m_parameters = Volatile.Read(ref m_parameters);
            return copy;
        }

        public static bool AreEqual(SIPParameters params1, SIPParameters params2)
        {
            return params1 == params2;
        }

        public override bool Equals(object obj)
        {
            return AreEqual(this, (SIPParameters)obj);
        }

        /// <summary>
        /// Two SIPParameters objects are considered equal if they have the same keys and values. The
        /// order of the keys does not affect the equality comparison.
        /// </summary>
        public static bool operator ==(SIPParameters x, SIPParameters y)
        {
            if (object.ReferenceEquals(x, y))
            {
                return true;
            }
            else if (x is null || y is null)
            {
                return false;
            }

            KeyValuePair<string, string>[] xParameters = x.Parameters, yParameters = y.Parameters;

            return xParameters.Length == yParameters.Length && xParameters.All(parameter =>
            {
                int index = IndexOf(yParameters, parameter.Key);
                return index != -1 && String.Equals(parameter.Value, yParameters[index].Value, StringComparison.InvariantCultureIgnoreCase);
            });
        }

        public static bool operator !=(SIPParameters x, SIPParameters y)
        {
            return !(x == y);
        }
    }
}
