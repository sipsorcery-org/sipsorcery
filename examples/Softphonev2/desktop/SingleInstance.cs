using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SIPSorcery.Softphone;

/// <summary>
/// One running copy per profile. The first launch with a profile owns it (a named mutex, held for
/// the life of the process) and listens on a named pipe. A later launch with the same profile
/// sends its command line down the pipe and exits; the running copy comes forward, and places the
/// call if the command line has <c>--dial</c>. So clicking the app again, from the Start menu or
/// the taskbar, goes back to the softphone that's open rather than starting a second one.
///
/// A launch with another <c>--profile</c> is a copy of its own, with its own SIP port, accounts and
/// history: that's how two softphones on one PC call each other.
/// </summary>
internal static class SingleInstance
{
    /// <summary>How long a later launch waits for the running copy's pipe: it may still be starting.</summary>
    private const int ConnectTimeoutMs = 5000;

    private static Mutex? _profileLock;

    /// <summary>
    /// The profile's pipe. Pipe names are machine-wide, unlike the mutex's <c>Local\</c> name, so
    /// it carries the Windows session too; <see cref="PipeOptions.CurrentUserOnly"/> keeps other
    /// users out.
    /// </summary>
    private static string PipeName(string profile) =>
        $"SIPSorcery.Softphonev2.{System.Diagnostics.Process.GetCurrentProcess().SessionId}.{profile}";

    /// <summary>
    /// True if this process now has the profile and should start. False if another copy has it:
    /// the command line has gone to that copy, and this process should exit.
    /// </summary>
    public static bool Claim(string profile, string[] args)
    {
        var mutex = new Mutex(true, $@"Local\SIPSorcery.Softphonev2.{profile}", out bool mine);
        if (mine)
        {
            _profileLock = mutex;
            return true;
        }
        mutex.Dispose();

        // Windows lets a window take the foreground only from the app the user is working with,
        // which is this launch, not the running copy: so pass that right on to it.
        AllowSetForegroundWindow(ASFW_ANY);
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(profile), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(ConnectTimeoutMs);
            JsonSerializer.Serialize(pipe, args);
        }
        catch (Exception)
        {
            // The running copy is closing, or not answering: there's nothing more a second launch
            // can do, and starting anyway would fight it for the profile's files.
        }
        return false;
    }

    /// <summary>
    /// Listens for later launches for as long as the app runs, and passes each one's command line
    /// to <paramref name="launched"/>, on a thread-pool thread.
    /// </summary>
    public static void Listen(string profile, Action<string[]> launched, Action<string> log)
    {
        var name = PipeName(profile);
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync();
                    var args = await JsonSerializer.DeserializeAsync<string[]>(pipe) ?? [];
                    launched(args);
                }
                catch (Exception ex)
                {
                    log($"launched again: {ex.Message}");
                    await Task.Delay(1000);
                }
            }
        });
    }

    /// <summary>Brings a window to the front, restoring it first if it's minimised (to maximised, if it was).</summary>
    public static void BringForward(Form form)
    {
        if (IsIconic(form.Handle)) ShowWindow(form.Handle, SW_RESTORE);
        SetForegroundWindow(form.Handle);
        form.Activate();
    }

    private const int ASFW_ANY = -1;
    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int cmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
