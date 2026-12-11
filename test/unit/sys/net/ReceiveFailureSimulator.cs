//-----------------------------------------------------------------------------
// Filename: ReceiveFailureSimulator.cs
//
// Description: Stands in for a UDP socket whose receives fail at once, for
// the receive loops of SIPUDPChannel and UdpReceiver.
//
// History:
// 11 Dec 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;

namespace SIPSorcery.UnitTests
{
    /// <summary>
    /// Stands in for a UDP socket whose receives fail at once, as they do on a socket that has died: after iOS has
    /// reclaimed a suspended app's sockets every receive fails straight away with ENOTCONN. A test subclass of a
    /// receive loop calls <see cref="TryBegin"/> and <see cref="ThrowIfSimulated"/> from its BeginSocketReceive and
    /// EndSocketReceive overrides, and uses the real socket once the simulated failures run out.
    /// </summary>
    /// <remarks>
    /// By default a failure is reported the way .NET 6 and later report a receive whose error is already waiting:
    /// BeginReceiveFrom runs the callback before it returns, with <see cref="IAsyncResult.CompletedSynchronously"/>
    /// set, and EndReceiveFrom throws. With <c>beginThrows</c> it's reported the way .NET Framework and .NET Core
    /// up to 5 report it: BeginReceiveFrom throws.
    /// </remarks>
    internal class ReceiveFailureSimulator
    {
        /// <summary>
        /// How deep simulated receives may nest on one thread's stack before the simulator stops completing them.
        /// A receive loop that recursed would otherwise overflow the stack and end the test run.
        /// </summary>
        public const int MAX_NESTING = 100;

        /// <summary>
        /// How deep the stack may be, in frames, when a simulated receive starts before the simulator stops completing
        /// them. A loop that recurses from where it catches the failures thrown from BeginReceiveFrom isn't seen by
        /// <see cref="MAX_NESTING"/>, and on Windows overflows the stack within a couple of hundred receives: .NET runs
        /// a catch block on top of the frames of the throw it catches.
        /// </summary>
        public const int MAX_STACK_FRAMES = 300;

        /// <summary>
        /// How many simulated receives are nested on this thread's stack right now.
        /// </summary>
        [ThreadStatic]
        private static int t_nesting;

        private int m_failuresLeft;
        private int m_maxNesting;
        private int m_maxStackFrames;
        private int m_receives;
        private SocketError m_error;
        private bool m_beginThrows;

        /// <summary>
        /// The deepest that simulated receives have nested on one thread's stack. A receive loop that doesn't
        /// recurse keeps it at 1. It doesn't see a loop that recurses from where it catches a failure thrown by
        /// BeginReceiveFrom, since that throw has already left the simulated receive: see <see cref="MaxStackFrames"/>.
        /// </summary>
        public int MaxNesting => Volatile.Read(ref m_maxNesting);

        /// <summary>
        /// The deepest stack, in frames, that a simulated receive has been started from. A receive loop that recursed
        /// once per receive would add a few frames each time.
        /// </summary>
        public int MaxStackFrames => Volatile.Read(ref m_maxStackFrames);

        /// <summary>
        /// How many simulated receives have been started.
        /// </summary>
        public int Receives => Volatile.Read(ref m_receives);

        /// <summary>
        /// How many simulated failures are still to come, or -1 if every receive is to fail.
        /// </summary>
        public int FailuresLeft => Volatile.Read(ref m_failuresLeft);

        /// <summary>
        /// Makes the next receives fail.
        /// </summary>
        /// <param name="error">The error each receive fails with.</param>
        /// <param name="count">How many receives fail, or -1 for every receive from now on.</param>
        /// <param name="beginThrows">True to throw from BeginReceiveFrom, as .NET Framework and .NET Core up to 5 do,
        /// rather than complete the receive inline and throw from EndReceiveFrom, as .NET 6 and later do.</param>
        public void Fail(SocketError error, int count, bool beginThrows)
        {
            m_error = error;
            m_beginThrows = beginThrows;
            Volatile.Write(ref m_failuresLeft, count);
        }

        /// <summary>
        /// Starts a simulated receive, if there are failures left to simulate.
        /// </summary>
        /// <param name="callback">The receive loop's callback, which is run before this returns.</param>
        /// <param name="asyncResult">The simulated receive.</param>
        /// <returns>False if there are no failures left: the caller should start a real receive.</returns>
        public bool TryBegin(AsyncCallback callback, out IAsyncResult asyncResult)
        {
            asyncResult = null;

            int failuresLeft = Volatile.Read(ref m_failuresLeft);
            if (failuresLeft == 0)
            {
                return false;
            }
            else if (failuresLeft > 0)
            {
                Interlocked.Decrement(ref m_failuresLeft);
            }

            Interlocked.Increment(ref m_receives);
            int nesting = EnterNesting();

            try
            {
                int stackFrames = new StackTrace().FrameCount;
                RaiseToAtLeast(ref m_maxNesting, nesting);
                RaiseToAtLeast(ref m_maxStackFrames, stackFrames);

                if (nesting > MAX_NESTING || stackFrames > MAX_STACK_FRAMES)
                {
                    // The receive loop is recursing. Leave this receive pending for good rather than overflow the stack.
                    asyncResult = new SimulatedReceive(m_error, false);
                    return true;
                }

                if (m_beginThrows)
                {
                    throw new SocketException((int)m_error);
                }

                asyncResult = new SimulatedReceive(m_error, true);
                callback(asyncResult);
                return true;
            }
            finally
            {
                ExitNesting();
            }
        }

        /// <summary>
        /// Notes that a simulated receive has started on this thread's stack.
        /// </summary>
        /// <returns>How many simulated receives are now nested on this thread's stack.</returns>
        private static int EnterNesting()
        {
            return ++t_nesting;
        }

        /// <summary>
        /// Notes that the innermost simulated receive on this thread's stack has returned.
        /// </summary>
        private static void ExitNesting()
        {
            t_nesting--;
        }

        private static void RaiseToAtLeast(ref int location, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref location)) &&
                Interlocked.CompareExchange(ref location, value, current) != current)
            { }
        }

        /// <summary>
        /// Completes a simulated receive by throwing its error. Does nothing for a real receive, which the caller
        /// should then complete on the real socket.
        /// </summary>
        /// <param name="asyncResult">The receive to complete.</param>
        public void ThrowIfSimulated(IAsyncResult asyncResult)
        {
            if (asyncResult is SimulatedReceive simulated)
            {
                throw new SocketException((int)simulated.Error);
            }
        }

        private class SimulatedReceive : IAsyncResult
        {
            public SimulatedReceive(SocketError error, bool completed)
            {
                Error = error;
                IsCompleted = completed;
            }

            public SocketError Error { get; }
            public object AsyncState => null;
            public WaitHandle AsyncWaitHandle => throw new NotSupportedException();
            public bool CompletedSynchronously => IsCompleted;
            public bool IsCompleted { get; }
        }
    }
}
