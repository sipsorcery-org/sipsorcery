namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Makes the window when iOS connects the app's one scene (named in Info.plist), and notes the
/// app coming on screen and going into the background, for the log and the readings.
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
            Window.RootViewController = new MainViewController();
            Window.MakeKeyAndVisible();
        }
    }

    [Export("sceneDidBecomeActive:")]
    public void DidBecomeActive(UIScene scene)
    {
        Readings.Place = "on screen";
        AppLog.Write("app: on screen");
    }

    [Export("sceneWillResignActive:")]
    public void WillResignActive(UIScene scene) => AppLog.Detail("app: leaving the screen");

    [Export("sceneDidEnterBackground:")]
    public void DidEnterBackground(UIScene scene)
    {
        if (Readings.Place != "locked") Readings.Place = "in the background";
        AppLog.Write("app: in the background");
    }

    [Export("sceneWillEnterForeground:")]
    public void WillEnterForeground(UIScene scene) => AppLog.Detail("app: coming back");
}
