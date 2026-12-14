using AgentEval.Assertions;
using AgentEval.Comparison;
using AgentEval.Core;
using AgentEval.MAF;
using AgentEval.Models;
using AgentEval.Output;
using AgentEvalDemo.Agents;
using AgentEvalDemo.Infrastructure;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: stochastic evaluation. One green run proves nothing about a non-deterministic model, so the same test
/// is repeated and the assertions are made on the pass rate and on the spread of the scores.
/// </summary>
public sealed class StochasticScenario : IScenario
{
    private const double PassRateThreshold = 0.8;

    public string Id => "stochastic";

    public string Title => "Stochastic evaluation";

    public string Summary => "Repeat a test several times and assert on the pass rate and the score spread instead of a single run.";

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        var chatClient = context.Models.CreateChatClient();
        var deployment = context.Models.PrimaryDeployment;

        var harness = new MAFEvaluationHarness(verbose: false);
        var runner = new StochasticRunner(
            harness,
            statisticsCalculator: null,
            new EvaluationOptions { TrackTools = true, TrackPerformance = true });

        // A factory gives every run its own agent, so the runs are independent samples of the same behaviour.
        // (A single shared agent would keep one conversation, and the later runs would see the earlier answers.)
        var factory = new DelegateAgentFactory(deployment, deployment, () => ConferenceAgent.Create(chatClient, deployment));

        // ── 1. The real test: five independent runs ─────────────────────────────────────────────
        context.Heading("1. Same question, five independent runs");
        var testCase = new TestCase
        {
            Name = "Room of the evaluation session",
            Input = "In which room is the session about evaluating AI agents?",
            ExpectedOutputContains = "Room A",
        };

        var result = await runner.RunStochasticTestAsync(
            factory,
            testCase,
            new StochasticOptions(
                Runs: 5,
                SuccessRateThreshold: PassRateThreshold,
                MaxParallelism: 3,
                OnProgress: progress => context.Info(
                    $"run {progress.CurrentRun}/{progress.TotalRuns}: {(progress.LastResult?.Passed == true ? "passed" : "failed")} " +
                    $"(score {progress.LastResult?.Score:F0})")),
            cancellationToken);

        AnsiConsole.MarkupLine($"  {result.Summary.EscapeMarkup()}");
        result.PrintTable("Conference agent, 5 runs");
        result.PrintToolSummary("GetSessionDetails");

        if (result.Verdict is StochasticVerdict.Undecided or StochasticVerdict.NotMeasured)
        {
            // Runs that threw (for example a throttled request) have no verdict: that is not a failure of the agent.
            context.Skip("The pass rate is at least 80%", $"{result.NotMeasuredCount} run(s) were not measured: {result.Summary}");
        }
        else
        {
            context.Check(
                "The pass rate is at least 80% and the mean score at least 70",
                () => result.Should().HavePassRateAtLeast(PassRateThreshold).HaveMeanScoreAtLeast(70),
                result.Summary);
        }

        // ── 2. Negative control ─────────────────────────────────────────────────────────────────
        context.Heading("2. Negative control: an expectation no run can meet");
        var impossible = new TestCase
        {
            Name = "Room that does not exist",
            Input = testCase.Input,
            ExpectedOutputContains = "Room Z",
        };

        var failing = await runner.RunStochasticTestAsync(
            factory,
            impossible,
            new StochasticOptions(Runs: 3, SuccessRateThreshold: PassRateThreshold, MaxParallelism: 3),
            cancellationToken);

        AnsiConsole.MarkupLine($"  {failing.Summary.EscapeMarkup()}");
        context.Check(
            "The runner reports the impossible test as Failed",
            failing.Verdict == StochasticVerdict.Failed,
            $"verdict: {failing.Verdict}");

        if (failing.Verdict == StochasticVerdict.Failed)
        {
            context.CheckFails(
                "The pass-rate assertion throws with a readable message",
                () => failing.Should().HavePassRateAtLeast(PassRateThreshold));
        }
    }
}
