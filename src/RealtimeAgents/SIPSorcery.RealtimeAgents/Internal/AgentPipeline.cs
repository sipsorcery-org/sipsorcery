//-----------------------------------------------------------------------------
// Filename: AgentPipeline.cs
//
// Description: What AgentSession needs from a pipeline shape: the cascade
// (recogniser, chat client, synthesiser) or a speech-to-speech engine. The
// session owns the call (media, state, transcript, playout clock, tools);
// a pipeline turns the caller's audio and text into speech on that clock.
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

using System.Threading;
using System.Threading.Tasks;

namespace SIPSorcery.RealtimeAgents;

/// <summary>One way of turning what the caller says into what the agent says.</summary>
internal abstract class AgentPipeline
{
    protected AgentPipeline(AgentSession session)
    {
        Session = session;
    }

    protected AgentSession Session { get; }

    /// <summary>Starts the engines (they are already warm) and the pipeline's own loops.</summary>
    public abstract Task StartAsync(CancellationToken cancellationToken);

    /// <summary>A block of caller audio, at whatever rate the media stream decoded. Only valid during the call.</summary>
    public abstract void OnCallerAudio(AudioSegment segment);

    /// <summary>A line the caller typed.</summary>
    public abstract void OnCallerText(string text);

    /// <summary>Says the host's line, queued behind anything being said. Completes once it's been said or dropped.</summary>
    public abstract Task SayAsync(string text, CancellationToken cancellationToken);

    /// <summary>Stops speaking and generating now, and drops anything queued to say.</summary>
    public abstract void Interrupt();

    /// <summary>Unhooks from the engines and disposes the per-call ones. The session's token is already cancelled.</summary>
    public abstract Task StopAsync();
}
