//-----------------------------------------------------------------------------
// Filename: Signalling.cs
//
// Description: Carries descriptions and candidates between the browser and the
// SIPSorcery peer connection, the way an application's signalling would.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;

namespace SIPSorcery.BrowserTests
{
    /// <summary>Which peer connection makes an offer.</summary>
    public enum Side
    {
        Browser,
        Sipsorcery
    }

    /// <summary>An offer and the answer to it, as each side sent them.</summary>
    public sealed record Exchange(Side Offerer, RTCSessionDescriptionInit Offer, RTCSessionDescriptionInit Answer)
    {
        public SdpView OfferView => new SdpView(Offer.sdp);
        public SdpView AnswerView => new SdpView(Answer.sdp);
    }

    /// <summary>
    /// The signalling between the two peer connections. The test calls these where an application's
    /// signalling would deliver something, so the order of every step is the test's.
    /// </summary>
    public sealed class Signalling
    {
        private readonly BrowserPeer _browser;
        private readonly SipPeer _sip;
        private readonly ILogger _logger;
        private readonly List<object?> _toBrowser = new List<object?>();

        /// <summary>Every exchange so far, in order.</summary>
        public List<Exchange> Exchanges { get; } = new List<Exchange>();

        /// <summary>Whether SIPSorcery leaves its candidates out of its descriptions, so they all go by trickle.</summary>
        public bool SipTrickleOnly { get; set; }

        /// <summary>Whether candidates are passed on as they're gathered. Off for tests of signalling without trickle.</summary>
        public bool Trickle { get; set; } = true;

        public Signalling(BrowserPeer browser, SipPeer sip, ILogger logger)
        {
            _browser = browser;
            _sip = sip;
            _logger = logger;
        }

        public void LogDescription(Side from, RTCSessionDescriptionInit description) =>
            _logger.LogInformation("{From} {Type} (exchange {Exchange}):\n{Sdp}", from, description.type, Exchanges.Count + 1, description.sdp);

        public static Side Other(Side side) => side == Side.Browser ? Side.Sipsorcery : Side.Browser;

        /// <summary>
        /// One offer/answer exchange. <paramref name="beforeAnswer"/> runs on the answering side
        /// between the offer arriving and the answer being created: where an application adds the
        /// tracks it answers a new m-line with.
        /// </summary>
        public async Task<Exchange> NegotiateAsync(Side offerer, Func<Task>? beforeAnswer = null)
        {
            if (offerer == Side.Browser)
            {
                var offer = _browser.SetLocal(_browser.CreateOffer());
                LogDescription(Side.Browser, offer);
                _sip.SetRemote(offer);
                if (beforeAnswer != null)
                {
                    await beforeAnswer().ConfigureAwait(false);
                }
                var answer = _sip.CreateAnswer(trickleOnly: SipTrickleOnly);
                LogDescription(Side.Sipsorcery, answer);
                await _sip.SetLocalAsync(answer).ConfigureAwait(false);
                _browser.SetRemote(answer);
                return Record(new Exchange(offerer, offer, answer));
            }
            else
            {
                var offer = _sip.CreateOffer(trickleOnly: SipTrickleOnly);
                LogDescription(Side.Sipsorcery, offer);
                await _sip.SetLocalAsync(offer).ConfigureAwait(false);
                _browser.SetRemote(offer);
                if (beforeAnswer != null)
                {
                    await beforeAnswer().ConfigureAwait(false);
                }
                var answer = _browser.SetLocal(_browser.CreateAnswer());
                LogDescription(Side.Browser, answer);
                _sip.SetRemote(answer);
                return Record(new Exchange(offerer, offer, answer));
            }
        }

        /// <summary>Records an exchange the test made itself, step by step.</summary>
        public Exchange Record(Exchange exchange)
        {
            Exchanges.Add(exchange);
            return exchange;
        }

        /// <summary>
        /// Passes on the candidates each side has gathered since the last call. The browser's go to
        /// SIPSorcery at once; SIPSorcery's wait until the browser has a remote description, which it
        /// needs before it can take a candidate.
        /// </summary>
        public void RelayCandidates()
        {
            var fromBrowser = _browser.TakeCandidates();
            var fromSip = _sip.TakeCandidates();
            if (!Trickle)
            {
                return;
            }

            foreach (var candidate in fromBrowser)
            {
                _sip.Pc.addIceCandidate(ToInit(candidate));
            }

            foreach (var candidate in fromSip)
            {
                _toBrowser.Add(candidate == null ? null : JsonSerializer.Deserialize<JsonElement>(candidate.toJSON()));
            }

            if (_browser.HasRemoteDescription && _toBrowser.Count > 0)
            {
                foreach (var candidate in _toBrowser)
                {
                    _browser.AddCandidate(candidate);
                }
                _toBrowser.Clear();
            }
        }

        private static RTCIceCandidateInit ToInit(JsonElement? candidate)
        {
            if (candidate == null)
            {
                // End-of-candidates.
                return new RTCIceCandidateInit { candidate = string.Empty };
            }

            var c = candidate.Value;
            return new RTCIceCandidateInit
            {
                candidate = c.TryGetProperty("candidate", out var text) ? text.GetString() : null,
                sdpMid = c.TryGetProperty("sdpMid", out var mid) && mid.ValueKind == JsonValueKind.String ? mid.GetString() : null,
                sdpMLineIndex = c.TryGetProperty("sdpMLineIndex", out var index) && index.ValueKind == JsonValueKind.Number ? index.GetUInt16() : (ushort)0,
                usernameFragment = c.TryGetProperty("usernameFragment", out var ufrag) && ufrag.ValueKind == JsonValueKind.String ? ufrag.GetString() : null
            };
        }

        /// <summary>
        /// Relays candidates until both sides are connected, and fails if either side fails or it takes
        /// longer than <paramref name="timeoutMs"/>.
        /// </summary>
        public async Task WaitConnectedAsync(int timeoutMs = 20000)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                RelayCandidates();
                var browserState = _browser.State();
                var sipState = _sip.Pc.connectionState;

                if (browserState.ConnectionState == "connected" && sipState == RTCPeerConnectionState.connected)
                {
                    return;
                }
                if (browserState.ConnectionState is "failed" or "closed" || sipState is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed)
                {
                    throw new TimeoutException($"Not connected: the browser is {browserState.ConnectionState} (ICE {browserState.IceConnectionState}), SIPSorcery {sipState} (ICE {_sip.Pc.iceConnectionState}).");
                }
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException($"Not connected after {timeoutMs} ms: the browser is {browserState.ConnectionState} (ICE {browserState.IceConnectionState}), SIPSorcery {sipState} (ICE {_sip.Pc.iceConnectionState}).");
                }
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Relays candidates for a while, for checks that need media to have been flowing (or not)
        /// for that long.
        /// </summary>
        public async Task RunAsync(int milliseconds)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                RelayCandidates();
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Relays candidates until a condition holds, and fails with what <paramref name="describe"/>
        /// says if it doesn't within the time.
        /// </summary>
        public async Task UntilAsync(Func<bool> condition, Func<string> describe, int timeoutMs = 10000)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException($"After {timeoutMs} ms: {describe()}");
                }
                RelayCandidates();
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }
}
