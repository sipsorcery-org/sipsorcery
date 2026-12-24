//-----------------------------------------------------------------------------
// Filename: RTCIceCandidate.cs
//
// Description: Represents a candidate used in the Interactive Connectivity 
// Establishment (ICE) negotiation to set up a usable network connection 
// between two peers as per RFC8445 https://tools.ietf.org/html/rfc8445
// (previously implemented for RFC5245 https://tools.ietf.org/html/rfc5245).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 26 Feb 2016	Aaron Clauson	Created, Hobart, Australia.
// 15 Mar 2020  Aaron Clauson   Updated for RFC8445.
// 17 Mar 2020  Aaron Clauson   Renamed from IceCandidate to RTCIceCandidate.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;

namespace SIPSorcery.Net
{
    public class RTCIceCandidate : IRTCIceCandidate
    {
        public const string m_CRLF = "\r\n";
        public const string TCP_TYPE_KEY = "tcptype";

        /// <summary>
        /// The placeholder port used by active TCP candidates (RFC 6544 section 4.5). Active
        /// candidates only make outbound connections so they have no listening port and use
        /// the discard port instead. Nothing can be sent to it.
        /// </summary>
        public const ushort TCP_ACTIVE_DISCARD_PORT = 9;
        public const string REMOTE_ADDRESS_KEY = "raddr";
        public const string REMOTE_PORT_KEY = "rport";
        public const string CANDIDATE_PREFIX = "candidate";

        /// <summary>
        /// The ICE server (STUN or TURN) the candidate was generated from.
        /// Will be null for non-ICE server candidates.
        /// </summary>
        public IceServer IceServer { get; internal set; }

        public string candidate => ToString();

        public string sdpMid { get; set; }

        public ushort sdpMLineIndex { get; set; }

        /// <summary>
        /// Composed of 1 to 32 chars. It is an
        /// identifier that is equivalent for two candidates that are of the
        /// same type, share the same base, and come from the same STUN
        /// server.
        /// </summary>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc8445#section-5.1.1.3.
        /// </remarks>
        public string foundation { get; set; }

        /// <summary>
        ///  Is a positive integer between 1 and 256 (inclusive)
        /// that identifies the specific component of the data stream for
        /// which this is a candidate.
        /// </summary>
        public RTCIceComponent component { get; set; } = RTCIceComponent.rtp;

        /// <summary>
        /// A positive integer between 1 and (2**31 - 1) inclusive.
        /// This priority will be used by ICE to determine the order of the
        /// connectivity checks and the relative preference for candidates.
        /// Higher-priority values give more priority over lower values.
        /// </summary>
        /// <remarks>
        /// See specification at https://tools.ietf.org/html/rfc8445#section-5.1.2.
        /// </remarks>
        public uint priority { get; set; }

        /// <summary>
        /// The address or hostname for the candidate.
        /// </summary>
        public string address { get; set; }

        /// <summary>
        /// The transport protocol for the candidate, supported options are UDP and TCP.
        /// </summary>
        public RTCIceProtocol protocol { get; set; }

        /// <summary>
        /// The local port the candidate is listening on.
        /// </summary>
        public ushort port { get; set; }

        /// <summary>
        /// The type of ICE candidate, host, srflx etc.
        /// </summary>
        public RTCIceCandidateType type { get; set; }

        /// <summary>
        /// For TCP candidates the role they are fulfilling (client, server or both).
        /// </summary>
        public RTCIceTcpCandidateType tcpType { get; set; }

        public string relatedAddress { get; set; }

        public ushort relatedPort { get; set; }

        public string usernameFragment { get; set; }

        /// <summary>
        /// This is the end point to use for a remote candidate. The address supplied for an ICE
        /// candidate could be a hostname or IP address. This field will be set before the candidate
        /// is used.
        /// </summary>
        public IPEndPoint DestinationEndPoint { get; private set; }

        private RTCIceCandidate()
        { }

        public RTCIceCandidate(RTCIceCandidateInit init)
        {
            sdpMid = init.sdpMid;
            sdpMLineIndex = init.sdpMLineIndex;
            usernameFragment = init.usernameFragment;

            if (!String.IsNullOrEmpty(init.candidate))
            {
                var iceCandidate = Parse(init.candidate);
                foundation = iceCandidate.foundation;
                priority = iceCandidate.priority;
                component = iceCandidate.component;
                protocol = iceCandidate.protocol;
                address = iceCandidate.address;
                port = iceCandidate.port;
                type = iceCandidate.type;
                tcpType = iceCandidate.tcpType;
                relatedAddress = iceCandidate.relatedAddress;
                relatedPort = iceCandidate.relatedPort;
            }
        }

