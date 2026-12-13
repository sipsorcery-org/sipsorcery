//-----------------------------------------------------------------------------
// Filename: IceTcpReceiver.cs
//
// Description: TBD.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 24 Aug 2025  Aaron Clauson   Refactored from RtpIceChannel.
//
// License: 
// BSD 3-Clause "New" or "Revised" License and the additional
// BDS BY-NC-SA restriction, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

public class IceTcpReceiver : UdpReceiver
{
    protected const int REVEIVE_TCP_BUFFER_SIZE = RECEIVE_BUFFER_SIZE * 2;

    protected int m_recvOffset;
    protected bool m_isEndOfStream;

    public IceTcpReceiver(Socket socket, int mtu = REVEIVE_TCP_BUFFER_SIZE) : base(socket, mtu)
    {
        m_recvOffset = 0;
    }

    /// <summary>
    /// True once a receive has completed with zero bytes, which on a stream socket means the remote end
    /// has closed the connection. Once set it stays set: the connection is finished and this receiver's
    /// socket cannot serve another one.
    /// </summary>
    /// <remarks>
    /// This is the reliable signal that the connection is gone. <see cref="Socket.Connected"/> is not: it
    /// reports the state as of the last I/O operation and stays true after the remote end's FIN, so a half
    /// closed connection still looks connected to any caller that checks it. Callers that need to know
    /// whether the connection is usable should consult this as well.
    /// <para>
    /// There is no recovery in place. A connected socket cannot be reused once disconnected
    /// (<see cref="Socket.Connect(EndPoint)"/> throws <see cref="InvalidOperationException"/> after
    /// <see cref="Socket.Disconnect(bool)"/>, whatever endpoint is passed), so resuming means a new socket
    /// and a new receiver.
    /// </para>
    /// </remarks>
    public virtual bool IsEndOfStream => m_isEndOfStream;

    /// <summary>
    /// Starts the receive. This method returns immediately. An event will be fired in the corresponding "End" event to
    /// return any data received.
    /// </summary>
    public override void BeginReceiveFrom()
    {
        //Prevent call BeginReceiveFrom if it is already running or into invalid state
        if ((m_isClosed || !m_socket.Connected) && m_isRunningReceive)
        {
            m_isRunningReceive = false;
        }
        if (m_isRunningReceive || m_isClosed || !m_socket.Connected)
        {
            return;
        }

        try
        {
            m_isRunningReceive = true;
            EndPoint recvEndPoint = m_addressFamily == AddressFamily.InterNetwork ? new IPEndPoint(IPAddress.Any, 0) : new IPEndPoint(IPAddress.IPv6Any, 0);
            var recvLength = m_recvBuffer.Length - m_recvOffset;
            //Discard fragmentation buffer as seems that we will have an incorrect result based in cached values
            if (recvLength <= 0 || m_recvOffset < 0)
            {
                m_recvOffset = 0;
                recvLength = m_recvBuffer.Length;
            }
            m_socket.BeginReceiveFrom(m_recvBuffer, m_recvOffset, recvLength, SocketFlags.None, ref recvEndPoint, EndReceiveFrom, null);
        }
        // Thrown when socket is closed. Can be safely ignored.
        // This exception can be thrown in response to an ICMP packet. The problem is the ICMP packet can be a false positive.
        // For example if the remote RTP socket has not yet been opened the remote host could generate an ICMP packet for the 
        // initial RTP packets. Experience has shown that it's not safe to close an RTP connection based solely on ICMP packets.
        catch (ObjectDisposedException)
        {
            m_isRunningReceive = false;
        }
        catch (SocketException sockExcp)
        {
            m_isRunningReceive = false;
            logger.LogWarning(sockExcp, "Socket error {SocketErrorCode} in IceTcpReceiver.BeginReceiveFrom. {ErrorMessage}", sockExcp.SocketErrorCode, sockExcp.Message);
            //Close(sockExcp.Message);
        }
        catch (Exception excp)
        {
            m_isRunningReceive = false;
            // From https://github.com/dotnet/corefx/blob/e99ec129cfd594d53f4390bf97d1d736cff6f860/src/System.Net.Sockets/src/System/Net/Sockets/Socket.cs#L3262
            // the BeginReceiveFrom will only throw if there is an problem with the arguments or the socket has been disposed of. In that
            // case the socket can be considered to be unusable and there's no point trying another receive.
            logger.LogError(excp, "Exception IceTcpReceiver.BeginReceiveFrom. {ErrorMessage}", excp.Message);
            Close(excp.Message);
        }
    }

