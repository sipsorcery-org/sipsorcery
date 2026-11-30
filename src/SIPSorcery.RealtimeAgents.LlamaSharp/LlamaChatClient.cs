//-----------------------------------------------------------------------------
// Filename: LlamaChatClient.cs
//
// Description: A GGUF chat model run in process with LLamaSharp (llama.cpp),
// as a Microsoft.Extensions.AI IChatClient for the agent session's cascade.
// LLamaSharp's own IChatClient does the work; this adds what a shared engine
// needs: the model's own chat template, one inference at a time (a
// StatelessExecutor reuses one llama_context, and concurrent calls die in a
// native assert), a warm-up, a reply length for a spoken answer, and
// llama.cpp's own console logging routed to the app's logger.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              LlamaSharpLlmClient.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using LLama;
using LLama.Abstractions;
using LLama.Common;
using LLama.Native;
using LLama.Transformers;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SIPSorcery.RealtimeAgents.LlamaSharp;

/// <summary>Options for loading a <see cref="LlamaChatClient"/>.</summary>
public sealed class LlamaChatClientOptions
{
    /// <summary>The context, in tokens: the instructions, the conversation and the reply. Default 4096.</summary>
    public uint ContextSize { get; init; } = 4096;

    /// <summary>
    /// Layers to run on the GPU; 0, the default, runs on the CPU. It needs a GPU
    /// backend package (LLamaSharp.Backend.Cuda12, LLamaSharp.Backend.Vulkan) to matter.
    /// </summary>
    public int GpuLayerCount { get; init; }

    /// <summary>
    /// The longest reply, in tokens, when the request doesn't say. Default 256: a
    /// spoken answer is a few sentences, and a small model left to run on rambles.
    /// </summary>
    public int MaxOutputTokens { get; init; } = 256;

    /// <summary>Logging; none if null. llama.cpp's own errors and warnings come out here too.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }
}

/// <summary>
/// A GGUF chat model in process, through LLamaSharp. Load it once and share it:
/// requests are answered one at a time. Tools aren't offered to the model;
/// LLamaSharp's chat client can't call them.
/// </summary>
public sealed class LlamaChatClient : IChatClient, IWarmable
{
    private static int _nativeLogSet;

    private readonly LLamaWeights _weights;
    private readonly IChatClient _inner;
    private readonly LlamaChatClientOptions _options;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _warmUpLock = new();
    private Task? _warmUp;
    private int _toolsWarned;
    private bool _disposed;

    private LlamaChatClient(LLamaWeights weights, IChatClient inner, string modelName, LlamaChatClientOptions options, ILogger logger)
    {
        _weights = weights;
        _inner = inner;
        _options = options;
        _logger = logger;
        ModelName = modelName;
    }

    /// <summary>The model, from its file name.</summary>
    public string ModelName { get; }

    /// <summary>Loads the GGUF chat model at <paramref name="modelPath"/>.</summary>
    /// <exception cref="FileNotFoundException">There's no file there.</exception>
    public static LlamaChatClient Load(string modelPath, LlamaChatClientOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            throw new ArgumentException("The model's path is required.", nameof(modelPath));
        }
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException($"No model at {modelPath}.", modelPath);
        }

        options ??= new LlamaChatClientOptions();
        var logger = (options.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<LlamaChatClient>();
        RouteNativeLog(logger);

        var parameters = new ModelParams(modelPath)
        {
            ContextSize = options.ContextSize,
            GpuLayerCount = options.GpuLayerCount,
        };

        var sw = Stopwatch.StartNew();
        var weights = LLamaWeights.LoadFromFile(parameters);
        try
        {
            var executor = new StatelessExecutor(weights, parameters);
            // The model's own chat template, from its GGUF metadata, ending with the assistant's turn.
            var inner = executor.AsChatClient(new PromptTemplateTransformer(weights, withAssistant: true));
            var name = Path.GetFileNameWithoutExtension(modelPath);
            logger.LogInformation("Loaded the model {Model} ({GpuLayers} layers on the GPU) in {Ms} ms.",
                name, options.GpuLayerCount, sw.ElapsedMilliseconds);
            return new LlamaChatClient(weights, inner, name, options, logger);
        }
        catch
        {
            weights.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            return await _inner.GetResponseAsync(messages, Prepare(options), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Held for the whole reply: the context isn't shared.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await foreach (var update in _inner.GetStreamingResponseAsync(messages, Prepare(options), cancellationToken).ConfigureAwait(false))
            {
                yield return update;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Runs a one-token reply, which pages the weights in and sets up llama.cpp's
    /// buffers: without it a cold model's first answer is several seconds slower.
    /// </summary>
    public Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        lock (_warmUpLock)
        {
            _warmUp ??= Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                await GetResponseAsync([new ChatMessage(ChatRole.User, "Hi")], new ChatOptions { MaxOutputTokens = 1 }).ConfigureAwait(false);
                _logger.LogDebug("Model {Model} warmed up in {Ms} ms.", ModelName, sw.ElapsedMilliseconds);
            });
            return _warmUp.WaitAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceType == null)
        {
            throw new ArgumentNullException(nameof(serviceType));
        }
        return serviceKey == null && serviceType.IsInstanceOfType(this) ? this : _inner.GetService(serviceType, serviceKey);
    }

    private ChatOptions Prepare(ChatOptions? options)
    {
        var prepared = options?.Clone() ?? new ChatOptions();
        prepared.MaxOutputTokens ??= _options.MaxOutputTokens;

        if (prepared.Tools is { Count: > 0 })
        {
            if (Interlocked.Exchange(ref _toolsWarned, 1) == 0)
            {
                _logger.LogWarning("Model {Model} is run without its {Count} tool(s): LLamaSharp's chat client can't call tools.", ModelName, prepared.Tools.Count);
            }
            prepared.Tools = null;
        }
        return prepared;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(LlamaChatClient));
        }
    }

    // llama.cpp writes a lot (the KV cache layout, the model's metadata) straight to the
    // console. Errors and warnings go to the first logger given; the rest is dropped.
    // It's process-wide, and must be set before the first native call.
    private static void RouteNativeLog(ILogger logger)
    {
        if (Interlocked.Exchange(ref _nativeLogSet, 1) == 1)
        {
            return;
        }

        NativeLogConfig.llama_log_set((level, message) =>
        {
            var text = message?.TrimEnd('\n');
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            if (level == LLamaLogLevel.Error)
            {
                logger.LogWarning("llama.cpp: {Message}", text);
            }
            else if (level == LLamaLogLevel.Warning)
            {
                logger.LogDebug("llama.cpp: {Message}", text);
            }
        });
    }

    /// <summary>Frees the model, after the reply in progress (waiting up to 5 s for it).</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        bool idle = _gate.Wait(TimeSpan.FromSeconds(5));
        try
        {
            _disposed = true;
            _inner.Dispose();
            _weights.Dispose();
        }
        finally
        {
            if (idle)
            {
                _gate.Release();
            }
        }
    }
}
