using CoreFoundation;
using PushKit;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// PushKit's VoIP pushes, which wake or launch the app for an incoming call (PLAN.md section 3).
/// The device's token goes on each account's registration as RFC 8599 parameters
/// (<see cref="Phone.SetPush"/>), so a server that does push can reach the phone while the app's
/// suspended; each push is reported to CallKit before its handler returns
/// (<see cref="CallCenter.ReportPushCall"/>), as iOS requires.
/// </summary>
/// <remarks>
/// Made in <see cref="AppDelegate.FinishedLaunching"/>, so a launch for a push finds it there.
/// Pushes need the Push Notifications entitlement (<c>aps-environment</c>), which the build adds
/// when the provisioning profile has it; without it PushKit gives no token and the app takes calls
/// only while it's open. The last token is kept, so the first registrations after a launch already
/// carry it.
/// </remarks>
public sealed class VoipPush : PKPushRegistryDelegate
{
    private const string SavedParam = "push.param", SavedPrid = "push.prid";

    private readonly Phone _phone;
    private readonly CallCenter _calls;
    private readonly PKPushRegistry _registry;

    public VoipPush(Phone phone, CallCenter calls)
    {
        _phone = phone;
        _calls = calls;
        _registry = new PKPushRegistry(DispatchQueue.MainQueue) { Delegate = this };
        _registry.DesiredPushTypes = new NSSet(new NSObject[] { (NSString)PKPushType.Voip });
        AppLog.Detail("push: asked PushKit for VoIP pushes");
    }

    /// <summary>The push address PushKit last gave, from before this launch: null the first time.</summary>
    public static Phone.PushContact? Saved()
    {
        var defaults = NSUserDefaults.StandardUserDefaults;
        var param = defaults.StringForKey(SavedParam);
        var prid = defaults.StringForKey(SavedPrid);
        return string.IsNullOrEmpty(param) || string.IsNullOrEmpty(prid) ? null : new Phone.PushContact("apns", param, prid);
    }

    public override void DidUpdatePushCredentials(PKPushRegistry registry, PKPushCredentials credentials, string type)
    {
        var token = Convert.ToHexString(credentials.Token.ToArray()).ToLowerInvariant();
        // RFC 8599's pn-param for Apple's service: the team ID, the bundle ID and ".voip".
        var team = KeychainProtector.AppIdPrefix();
        var bundle = NSBundle.MainBundle.BundleIdentifier;
        if (team == null)
        {
            AppLog.Write("push: got a token, but not the team ID from the Keychain, so the registrations go without push");
            return;
        }
        var push = new Phone.PushContact("apns", $"{team}.{bundle}.voip", token);
        // The whole token, so it can be copied from a shared log for the push test (ios/push-test):
        // nothing can be sent to it without the team's APNs key.
        if (_phone.Push != push) AppLog.Write($"push: VoIP token {token} ({push.Param})");
        var defaults = NSUserDefaults.StandardUserDefaults;
        defaults.SetString(push.Param, SavedParam);
        defaults.SetString(push.Prid, SavedPrid);
        _phone.SetPush(push);
    }

    public override void DidInvalidatePushToken(PKPushRegistry registry, string type)
    {
        AppLog.Write("push: PushKit took the token back; registering without push");
        NSUserDefaults.StandardUserDefaults.RemoveObject(SavedParam);
        NSUserDefaults.StandardUserDefaults.RemoveObject(SavedPrid);
        _phone.SetPush(null);
    }

    public override void DidReceiveIncomingPush(PKPushRegistry registry, PKPushPayload payload, string type, Action completion) =>
        _calls.ReportPushCall(payload.DictionaryPayload, completion);
}
