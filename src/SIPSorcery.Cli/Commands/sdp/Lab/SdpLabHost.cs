//-----------------------------------------------------------------------------
// Filename: SdpLabHost.cs
//
// Description: Keeps the lab the page is showing. Loopback and SIP have one
// for as long as sdp lab runs. A browser's page that's loaded again, or a WHIP
// client that comes back, is another session, and ours can't be used twice, so
// the host makes a new lab for it, with a new trace: a trace is one session's.
// The page loads itself again when it sees that the lab is another. With a
// trace file, the second session's is beside the first's: lab.jsonl, then
// lab-2.jsonl.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for SDP inspector step 5.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpLabHost : IDisposable
{
    private readonly object _lock = new();
    private readonly Func<SdpLabLog, SdpLab>? _create;
    private readonly string? _tracePath;
    private readonly Action<string, Exception>? _traceFailed;
    private SdpLabLog? _log;
    private volatile SdpLab _lab;
    private int _count = 1;
    private bool _disposed;

    /// <summary>
    /// Makes the first lab. Throws what <paramref name="create"/> throws, and an IOException or
    /// UnauthorizedAccessException if the trace file can't be written.
    /// </summary>
    /// <param name="create">Makes a lab that writes to a log.</param>
    /// <param name="tracePath">A file to write the trace to as well, or null.</param>
    /// <param name="traceFailed">Told the file, and why, if it can't be written part-way through.</param>
    public SdpLabHost(Func<SdpLabLog, SdpLab> create, string? tracePath = null, Action<string, Exception>? traceFailed = null)
    {
        _create = create;
        _tracePath = tracePath;
        _traceFailed = traceFailed;
        _log = NewLog(OpenTrace(1), 1);

        try
        {
            _lab = create(_log);
        }
        catch
        {
            _log.Dispose();
            throw;
        }
    }

    /// <summary>A host for a lab that's someone else's to dispose of, and is the only one.</summary>
    public SdpLabHost(SdpLab lab)
    {
        _lab = lab;
    }

    /// <summary>The lab now.</summary>
    public SdpLab Lab => _lab;

    /// <summary>The trace file of the nth session: the path, then "-2" and so on before its extension.</summary>
    internal static string TracePathOf(string path, int n)
        => n == 1 ? path : Path.Join(Path.GetDirectoryName(path) ?? string.Empty, $"{Path.GetFileNameWithoutExtension(path)}-{n}{Path.GetExtension(path)}");

    private TextWriter? OpenTrace(int n)
        => _tracePath == null ? null : new StreamWriter(TracePathOf(_tracePath, n), false) { NewLine = "\n" };

    private SdpLabLog NewLog(TextWriter? file, int n)
        => new(file, excp => _traceFailed?.Invoke(TracePathOf(_tracePath!, n), excp));

    /// <summary>
    /// A new lab in place of one that's over: the one there is, if that's been done already or can't be.
    /// </summary>
    public SdpLab Renew(SdpLab over)
    {
        SdpLabLog? oldLog;

        lock (_lock)
        {
            if (_disposed || _create == null || _lab != over)
            {
                return _lab;
            }

            _count++;
            TextWriter? file = null;
            string? failure = null;

            try
            {
                file = OpenTrace(_count);
            }
            catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
            {
                failure = $"This session's trace couldn't be written to {TracePathOf(_tracePath!, _count)}: {excp.Message}";
            }

            var log = NewLog(file, _count);

            try
            {
                var lab = _create(log);
                oldLog = _log;
                _log = log;
                _lab = lab;
            }
            catch
            {
                log.Dispose();
                throw;
            }

            if (failure != null)
            {
                _lab.Note(failure);
            }
        }

        // The new one is in place before the old one's log wakes the event streams, for them to see it.
        over.Dispose();
        oldLog?.Dispose();
        return _lab;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        if (_create != null)
        {
            _lab.Dispose();
            _log?.Dispose();
        }
    }
}
