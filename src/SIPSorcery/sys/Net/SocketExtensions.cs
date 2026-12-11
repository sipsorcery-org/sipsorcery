// Adapted from lostmsu's fix for #1494.
// See https://github.com/sipsorcery-org/sipsorcery/issues/1494

using System;
using System.Net;
using System.Net.Sockets;

namespace SIPSorcery.Sys
{
    static class SocketExtensions
    {
        /// <summary>
        /// Completes a pending <see cref="Socket.EndReceiveFrom"/> on a socket that
        /// is already closed. Per the .NET APM contract, <c>End*</c> must always be
        /// called for every <c>Begin*</c>. Skipping the call leaves the underlying
        /// <see cref="IAsyncResult"/> task uncompleted, which surfaces as an
        /// <c>UnobservedTaskException</c> that can crash the process.
        /// </summary>
        public static void EndReceiveFromClosed(this Socket socket, IAsyncResult asyncResult, ref EndPoint ep)
        {
            try
            {
                socket.EndReceiveFrom(asyncResult, ref ep);
            }
            catch (ObjectDisposedException)
            {
                // Socket has been closed, ignore.
            }
            catch (SocketException abort) when (abort.SocketErrorCode == SocketError.OperationAborted)
            {
                // Socket has been closed, ignore.
            }
        }

        /// <summary>
        /// Whether an error from a receive on a UDP socket is about one datagram rather than about the socket.
        /// On an unconnected UDP socket Windows reports an ICMP port unreachable for an earlier send as
        /// <see cref="SocketError.ConnectionReset"/>, an ICMP time exceeded as <see cref="SocketError.NetworkReset"/>,
        /// and a datagram too big for the receive buffer, which it truncates, as <see cref="SocketError.MessageSize"/>.
        /// </summary>
        /// <remarks>
        /// Each of these uses up the ICMP message or datagram it reports, so the next receive moves on: they can't keep
        /// a receive failing by themselves. Anyone who can send to the socket can cause them, by spoofing ICMP or
        /// sending large datagrams, so they must not slow receiving down either. Linux and macOS don't report ICMP
        /// errors on unconnected UDP sockets, and silently truncate large datagrams.
        /// </remarks>
        /// <param name="error">The error from the receive.</param>
        public static bool IsDatagramError(this SocketError error)
        {
            return error == SocketError.ConnectionReset ||
                error == SocketError.NetworkReset ||
                error == SocketError.MessageSize;
        }
    }
}