    /// <summary>
    /// Handler for end of the begin receive call.
    /// </summary>
    /// <param name="ar">Contains the results of the receive.</param>
    protected override void EndReceiveFrom(IAsyncResult ar)
    {
        // Set when a receive completes with zero bytes. On a stream socket that is the end of stream
        // indication, not an empty datagram as it would be on the UDP receive path, so the receive loop
        // must not be re-armed. Socket.Connected remains true after the peer's FIN, so the guard in
        // BeginReceiveFrom does not stop it: the re-arm would complete synchronously with zero bytes and
        // call straight back into this method, recursing until the process died with a StackOverflowException.
        // It is also surfaced on IsEndOfStream so the send path can tell a half closed connection from a
        // live one, which Socket.Connected cannot.
        bool endOfStream = false;

        try
        {
            EndPoint remoteEP = m_addressFamily == AddressFamily.InterNetwork ? new IPEndPoint(IPAddress.Any, 0) : new IPEndPoint(IPAddress.IPv6Any, 0);
            // When socket is closed the object will be disposed of in the middle of a receive.
            if (!m_isClosed)
            {
                int bytesRead = m_socket.EndReceiveFrom(ar, ref remoteEP);

                if (bytesRead > 0)
                {
                    ProcessRawBuffer(bytesRead + m_recvOffset, remoteEP as IPEndPoint);
                }
                else
                {
                    endOfStream = true;
                }
            }
            else
            {
                m_socket.EndReceiveFromClosed(ar, ref remoteEP);
            }

            // If there is still data available it should be read now. This is more efficient than calling
            // BeginReceiveFrom which will incur the overhead of creating the callback and then immediately firing it.
            // It also avoids the situation where if the application cannot keep up with the network then BeginReceiveFrom
            // will be called synchronously (if data is available it calls the callback method immediately) which can
            // create a very nasty stack.
            if (!m_isClosed && m_socket.Available > 0)
            {
                while (!m_isClosed && m_socket.Available > 0)
                {
                    remoteEP = m_addressFamily == AddressFamily.InterNetwork ? new IPEndPoint(IPAddress.Any, 0) : new IPEndPoint(IPAddress.IPv6Any, 0);
                    var recvLength = m_recvBuffer.Length - m_recvOffset;
                    //Discard fragmentation buffer as seems that we will have an incorrect result based in cached values
                    if (recvLength <= 0 || m_recvOffset < 0)
                    {
                        m_recvOffset = 0;
                        recvLength = m_recvBuffer.Length;
                    }
                    int bytesReadSync = m_socket.ReceiveFrom(m_recvBuffer, m_recvOffset, recvLength, SocketFlags.None, ref remoteEP);

                    if (bytesReadSync > 0)
                    {
                        if (ProcessRawBuffer(bytesReadSync + m_recvOffset, remoteEP as IPEndPoint) == 0)
                        {
                            break;
                        }
                    }
                    else
                    {
                        endOfStream = true;
                        break;
                    }
                }
            }
        }
        catch (SocketException resetSockExcp) when (resetSockExcp.SocketErrorCode == SocketError.ConnectionReset)
        {
            // This is a connected TCP socket to a STUN/TURN server, so unlike the UDP case this is a real
            // RST from the peer rather than a possibly spurious ICMP "port unreachable": the connection is
            // genuinely gone. It is still not a reason to close the receiver. The socket is reconnected
            // lazily by RtpIceChannel.SendOverTCP the next time a message needs to go to that ICE server,
            // and that reconnect only re-arms this receive loop while the receiver has not been closed.
            // Closing here would make the reconnect permanently unable to resume receiving. Re-arming is
            // safe because BeginReceiveFrom returns immediately while the socket is not connected.
            logger.LogWarning(resetSockExcp, "SocketException IceTcpReceiver.EndReceiveFrom ({SocketErrorCode}). {ErrorMessage}", resetSockExcp.SocketErrorCode, resetSockExcp.Message);
        }
        catch (SocketException sockExcp)
        {
            // Other socket errors are handled the same way and for the same reason: the reconnect in
            // SendOverTCP is what recovers the connection, and it needs this receiver left open to do it.
            logger.LogWarning(sockExcp, "SocketException IceTcpReceiver.EndReceiveFrom ({SocketErrorCode}). {ErrorMessage}", sockExcp.SocketErrorCode, sockExcp.Message);
        }
        catch (ObjectDisposedException) // Thrown when socket is closed. Can be safely ignored.
        { }
        catch (Exception excp)
        {
            // A non-socket exception here almost always originates from processing a single inbound packet
            // (e.g. a malformed STUN/TURN packet throwing in the packet-received handler). Closing the
            // receiver on one bad packet permanently kills the ICE-over-TCP path for the session because
            // Close sets m_isClosed and the re-arm in the finally block below then becomes a no-op. Log and
            // drop the offending packet instead and let the receive loop continue, mirroring the
            // drop-and-continue behaviour of the base UdpReceiver.EndReceiveFrom. Genuine socket failures
            // are handled by the SocketException/ObjectDisposedException catches above.
            logger.LogError(excp, "Exception IceTcpReceiver.EndReceiveFrom. {ErrorMessage}", excp.Message);
        }
        finally
        {
            m_isRunningReceive = false;
            // On end of stream the receiver is left open but idle rather than closed. Closing here would
            // fire OnClosed and tear down state for what is a normal way for a connection to end. The flag
            // is published after m_isRunningReceive is cleared so a caller that observes the receiver as
            // idle also sees why it went idle, which is what RtpIceChannel.SendOverTCP checks before it
            // tries to send anything else to that ICE server.
            if (endOfStream)
            {
                m_isEndOfStream = true;
            }

            if (!m_isClosed && !endOfStream)
            {
                BeginReceiveFrom();
            }
        }
    }

