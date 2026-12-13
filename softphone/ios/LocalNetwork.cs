using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Whether iOS lets the app reach the local network. iOS asks the first time the app sends to
/// an address on it, and until the answer is yes, packets to and from the network fail with "No
/// route to host". In build 1 the prompt came up only once the call's audio first went to the
/// desktop's private address, so the first seconds each way were lost; a direct call's INVITE
/// would have met it first.
/// </summary>
/// <remarks>
/// <see cref="Check"/> sends one byte over UDP to the Wi-Fi network's first address (usually the
/// router; port 9, discard). At launch that brings the prompt up before any call; once it's been
/// answered, the send says whether the local network is allowed.
/// </remarks>
public static class LocalNetwork
{
    private const int DiscardPort = 9;

    /// <summary>
    /// Sends the probe and logs what came of it: true if allowed, false if not (or the prompt is
    /// still up), null if there's no Wi-Fi address to try.
    /// </summary>
    public static bool? Check(string why)
    {
        try
        {
            if (Target() is not ({ } own, { } target))
            {
                AppLog.Write($"local network ({why}): no Wi-Fi IPv4 address, so not checked");
                return null;
            }
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                socket.SendTo(new byte[1], new IPEndPoint(target, DiscardPort));
                AppLog.Write($"local network ({why}): allowed (from {own})");
                return true;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.HostUnreachable)
            {
                AppLog.Write($"local network ({why}): not allowed yet. iOS asks once; if the answer was Don't Allow, " +
                    "turn it on in Settings › Privacy & Security › Local Network › Softphone.");
                return false;
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"local network ({why}): couldn't check: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The Wi-Fi interface's IPv4 address and the first address of its subnet (or the second, if
    /// the first is this phone's); also what <see cref="Bench"/> sends to.
    /// </summary>
    public static (IPAddress Own, IPAddress Target)? Target()
    {
        var wifi = NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up)
            .OrderByDescending(ni => ni.Name == "en0")
            .FirstOrDefault(ni => ni.Name == "en0" || ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
        var info = wifi?.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
        if (info == null) return null;

        uint own = ToUInt(info.Address);
        uint mask = 0;
        try { mask = ToUInt(info.IPv4Mask); } catch { }
        // A mask that isn't there or leaves no room for another host: take the usual /24.
        if (mask == 0 || ~mask < 3) mask = 0xFFFFFF00;
        uint first = (own & mask) + 1;
        if (first == own) first++;
        return (info.Address, FromUInt(first));
    }

    private static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static IPAddress FromUInt(uint v) => new([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
}