        /// <summary>
        /// Convenience constructor for cases when the application wants
        /// to create an ICE candidate,
        /// </summary>
        public RTCIceCandidate(
            RTCIceProtocol cProtocol,
            IPAddress cAddress,
            ushort cPort,
            RTCIceCandidateType cType)
        {
            SetAddressProperties(cProtocol, cAddress, cPort, cType, null, 0);
        }

        public void SetAddressProperties(
            RTCIceProtocol cProtocol,
            IPAddress cAddress,
            ushort cPort,
            RTCIceCandidateType cType,
            IPAddress cRelatedAddress,
            ushort cRelatedPort)
        {
            protocol = cProtocol;
            address = cAddress.ToString();
            port = cPort;
            type = cType;
            relatedAddress = cRelatedAddress?.ToString();
            relatedPort = cRelatedPort;

            foundation = GetFoundation();
            priority = GetPriority();
        }

        public static RTCIceCandidate Parse(string candidateLine)
        {
            if (string.IsNullOrEmpty(candidateLine))
            {
                throw new ArgumentNullException("Cant parse ICE candidate from empty string.", candidateLine);
            }
            else
            {
                candidateLine = candidateLine.Replace("candidate:", "");

                RTCIceCandidate candidate = new RTCIceCandidate();

                string[] candidateFields = candidateLine.Trim().Split(' ');

                candidate.foundation = candidateFields[0];

                if (Enum.TryParse<RTCIceComponent>(candidateFields[1], out var candidateComponent))
                {
                    candidate.component = candidateComponent;
                }

                // Firefox sends the transport in upper case, e.g. "UDP" and "TCP".
                if (Enum.TryParse<RTCIceProtocol>(candidateFields[2], true, out var candidateProtocol))
                {
                    candidate.protocol = candidateProtocol;
                }

                if (uint.TryParse(candidateFields[3], out var candidatePriority))
                {
                    candidate.priority = candidatePriority;
                }

                candidate.address = candidateFields[4];
                candidate.port = Convert.ToUInt16(candidateFields[5]);

                if (Enum.TryParse<RTCIceCandidateType>(candidateFields[7], out var candidateType))
                {
                    candidate.type = candidateType;
                }

                // The remaining fields are name/value pairs. The order isn't fixed, e.g. for TCP candidates
                // "tcptype" (RFC 6544) can come before or after "raddr"/"rport", and extensions such as
                // "generation", "ufrag" and "network-id" can appear anywhere.
                // {"candidate":"candidate:4 1 TCP 2105458943 10.0.1.16 9 typ host tcptype active","sdpMid":"sdparta_0","sdpMLineIndex":0}
                for (int i = 8; i + 1 < candidateFields.Length; i += 2)
                {
                    var key = candidateFields[i];
                    var value = candidateFields[i + 1];

                    if (string.Equals(key, REMOTE_ADDRESS_KEY, StringComparison.OrdinalIgnoreCase))
                    {
                        candidate.relatedAddress = value;
                    }
                    else if (string.Equals(key, REMOTE_PORT_KEY, StringComparison.OrdinalIgnoreCase))
                    {
                        candidate.relatedPort = Convert.ToUInt16(value);
                    }
                    else if (candidate.protocol == RTCIceProtocol.tcp &&
                        string.Equals(key, TCP_TYPE_KEY, StringComparison.OrdinalIgnoreCase) &&
                        Enum.TryParse<RTCIceTcpCandidateType>(value, true, out var candidateTcpType))
                    {
                        candidate.tcpType = candidateTcpType;
                    }
                }

                return candidate;
            }
        }

        /// <summary>
        /// Serialises an ICE candidate to a string that's suitable for inclusion in an SDP session
        /// description payload.
        /// </summary>
        /// <remarks>
        /// The specification regarding how an ICE candidate should be serialised in SDP is at
        /// https://tools.ietf.org/html/draft-ietf-mmusic-ice-sip-sdp-39#section-5.1.   
        /// </remarks>
        /// <returns>A string representing the ICE candidate suitable for inclusion in an SDP session
        /// description.</returns>
        public override string ToString()
        {
            if (type == RTCIceCandidateType.host || type == RTCIceCandidateType.prflx)
            {
                string candidateStr;
                if (protocol == RTCIceProtocol.tcp)
                {
                    candidateStr = $"{foundation} {component.GetHashCode()} tcp {priority} {address} {port} typ {type} tcptype {tcpType} generation 0";
                }
                else
                {
                    candidateStr = $"{foundation} {component.GetHashCode()} udp {priority} {address} {port} typ {type} generation 0";
                }

                return candidateStr;
            }
            else
            {
                string relAddr = relatedAddress;

                if (string.IsNullOrWhiteSpace(relAddr))
                {
                    relAddr = IPAddress.Any.ToString();
                }

                string candidateStr;
                if (protocol == RTCIceProtocol.tcp)
                {
                    candidateStr = $"{foundation} {component.GetHashCode()} tcp {priority} {address} {port} typ {type} tcptype {tcpType} raddr {relAddr} rport {relatedPort} generation 0";
                }
                else
                {
                    candidateStr = $"{foundation} {component.GetHashCode()} udp {priority} {address} {port} typ {type} raddr {relAddr} rport {relatedPort} generation 0";
                }

                return candidateStr;
            }
        }

