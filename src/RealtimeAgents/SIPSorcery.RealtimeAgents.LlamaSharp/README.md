# SIPSorcery.RealtimeAgents.LlamaSharp

**Status: prototype.** A language model for a [SIPSorcery.RealtimeAgents](../SIPSorcery.RealtimeAgents)
agent, in process: a GPT-Generated Unified Format (GGUF) model, that bundles model weights, tokenizer data, 
and architecture metadata into one self-contained files, run by [LLamaSharp](https://github.com/SciSharp/LLamaSharp)
(llama.cpp), as a Microsoft.Extensions.AI `IChatClient`. No model server to install or run.

## What it does

`LlamaChatClient` wraps LLamaSharp's own chat client with what a shared engine on a call needs:

- **The model's own chat template**, from its GGUF metadata.
- **One reply at a time.** llama.cpp reuses one context, and concurrent requests on it crash
  the process; here they queue.
- **A warm-up** (`IWarmable`): without it a cold model's first answer is seconds slower.
- **A spoken-length reply**: `MaxOutputTokens` defaults to 256 when the request doesn't say.
- **llama.cpp's console output** goes to the app's logger (errors and warnings), not stdout.

## Use

```csharp
// Load once and share across calls.
var model = LlamaChatClient.Load(@"C:\models\Llama-3.2-3B-Instruct-Q4_K_M.gguf",
    new LlamaChatClientOptions { LoggerFactory = loggerFactory });

var session = new AgentSession(new AgentSessionOptions
{
    ChatClient = model,
    Instructions = "You are the front desk for ...",
    /* ... */
});
```

## Notes

- **No tools.** LLamaSharp's chat client can't call them, so a session's tools aren't offered
  to the model (it logs a warning once). For an agent that is mostly its tools, use a model
  that does tool calls through its `IChatClient`.
- **CPU by default.** The CPU backend is included. For a GPU, add a backend package
  (LLamaSharp.Backend.Cuda12, LLamaSharp.Backend.Vulkan) and set `GpuLayerCount`.
- **Size.** The CPU backend adds about 80 MB of native libraries across its platforms, which
  is why this is its own package and not part of SIPSorcery.RealtimeAgents.Sherpa.
- **Logging.** LLamaSharp needs Microsoft.Extensions.Logging.Abstractions 10, so it brings
  that to .NET 8 and 9 apps too.
- On an Intel i9-10900, CPU only, Llama 3.2 3B (Q4_K_M) loads in about 3 s, warms up in
  1.2 s and starts a short reply in under a second.
