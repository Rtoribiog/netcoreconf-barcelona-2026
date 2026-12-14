using AgentEval.Comparison;
using AgentEval.Core;
using AgentEval.MAF;
using AgentEval.Models;
using AgentEvalDemo.Agents;
using AgentEvalDemo.Infrastructure;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: model comparison. The same agent and the same test run against several deployments, and AgentEval ranks
/// them on quality, speed, cost and reliability with a configurable weighting.
/// </summary>
public sealed class CompareScenario : IScenario
{
    public string Id => "compare";

    public string Title => "Model comparison";

    public string Summary => "Run the same test on two deployments and rank them on quality, speed, cost and reliability.";

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        var first = context.Models.PrimaryDeployment;
        var second = context.Models.SecondDeployment;
        if (string.IsNullOrWhiteSpace(second) || second.Equals(first, StringComparison.OrdinalIgnoreCase))
        {
            context.Skip("Compare two deployments", "set AOAI_GPT_MODEL_2 to a second, different deployment to enable this scenario");
            return;
        }

        context.Heading($"1. {first} against {second}");
        List<IAgentFactory> factories =
        [
            CreateFactory(context, first),
            CreateFactory(context, second),
        ];

        // No ModelName in the options: each agent names its own deployment, so each one is priced at its own rate.
        var runner = new StochasticRunner(
            new MAFEvaluationHarness(verbose: false),
            statisticsCalculator: null,
            new EvaluationOptions { TrackTools = true, TrackPerformance = true });
        var comparer = new ModelComparer(runner);

        var result = await comparer.CompareModelsAsync(
            factories,
            new TestCase
            {
                Name = "Room of the evaluation session",
                Input = "In which room is the session about evaluating AI agents?",
                ExpectedOutputContains = "Room A",
            },
            new ModelComparisonOptions(
                RunsPerModel: 3,
                ScoringWeights: ScoringWeights.QualityFocused,
                EnableCostAnalysis: true,
                EnableStatistics: true,
                MaxParallelism: 1),
            cancellationToken);

        ShowRanking(result);

        // ── 2. Checks ───────────────────────────────────────────────────────────────────────────
        context.Heading("2. What the comparison proves");
        context.Check(
            "Both deployments answered correctly at least once",
            result.ModelResults.All(model => model.StochasticResult.PassedCount > 0),
            string.Join(", ", result.ModelResults.Select(model => $"{model.ModelName}: {model.StochasticResult.PassedCount}/{model.StochasticResult.IndividualResults.Count}")));
        context.Check(
            "A winner was named from the composite score",
            result.Ranking.Count == 2,
            $"winner: {result.Winner.ModelName} ({result.Winner.CompositeScore:F1}/100)");

        // A dimension that could not be measured is reported as such; it is never scored as a clean 100.
        if (result.SpeedNotMeasuredReason is { } speedReason)
        {
            context.Skip("Speed ranking", speedReason);
        }

        if (result.CostNotMeasuredReason is { } costReason)
        {
            context.Skip("Cost ranking", costReason);
        }

        var reportPath = context.OutputPath("model-comparison.md");
        await result.SaveToMarkdownAsync(reportPath);
        context.Check("The Markdown report was written", File.Exists(reportPath), reportPath);
    }

    private static DelegateAgentFactory CreateFactory(ScenarioContext context, string deployment)
    {
        var chatClient = context.Models.CreateChatClient(deployment);
        return new DelegateAgentFactory(deployment, deployment, () => ConferenceAgent.Create(chatClient, deployment));
    }

    private static void ShowRanking(ModelComparisonResult result)
    {
        var table = new Table()
            .RoundedBorder()
            .AddColumn("#")
            .AddColumn("Model")
            .AddColumn(new TableColumn("Composite").RightAligned())
            .AddColumn(new TableColumn("Quality").RightAligned())
            .AddColumn(new TableColumn("Speed").RightAligned())
            .AddColumn(new TableColumn("Cost").RightAligned())
            .AddColumn(new TableColumn("Reliability").RightAligned());

        foreach (var ranking in result.Ranking)
        {
            table.AddRow(
                ranking.Rank.ToString(),
                ranking.ModelName.EscapeMarkup(),
                $"{ranking.CompositeScore:F1}",
                $"{ranking.QualityScore:F1}",
                FormatScore(ranking.SpeedScore),
                FormatScore(ranking.CostScore),
                $"{ranking.ReliabilityScore:F1}");
        }

        AnsiConsole.Write(table);
    }

    private static string FormatScore(double? score) => score is { } value ? $"{value:F1}" : "n/a";
}
