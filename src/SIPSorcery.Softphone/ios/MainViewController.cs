using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SIPSorcery.SIP;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Phase 0's only screen: proof that the app was built, signed and installed, and what it runs
/// on. The SIP line runs a little of SIPSorcery, so a library that didn't survive the iOS build
/// would show here rather than in phase 1.
/// </summary>
public class MainViewController : UIViewController
{
    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        View!.BackgroundColor = UIColor.SystemBackground;

        var stack = new UIStackView(Lines().Select(MakeLabel).ToArray())
        {
            Axis = UILayoutConstraintAxis.Vertical,
            Alignment = UIStackViewAlignment.Center,
            Spacing = 12,
            TranslatesAutoresizingMaskIntoConstraints = false,
        };
        View.AddSubview(stack);

        var margins = View.LayoutMarginsGuide;
        NSLayoutConstraint.ActivateConstraints(
        [
            stack.CenterYAnchor.ConstraintEqualTo(View.SafeAreaLayoutGuide.CenterYAnchor),
            stack.LeadingAnchor.ConstraintEqualTo(margins.LeadingAnchor),
            stack.TrailingAnchor.ConstraintEqualTo(margins.TrailingAnchor),
        ]);
    }

    private static IEnumerable<(string Text, UIFontTextStyle Style)> Lines()
    {
        yield return ("Softphone", UIFontTextStyle.LargeTitle);
        yield return ($"Version {Info("CFBundleShortVersionString")} ({Info("CFBundleVersion")})", UIFontTextStyle.Body);
        yield return ($"SIPSorcery {LibraryVersion()}", UIFontTextStyle.Body);
        yield return (SipCheck(), UIFontTextStyle.Body);
        yield return (RuntimeInformation.FrameworkDescription, UIFontTextStyle.Footnote);
        yield return (RuntimeFeature.IsDynamicCodeCompiled ? "Dynamic code: compiled" : "Dynamic code: interpreted", UIFontTextStyle.Footnote);
        var device = UIDevice.CurrentDevice;
        yield return ($"{device.SystemName} {device.SystemVersion}, {RuntimeInformation.ProcessArchitecture}", UIFontTextStyle.Footnote);
    }

    private static string Info(string key) => NSBundle.MainBundle.ObjectForInfoDictionary(key)?.ToString() ?? "?";

    private static string LibraryVersion()
    {
        var assembly = typeof(SIPTransport).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "?";
        // Drop the commit hash SourceLink appends.
        int plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }

    private static string SipCheck()
    {
        try
        {
            var uri = SIPURI.ParseSIPURI("sip:100@sipsorcery.com;transport=tcp");
            return $"SIP: parsed {uri.User}@{uri.Host} over {uri.Protocol}";
        }
        catch (Exception ex)
        {
            return $"SIP: {ex.GetType().Name}: {ex.Message}";
        }
    }

    private static UIView MakeLabel((string Text, UIFontTextStyle Style) line) => new UILabel
    {
        Text = line.Text,
        // Never null for the system's own text styles; the binding just can't say so.
        Font = UIFont.GetPreferredFontForTextStyle(line.Style)!,
        AdjustsFontForContentSizeCategory = true,
        TextColor = line.Style == UIFontTextStyle.Footnote ? UIColor.SecondaryLabel : UIColor.Label,
        TextAlignment = UITextAlignment.Center,
        Lines = 0,
    };
}
