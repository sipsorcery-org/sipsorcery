//-----------------------------------------------------------------------------
// Filename: ToolRunner.cs
//
// Description: Runs the model's tool calls for both pipelines, and is the one
// place that guarantees every call passes the host's IAgentToolPolicy first.
// The model only ever sees declarations of the tools (AsDeclarationOnly), so
// a chat client that invokes functions itself (FunctionInvokingChatClient)
// can't run one behind the policy's back.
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents;

/// <summary>Reviews, runs and reports the model's tool calls.</summary>
internal sealed class ToolRunner
{
    private readonly Dictionary<string, AIFunction> _tools;
    private readonly IAgentToolPolicy? _policy;
    private readonly Action<AgentToolActivity> _report;
    private readonly ILogger _logger;

    public ToolRunner(IReadOnlyList<AIFunction> tools, IAgentToolPolicy? policy, Action<AgentToolActivity> report, ILogger logger)
    {
        _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        _policy = policy;
        _report = report;
        _logger = logger;
        Declarations = tools.Select(t => (AITool)t.AsDeclarationOnly()).ToList();
    }

    /// <summary>What the model is told about the tools: descriptions it can't invoke.</summary>
    public IReadOnlyList<AITool> Declarations { get; }

    /// <summary>
    /// Reviews <paramref name="call"/> with the policy and, if allowed, runs
    /// it. Never throws for a refused or failing tool: the model gets told
    /// what happened, as the tool's result, so it can carry on.
    /// </summary>
    public async Task<FunctionResultContent> RunAsync(FunctionCallContent call, CancellationToken cancellationToken)
    {
        var arguments = call.Arguments ?? new Dictionary<string, object?>();
        var agentCall = new AgentToolCall(call.CallId, call.Name, new Dictionary<string, object?>(arguments));
        _report(new AgentToolActivity(agentCall, null));

        ToolCallVerdict verdict;
        if (!_tools.TryGetValue(call.Name, out var tool))
        {
            verdict = ToolCallVerdict.Deny($"There is no tool called {call.Name}.");
        }
        else if (_policy == null)
        {
            verdict = ToolCallVerdict.Deny("No tool policy is set.");
        }
        else
        {
            try
            {
                verdict = await _policy.ReviewAsync(agentCall, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception excp) when (excp is not OperationCanceledException)
            {
                _logger.LogWarning(excp, "Tool policy failed reviewing {Tool}; refusing the call.", call.Name);
                verdict = ToolCallVerdict.Deny("The tool could not be approved.");
            }
        }

        _report(new AgentToolActivity(agentCall, verdict));

        if (!verdict.Allowed || tool == null)
        {
            _logger.LogInformation("Tool call {Tool} refused: {Reason}", call.Name, verdict.Reason);
            return new FunctionResultContent(call.CallId, $"Not allowed: {verdict.Reason ?? "refused."}");
        }

        try
        {
            var result = await tool.InvokeAsync(new AIFunctionArguments(arguments), cancellationToken).ConfigureAwait(false);
            _report(new AgentToolActivity(agentCall, verdict, result));
            return new FunctionResultContent(call.CallId, result);
        }
        catch (Exception excp) when (excp is not OperationCanceledException)
        {
            // The host sees the details; the model only learns that it failed, as
            // FunctionInvokingChatClient does by default.
            _logger.LogWarning(excp, "Tool {Tool} failed.", call.Name);
            _report(new AgentToolActivity(agentCall, verdict, Error: excp.Message));
            return new FunctionResultContent(call.CallId, "Error: the tool failed.") { Exception = excp };
        }
    }
}