        /// <summary>
        /// Sets the remote end point for a remote candidate.
        /// </summary>
        /// <param name="destinationEP">The resolved end point for the candidate.</param>
        public void SetDestinationEndPoint(IPEndPoint destinationEP)
        {
            DestinationEndPoint = destinationEP;
        }
       
        private string GetFoundation()
        {
            var serverProtocol = IceServer != null ? IceServer.Protocol.ToString().ToLower() : "udp";
            var builder = new System.Text.StringBuilder();
            builder = builder.Append(type).Append(address).Append(protocol).Append(serverProtocol);
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(builder.ToString());
            return UpdateCrc32(0, bytes).ToString();

            /*int addressVal = !String.IsNullOrEmpty(address) ? Crypto.GetSHAHash(address).Sum(x => (byte)x) : 0;
            int svrVal = (type == RTCIceCandidateType.relay || type == RTCIceCandidateType.srflx) ?
                Crypto.GetSHAHash(IceServer != null ? IceServer._uri.ToString() : "").Sum(x => (byte)x) : 0;
            return (type.GetHashCode() + addressVal + svrVal + protocol.GetHashCode()).ToString();*/
        }

        private uint GetPriority()
        {
            uint localPreference = 0;
            IPAddress addr;

            //Calculate our LocalPreference Priority
            if (IPAddress.TryParse(address, out addr))
            {
                uint addrPref = IPAddressHelper.IPAddressPrecedence(addr);

                // relay_preference in original code was sorted with params:
                // UDP == 2
                // TCP == 1
                // TLS == 0
                // For a relay candidate it's how the TURN server is reached, as libwebrtc has it: the candidate
                // itself is always UDP, but a relay reached over TCP or TLS carries the media over a connection
                // that holds it up behind any loss. Both are gathered, and checked, and the UDP one is preferred.
                uint relayPreference = type == RTCIceCandidateType.relay && IceServer != null
                    ? (IceServer._uri.Scheme == STUNSchemesEnum.turns ? 0u : IceServer.Protocol == System.Net.Sockets.ProtocolType.Udp ? 2u : 1u)
                    : protocol == RTCIceProtocol.udp ? 2u : 1u;

                // TODO: Original implementation consider network adapter preference as strength of wifi
                // We will ignore it as its seems to not be a trivial implementation for use in net-standard 2.0
                uint networkAdapterPreference = 0;

                localPreference = ((networkAdapterPreference << 8) | addrPref) + relayPreference;
            }

            // RTC 5245 Define priority for RTCIceCandidateType
            // https://datatracker.ietf.org/doc/html/rfc5245
            uint typePreference = 0;
            switch (type)
            {
                case RTCIceCandidateType.host:
                    typePreference = 126;
                    break;
                case RTCIceCandidateType.prflx:
                    typePreference = 110;
                    break;
                case RTCIceCandidateType.srflx:
                    typePreference = 100;
                    break;
            }

            //Use formula found in RFC 5245 to define candidate priority
            return (uint)((typePreference << 24) | (localPreference << 8) | (256u - component.GetHashCode()));
        }

        /// <summary>
        /// The candidate for another m-line, one that shares the transport it belongs to.
        /// </summary>
        internal RTCIceCandidate ForMLine(string mid, ushort mLineIndex)
        {
            var candidate = (RTCIceCandidate)MemberwiseClone();
            candidate.sdpMid = mid;
            candidate.sdpMLineIndex = mLineIndex;
            return candidate;
        }

        public string toJSON()
        {
            var rtcCandInit = new RTCIceCandidateInit
            {
                sdpMid = sdpMid ?? sdpMLineIndex.ToString(),
                sdpMLineIndex = sdpMLineIndex,
                usernameFragment = usernameFragment,
                candidate = $"{CANDIDATE_PREFIX}:{this}"
            };

            return rtcCandInit.toJSON();
        }

