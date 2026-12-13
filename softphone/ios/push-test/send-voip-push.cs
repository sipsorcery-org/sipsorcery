#:property LangVersion=latest
#:property Nullable=enable
#:property ImplicitUsings=enable

// Sends the iOS softphone a VoIP push, as sipsorcery.com will for an incoming call (PLAN.md
// section 3, The push), so the phone's half of incoming calls can be tried before the server
// does push. Needs the team's APNs key (a .p8 from the Apple Developer account, with its key ID)
// and the phone's token (the app logs "push: VoIP token …"; Share log in Settings › Diagnostics).
//
//   dotnet run send-voip-push.cs -- --key AuthKey_ABC123DEFG.p8 --key-id ABC123DEFG --team DEF456GHIJ --token <hex>
//       [--from sip:alice@example.com] [--name Alice] [--to sip:bob@sipsorcery.com] [--video]
//       [--call-id <the INVITE's Call-ID>] [--bundle com.sipsorcery.softphone] [--sandbox] [--dry-run]
//
// TestFlight and App Store builds take pushes from APNs' production server, the default;
// --sandbox is for a development-signed build. --dry-run prints the request and checks the
// token's signature without sending it. With no --call-id the phone matches the push to the next
// INVITE, so a call placed to the phone directly (sip:<its address>:<port>) just before sending
// the push is answered on the push's call screen: the caller's INVITE is sent again until the
// phone has woken and opened its SIP port.

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
for (int i = 0; i < args.Length; i++)
{
    if (!args[i].StartsWith("--")) continue;
    var name = args[i][2..];
    if (name is "video" or "sandbox" or "dry-run") flags.Add(name);
    else if (i + 1 < args.Length) opts[name] = args[++i];
}
string? Opt(string name) => opts.TryGetValue(name, out var v) ? v : null;
string Need(string name) => Opt(name) ?? throw new ArgumentException($"--{name} is needed (see the top of send-voip-push.cs)");

try
{
    var keyPath = Need("key");
    var keyId = Need("key-id");
    var team = Need("team");
    var token = Need("token").Replace(" ", "").ToLowerInvariant();
    var bundle = Opt("bundle") ?? "com.sipsorcery.softphone";
    var host = flags.Contains("sandbox") ? "api.sandbox.push.apple.com" : "api.push.apple.com";

    // The provider token: an ES256 JWT with the key ID and team ID, signed with the .p8 key
    // (Apple's "Establishing a token-based connection to APNs"). Good for up to an hour.
    using var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(keyPath));
    static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    // (JSON by JsonObject: a file-based app is built for native AOT, which has no reflection.)
    static string Part(JsonObject o) => B64(Encoding.UTF8.GetBytes(o.ToJsonString()));
    var signedPart = Part(new JsonObject { ["alg"] = "ES256", ["kid"] = keyId }) + "."
        + Part(new JsonObject { ["iss"] = team, ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
    // .NET signs as r||s (IEEE P1363), which is what JWS wants for ES256.
    var signature = key.SignData(Encoding.ASCII.GetBytes(signedPart), HashAlgorithmName.SHA256);
    var jwt = signedPart + "." + B64(signature);

    // The payload the app reads (CallCenterPush.cs): every field optional.
    var call = new JsonObject();
    if (Opt("call-id") is { } callId) call["call-id"] = callId;
    if (Opt("from") is { } from) call["from"] = from;
    if (Opt("name") is { } displayName) call["name"] = displayName;
    if (Opt("to") is { } to) call["to"] = to;
    call["video"] = flags.Contains("video");
    var body = new JsonObject { ["sip"] = call }.ToJsonString();

    var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/3/device/{token}")
    {
        Version = HttpVersion.Version20,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
    request.Headers.Authorization = new AuthenticationHeaderValue("bearer", jwt);
    request.Headers.Add("apns-push-type", "voip");
    request.Headers.Add("apns-topic", bundle + ".voip");
    request.Headers.Add("apns-priority", "10");
    // Now or never: a call's push delivered late would ring for a call long gone.
    request.Headers.Add("apns-expiration", "0");

    Console.WriteLine($"POST https://{host}/3/device/{token[..Math.Min(8, token.Length)]}…  topic {bundle}.voip");
    Console.WriteLine($"payload {body}");
    if (flags.Contains("dry-run"))
    {
        bool valid = key.VerifyData(Encoding.ASCII.GetBytes(signedPart), signature, HashAlgorithmName.SHA256);
        Console.WriteLine($"provider token {jwt[..Math.Min(40, jwt.Length)]}… ({(valid ? "signature checks out" : "SIGNATURE DOESN'T CHECK OUT")}); not sent (--dry-run)");
        return valid ? 0 : 1;
    }

    using var http = new HttpClient();
    using var response = await http.SendAsync(request);
    var reply = await response.Content.ReadAsStringAsync();
    var apnsId = response.Headers.TryGetValues("apns-id", out var ids) ? ids.First() : "-";
    Console.WriteLine($"{(int)response.StatusCode} {response.StatusCode} (apns-id {apnsId}) {reply}");
    // APNs' usual refusals, in plain words.
    if (reply.Contains("BadDeviceToken")) Console.WriteLine("The token isn't for this server: a TestFlight build wants production (no --sandbox), a development build --sandbox.");
    else if (reply.Contains("InvalidProviderToken")) Console.WriteLine("APNs didn't accept the key: check --key-id and --team, and that the key has Apple Push Notifications.");
    else if (reply.Contains("DeviceTokenNotForTopic") || reply.Contains("TopicDisallowed")) Console.WriteLine("The token isn't for this app's VoIP topic: check --bundle.");
    else if (reply.Contains("Unregistered")) Console.WriteLine("The app's no longer on that phone, or its token changed: take the latest from its log.");
    return response.IsSuccessStatusCode ? 0 : 1;
}
catch (Exception ex) when (ex is ArgumentException or IOException or CryptographicException or HttpRequestException)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
