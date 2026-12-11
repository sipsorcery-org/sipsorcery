namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Makes the window when iOS connects the app's one scene (named in Info.plist), and notes the
/// app coming on screen and going into the background, for the log and the readings. The first
/// time on screen it checks the local network, so iOS asks about it before any call.
/// </summary>
[Register("SceneDelegate")]
public class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        if (scene is UIWindowScene windowScene)
        {
            Window ??= new UIWindow(windowScene);
            Window.RootViewController = new PageViewController(AppDelegate.Host);
            Window.MakeKeyAndVisible();
        }
    }

    private bool _checkedLocalNetwork;

    [Export("sceneDidBecomeActive:")]
    public void DidBecomeActive(UIScene scene)
    {
        // Locking comes as "locked", then on screen for a moment, then the background, so this
        // mustn't undo "locked"; unlocking sets the place again (AppDelegate).
        if (Readings.Place != "locked") Readings.Place = "on screen";
        AppLog.Write("app: on screen");
        // Not the moment "on screen" that locking brings (above): the app's on its way out then.
        if (Readings.Place != "locked") AppDelegate.Host.Calls.Video?.Path.BackOnScreen();
        // The first time, so iOS asks about the local network now rather than in a call.
        if (!_checkedLocalNetwork)
        {
            _checkedLocalNetwork = true;
            LocalNetwork.Check("launch");
        }
    }

    [Export("sceneWillResignActive:")]
    public void WillResignActive(UIScene scene) => AppLog.Detail("app: leaving the screen");

    [Export("sceneDidEnterBackground:")]
    public void DidEnterBackground(UIScene scene)
    {
        if (Readings.Place != "locked") Readings.Place = "in the background";
        AppLog.Write("app: in the background");
        AppDelegate.Host.EnteredBackground();
    }

    [Export("sceneWillEnterForeground:")]
    public void WillEnterForeground(UIScene scene)
    {
        // Coming back means the phone's unlocked, even if the notice of it came while the app was
        // suspended and so never arrived.
        if (Readings.Place == "locked") Readings.Place = "in the background";
        AppLog.Detail("app: coming back");
        AppDelegate.Host.ComingBack();
    }
}
