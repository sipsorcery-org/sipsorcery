// Softphone v2, desktop prototype: one SIP video call in a WebView2 window.
//
// Options: --config <softphone.json>  --port <sip port>  --profile <name>  --fake-media
// See README.md.

namespace SIPSorcery.Softphone;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // It's a WinExe, so there's no console: an error at startup would otherwise just close it.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowError(e.ExceptionObject as Exception);

        try
        {
            ApplicationConfiguration.Initialize();
            if (!WebView2Installed()) return;
            LibraryLog.Install();
            var settings = Settings.Load(args);
            // A copy with this profile is already running: it has the command line now.
            if (!SingleInstance.Claim(settings.Profile, args)) return;
            Application.Run(new MainForm(settings));
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    /// <summary>
    /// The page runs in WebView2, so nothing works without its runtime. Windows 11 always has it,
    /// and nearly every Windows 10 PC does; on one that doesn't, say so plainly (rather than the
    /// "Softphone failed" box with a stack trace) and offer Microsoft's download page.
    /// </summary>
    private static bool WebView2Installed()
    {
        try
        {
            if (!string.IsNullOrEmpty(Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()))
                return true;
        }
        catch (Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException) { }

        var answer = MessageBox.Show(
            "Softphone needs the Microsoft Edge WebView2 Runtime, which isn't installed on this PC." +
            $"{Environment.NewLine}{Environment.NewLine}Open Microsoft's download page?",
            "Softphone", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer == DialogResult.Yes)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
        return false;
    }

    private static void ShowError(Exception? ex)
    {
        // Kept in a file too: an error while the app is closing can take the process down before
        // anyone sees the box (all that's left of it is the error sound).
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIPSorcery", "Softphonev2");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "errors.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { /* the box still shows */ }
        MessageBox.Show(ex?.ToString() ?? "Unknown error", "Softphone failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
