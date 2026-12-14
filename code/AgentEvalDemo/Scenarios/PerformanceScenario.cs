using AgentEval.Assertions;
using AgentEval.Core;
using AgentEval.MAF;
using AgentEval.Models;
using AgentEvalDemo.Agents;
using AgentEvalDemo.Infrastructure;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: performance and cost budgets. Latency, time to first token (TTFT), token usage and estimated cost are
/// captured on every run, so a slow or expensive agent fails a test exactly like a wrong answer does.
/// </summary>
public sealed class PerformanceScenario : IScenario
{
    public string Id => "performance";

    public string Title => "Performance and cost budgets";

    public string Summary => "Measure latency, time to first token, tokens and estimated cost, and fail the test when a budget is exceeded.";

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        var chatClient = context.Models.CreateChatClient();
        var deployment = context.Models.PrimaryDeployment;
        var harness = new MAFEvaluationHarness(verbose: false);
        var options = new EvaluationOptions { TrackTools = true, TrackPerformance = true };

        // ── 1. Request/response run with tools ──────────────────────────────────────────────────
        context.Heading("1. Request/response run (the agent calls tools)");
        var request = (await harness.RunEvaluationAsync(
            ConferenceAgent.Create(chatClient, deployment),
            new TestCase { Name = "Security sessions", Input = "Which sessions are about security?" },
            options,
            cancellationToken)).ThrowIfRunFailed();
        ShowMetrics(request);
        CheckBudgets(context, "Request/response", request);

        // ── 2. Streaming run: only streaming can measure time to first token ────────────────────
        context.Heading("2. Streaming run (time to first token)");
        var streaming = (await harness.RunEvaluationStreamingAsync(
            ConferenceAgent.Create(chatClient, deployment),
            new TestCase { Name = "Introduction", Input = "In one sentence, what can you help me with?" },
            streamingOptions: new StreamingOptions(),
            options: options,
            cancellationToken: cancellationToken)).ThrowIfRunFailed();
        ShowMetrics(streaming);
        CheckBudgets(context, "Streaming", streaming);

        if (streaming.Performance?.TimeToFirstToken is { } firstToken)
        {
            context.Check("The first token arrives within 10 s", () =>
                streaming.Performance!.Should().HaveTimeToFirstTokenUnder(TimeSpan.FromSeconds(10)),
                $"TTFT {firstToken.TotalMilliseconds:F0} ms");
        }
        else
        {
            context.Skip("The first token arrives within 10 s", "no time to first token was reported");
        }

        // ── 3. Negative control ─────────────────────────────────────────────────────────────────
        context.Heading("3. Negative control: a budget that cannot be met");
        if (request.Performance is { } performance)
        {
            context.CheckFails(
                "A 1 ms latency budget must be reported as exceeded",
                () => performance.Should().HaveTotalDurationUnder(TimeSpan.FromMilliseconds(1)));
        }
        else
        {
            context.Skip("A 1 ms latency budget must be reported as exceeded", "no performance data was captured");
        }
    }

    private static void ShowMetrics(TestResult result)
    {
        if (result.Performance is not { } performance)
        {
            AnsiConsole.MarkupLine("  [yellow]No performance data was captured.[/]");
            return;
        }

        var table = new Table().RoundedBorder().AddColumn("Metric").AddColumn(new TableColumn("Value").RightAligned());
        table.AddRow("Total duration", $"{performance.TotalDuration.TotalMilliseconds:F0} ms");
        table.AddRow(
            "Time to first token",
            performance.TimeToFirstToken is { } firstToken ? $"{firstToken.TotalMilliseconds:F0} ms" : "n/a (needs streaming)");
        table.AddRow("Tool time", $"{performance.TotalToolTime.TotalMilliseconds:F0} ms in {performance.ToolCallCount} call(s)");
        table.AddRow(
            "Tokens (prompt / completion / total)",
            $"{performance.PromptTokens} / {performance.CompletionTokens} / {performance.TotalTokens}");
        table.AddRow(
            "Estimated cost",
            performance.EstimatedCost is { } cost ? $"${cost:F6}" : "unknown (no price for this model)");
        table.AddRow("Model", (performance.ModelUsed ?? "n/a").EscapeMarkup());
        AnsiConsole.Write(table);
    }

    private static void CheckBudgets(ScenarioContext context, string label, TestResult result)
    {
        if (result.Performance is not { } performance)
        {
            context.Fail($"{label}: performance data was captured", "TrackPerformance is on, but nothing was recorded");
            return;
        }

        context.Check($"{label}: finished within 30 s", () =>
            performance.Should().HaveTotalDurationUnder(TimeSpan.FromSeconds(30)));
        context.Check(
            $"{label}: at most 4 tool calls",
            performance.ToolCallCount <= 4,
            $"{performance.ToolCallCount} call(s)");

        if (performance.TotalTokens is > 0)
        {
            context.Check($"{label}: under 8 000 tokens", () => performance.Should().HaveTokenCountUnder(8000));
        }
        else
        {
            context.Skip($"{label}: token budget", "the service did not report token usage");
        }

        if (performance.EstimatedCost is not null)
        {
            context.Check($"{label}: costs less than $0.01", () => performance.Should().HaveEstimatedCostUnder(0.01m));
        }
        else
        {
            context.Skip($"{label}: cost budget", "unknown price: set AOAI_PRICE_INPUT_PER_1K and AOAI_PRICE_OUTPUT_PER_1K");
        }
    }
}
