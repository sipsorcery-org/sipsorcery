using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The phone: one call at a time, out only, straight to an address (phase 1).
/// </summary>
/// <remarks>
/// This first build has no audio hardware: the call sends a beep pattern and reads the jitter
/// buffer on a clock (<see cref="ToneAudio"/>), which proves SIP, RTP and SRTP on the phone before
/// the microphone, speaker and CallKit come in.
/// </remarks>
public sealed class Phone
{
    public static Phone Shared { get; } = new();

    private ToneAudio? _tone;

    /// <summary>The call, or the last one.</summary>
    public SipCall? Call { get; private set; }

    public Readings? Readings { get; set; }

    /// <summary>The call changed state. Raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>The codecs offered, in order.</summary>
    public static IReadOnlyList<AudioFormat> Formats { get; } =
    [
        new(SDPWellKnownMediaFormatsEnum.PCMU),
        new(SDPWellKnownMediaFormatsEnum.PCMA),
    ];

    public bool InCall => Call is { State: not CallState.Ended };

    /// <summary>Calls <paramref name="address"/>. Call on the main thread.</summary>
    public void Start(string address)
    {
        if (InCall) return;
        SipCall call;
        try
        {
            call = new SipCall(address, Formats, UIDevice.CurrentDevice.Name);
        }
        catch (Exception ex)
        {
            AppLog.Write($"call: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        Call = call;
        call.Changed += OnCallChanged;
        _tone = new ToneAudio(call);
        Changed?.Invoke();
        _ = call.PlaceAsync();
    }

    /// <summary>Hangs up, or cancels a call that's still ringing.</summary>
    public void End() => Call?.Hangup();

    private void OnCallChanged(SipCall call)
    {
        if (call != Call) return;
        if (call.State == CallState.Connected) Readings?.CallStarted();
        if (call.State == CallState.Ended)
        {
            Readings?.CallEnded();
            _tone?.Dispose();
            _tone = null;
        }
        Changed?.Invoke();
    }
}
