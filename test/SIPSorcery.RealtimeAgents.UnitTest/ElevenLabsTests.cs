//-----------------------------------------------------------------------------
// Filename: ElevenLabsTests.cs
//
// Description: Tests for the ElevenLabs engines, against a fake HTTP handler
// and a local WebSocket server playing the API's part.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created.
// 02 Dec 2026  Aaron Clauson   The voice lookup and listing.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents.ElevenLabs;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public class ElevenLabsTests
{
    private const string KEY = "test-key";

    [Fact]
    public async Task SynthesizerPostsTheTextAndStreamsThePcm()
    {
        var pcm = Enumerable.Range(0, 5000).Select(i => (short)(i * 7 - 9000)).ToArray();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes(pcm)) });
        using var synthesizer = new ElevenLabsSpeechSynthesizer(Options(handler));

        var segments = await Collect(synthesizer.SynthesizeAsync("Hello there."));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.test/v1/text-to-speech/voice-1?output_format=pcm_16000", request.Uri);
        Assert.Equal(KEY, request.ApiKey);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("Hello there.", body.RootElement.GetProperty("text").GetString());
        Assert.Equal("tts-model", body.RootElement.GetProperty("model_id").GetString());

        // 100 ms segments at 16 kHz, then the rest.
        Assert.Equal(new[] { 1600, 1600, 1600, 200 }, segments.Select(s => s.Pcm16.Length));
        Assert.All(segments, s => Assert.Equal(16000, s.SampleRateHz));
        Assert.Equal(pcm, segments.SelectMany(s => s.Pcm16.ToArray()));
    }

    [Fact]
    public async Task SynthesizerThrowsWhatTheApiSaid()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"detail\":\"invalid_api_key\"}") });
        using var synthesizer = new ElevenLabsSpeechSynthesizer(Options(handler));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Collect(synthesizer.SynthesizeAsync("Hello.")));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Contains("invalid_api_key", error.Message);
    }

    [Fact]
    public async Task RecognizerSendsEachUtteranceAsAWav()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"text\":\" Hello there. \",\"language_code\":\"en\"}") });
        using var recognizer = new ElevenLabsSpeechRecognizer(Options(handler));
        var heard = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        recognizer.OnUtterance += text => heard.TrySetResult(text);
        await recognizer.StartAsync();

        // A second of speech at 48 kHz, then silence to end it.
        var audio = Enumerable.Range(0, 48000).Select(i => (short)(3000 * Math.Sin(2 * Math.PI * 300 * i / 48000.0)))
            .Concat(new short[48000]).ToArray();
        for (int i = 0; i < audio.Length; i += 960)
        {
            recognizer.WriteAudio(audio.AsSpan(i, 960), 48000);
        }

        Assert.Equal("Hello there.", await heard.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.test/v1/speech-to-text", request.Uri);
        Assert.Equal(KEY, request.ApiKey);
        Assert.Contains("name=model_id", request.Body);
        Assert.Contains("stt-model", request.Body);

        // The WAV: RIFF, mono 16-bit PCM at 16 kHz.
        var wav = ElevenLabsSpeechRecognizer.ToWav(new short[] { 1, -2, 3 }, 16000);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(wav, 8, 8));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(6, BitConverter.ToInt32(wav, 40));
        Assert.Equal(new short[] { 1, -2, 3 }, Enumerable.Range(0, 3).Select(i => BitConverter.ToInt16(wav, 44 + i * 2)));
        Assert.Contains("RIFF", request.Body);
    }

    [Fact]
    public async Task StreamingSynthesizerSendsTheTextAsItComes()
    {
        var received = new ConcurrentQueue<string>();
        string? query = null;
        string? key = null;
        await using var server = await WebSocketServer.StartAsync(async (context, ws) =>
        {
            query = context.Request.Path + context.Request.QueryString;
            key = context.Request.Headers["xi-api-key"];

            // Audio for each sentence as it arrives, then the end.
            int sentences = 0;
            while (true)
            {
                var message = await WebSocketServer.ReceiveAsync(ws);
                if (message == null) { break; }
                received.Enqueue(message);
                var text = JsonDocument.Parse(message).RootElement.GetProperty("text").GetString();
                if (text == "")
                {
                    await WebSocketServer.SendAsync(ws, new { audio = (string?)null, isFinal = true });
                    break;
                }
                if (text!.Trim().Length > 0)
                {
                    sentences++;
                    await WebSocketServer.SendAsync(ws, new { audio = Convert.ToBase64String(Bytes(Enumerable.Repeat((short)sentences, 800).ToArray())), isFinal = (bool?)null });
                }
            }
        });

        using var synthesizer = new ElevenLabsStreamingSpeechSynthesizer(Options(null, server.BaseUri));
        var segments = await Collect(synthesizer.SynthesizeAsync(Sentences("Hello there.", "How are you?")));

        Assert.Equal("/v1/text-to-speech/voice-1/stream-input?model_id=tts-model&output_format=pcm_16000", query);
        Assert.Equal(KEY, key);
        var texts = received.Select(m => JsonDocument.Parse(m).RootElement.GetProperty("text").GetString()).ToArray();
        Assert.Equal(new[] { " ", "Hello there. ", "How are you? ", "" }, texts);
        Assert.True(JsonDocument.Parse(received.First()).RootElement.TryGetProperty("voice_settings", out _));

        Assert.Equal(2, segments.Count);
        Assert.Equal(Enumerable.Repeat((short)1, 800), segments[0].Pcm16.ToArray());
        Assert.Equal(Enumerable.Repeat((short)2, 800), segments[1].Pcm16.ToArray());
        Assert.All(segments, s => Assert.Equal(16000, s.SampleRateHz));
    }

    [Fact]
    public async Task StreamingSynthesizerThrowsAnApiError()
    {
        await using var server = await WebSocketServer.StartAsync(async (_, ws) =>
        {
            await WebSocketServer.ReceiveAsync(ws);
            await WebSocketServer.SendAsync(ws, new { error = "quota_exceeded", message = "No characters left." });
            await WebSocketServer.ReceiveAsync(ws);
        });

        using var synthesizer = new ElevenLabsStreamingSpeechSynthesizer(Options(null, server.BaseUri));
        var error = await Assert.ThrowsAsync<WebSocketException>(() => Collect(synthesizer.SynthesizeAsync("Hello.")));
        Assert.Contains("quota_exceeded", error.Message);
    }

    [Fact]
    public async Task RealtimeRecognizerStreamsAudioAndRaisesTranscripts()
    {
        var chunks = new ConcurrentQueue<JsonElement>();
        string? query = null;
        var gotAudio = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await WebSocketServer.StartAsync(async (context, ws) =>
        {
            query = context.Request.Path + context.Request.QueryString;
            await WebSocketServer.SendAsync(ws, new { message_type = "session_started" });

            int samples = 0;
            while (samples < 3200)
            {
                var message = await WebSocketServer.ReceiveAsync(ws);
                if (message == null) { return; }
                var root = JsonDocument.Parse(message).RootElement.Clone();
                chunks.Enqueue(root);
                samples += Convert.FromBase64String(root.GetProperty("audio_base_64").GetString()!).Length / 2;
            }
            gotAudio.TrySetResult();

            await WebSocketServer.SendAsync(ws, new { message_type = "partial_transcript", text = "" });
            await WebSocketServer.SendAsync(ws, new { message_type = "partial_transcript", text = "Hel" });
            await WebSocketServer.SendAsync(ws, new { message_type = "partial_transcript", text = "Hello the" });
            await WebSocketServer.SendAsync(ws, new { message_type = "committed_transcript", text = " Hello there. " });
            await WebSocketServer.SendAsync(ws, new { message_type = "partial_transcript", text = "And" });
            while (await WebSocketServer.ReceiveAsync(ws) != null) { }
        });

        using var recognizer = new ElevenLabsRealtimeSpeechRecognizer(Options(null, server.BaseUri));
        var events = new ConcurrentQueue<string>();
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recognizer.OnSpeechStarted += () => events.Enqueue("onset");
        recognizer.OnPartialUtterance += text => events.Enqueue("partial " + text);
        recognizer.OnUtterance += text => events.Enqueue("utterance " + text);
        recognizer.OnPartialUtterance += text => { if (text == "And") { committed.TrySetResult(); } };
        await recognizer.StartAsync();

        // 240 ms at 48 kHz, in 20 ms blocks: 3840 samples at 16 kHz.
        for (int i = 0; i < 12; i++)
        {
            recognizer.WriteAudio(Enumerable.Repeat((short)1000, 960).ToArray(), 48000);
        }

        await gotAudio.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await committed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("/v1/speech-to-text/realtime?model_id=realtime-model&audio_format=pcm_16000&commit_strategy=vad", query);
        Assert.All(chunks, c =>
        {
            Assert.Equal("input_audio_chunk", c.GetProperty("message_type").GetString());
            Assert.Equal(16000, c.GetProperty("sample_rate").GetInt32());
        });

        // One onset an utterance, at its first words.
        Assert.Equal(new[] { "onset", "partial Hel", "partial Hello the", "utterance Hello there.", "onset", "partial And" }, events);
    }

    [Fact]
    public async Task VoiceLookupFindsAVoiceOnTheAccount()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK,
            "{\"voice_id\":\"voice-1\",\"name\":\"Eldrin - Crisp British Baritone\",\"category\":\"professional\",\"labels\":{\"gender\":\"male\",\"accent\":\"american\"}}"));

        var voice = await ElevenLabsVoices.GetAsync(Options(handler));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.test/v1/voices/voice-1", request.Uri);
        Assert.Equal(KEY, request.ApiKey);
        Assert.Equal(new ElevenLabsVoice("voice-1", "Eldrin - Crisp British Baritone", "professional", "male"), voice);
        Assert.Equal("Eldrin - Crisp British Baritone (voice-1)", voice!.ToString());
    }

    // The lookup answers a voice that isn't on the account with a 400, as a live account did, and
    // text-to-speech with a 404.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task VoiceLookupIsNullForAVoiceNotOnTheAccount(HttpStatusCode status)
    {
        var handler = new FakeHandler(_ => Json(status,
            "{\"detail\":{\"type\":\"not_found\",\"code\":\"voice_not_found\",\"message\":\"A voice with ID 'library-voice' was not found.\",\"status\":\"voice_not_found\",\"request_id\":\"r1\"}}"));

        Assert.Null(await ElevenLabsVoices.GetAsync(Options(handler), "library-voice"));
        Assert.Equal("https://api.test/v1/voices/library-voice", Assert.Single(handler.Requests).Uri);
    }

    [Fact]
    public async Task VoiceLookupThrowsAnyOtherBadRequest()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.BadRequest, "{\"detail\":{\"status\":\"invalid_request\",\"message\":\"Bad id.\"}}"));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => ElevenLabsVoices.GetAsync(Options(handler)));
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
    }

    [Fact]
    public async Task SpeakCheckSaysAWordWithTheVoice()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[3200]) });

        Assert.True(await ElevenLabsVoices.CanSpeakAsync(Options(handler), "voice-2"));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.test/v1/text-to-speech/voice-2?output_format=pcm_16000", request.Uri);
        Assert.Equal(KEY, request.ApiKey);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("Hi.", body.RootElement.GetProperty("text").GetString());
        Assert.Equal("tts-model", body.RootElement.GetProperty("model_id").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{\"detail\":{\"code\":\"voice_not_found\",\"message\":\"A voice with voice_id 'voice-1' was not found.\"}}")]
    [InlineData(HttpStatusCode.PaymentRequired, "{\"detail\":{\"status\":\"payment_required\",\"message\":\"This voice is not available for free users.\"}}")]
    [InlineData(HttpStatusCode.Unauthorized, "{\"detail\":{\"status\":\"voice_not_allowed\",\"message\":\"Not on this plan.\"}}")]
    public async Task SpeakCheckIsFalseWhenTheVoiceIsRefused(HttpStatusCode status, string json)
    {
        var handler = new FakeHandler(_ => Json(status, json));

        Assert.False(await ElevenLabsVoices.CanSpeakAsync(Options(handler)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "{\"detail\":{\"status\":\"invalid_api_key\",\"message\":\"Invalid API key.\"}}")]
    [InlineData(HttpStatusCode.Unauthorized, "{\"detail\":{\"status\":\"quota_exceeded\",\"message\":\"No characters left.\"}}")]
    [InlineData(HttpStatusCode.TooManyRequests, "{\"detail\":{\"status\":\"too_many_concurrent_requests\",\"message\":\"Slow down.\"}}")]
    [InlineData(HttpStatusCode.InternalServerError, "oops")]
    public async Task SpeakCheckThrowsARefusalThatIsNotAboutTheVoice(HttpStatusCode status, string body)
    {
        var handler = new FakeHandler(_ => Json(status, body));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => ElevenLabsVoices.CanSpeakAsync(Options(handler)));
        Assert.Equal(status, error.StatusCode);
    }

    [Fact]
    public async Task StandInSearchTriesTheGenderAndTheAccountsOwnVoicesFirst()
    {
        const string list = "{\"voices\":[" +
            "{\"voice_id\":\"library-male\",\"name\":\"Library\",\"category\":\"professional\",\"labels\":{\"gender\":\"male\"}}," +
            "{\"voice_id\":\"premade-female\",\"name\":\"Alice\",\"category\":\"premade\",\"labels\":{\"gender\":\"female\"}}," +
            "{\"voice_id\":\"generated-male\",\"name\":\"Designed\",\"category\":\"generated\",\"labels\":{\"gender\":\"male\"}}," +
            "{\"voice_id\":\"premade-male\",\"name\":\"Brian\",\"category\":\"premade\",\"labels\":{\"gender\":\"male\"}}," +
            "{\"voice_id\":\"voice-1\",\"name\":\"Configured\",\"category\":\"premade\",\"labels\":{\"gender\":\"male\"}}" +
            "],\"has_more\":false}";
        var handler = new FakeHandler(request => request.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, list)
            : request.RequestUri!.AbsolutePath.EndsWith("/generated-male")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[320]) }
                : Json(HttpStatusCode.NotFound, "{\"detail\":{\"code\":\"voice_not_found\",\"message\":\"Not found.\"}}"));

        var voice = await ElevenLabsVoices.FindSpeakingVoiceAsync(Options(handler), "male");

        Assert.Equal("generated-male", voice?.VoiceId);
        Assert.Equal(new[]
        {
            "https://api.test/v2/voices?page_size=100",
            "https://api.test/v1/text-to-speech/premade-male?output_format=pcm_16000",
            "https://api.test/v1/text-to-speech/generated-male?output_format=pcm_16000",
        }, handler.Requests.Select(r => r.Uri));
    }

    [Fact]
    public async Task StandInSearchGivesUpAfterItsTries()
    {
        var handler = new FakeHandler(request => request.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, "{\"voices\":[{\"voice_id\":\"a\"},{\"voice_id\":\"b\"},{\"voice_id\":\"c\"}],\"has_more\":false}")
            : Json(HttpStatusCode.BadRequest, "{\"detail\":{\"code\":\"voice_not_found\",\"message\":\"Not found.\"}}"));

        Assert.Null(await ElevenLabsVoices.FindSpeakingVoiceAsync(Options(handler), maxTries: 2));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task VoiceLookupThrowsAnyOtherRefusal()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.Unauthorized,
            "{\"detail\":{\"status\":\"missing_permissions\",\"message\":\"The API key is missing the permission voices_read.\"}}"));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => ElevenLabsVoices.GetAsync(Options(handler)));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Contains("voices_read", error.Message);
    }

    [Fact]
    public async Task VoiceListingFollowsThePagesUpToTheMax()
    {
        var handler = new FakeHandler(request => request.RequestUri!.Query.Contains("next_page_token")
            ? Json(HttpStatusCode.OK, "{\"voices\":[{\"voice_id\":\"v3\",\"name\":\"Three\"},{\"voice_id\":\"v4\",\"name\":\"Four\"}],\"has_more\":true,\"next_page_token\":\"page-3\"}")
            : Json(HttpStatusCode.OK, "{\"voices\":[{\"voice_id\":\"v1\",\"name\":\"One\",\"labels\":{\"gender\":\"male\"}},{\"voice_id\":\"v2\"},{\"name\":\"no id\"}],\"has_more\":true,\"next_page_token\":\"page-2\"}"));

        var voices = await ElevenLabsVoices.ListAsync(Options(handler), "male", 4);

        Assert.Equal(new[] { "v1", "v2", "v3", "v4" }, voices.Select(v => v.VoiceId));
        Assert.Equal(new[] { "One", "v2", "Three", "Four" }, voices.Select(v => v.Name));
        Assert.Equal("male", voices[0].Gender);
        Assert.Equal("v2", voices[1].ToString());
        Assert.Equal(new[]
        {
            "https://api.test/v2/voices?page_size=4&gender=male",
            "https://api.test/v2/voices?page_size=2&gender=male&next_page_token=page-2",
        }, handler.Requests.Select(r => r.Uri));
    }

    [Fact]
    public async Task VoiceListingOfAnAccountWithNoVoicesIsEmpty()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, "{\"voices\":[],\"has_more\":false,\"next_page_token\":null}"));

        Assert.Empty(await ElevenLabsVoices.ListAsync(Options(handler)));
        Assert.Equal("https://api.test/v2/voices?page_size=100", Assert.Single(handler.Requests).Uri);
    }

    [Fact]
    public void RejectsOptionsWithoutAKey()
    {
        Assert.Throws<ArgumentException>(() => new ElevenLabsSpeechSynthesizer(new ElevenLabsOptions { ApiKey = " " }));
    }

    private static ElevenLabsOptions Options(HttpMessageHandler? handler, Uri? baseUri = null) => new()
    {
        ApiKey = KEY,
        VoiceId = "voice-1",
        SpeechModel = "tts-model",
        TranscriptionModel = "stt-model",
        RealtimeTranscriptionModel = "realtime-model",
        BaseUri = baseUri ?? new Uri("https://api.test"),
        HttpClient = handler == null ? null : new HttpClient(handler),
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static byte[] Bytes(short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static async Task<List<AudioSegment>> Collect(IAsyncEnumerable<AudioSegment> segments)
    {
        var list = new List<AudioSegment>();
        await foreach (var segment in segments)
        {
            list.Add(segment);
        }
        return list;
    }

    private static async IAsyncEnumerable<string> Sentences(params string[] sentences)
    {
        foreach (var sentence in sentences)
        {
            await Task.Delay(20);
            yield return sentence;
        }
    }

    private sealed record SeenRequest(HttpMethod Method, string Uri, string? ApiKey, string Body);

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public ConcurrentQueue<SeenRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : Encoding.Latin1.GetString(await request.Content.ReadAsByteArrayAsync(cancellationToken));
            Requests.Enqueue(new SeenRequest(request.Method, request.RequestUri!.ToString(),
                request.Headers.TryGetValues("xi-api-key", out var keys) ? keys.Single() : null, body));
            return _respond(request);
        }
    }

    /// <summary>A WebSocket server on a free loopback port, one handler for every connection.</summary>
    private sealed class WebSocketServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private WebSocketServer(WebApplication app, Uri baseUri)
        {
            _app = app;
            BaseUri = baseUri;
        }

        public Uri BaseUri { get; }

        public static async Task<WebSocketServer> StartAsync(Func<HttpContext, WebSocket, Task> handle)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.UseWebSockets();
            app.Run(async context =>
            {
                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = 400;
                    return;
                }
                using var ws = await context.WebSockets.AcceptWebSocketAsync();
                await handle(context, ws);
                if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
                }
            });
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new WebSocketServer(app, new Uri(address));
        }

        public static async Task<string?> ReceiveAsync(WebSocket ws)
        {
            var buffer = new byte[64 * 1024];
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            try
            {
                do
                {
                    result = await ws.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return null;
                    }
                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
            }
            catch (WebSocketException)
            {
                return null;
            }
            return Encoding.UTF8.GetString(message.ToArray());
        }

        public static Task SendAsync(WebSocket ws, object message) =>
            ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
