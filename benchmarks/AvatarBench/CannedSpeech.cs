//-----------------------------------------------------------------------------
// Filename: CannedSpeech.cs
//
// Description: The engines the bench gives its AgentSession: a synthesiser
// that plays the canned lines (and speaks typed text with the local voice, or
// babbles it), and a chat client that is never asked anything, since the
// bench has no recogniser and only ever uses Say.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using SIPSorcery.RealtimeAgents;

namespace AvatarBench;

/// <summary>
/// Plays a canned line when asked for its text, in 100 ms segments as a
/// streaming synthesiser would. Anything else is spoken by the voice, or
/// babbled when there isn't one.
/// </summary>
public sealed class CannedSynthesizer : ISpeechSynthesizer, IWarmable
{
    private const int SEGMENT_MS = 100;

    private readonly Dictionary<string, CannedLine> _byText;
    private readonly ISpeechSynthesizer? _voice;

    public CannedSynthesizer(IEnumerable<CannedLine> lines, ISpeechSynthesizer? voice)
    {
        _byText = lines.GroupBy(l => l.Text.Trim()).ToDictionary(g => g.Key, g => g.First());
        _voice = voice;
    }

    public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!_byText.ContainsKey(text.Trim()) && _voice != null)
        {
            await foreach (var segment in _voice.SynthesizeAsync(text, cancellationToken).ConfigureAwait(false))
            {
                yield return segment;
            }
            yield break;
        }

        var (pcm, rate) = _byText.TryGetValue(text.Trim(), out var line) ? (line.Pcm, line.RateHz) : Babble.Make(text);

        int step = rate * SEGMENT_MS / 1000;
        for (int offset = 0; offset < pcm.Length; offset += step)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new AudioSegment(pcm.AsMemory(offset, Math.Min(step, pcm.Length - offset)), rate);
        }
    }

    /// <summary>The session warms its engines as a call starts; the voice's first line is the slow one.</summary>
    public Task WarmUpAsync(CancellationToken cancellationToken = default) =>
        _voice is IWarmable warmable ? warmable.WarmUpAsync(cancellationToken) : Task.CompletedTask;

    public void Dispose()
    {
    }
}

/// <summary>The cascade needs a chat client; with no recogniser this one is never called.</summary>
public sealed class NoChatClient : IChatClient
{
    private const string REPLY = "The avatar bench has no model; it only says its canned lines.";

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, REPLY)));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, REPLY);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
