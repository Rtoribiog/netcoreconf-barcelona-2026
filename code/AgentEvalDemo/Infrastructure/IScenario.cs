namespace AgentEvalDemo.Infrastructure;

/// <summary>One self-contained demonstration of an AgentEval capability.</summary>
public interface IScenario
{
    /// <summary>Short identifier used on the command line (<c>--scenario tools</c>).</summary>
    string Id { get; }

    string Title { get; }

    /// <summary>The AgentEval capability the scenario showcases, in one line.</summary>
    string Summary { get; }

    /// <summary>
    /// False for scenarios that can run without Azure OpenAI (they use <see cref="ScenarioContext.HasModels"/> to
    /// decide what to do when it is missing).
    /// </summary>
    bool RequiresModel => true;

    Task RunAsync(ScenarioContext context, CancellationToken cancellationToken);
}