    /// <summary>
    /// Splits what has been read off the connection into the messages it carries and passes each one on:
    /// STUN messages, framed by the length in their 20 byte header, and TURN ChannelData, framed by the
    /// length in its 4 byte header and padded to a multiple of four bytes over TCP (RFC 8656 Section 12.5).
    /// The padding isn't passed on. A message not all read yet is kept at the start of the buffer for the
    /// next read to add to.
    /// </summary>
    /// <param name="bytesRead">The bytes in the buffer, those kept from before included.</param>
    /// <param name="remoteEP">Where they came from.</param>
    /// <returns>The number of messages passed on.</returns>
    protected virtual int ProcessRawBuffer(int bytesRead, IPEndPoint remoteEP)
    {
        int extractCount = 0;
        int offset = 0;

        // Four bytes hold the length field of either kind of message. Waiting for a whole STUN header
        // instead held back a message that was only a header, and ChannelData shorter than one.
        while (bytesRead - offset >= TurnChannelData.HEADER_LENGTH)
        {
            byte firstByte = m_recvBuffer[offset];
            int length = (m_recvBuffer[offset + 2] << 8) | m_recvBuffer[offset + 3];
            int messageLength;
            int frameLength;

            if (TurnChannelData.IsChannelData(firstByte))
            {
                messageLength = TurnChannelData.HEADER_LENGTH + length;
                frameLength = messageLength + TurnChannelData.GetPadding(length);
            }
            else if ((firstByte & 0xC0) == 0)
            {
                // A STUN message's length is a multiple of four. One that isn't is taken to be padded, as
                // it always has been here.
                frameLength = STUNHeader.STUN_HEADER_LENGTH + length;
                frameLength += (4 - (frameLength % 4)) % 4;
                messageLength = frameLength;
            }
            else
            {
                // Neither a STUN message nor ChannelData, so the stream has lost its framing and nothing
                // before the next read can be trusted to start a message.
                logger.LogWarning("IceTcpReceiver discarded {Bytes} bytes from {RemoteEndPoint} that didn't start with a STUN message or TURN ChannelData.", bytesRead - offset, remoteEP);
                offset = bytesRead;
                break;
            }

            if (bytesRead - offset < frameLength)
            {
                // The rest of the message is still to come.
                break;
            }

            byte[] packetBuffer = new byte[messageLength];
            Buffer.BlockCopy(m_recvBuffer, offset, packetBuffer, 0, messageLength);
            offset += frameLength;
            extractCount++;

            // A throw from the packet handler must not escape the framing loop. Unwinding here would skip
            // the bookkeeping below, so the next read would be written at a stale offset and every
            // subsequent message on the stream would be mis-framed. Log the bad packet, keep the framing
            // state consistent and carry on with the rest of the buffer.
            try
            {
                CallOnPacketReceivedCallback(m_localEndPoint.Port, remoteEP, packetBuffer);
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception IceTcpReceiver processing a received packet from {RemoteEndPoint}. {ErrorMessage}", remoteEP, excp.Message);
            }
        }

        // Keep the start of a message not all read yet at the start of the buffer, where the next read
        // adds to it.
        int remaining = bytesRead - offset;
        if (remaining > 0 && offset > 0)
        {
            Buffer.BlockCopy(m_recvBuffer, offset, m_recvBuffer, 0, remaining);
        }
        m_recvOffset = remaining;

        return extractCount;
    }

    /// <summary>
    /// Closes the socket and stops any new receives from being initiated.
    /// </summary>
    public override void Close(string reason)
    {
        if (!m_isClosed)
        {
            if (m_socket != null && m_socket.Connected)
            {
                m_socket.Disconnect(false);
            }
            base.Close(reason);
        }
    }
}
