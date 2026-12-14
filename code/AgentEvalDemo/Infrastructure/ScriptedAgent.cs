using AgentEval.Core;

namespace AgentEvalDemo.Infrastructure;

/// <summary>
/// An agent that answers without a model and never calls a tool: either replaying canned answers or computing the answer
/// from the prompt. It makes negative controls deterministic and free: no model is involved, so a check that must fail
/// can be proven to fail every time.
/// </summary>
public sealed class ScriptedAgent : IEvaluableAgent
{
    private readonly Func<string, string> _respond;

    public ScriptedAgent(string name, params string[] replies)
    {
        Name = name;
        var canned = replies.Length > 0 ? replies : [string.Empty];
        var next = -1;
        _respond = _ => canned[Math.Min(Interlocked.Increment(ref next), canned.Length - 1)];
    }

    public ScriptedAgent(string name, Func<string, string> respond)
    {
        Name = name;
        _respond = respond;
    }

    public string Name { get; }

    public Task<AgentResponse> InvokeAsync(string prompt, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AgentResponse { Text = _respond(prompt) });
}
