using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The app's delegate. With the scene life cycle the window belongs to <see cref="SceneDelegate"/>;
/// this starts the log, the library's logging into it, and the readings, and notes the phone
/// locking and unlocking. PushKit will start here (PLAN.md phase 5).
/// </summary>
[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate
{
    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        var caches = NSFileManager.DefaultManager.GetUrls(NSSearchPathDirectory.CachesDirectory, NSSearchPathDomain.User)[0].Path!;
        AppLog.Start(caches,
            $"Softphone {MainViewController.Info("CFBundleShortVersionString")} ({MainViewController.Info("CFBundleVersion")}) started; " +
            $"SIPSorcery {MainViewController.LibraryVersion()}; {RuntimeInformation.FrameworkDescription}, " +
            $"dynamic code {(RuntimeFeature.IsDynamicCodeCompiled ? "compiled" : "interpreted")}");

        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write($"crash: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Write($"unobserved task exception: {e.Exception.GetBaseException()}");
            e.SetObserved();
        };
        ObjCRuntime.Runtime.MarshalManagedException += (_, e) => AppLog.Write($"managed exception into Objective-C: {e.Exception}");
        ObjCRuntime.Runtime.MarshalObjectiveCException += (_, e) =>
            AppLog.Write($"Objective-C exception: {e.Exception?.Name}: {e.Exception?.Reason}");

        // What runs our code: ReadyToRun or the interpreter (RuntimeCheck.cs).
        AppLog.Write(RuntimeCheck.Describe());
        RuntimeCheck.Start();
        RuntimeCheck.NoteThread("main (UI)");

        // The library's warnings and errors (as the desktop has them).
        LibraryLog.Line += AppLog.Write;
        LibraryLog.Install();

        try
        {
            AppLog.Write($"device: {Readings.Describe()}");
            Phone.Shared.Readings = new Readings();
        }
        catch (Exception ex)
        {
            AppLog.Write($"readings unavailable: {ex.GetType().Name}: {ex.Message}");
        }
        return true;
    }

    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        UISceneConfiguration.Create("Default Configuration", connectingSceneSession.Role);

    // With a passcode set, these come as the phone locks and unlocks.
    public override void ProtectedDataWillBecomeUnavailable(UIApplication application)
    {
        Readings.Place = "locked";
        AppLog.Write("app: the phone locked");
    }

    public override void ProtectedDataDidBecomeAvailable(UIApplication application)
    {
        if (Readings.Place == "locked") Readings.Place = application.ApplicationState == UIApplicationState.Active ? "on screen" : "in the background";
        // During a call this comes twice in the same millisecond; one line is enough.
        long now = Environment.TickCount64;
        if (now - _unlockedAt > 1000) AppLog.Write("app: the phone unlocked");
        _unlockedAt = now;
    }

    private long _unlockedAt = long.MinValue / 2;

    public override void ReceiveMemoryWarning(UIApplication application) =>
        AppLog.Write($"app: memory warning (GC heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB)");

    public override void WillTerminate(UIApplication application) => AppLog.Write("app: terminating");
}
