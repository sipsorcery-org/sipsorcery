//-----------------------------------------------------------------------------
// Filename: SIPTransportDiagnostics.cs
//
// Description: Trace spans for SIP sends, recorded with System.Diagnostics.ActivitySource
// so that any listener, such as OpenTelemetry, can collect them. Nothing is recorded
// unless something has subscribed to the source.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace SIPSorcery.SIP
{
    internal static class SIPTransportDiagnostics
    {
        private static readonly ActivitySource Source = new ActivitySource(SIPTransport.ActivitySourceName);

        /// <summary>
        /// False until something subscribes to the source. Sends skip tracing entirely until then.
        /// </summary>
        internal static bool IsEnabled => Source.HasListeners();

        internal static Task<SocketError> TraceSendAsync(SIPRequest request, Func<Task<SocketError>> send) =>
            TraceSendAsync($"SIP send {request?.Method}", request?.Header, null, send);

        internal static Task<SocketError> TraceSendAsync(SIPResponse response, Func<Task<SocketError>> send) =>
            TraceSendAsync($"SIP send {response?.StatusCode}", response?.Header, response?.StatusCode, send);

        /// <summary>
        /// Runs a send inside a span that records its result. A result other than Success or
        /// InProgress, or an exception, marks the span as an error. Success leaves the status
        /// unset, as OpenTelemetry recommends for instrumentation libraries.
        /// </summary>
        private static async Task<SocketError> TraceSendAsync(string name, SIPHeader header, int? statusCode, Func<Task<SocketError>> send)
        {
            // Null when no listener samples this span; every use below allows for that.
            using var activity = Source.StartActivity(name, ActivityKind.Producer);

            if (activity?.IsAllDataRequested == true && header != null)
            {
                activity.SetTag("sip.call_id", header.CallId);
                activity.SetTag("sip.cseq", header.CSeq);
                activity.SetTag("sip.cseq_method", header.CSeqMethod.ToString());

                if (statusCode.HasValue)
                {
                    activity.SetTag("sip.status_code", statusCode.Value);
                }
            }

            try
            {
                var result = await send().ConfigureAwait(false);

                activity?.SetTag("sip.send_result", result.ToString());

                // InProgress means a DNS lookup was started and the transaction will send again.
                if (result != SocketError.Success && result != SocketError.InProgress)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, result.ToString());
                }

                return result;
            }
            catch (Exception excp)
            {
                activity?.SetStatus(ActivityStatusCode.Error, excp.Message);
                activity?.SetTag("exception.type", excp.GetType().FullName);
                throw;
            }
        }

        /// <summary>
        /// Adds the end points to the current send span once the transport has chosen a channel.
        /// Does nothing if the current activity isn't a SIP send span.
        /// </summary>
        internal static void SetEndPoints(SIPEndPoint local, SIPEndPoint remote)
        {
            var activity = Activity.Current;

            if (activity?.Source == Source && activity.IsAllDataRequested)
            {
                activity.SetTag("network.transport", remote.Protocol.ToString());
                activity.SetTag("network.peer.address", remote.Address?.ToString());
                activity.SetTag("network.peer.port", remote.Port);
                activity.SetTag("network.local.address", local?.Address?.ToString());
                activity.SetTag("network.local.port", local?.Port);
            }
        }
    }
}
