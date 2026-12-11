using AVFoundation;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Where a call's audio goes, for the page's ▾ by Mute (in place of the desktop's microphone and
/// speaker menu: WebKit can't pick an output). The earpiece, the speaker, and each headset the
/// phone has (Bluetooth, wired, a car): choosing one asks the session for it, and the speaker
/// button on CallKit's screen does the same, so the two agree.
/// </summary>
public static class AudioRoutes
{
    public sealed record Route(string Name, bool Current, Action Choose);

    public static List<Route> Available(Action<bool> setSpeaker)
    {
        var session = AVAudioSession.SharedInstance();
        var current = session.CurrentRoute;
        string speakerType = AVAudioSession.PortBuiltInSpeaker.ToString(), builtInMic = AVAudioSession.PortBuiltInMic.ToString();
        bool onSpeaker = current.Outputs.Any(o => o.PortType.ToString() == speakerType);
        var inputUid = current.Inputs.FirstOrDefault()?.UID;
        var inputs = session.AvailableInputs ?? [];
        var routes = new List<Route>();

        var phoneMic = inputs.FirstOrDefault(p => p.PortType.ToString() == builtInMic);
        var headsets = inputs.Where(p => p.PortType.ToString() != builtInMic).ToList();
        bool onHeadset = !onSpeaker && headsets.Any(h => h.UID == inputUid);

        routes.Add(new Route("iPhone", !onSpeaker && !onHeadset, () =>
        {
            if (phoneMic != null) Prefer(phoneMic);
            setSpeaker(false);
        }));
        routes.Add(new Route("Speaker", onSpeaker, () => setSpeaker(true)));
        foreach (var headset in headsets)
        {
            routes.Add(new Route(headset.PortName, !onSpeaker && headset.UID == inputUid, () =>
            {
                setSpeaker(false);
                Prefer(headset);
            }));
        }
        return routes;
    }

    /// <summary>
    /// Where the call's audio goes now, for the page's ▾: "iPhone" (the earpiece), "Speaker", or a
    /// headset by its name (Bluetooth, AirPods, wired, a car), with its kind for the icon.
    /// </summary>
    public static (string Name, string Kind) Current()
    {
        var output = AVAudioSession.SharedInstance().CurrentRoute.Outputs.FirstOrDefault();
        var type = output?.PortType.ToString();
        if (type == null || type == AVAudioSession.PortBuiltInReceiver.ToString()) return ("iPhone", "iphone");
        if (type == AVAudioSession.PortBuiltInSpeaker.ToString()) return ("Speaker", "speaker");
        return (output!.PortName, "headset");
    }

    private static void Prefer(AVAudioSessionPortDescription port)
    {
        if (!AVAudioSession.SharedInstance().SetPreferredInput(port, out var error))
            AppLog.Write($"audio: couldn't switch to {port.PortName}: {error?.LocalizedDescription}");
        else AppLog.Write($"audio: switched to {port.PortName}");
    }
}
