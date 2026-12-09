namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The app's delegate. With the scene life cycle it does little: the window belongs to
/// <see cref="SceneDelegate"/>. CallKit and PushKit will start here (PLAN.md phases 1 and 5).
/// </summary>
[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate
{
    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions) => true;

    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession connectingSceneSession, UISceneConnectionOptions options) =>
        UISceneConfiguration.Create("Default Configuration", connectingSceneSession.Role);
}
