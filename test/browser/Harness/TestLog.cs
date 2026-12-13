//-----------------------------------------------------------------------------
// Filename: TestLog.cs
//
// Description: The log for the whole run, SIPSorcery's own included, written
// to the output of the test that is running.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// One log factory for the whole run, writing to the output of the test that is running.
    /// </summary>
    /// <remarks>
    /// SIPSorcery's classes take their loggers once, from the factory set when each class is first
    /// used (a static field set from LogFactory.CreateLogger). A factory set per test left them all
    /// writing to the first test's output, so the tests after it had none of SIPSorcery's own log,
    /// its ICE checks among it. The tests in the collection run one at a time, so one factory
    /// writing to whichever test is attached serves them all. What is logged between one test
    /// detaching and the next attaching is dropped.
    /// </remarks>
    internal static class TestLog
    {
        public const string LEVEL_ENV = "SIPSORCERY_BROWSER_TEST_LOG";

        private const string OUTPUT_TEMPLATE = "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

        private static readonly CurrentTestOutput _output = new CurrentTestOutput();

        public static Microsoft.Extensions.Logging.ILoggerFactory Factory { get; } = CreateFactory();

        private static Microsoft.Extensions.Logging.ILoggerFactory CreateFactory()
        {
            var level = Enum.TryParse<LogEventLevel>(Environment.GetEnvironmentVariable(LEVEL_ENV), true, out var parsed)
                ? parsed : LogEventLevel.Debug;
            var serilog = new LoggerConfiguration()
                .MinimumLevel.Is(level)
                .WriteTo.TestOutput(_output, outputTemplate: OUTPUT_TEMPLATE)
                .CreateLogger();
            var factory = new SerilogLoggerFactory(serilog);
            SIPSorcery.LogFactory.Set(factory);
            return factory;
        }

        /// <summary>Sets SIPSorcery's log factory, if it isn't yet, before any of its classes is used.</summary>
        public static void Initialise() => _ = Factory;

        /// <summary>Writes the log to a test's output until it detaches.</summary>
        public static void Attach(ITestOutputHelper output) => _output.Attach(output);

        /// <summary>Stops writing the log to a test's output.</summary>
        public static void Detach(ITestOutputHelper output) => _output.Detach(output);

        /// <summary>Passes lines on to the output of the test attached, if one is.</summary>
        private sealed class CurrentTestOutput : ITestOutputHelper
        {
            private readonly object _lock = new object();
            private ITestOutputHelper? _current;

            public void Attach(ITestOutputHelper output)
            {
                lock (_lock)
                {
                    _current = output;
                }
            }

            public void Detach(ITestOutputHelper output)
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_current, output))
                    {
                        _current = null;
                    }
                }
            }

            public void WriteLine(string message)
            {
                lock (_lock)
                {
                    try
                    {
                        _current?.WriteLine(message);
                    }
                    catch (InvalidOperationException)
                    {
                        // xUnit refuses output for a test that has finished.
                    }
                }
            }

            public void WriteLine(string format, params object[] args) => WriteLine(string.Format(format, args));
        }
    }
}
