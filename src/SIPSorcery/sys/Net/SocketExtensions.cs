// Adapted from lostmsu's fix for #1494.
// See https://github.com/sipsorcery-org/sipsorcery/issues/1494

#nullable enable

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SIPSorcery.Sys
{
    /// <summary>
    /// Provides socket send and receive compatibility helpers.
    /// </summary>
    static class SocketExtensions
    {
        extension(Socket socket)
        {
            /// <summary>
            /// Begins a send and releases its owner after completion or initiation failure.
            /// </summary>
            /// <param name="buffer">The data to send.</param>
            /// <param name="memoryOwner">The optional owner of the memory, transferred to this method.</param>
            /// <param name="socketFlags">The flags applied to the send.</param>
            /// <param name="remoteEndPoint">The destination endpoint.</param>
            /// <param name="callback">The optional callback invoked when the send completes.</param>
            /// <param name="state">The optional state exposed by the asynchronous result.</param>
            /// <returns>The asynchronous result representing the send.</returns>
            public IAsyncResult BeginSendTo(ReadOnlyMemory<byte> buffer, IDisposable? memoryOwner, SocketFlags socketFlags, EndPoint remoteEndPoint, AsyncCallback? callback, object? state)
            {
                ValueTask<int> operation;
                try
                {
                    operation = socket.SendToAsync(buffer, socketFlags, remoteEndPoint);
                }
                catch
                {
                    memoryOwner?.Dispose();
                    throw;
                }

                return TaskToAsyncResult.Begin(CompleteSendAsync(operation, memoryOwner), callback, state);

                static async Task<int> CompleteSendAsync(ValueTask<int> operation, IDisposable? memoryOwner)
                {
                    try
                    {
                        return await operation.ConfigureAwait(false);
                    }
                    finally
                    {
                        memoryOwner?.Dispose();
                    }
                }
            }

            /// <summary>
            /// Completes a send started by the memory-based BeginSendTo overload.
            /// </summary>
            /// <param name="asyncResult">The asynchronous result returned by BeginSendTo.</param>
            /// <returns>The number of bytes sent.</returns>
            /// <remarks>
            /// Call this method on the socket used to start the send.
            /// </remarks>
            public int EndSendToFromMemory(IAsyncResult asyncResult)
            {
#if !NET8_0_OR_GREATER
                if (!TaskToAsyncResult.IsWrapped(asyncResult))
                {
                    return socket.EndSendTo(asyncResult);
                }
#endif
                return TaskToAsyncResult.End<int>(asyncResult);
            }

            /// <summary>
            /// Completes a pending <see cref="Socket.EndReceiveFrom"/> on a socket that
            /// is already closed. Per the .NET APM contract, <c>End*</c> must always be
            /// called for every <c>Begin*</c>. Skipping the call leaves the underlying
            /// <see cref="IAsyncResult"/> task uncompleted, which surfaces as an
            /// <c>UnobservedTaskException</c> that can crash the process.
            /// </summary>
            /// <param name="asyncResult">The asynchronous receive operation to complete.</param>
            /// <param name="ep">The remote endpoint associated with the receive operation.</param>
            public void EndReceiveFromClosed(IAsyncResult asyncResult, ref EndPoint ep)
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
        }

        extension(SocketError error)
        {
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
        public bool IsDatagramError()
        {
            return error is SocketError.ConnectionReset or
                SocketError.NetworkReset or
                SocketError.MessageSize;
        }
        }

#if !NET8_0_OR_GREATER
        private static class TaskToAsyncResult
        {
            public static bool IsWrapped(IAsyncResult result) => result is AsyncResult;

            public static IAsyncResult Begin(Task task, AsyncCallback? callback, object? state)
            {
                ArgumentNullException.ThrowIfNull(task);
                return new AsyncResult(task, callback, state);
            }

            public static TResult End<TResult>(IAsyncResult asyncResult)
            {
                ArgumentNullException.ThrowIfNull(asyncResult);
                if (asyncResult is not AsyncResult result || result.Task is not Task<TResult> task)
                {
                    throw new ArgumentException("Invalid asynchronous result.", nameof(asyncResult));
                }

                return task.GetAwaiter().GetResult();
            }

            private sealed class AsyncResult : IAsyncResult
            {
                public Task Task { get; }
                public object? AsyncState { get; }
                public WaitHandle AsyncWaitHandle => ((IAsyncResult)Task).AsyncWaitHandle;
                public bool CompletedSynchronously { get; }
                public bool IsCompleted => Task.IsCompleted;

                public AsyncResult(Task task, AsyncCallback? callback, object? state)
                {
                    Task = task;
                    AsyncState = state;
                    CompletedSynchronously = task.IsCompleted;

                    if (callback is not null)
                    {
                        if (CompletedSynchronously)
                        {
                            callback(this);
                        }
                        else
                        {
                            task.ConfigureAwait(false).GetAwaiter().OnCompleted(() => callback(this));
                        }
                    }
                }
            }
        }
#endif
    }
}
