//-----------------------------------------------------------------------------
// Filename: RelaySettings.cs
//
// Description: The TURN servers a verb's own peer connections should use, from
// its --turn, --relay-only and --insecure options. With --relay-only and no --turn
// server, Cloudflare TURN is used if its credentials are available.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Jan 2027	Aaron Clauson	Created, Wexford, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Common;

/// <summary>The Cloudflare TURN key that short lived credentials are requested with, and the server URL they are for.</summary>
public sealed record CloudflareTurnKey(string KeyId, string Token, string Url);

/// <summary>Either a list of TURN servers or a Cloudflare TURN key, never both.</summary>
public sealed record RelaySettings(IReadOnlyList<RTCIceServer> TurnServers, bool RelayOnly, bool Insecure,
    CloudflareTurnKey? Cloudflare = null)
{
    private const string CLOUDFLARE_STUN_URL = "stun:stun.cloudflare.com:3478";

    /// <summary>
    /// How long the Cloudflare credentials are good for. An allocation cannot be refreshed once its
    /// credentials expire, so this has to outlast a viewer rather than just the connection's set up.
    /// </summary>
    private const int CLOUDFLARE_TTL_SECONDS = 86400;

    private const int CLOUDFLARE_FETCH_TIMEOUT_SECONDS = 10;

    /// <summary>
    /// Parses the --turn values, each "turn:host[:port][?transport=tcp];username;password" (or turns:).
    /// The settings are null, without an error, when no TURN server was given. With relayOnly and no
    /// TURN server the Cloudflare credentials are used, and not having them is an error.
    /// </summary>
    public static bool TryParse(IReadOnlyList<string> turnServers, bool relayOnly, bool insecure,
        string? cloudflareKeyId, string? cloudflareToken, string cloudflareTransport,
        out RelaySettings? settings, out string? error)
    {
        settings = null;
        error = null;

        if (turnServers.Count == 0)
        {
            if (!relayOnly)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(cloudflareKeyId) || string.IsNullOrWhiteSpace(cloudflareToken))
            {
                error = "--relay-only requires a --turn server, or Cloudflare TURN credentials in the " +
                        "CLOUDFLARE_TURN_KEY_ID and CLOUDFLARE_API_TOKEN environment variables.";
                return false;
            }

            if (!CloudflareTurn.TryResolveTurnUrl(cloudflareTransport, out string cloudflareUrl, out error))
            {
                return false;
            }

            settings = new RelaySettings([], relayOnly, insecure, new CloudflareTurnKey(cloudflareKeyId, cloudflareToken, cloudflareUrl));
            return true;
        }

        var servers = new List<RTCIceServer>();
        foreach (string turn in turnServers)
        {
            // At most three fields, so a password can contain a semicolon.
            string[] fields = turn.Split(';', 3);
            string url = fields[0].Trim();

            if (fields.Length != 3 || !IsTurnUrl(url))
            {
                // Only the URL is repeated back: the other fields are credentials.
                error = $"Could not parse TURN server \"{url}\". Expected format \"turn:host[:port];username;password\".";
                return false;
            }

            servers.Add(new RTCIceServer
            {
                urls = url,
                username = fields[1],
                credential = fields[2],
                credentialType = RTCIceCredentialType.password
            });
        }

        settings = new RelaySettings(servers, relayOnly, insecure);
        return true;
    }

    /// <summary>The TURN server URLs, for messages.</summary>
    public string Describe() => Cloudflare != null
        ? $"Cloudflare {Cloudflare.Url}"
        : string.Join(", ", TurnServers.Select(x => x.urls));

    /// <summary>
    /// Gets the TURN servers for one peer connection, which for Cloudflare means requesting fresh
    /// credentials. Exactly one of the results is null.
    /// </summary>
    public async Task<(IReadOnlyList<RTCIceServer>? Servers, string? Error)> GetServersAsync(ILogger logger, CancellationToken ct)
    {
        if (Cloudflare == null)
        {
            return (TurnServers, null);
        }

        var fetch = await CloudflareTurn.FetchIceServerAsync(Cloudflare.KeyId, Cloudflare.Token, CLOUDFLARE_TTL_SECONDS,
            Cloudflare.Url, CLOUDFLARE_FETCH_TIMEOUT_SECONDS, logger, ct).ConfigureAwait(false);

        return fetch.IceServer != null
            ? ([fetch.IceServer], null)
            : (null, $"Could not get Cloudflare TURN credentials: {fetch.Error}");
    }

    public RTCConfiguration ToConfiguration(IReadOnlyList<RTCIceServer> servers, int gatherTimeoutMs) => new()
    {
        iceServers = servers.ToList(),
        iceTransportPolicy = RelayOnly ? RTCIceTransportPolicy.relay : RTCIceTransportPolicy.all,
        X_GatherTimeoutMs = gatherTimeoutMs,
        X_IceServerCertificateValidation = IceServerTls.CertificateValidation(Insecure)
    };

    /// <summary>
    /// The first TURN server's address as a stun: URL, for the far end to find its public address with.
    /// A turns: or TCP server's port is not a UDP STUN one, so those get the default port.
    /// </summary>
    public string StunUrl
    {
        get
        {
            if (Cloudflare != null)
            {
                return CLOUDFLARE_STUN_URL;
            }

            var uri = STUNUri.ParseSTUNUri(TurnServers[0].urls);
            bool isUdp = uri.Scheme == STUNSchemesEnum.turn && uri.Transport == STUNProtocolsEnum.udp;
            return isUdp ? $"stun:{uri.Host}:{uri.Port}" : $"stun:{uri.Host}";
        }
    }

    private static bool IsTurnUrl(string url)
    {
        if (!url.StartsWith("turn:", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("turns:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(url[(url.IndexOf(':') + 1)..]) &&
            STUNUri.TryParse(url, out var uri) && !string.IsNullOrWhiteSpace(uri.Host);
    }
}
