//-----------------------------------------------------------------------------
// Filename: IceServerTls.cs
//
// Description: The --insecure option of the verbs that can reach a STUN or TURN
// server over TLS (a stuns: or turns: URL), and the certificate check it stands
// for. By default the library accepts a server's certificate only if it is valid
// for the host name in the URL and chains to a trusted root; --insecure accepts
// any, for a test server with a self signed certificate.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.CommandLine;
using System.Net.Security;

namespace SIPSorcery.Cli.Common;

public static class IceServerTls
{
    public static Option<bool> CreateInsecureOption() => new("--insecure")
    {
        Description = "Accept any certificate from a stuns: or turns: server, for a test server with a self signed certificate."
    };

    /// <summary>
    /// The check of a STUN or TURN server's certificate: null for the library's default, or, with
    /// --insecure, one that accepts any certificate.
    /// </summary>
    public static RemoteCertificateValidationCallback? CertificateValidation(bool insecure) =>
        insecure ? (_, _, _, _) => true : null;
}
