//-----------------------------------------------------------------------------
// Filename: ElevenLabsVoices.cs
//
// Description: The voices an ElevenLabs account can speak with. The API only
// speaks with a voice that's on the account: its own, the default voices, and
// Voice Library voices once they're added to it (My Voices). Any other voice id
// fails with "voice_not_found", on a call's first sentence. These look a voice
// up before then, check the account can speak with it, list the account's
// voices, and find one of them that speaks.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Dec 2026  Aaron Clauson   Created.
// 02 Dec 2026  Aaron Clauson   voice_not_found is "not on the account" whatever the
//                              status (the lookup answers 400); CanSpeakAsync and
//                              FindSpeakingVoiceAsync.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SIPSorcery.RealtimeAgents.ElevenLabs;

/// <summary>A voice on an ElevenLabs account.</summary>
/// <param name="VoiceId">The id to speak with.</param>
/// <param name="Name">Its name, e.g. "Eldrin - Crisp British Baritone"; the id if it has none.</param>
/// <param name="Category">premade, cloned, generated or professional; null if not given.</param>
/// <param name="Gender">Its gender label; null if it has none.</param>
public sealed record ElevenLabsVoice(string VoiceId, string Name, string? Category, string? Gender)
{
    /// <summary>The name and the id, e.g. "Eldrin - Crisp British Baritone (6WwXjDDEMyNmFG95zycZ)".</summary>
    public override string ToString() => Name == VoiceId ? VoiceId : $"{Name} ({VoiceId})";
}

/// <summary>
/// The voices an ElevenLabs account can speak with. The API only speaks with a voice that's
/// on the account: its own, the default voices, and Voice Library voices once they're added
/// to it (My Voices), and some Library voices only on a paid plan. Any other voice fails on a
/// call's first sentence, so check the voice at startup instead. Looking voices up and listing
/// them need a key with the voices_read permission and use no credits; checking that a voice
/// speaks uses a few characters.
/// </summary>
public static class ElevenLabsVoices
{
    /// <summary>The most voices the API returns a page.</summary>
    private const int MAX_PAGE_SIZE = 100;

    /// <summary>ElevenLabs' code for a voice the account doesn't have; the lookup sends it with a 400.</summary>
    private const string VOICE_NOT_FOUND = "voice_not_found";

    /// <summary>What <see cref="CanSpeakAsync"/> says: short, to cost little.</summary>
    private const string CHECK_TEXT = "Hi.";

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
                ?? throw new HttpRequestException("ElevenLabs voice listing failed: not found.", null, HttpStatusCode.NotFound);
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

    /// <summary>
    /// Whether the account can speak with the voice <paramref name="voiceId"/>, by default the
    /// options' <see cref="ElevenLabsOptions.VoiceId"/>: it says "Hi." with it, over HTTP with the
    /// options' model, and drops the audio. That's a few characters of credit. It's the sure
    /// check: a voice can be on the account and still be refused (some Voice Library voices
    /// need a paid plan).
    /// </summary>
    /// <returns>False if ElevenLabs refused the voice.</returns>
    /// <exception cref="HttpRequestException">A refusal that isn't about the voice: the key
    /// (401), the quota or the rate (429), or the service (5xx).</exception>
    public static async Task<bool> CanSpeakAsync(ElevenLabsOptions options, string? voiceId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        voiceId ??= options.VoiceId;

        var uri = ElevenLabsApi.Https(options,
            $"/v1/text-to-speech/{Uri.EscapeDataString(voiceId)}?output_format={ElevenLabsApi.PcmFormat}");
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(new { text = CHECK_TEXT, model_id = options.SpeechModel }),
        };
        request.Headers.Add("xi-api-key", options.ApiKey);

        using var response = await ElevenLabsApi.Http(options).SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        var body = await ElevenLabsApi.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        if (IsAboutTheVoice(response.StatusCode, ElevenLabsApi.ErrorCode(body)))
        {
            return false;
        }
        throw ElevenLabsApi.Error(response, "text-to-speech", body);
    }

    /// <summary>
    /// One of the account's voices it can speak with, other than the options' own
    /// <see cref="ElevenLabsOptions.VoiceId"/>; null if none of those tried would. Voices with the
    /// gender label <paramref name="gender"/> are tried first, and the default voices and the
    /// account's own before Voice Library ones. Each try is a <see cref="CanSpeakAsync"/>, a few
    /// characters of credit, and there are at most <paramref name="maxTries"/>.
    /// </summary>
    /// <exception cref="HttpRequestException">The voices can't be listed (a key without the
    /// voices_read permission gets 401), or a refusal that isn't about the voice.</exception>
    public static async Task<ElevenLabsVoice?> FindSpeakingVoiceAsync(ElevenLabsOptions options, string? gender = null,
        int maxTries = 3, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var voices = await ListAsync(options, cancellationToken: cancellationToken).ConfigureAwait(false);
        var candidates = voices
            .Where(v => v.VoiceId != options.VoiceId)
            .OrderBy(v => gender != null && string.Equals(v.Gender, gender, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(v => v.Category switch { "premade" => 0, "generated" => 1, "cloned" => 2, _ => 3 })
            .Take(Math.Max(0, maxTries));

        foreach (var voice in candidates)
        {
            if (await CanSpeakAsync(options, voice.VoiceId, cancellationToken).ConfigureAwait(false))
            {
                return voice;
            }
        }
        return null;
    }

    /// <summary>
    /// Whether a refusal is about the voice, so that another voice might do: any 4xx but the
    /// key's (401) and the quota's or rate's (429), or anything with a voice code.
    /// </summary>
    private static bool IsAboutTheVoice(HttpStatusCode status, string? code) =>
        code?.Contains("voice", StringComparison.OrdinalIgnoreCase) == true ||
        ((int)status >= 400 && (int)status < 500 && status != HttpStatusCode.Unauthorized && status != HttpStatusCode.TooManyRequests);

    /// <summary>The response to a GET, as JSON; null for a 404 or a voice_not_found.</summary>
    private static async Task<JsonDocument?> GetJsonAsync(ElevenLabsOptions options, string pathAndQuery, string what,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ElevenLabsApi.Https(options, pathAndQuery));
        request.Headers.Add("xi-api-key", options.ApiKey);

        using var response = await ElevenLabsApi.Http(options).SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await ElevenLabsApi.ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound || ElevenLabsApi.ErrorCode(body) == VOICE_NOT_FOUND)
            {
                return null;
            }
            throw ElevenLabsApi.Error(response, what, body);
        }

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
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
