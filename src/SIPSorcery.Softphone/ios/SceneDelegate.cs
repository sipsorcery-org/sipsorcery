namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Makes the window when iOS connects the app's one scene (named in Info.plist).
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
}
