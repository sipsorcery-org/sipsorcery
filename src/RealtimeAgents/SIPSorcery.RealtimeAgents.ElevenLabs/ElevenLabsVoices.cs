//-----------------------------------------------------------------------------
// Filename: ElevenLabsVoices.cs
//
// Description: The voices an ElevenLabs account can speak with. The API only
// speaks with a voice that's on the account: its own, the default voices, and
// Voice Library voices once they're added to it (My Voices). Any other voice id
// fails with "voice_not_found", on a call's first sentence. These look a voice
// up before then, and list the ones the account has.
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
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SIPSorcery.RealtimeAgents.ElevenLabs;

/// <summary>A voice on an ElevenLabs account.</summary>
/// <param name="VoiceId">The id to speak with.</param>
/// <param name="Name">Its name, e.g. "Callum - Husky Trickster"; the id if it has none.</param>
/// <param name="Category">premade, cloned, generated or professional; null if not given.</param>
/// <param name="Gender">Its gender label; null if it has none.</param>
public sealed record ElevenLabsVoice(string VoiceId, string Name, string? Category, string? Gender)
{
    /// <summary>The name and the id, e.g. "Callum - Husky Trickster (fs2OqxduwXgp9foh2xjK)".</summary>
    public override string ToString() => Name == VoiceId ? VoiceId : $"{Name} ({VoiceId})";
}

/// <summary>
/// The voices an ElevenLabs account can speak with. The API only speaks with a voice that's
/// on the account: its own, the default voices, and Voice Library voices once they're added
/// to it (My Voices). Any other voice id fails with "voice_not_found" on a call's first
/// sentence, so look the voice up at startup instead. Both calls need a key with the
/// voices_read permission, and neither uses any credits.
/// </summary>
public static class ElevenLabsVoices
{
    /// <summary>The most voices the API returns a page.</summary>
    private const int MAX_PAGE_SIZE = 100;

    /// <summary>
    /// The voice <paramref name="voiceId"/>, by default the options' <see cref="ElevenLabsOptions.VoiceId"/>,
    /// or null if the account doesn't have it.
    /// </summary>
    /// <exception cref="HttpRequestException">Any other refusal: a key without the voices_read
    /// permission gets 401.</exception>
    public static async Task<ElevenLabsVoice?> GetAsync(ElevenLabsOptions options, string? voiceId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        voiceId ??= options.VoiceId;

        using var json = await GetJsonAsync(options, $"/v1/voices/{Uri.EscapeDataString(voiceId)}", "voice lookup",
            cancellationToken).ConfigureAwait(false);
        return json == null ? null : Parse(json.RootElement) ?? new ElevenLabsVoice(voiceId, voiceId, null, null);
    }

    /// <summary>
    /// The account's voices, up to <paramref name="max"/> of them: its own, the default voices
    /// and those added from the Voice Library. With <paramref name="gender"/>, only the voices
    /// with that gender label ("male", "female").
    /// </summary>
    /// <exception cref="HttpRequestException">ElevenLabs refused: a key without the voices_read
    /// permission gets 401.</exception>
    public static async Task<IReadOnlyList<ElevenLabsVoice>> ListAsync(ElevenLabsOptions options, string? gender = null,
        int max = MAX_PAGE_SIZE, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var voices = new List<ElevenLabsVoice>();
        string? pageToken = null;
        while (voices.Count < max)
        {
            var query = $"/v2/voices?page_size={Math.Min(max - voices.Count, MAX_PAGE_SIZE)}";
            if (!string.IsNullOrWhiteSpace(gender))
            {
                query += $"&gender={Uri.EscapeDataString(gender)}";
            }
            if (pageToken != null)
            {
                query += $"&next_page_token={Uri.EscapeDataString(pageToken)}";
            }

            using var json = await GetJsonAsync(options, query, "voice listing", cancellationToken).ConfigureAwait(false)
                ?? throw new HttpRequestException("ElevenLabs voice listing failed with 404 Not Found.", null, HttpStatusCode.NotFound);
            var page = json.RootElement;
            if (page.ValueKind != JsonValueKind.Object || !page.TryGetProperty("voices", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            foreach (var item in list.EnumerateArray())
            {
                if (Parse(item) is { } voice && voices.Count < max)
                {
                    voices.Add(voice);
                }
            }

            pageToken = Text(page, "next_page_token");
            if (!(page.TryGetProperty("has_more", out var hasMore) && hasMore.ValueKind == JsonValueKind.True) || pageToken == null)
            {
                break;
            }
        }
        return voices;
    }

    /// <summary>The response to a GET, as JSON; null for a 404.</summary>
    private static async Task<JsonDocument?> GetJsonAsync(ElevenLabsOptions options, string pathAndQuery, string what,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ElevenLabsApi.Https(options, pathAndQuery));
        request.Headers.Add("xi-api-key", options.ApiKey);

        using var response = await ElevenLabsApi.Http(options).SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        if (!response.IsSuccessStatusCode)
        {
            throw await ElevenLabsApi.ErrorAsync(response, what, cancellationToken).ConfigureAwait(false);
        }

        using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException excp)
        {
            throw new HttpRequestException($"ElevenLabs {what} returned something that isn't JSON: {excp.Message}", excp);
        }
    }

    private static ElevenLabsVoice? Parse(JsonElement voice)
    {
        if (Text(voice, "voice_id") is not { } voiceId)
        {
            return null;
        }
        var gender = voice.TryGetProperty("labels", out var labels) ? Text(labels, "gender") : null;
        return new ElevenLabsVoice(voiceId, Text(voice, "name") ?? voiceId, Text(voice, "category"), gender);
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;
}
