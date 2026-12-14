using AgentEval.Models;

namespace AgentEvalDemo.Infrastructure;

public static class TestResultExtensions
{
    /// <summary>
    /// AgentEval's harness turns an exception raised during a run (HTTP error, content filter, timeout...) into a
    /// failed <see cref="TestResult"/> instead of throwing. That is not an assertion failing, it means the agent
    /// never ran, so the scenario should stop with a readable message.
    /// </summary>
    public static TestResult ThrowIfRunFailed(this TestResult result)
    {
        if (result.Error is { } error)
        {
            throw new InvalidOperationException($"The agent run '{result.TestName}' failed: {error.Message}", error);
        }

        return result;
    }

    /// <summary>The recorded tool calls of a run that tracked tools.</summary>
    public static ToolUsageReport RequireToolUsage(this TestResult result) =>
        result.ToolUsage
        ?? throw new InvalidOperationException($"The run '{result.TestName}' recorded no tool usage (is TrackTools enabled?).");
}
