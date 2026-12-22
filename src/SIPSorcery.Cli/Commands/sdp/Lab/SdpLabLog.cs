//-----------------------------------------------------------------------------
// Filename: SdpLabLog.cs
//
// Description: The trace sdp lab writes as it goes: kept in memory for the
// page, which reads it all and then each line as it comes, and appended to a
// file when one was asked for. A line is one trace event (SdpTraceWriter).
// Anyone waiting is told when a line is added, or when the lab's state
// changes without one (an offer waiting to be sent, a call ringing). If the
// file can't be written, a full disk say, it stops there and the page goes on.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 4.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Text;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpLabLog : IDisposable
{
    private readonly object _lock = new();
    private readonly List<string> _lines = new();
    private readonly Action<Exception>? _fileFailed;
    private TextWriter? _file;
    private TaskCompletionSource<bool> _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _version;

    /// <param name="file">Where to append each line as well, or null.</param>
    /// <param name="fileFailed">Told once, if a line can't be written to the file: nothing more is.</param>
    public SdpLabLog(TextWriter? file = null, Action<Exception>? fileFailed = null)
    {
        _file = file;
        _fileFailed = fileFailed;
        Writer = new LineWriter(this);
    }

    /// <summary>A writer whose each line is one of the log's: give it to an SdpTraceWriter.</summary>
    public TextWriter Writer { get; }

    /// <summary>How many lines there are.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _lines.Count;
            }
        }
    }

    /// <summary>All of it, a line each, as a trace file has it.</summary>
    public string Text
    {
        get
        {
            lock (_lock)
            {
                return _lines.Count == 0 ? string.Empty : string.Join("\n", _lines) + "\n";
            }
        }
    }

    public void Add(string line)
    {
        Exception? failure = null;

        lock (_lock)
        {
            _lines.Add(line);
            Signal();

            try
            {
                _file?.WriteLine(line);
                _file?.Flush();
            }
            catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
            {
                // Whoever is adding the line, a SIP user agent's event say, can't do anything about the file. Part of
                // the line may be in it, so another after it would only be glued to that.
                failure = excp;
                CloseFailedFile();
            }
        }

        if (failure != null)
        {
            _fileFailed?.Invoke(failure);
        }
    }

    private void CloseFailedFile()
    {
        try
        {
            _file?.Dispose();
        }
        catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
        {
            // It tried to write what it still held, and that's what has just failed. The file is closed all the same.
        }

        _file = null;
    }

    /// <summary>Wakes anyone waiting, for a change that adds no line.</summary>
    public void Changed()
    {
        lock (_lock)
        {
            Signal();
        }
    }

    private void Signal()
    {
        _version++;
        var changed = _changed;
        _changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.TrySetResult(true);
    }

    /// <summary>
    /// The lines from <paramref name="from"/> on, the log's version, and a task that completes at the next change.
    /// </summary>
    public (IReadOnlyList<string> Lines, int Version, Task Next) Since(int from)
    {
        lock (_lock)
        {
            var start = Math.Clamp(from, 0, _lines.Count);
            return (_lines.GetRange(start, _lines.Count - start), _version, _changed.Task);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _file?.Dispose();
            _changed.TrySetResult(true);
        }
    }

    /// <summary>A TextWriter that adds each line it's given to the log.</summary>
    private sealed class LineWriter : TextWriter
    {
        private readonly SdpLabLog _log;
        private readonly StringBuilder _line = new();

        public LineWriter(SdpLabLog log)
        {
            _log = log;
            NewLine = "\n";
        }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\n')
            {
                _log.Add(_line.ToString().TrimEnd('\r'));
                _line.Clear();
            }
            else
            {
                _line.Append(value);
            }
        }

        public override void WriteLine(string? value)
        {
            _line.Append(value);
            Write('\n');
        }
    }
}
