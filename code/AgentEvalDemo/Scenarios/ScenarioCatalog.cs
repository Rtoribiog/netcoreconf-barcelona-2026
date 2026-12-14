using AgentEvalDemo.Infrastructure;

namespace AgentEvalDemo.Scenarios;

/// <summary>The scenarios in the order they are presented in the talk.</summary>
public static class ScenarioCatalog
{
    public static IReadOnlyList<IScenario> All { get; } =
    [
        // Does the agent do the right thing?
        new ToolsScenario(),
        new GuardrailsScenario(),
        new ConversationScenario(),
        new RagScenario(),

        // Is it fast, cheap and stable enough, and which model should we use?
        new PerformanceScenario(),
        new StochasticScenario(),
        new CompareScenario(),

        // Is it safe?
        new RedTeamScenario(),

        // How do we run all of this in CI without paying for a model?
        new OfflineScenario(),
        new TraceScenario(),
        new DatasetScenario(),
    ];
}