        /// <summary>
        /// Checks the candidate to identify whether it is equivalent to the specified
        /// protocol and IP end point. Primary use case is to check whether a candidate
        /// is a match for a remote end point that a message has been received from.
        /// </summary>
        /// <param name="epPotocol">The protocol to check equivalence for.</param>
        /// <param name="ep">The IP end point to check equivalence for.</param>
        /// <returns>True if the candidate is deemed equivalent or false if not.</returns>
        public bool IsEquivalentEndPoint(RTCIceProtocol epPotocol, IPEndPoint ep)
        {
            if (protocol == epPotocol && DestinationEndPoint != null &&
               ep.Address.Equals(DestinationEndPoint.Address) && DestinationEndPoint.Port == ep.Port)
            {
                return true;
            }
            else
            {
                return false;
            }
        }

        /// <summary>
        /// Gets a short description for the candidate that's helpful for log messages.
        /// </summary>
        /// <returns>A short string describing the key properties of the candidate.</returns>
        public string ToShortString()
        {
            string epDescription = $"{address}:{port}";
            if (IPAddress.TryParse(address, out var ipAddress))
            {
                IPEndPoint ep = new IPEndPoint(ipAddress, port);
                epDescription = ep.ToString();
            }

            return $"{protocol}:{epDescription} ({type})";
        }

        //CRC32 implementation from C++ to calculate foundation
        const uint kCrc32Polynomial = 0xEDB88320;
        private static uint[] LoadCrc32Table()
        {
            uint[] kCrc32Table = new uint[256];
            for (uint i = 0; i < kCrc32Table.Length; ++i)
            {
                uint c = i;
                for (int j = 0; j < 8; ++j)
                {
                    if ((c & 1) != 0)
                    {
                        c = kCrc32Polynomial ^ (c >> 1);
                    }
                    else
                    {
                        c >>= 1;
                    }
                }
                kCrc32Table[i] = c;
            }
            return kCrc32Table;
        }

        private uint UpdateCrc32(uint start, byte[] buf)
        {
            var kCrc32Table = LoadCrc32Table();

            long c = (int)(start ^ 0xFFFFFFFF);
            byte[] u = buf;
            for (int i = 0; i < buf.Length; ++i)
            {
                c = kCrc32Table[(c ^ u[i]) & 0xFF] ^ (c >> 8);
            }
            return (uint)(c ^ 0xFFFFFFFF);
        }

        /// <summary>
        /// Determines whether the specified ICE candidate is equivalent to this instance.
        /// </summary>
        /// <param name="other">The ICE candidate to compare against this instance.</param>
        /// <returns><see langword="true"/> when the candidates are equivalent; otherwise, <see langword="false"/>.</returns>
        public bool IsEquivalent(IRTCIceCandidate other)
        {
            if (ReferenceEquals(this, other))
            {
                return true;
            }

            if (other is null)
            {
                return false;
            }

            var usesTcpFormat = protocol == RTCIceProtocol.tcp;
            var otherUsesTcpFormat = other.protocol == RTCIceProtocol.tcp;

            if (!StringFieldEquals(foundation, other.foundation) ||
                component != other.component ||
                usesTcpFormat != otherUsesTcpFormat ||
                priority != other.priority ||
                !StringFieldEquals(address, other.address) ||
                port != other.port ||
                type != other.type)
            {
                return false;
            }

            if (usesTcpFormat && tcpType != other.tcpType)
            {
                return false;
            }

            if (type is RTCIceCandidateType.host or RTCIceCandidateType.prflx)
            {
                return true;
            }

            return relatedPort == other.relatedPort &&
                AddressEquals(relatedAddress, other.relatedAddress);

            static bool StringFieldEquals(string left, string right)
            {
                if (left is null)
                {
                    return string.IsNullOrEmpty(right);
                }

                if (right is null)
                {
                    return left.Length == 0;
                }

                return string.Equals(left, right, StringComparison.Ordinal);
            }

            static bool AddressEquals(string left, string right)
            {
                const string anyAddress = "0.0.0.0";

                if (string.IsNullOrWhiteSpace(left))
                {
                    return string.IsNullOrWhiteSpace(right) ||
                        string.Equals(right, anyAddress, StringComparison.Ordinal);
                }

                if (string.IsNullOrWhiteSpace(right))
                {
                    return string.Equals(left, anyAddress, StringComparison.Ordinal);
                }

                return string.Equals(left, right, StringComparison.Ordinal);
            }
        }
    }
}
