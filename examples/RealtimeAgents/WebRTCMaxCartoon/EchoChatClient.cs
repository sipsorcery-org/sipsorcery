//-----------------------------------------------------------------------------
// Filename: EchoChatClient.cs
//
// Description: The stand-in model for when none is configured: the reply is
// the caller's own words, so the avatar still says something.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created (as ChatClients.cs), from AvatarPipeline's
//                              LocalLlmClient, as Microsoft.Extensions.AI chat clients.
// 30 Nov 2026  Aaron Clauson   Renamed. The OpenAI-compatible client gave way to
//                              Microsoft.Extensions.AI.OpenAI (see Program.cs).
// 02 Dec 2026  Aaron Clauson   Copied into WebRTCMaxHeadroomCartoon.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace demo;

/// <summary>
/// The "model" when none is configured: it replies with the caller's last words, so the
/// avatar still talks back.
/// </summary>
public sealed class EchoChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, LastCallerText(messages))));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, LastCallerText(messages));
    }

    public object GetService(Type serviceType, object serviceKey = null) =>
        serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private static string LastCallerText(IEnumerable<ChatMessage> messages) =>
        messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
}
