// ============================================================================
// FileName: PortRange.cs
//
// Description:
// Contains a helper class to manage sequential or random allocation of
// UDP-Port pairs for RTP-Streams.
//
// Author(s):
// Tobias Stähli
//
// History:
// 6 Dec 2021	Tobias Stähli	Created, Frauenfeld, Switzerland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace SIPSorcery.Sys
{
    /// <summary>
    /// Class to manage port allocation for Rtp Ports. Ports are always even, because
    /// due Rtp data and control ports are always with data on even port and 
    /// control (if any) on data_port + 1
    /// 
    /// There are two operation modes:
    ///  - The sequential mode which hands out all ports within the assigned range and 
    /// wraps around if the last port was assigned
    ///  - The shuffled mode: Ports are handed out evenly distributed within the assigned
    ///  port range.
    /// </summary>
    public class PortRange
    {
        /// <summary>
        /// How long a range in which no free port was found is taken to be full.
        /// </summary>
        internal static TimeSpan ExhaustedPeriod = TimeSpan.FromSeconds(1);

        private readonly Random m_random;
        private readonly bool m_shuffle;
        public readonly int StartPort;
        public readonly int EndPort;
        private int m_nextPort;
        private long m_exhaustedUntil; // Stopwatch ticks.

        /// <summary>
        /// The RTP sockets that channels of this process have on ports of the range. The references are weak so that a
        /// channel that is never closed doesn't keep its port from being used once its socket is collected.
        /// </summary>
        private readonly Dictionary<IPEndPoint, WeakReference<Socket>> m_heldPorts = new Dictionary<IPEndPoint, WeakReference<Socket>>();

        /// <summary>
        /// Initializes a new PortRange.
        /// </summary>
        /// <param name="startPort">Inclusive, lowest port within this portrange. must be an even number</param>
        /// <param name="endPort">Inclusive, highest port within this portrange.</param>
        /// <param name="shuffle">optional, if set, the ports are assigned in a pseudorandom order.</param>
        /// <param name="randomSeed">optional, the seed for the pseudorandom order.</param>
        /// <exception cref="ArgumentException"></exception>
        public PortRange(int startPort, int endPort, bool shuffle = false, int? randomSeed = null)
        {
            if (startPort <= 0 || startPort > IPEndPoint.MaxPort)
            {
                throw new ArgumentException($"startPort must be greater than 0 and less than or equal {IPEndPoint.MaxPort}");
            }
            if (endPort <= 0 || endPort > IPEndPoint.MaxPort)
            {
                throw new ArgumentException($"endPort must be greater than 0 and less than or equal {IPEndPoint.MaxPort}");
            }
            if (endPort - startPort < 2)
            {
                throw new ArgumentException($"endPort({endPort}) - startPort({startPort}) must be at least 2, but is {endPort - startPort}");
            }
            if (startPort % 2 == 1)
            {
                throw new ArgumentException("startPort must be even");
            }
            if (endPort % 2 == 0)
            {
                endPort -= 1;// correct end-port to odd if even -> RtpPort are always handed out in pairs
            }
            StartPort = startPort;
            EndPort = endPort;
            m_shuffle = shuffle;
            if (shuffle)
            {
                m_random = randomSeed.HasValue ? new Random(randomSeed.Value) : new Random();
                m_nextPort = m_random.Next(StartPort, EndPort + 1) // The + 1 is needed to get an even distribution because Random.Next(start, end) is inclusive start but exclusive the end
                    & 0x0000_FFFE; // AND with IPEndPoint.MaxPort but last bit is set to zero to always have an even port
            }
            else
            {
                m_nextPort = startPort;
            }
        }

        /// <summary>
        /// Calculates the next port which should be tried.
        /// No guarantee is made, that the returned port can also be bound to; actual check is still needed.
        /// Caller of this method should try to bind to the socket and if not successful, try again for x times
        /// before giving up.
        /// 
        /// <see cref="NetServices"/> asks for 25 ports. If they are all in use it goes through the range itself, from the
        /// last of them and in steps of 2, whatever order an override of this method hands the ports out in.
        /// 
        /// This method is thread-safe
        /// </summary>
        /// <returns>port from the portrange</returns>
        public virtual int GetNextPort()
        {
            lock (this)
            {
                var res = m_nextPort;
                if (m_shuffle)
                {
                    m_nextPort = m_random.Next(StartPort, EndPort + 1) // The + 1 is needed to get an even distribution because Random.Next(start, end) is inclusive start but exclusive the end
                        & 0x0000_FFFE; // AND with IPEndPoint.MaxPort but last bit is set to zero to always have an even port
                }
                else
                {
                    m_nextPort = GetPortAfter(m_nextPort);
                }
                return res;
            }
        }

        /// <summary>
        /// The number of RTP ports in the range, each with the control port after it.
        /// </summary>
        internal int RtpPortCount => (EndPort - StartPort + 1) / 2;

        /// <summary>
        /// The RTP port that follows one of the range, which after the last is the first.
        /// </summary>
        internal int GetPortAfter(int port) => port + 2 > EndPort ? StartPort : port + 2;

        /// <summary>
        /// True for a short time after no free port was found in the range.
        /// </summary>
        internal bool IsRecentlyExhausted => Stopwatch.GetTimestamp() < Volatile.Read(ref m_exhaustedUntil);

        internal void MarkExhausted() =>
            Volatile.Write(ref m_exhaustedUntil, Stopwatch.GetTimestamp() + (long)(ExhaustedPeriod.TotalSeconds * Stopwatch.Frequency));

        /// <summary>
        /// Records that a channel has a UDP port of the range, so that it's passed over without an attempt to bind it.
        /// Whoever calls this has to call <see cref="Release"/> when the socket is closed.
        /// </summary>
        internal void Hold(Socket rtpSocket)
        {
            var localEndPoint = (IPEndPoint)rtpSocket.LocalEndPoint;
            lock (m_heldPorts)
            {
                m_heldPorts[new IPEndPoint(localEndPoint.Address, localEndPoint.Port)] = new WeakReference<Socket>(rtpSocket);
            }
        }

        /// <summary>
        /// Makes the port of a closed channel available again.
        /// </summary>
        internal void Release(IPEndPoint localEndPoint)
        {
            lock (m_heldPorts)
            {
                m_heldPorts.Remove(localEndPoint);
            }

            // There is a free port now.
            Volatile.Write(ref m_exhaustedUntil, 0);
        }

        /// <summary>
        /// True if a channel has the port on this same address. The port can be free on another address.
        /// </summary>
        internal bool IsHeld(IPAddress address, int port)
        {
            lock (m_heldPorts)
            {
                return m_heldPorts.TryGetValue(new IPEndPoint(address, port), out var rtpSocket) && rtpSocket.TryGetTarget(out _);
            }
        }
    }
}
