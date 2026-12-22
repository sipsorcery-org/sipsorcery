//-----------------------------------------------------------------------------
// Filename: IPEndPointMap.cs
//
// Description: Remembers what the last end point was mapped to, so a stream of
// packets to or from one end point maps it once.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;

namespace SIPSorcery.Sys
{
    internal static class IPEndPointMap
    {
        /// <summary>Maps IPv4 end points to IPv6 ones, to send to them on an IPv6 socket.</summary>
        public static IPEndPointMap<IPEndPoint> ToIPv6() =>
            new IPEndPointMap<IPEndPoint>(source => new IPEndPoint(source.Address.MapToIPv6(), source.Port));

        /// <summary>Maps IPv4-mapped IPv6 end points back to the IPv4 ones they stand for.</summary>
        public static IPEndPointMap<IPEndPoint> ToIPv4() =>
            new IPEndPointMap<IPEndPoint>(source => new IPEndPoint(source.Address.MapToIPv4(), source.Port));

        /// <summary>Maps end points to the form the socket takes them in.</summary>
        public static IPEndPointMap<SocketAddress> ToSocketAddress() =>
            new IPEndPointMap<SocketAddress>(source => source.Serialize());
    }

    /// <summary>
    /// Maps an end point, keeping the last result. The objects returned are shared by every packet with the same
    /// source, so they must not be modified.
    /// </summary>
    internal sealed class IPEndPointMap<T>
    {
        private readonly Func<IPEndPoint, T> _map;

        // Replaced as a whole, so threads that map at the same time never see half of an entry.
        private Entry _last;

        public IPEndPointMap(Func<IPEndPoint, T> map)
        {
            _map = map;
        }

        public T Map(IPEndPoint source)
        {
            var last = _last;

            // Compared by value: an IPEndPoint can be modified after it was mapped.
            if (last == null || last.Port != source.Port || !last.Address.Equals(source.Address))
            {
                last = new Entry(source.Address, source.Port, _map(source));
                _last = last;
            }

            return last.Mapped;
        }

        private sealed class Entry
        {
            public readonly IPAddress Address;
            public readonly int Port;
            public readonly T Mapped;

            public Entry(IPAddress address, int port, T mapped)
            {
                Address = address;
                Port = port;
                Mapped = mapped;
            }
        }
    }
}
