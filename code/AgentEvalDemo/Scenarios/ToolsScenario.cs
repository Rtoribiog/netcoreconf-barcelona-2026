using AgentEval.Assertions;
using AgentEval.Core;
using AgentEval.MAF;
using AgentEval.Models;
using AgentEvalDemo.Agents;
using AgentEvalDemo.Infrastructure;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: fluent tool-usage assertions. An agent answer can look right while the agent skipped its tools;
/// AgentEval records every tool call so the test can prove WHICH tools ran, in WHAT order and with WHICH arguments.
/// </summary>
public sealed class ToolsScenario : IScenario
{
    public string Id => "tools";

    public string Title => "Tool-call assertions";

    public string Summary => "Prove which tools ran, in which order, with which arguments, and that none failed.";

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        var chatClient = context.Models.CreateChatClient();
        var deployment = context.Models.PrimaryDeployment;
        var harness = new MAFEvaluationHarness(verbose: false);
        var options = new EvaluationOptions { TrackTools = true, TrackPerformance = true };

        // ── 1. A single tool call ───────────────────────────────────────────────────────────────
        context.Heading("1. One question, one tool");
        var agent = ConferenceAgent.Create(chatClient, deployment);
        var lookup = await harness.RunEvaluationAsync(
            agent,
            new TestCase
            {
                Name = "Find observability sessions",
                Input = "Which sessions are about observability?",
                ExpectedOutputContains = "OpenTelemetry",
            },
            options,
            cancellationToken);
        lookup.ThrowIfRunFailed().RequireToolUsage().DeclareAvailableTools(ConferenceAgent.ToolNames);

        RunView.ShowRun(context, lookup);

        context.Check("Harness text check (output contains 'OpenTelemetry')", lookup.Passed, lookup.Details);
        context.Check("The agent looked the programme up instead of guessing", () =>
            lookup.ToolUsage!.Should()
                .HaveCalledTool("SearchSessions", because: "the agent must read the programme, not guess")
                .WithoutError());

        // ── 2. Order and arguments across several tools ─────────────────────────────────────────
        context.Heading("2. Several tools: order and arguments (live tool events)");
        agent = ConferenceAgent.Create(chatClient, deployment);
        var chain = await harness.RunEvaluationStreamingAsync(
            agent,
            new TestCase
            {
                Name = "Room and time of the evaluation session",
                Input = "In which room and at what time is the session about evaluating AI agents?",
            },
            streamingOptions: new StreamingOptions
            {
                OnToolStart = tool => context.Info($"→ tool starting: {tool.Name}"),
                OnToolComplete = tool => context.Info(
                    $"← tool finished: {tool.Name} ({tool.Duration?.TotalMilliseconds:F0} ms){(tool.Exception is null ? string.Empty : " FAILED")}"),
            },
            options: options,
            cancellationToken: cancellationToken);
        chain.ThrowIfRunFailed().RequireToolUsage().DeclareAvailableTools(ConferenceAgent.ToolNames);

        RunView.ShowRun(context, chain);

        context.Check("SearchSessions runs before GetSessionDetails", () =>
            chain.ToolUsage!.Should()
                .HaveCalledTool("SearchSessions", because: "the room is only known after finding the session id")
                .BeforeTool("GetSessionDetails", because: "details need the id returned by the search")
                .WithoutError());
        context.Check("Exact call order is Search → Details", () =>
            chain.ToolUsage!.Should().HaveCallOrder("SearchSessions", "GetSessionDetails"));
        context.Check("GetSessionDetails received the right session id (S101)", () =>
            chain.ToolUsage!.Should()
                .HaveCalledTool("GetSessionDetails")
                .WithArgument("sessionId", "S101", because: "S101 is the AgentEval session"));
        context.Check("The answer contains the room and the time returned by the tool", () =>
            (chain.ActualOutput ?? string.Empty).Should().ContainAll("Room A", "10:00"));

        // ── 3. Soft assertions: collect every outcome instead of stopping at the first failure ──
        context.Heading("3. Soft assertions with AgentEvalScope.Collecting");
        var scope = AgentEvalScope.Collecting("conference agent");
        chain.ToolUsage!.Should().HaveCalledTool("SearchSessions");
        chain.ToolUsage!.Should().HaveCalledTool("GetSessionDetails");
        chain.ToolUsage!.Should().HaveCalledTool("RegisterAttendee", because: "(deliberately wrong) nobody asked to register");
        chain.ToolUsage!.Should().HaveNoErrors();
        scope.Dispose();

        RunView.ShowScope(scope);
        context.Check(
            "The scope kept running after the deliberate failure and reported every outcome",
            scope.PassedCount >= 3 && scope.FailureCount == 1,
            $"{scope.PassedCount} passed, {scope.FailureCount} failed");

        // ── 4. Negative control ─────────────────────────────────────────────────────────────────
        context.Heading("4. Negative control: what a failing assertion looks like");
        context.CheckFails(
            "Asserting a tool the agent never called must fail with a readable message",
            () => lookup.ToolUsage!.Should().HaveCalledTool("RegisterAttendee", because: "(deliberately wrong) it was never needed"));
    }
}
