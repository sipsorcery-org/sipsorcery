using System.Runtime.InteropServices;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The app's delegate. With the scene life cycle the window belongs to <see cref="SceneDelegate"/>;
/// this starts the log, the shared host with its phone (<see cref="Host"/>, for the app's life)
/// and the readings, and PushKit (<see cref="Push"/>, here so a launch for a push finds it), and
/// notes the phone locking and unlocking.
/// </summary>
[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate
{
    /// <summary>The shared host and its phone: registered, and the calls, whether the page is up or not.</summary>
    public static IosHost Host { get; private set; } = null!;

    /// <summary>VoIP pushes, for incoming calls while the app's suspended or not running.</summary>
    public static VoipPush? Push { get; private set; }

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        var caches = NSFileManager.DefaultManager.GetUrls(NSSearchPathDirectory.CachesDirectory, NSSearchPathDomain.User)[0].Path!;
        AppLog.Start(caches,
            $"Softphone {AppInfo.Version} started; " +
            $"SIPSorcery {AppInfo.LibraryVersion()}; {RuntimeInformation.FrameworkDescription} on {RuntimeCheck.Short}");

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

        // The library's warnings and errors (as the desktop has them): the host logs them.
        LibraryLog.Install();

        // IPv4 addresses through the NAT64 gateway on an IPv6-only network, and SIP's DNS servers
        // (Nat64.cs). Before anything of the library's touches the network: it keeps the address
        // it finds it reaches the internet from.
        Nat64Network.Start();

        // Accounts, contacts and history in Application Support (backed up, as the user's own
        // data is); their passwords encrypted with a key in the Keychain.
        var support = NSFileManager.DefaultManager.GetUrls(NSSearchPathDirectory.ApplicationSupportDirectory, NSSearchPathDomain.User)[0].Path!;
        AppData.Directory = Path.Combine(support, "Softphone");
        AppData.Secrets = new KeychainProtector();
        Host = new IosHost(new Settings());
        // A launch for a push: no scene comes to say the app's in the background.
        if (application.ApplicationState == UIApplicationState.Background)
        {
            Readings.Place = "in the background";
            AppLog.Write("app: launched in the background (for a push)");
            Host.LaunchedInBackground();
        }
        // The push address from before, so the first registrations carry it; PushKit confirms
        // it (or gives a new one) in a moment.
        if (VoipPush.Saved() is { } push) Host.Phone.SetPush(push);
        // Registers the accounts now, page or not: incoming calls shouldn't wait for it.
        Host.Start();
        try
        {
            Push = new VoipPush(Host.Phone, Host.Calls);
        }
        catch (Exception ex)
        {
            AppLog.Write($"push: unavailable ({ex.GetType().Name}: {ex.Message}); calls reach the phone only while the app's open");
        }

        try
        {
            AppLog.Write($"device: {Readings.Describe()}");
            Host.Calls.Readings = new Readings();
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
