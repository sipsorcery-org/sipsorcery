# Answering machine: a SIPSorcery Softphone plugin

A plugin for the [SIPSorcery Softphone](../../../src/SIPSorcery.Softphone/desktop/README.md):
calls you don't answer hear a greeting, spoken by one of Windows' voices, then a tone, and can
leave a message. Messages are saved as WAV files in `Documents\Softphone messages`. The caller
presses # or hangs up when they're done (2 minutes at most).

It's also the smallest whole plugin, to start your own from: connect, take calls, play audio,
record audio, and tell the softphone what's happening. How plugins work, and the pipe's
messages: [PLUGINS.md](../../../src/SIPSorcery.Softphone/desktop/PLUGINS.md).

## Running it

1. In the softphone's Settings, under **Plugins**, turn on **Let plugins answer calls for me**.
2. Run the plugin:

   ```
   dotnet run
   ```

3. Back in Settings, **Allow** *Answering machine*. Calls you don't answer in 20 s (you can
   change that there) now go to it, and so can a ringing call: **Send to Answering machine**.

While it has a call, the call's card shows what it's doing, with **Take over** to talk to the
caller yourself.

| Option | |
|---|---|
| `--profile <name>` | The softphone profile to answer for (`default` unless the softphone was started with `--profile`). |
| `--greeting <text>` | What it says. |
| `--folder <path>` | Where messages go. |

It reconnects by itself when the softphone restarts, and stops with Ctrl+C.
