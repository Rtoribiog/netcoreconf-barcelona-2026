using Spectre.Console;

namespace AgentEvalDemo.Infrastructure;

public enum CheckStatus
{
    Passed,
    Failed,
    Skipped,
}

public sealed record CheckResult(string Name, CheckStatus Status, string? Detail = null);

/// <summary>
/// Everything a scenario needs: model access, an output folder and a small reporting API.
/// AgentEval assertions throw when they fail; <see cref="Check"/> turns those exceptions into report lines so
/// that one failed assertion does not stop the rest of the scenario.
/// </summary>
public sealed class ScenarioContext
{
    private readonly List<CheckResult> _results = [];
    private readonly ModelFactory? _models;
    private readonly string _outputDirectory;

    public ScenarioContext(ModelFactory? models, string outputDirectory)
    {
        _models = models;
        _outputDirectory = outputDirectory;
    }

    /// <summary>False when no Azure OpenAI settings were loaded (only offline-capable scenarios can run).</summary>
    public bool HasModels => _models is not null;

    public ModelFactory Models =>
        _models ?? throw new InvalidOperationException("This step needs Azure OpenAI, but no settings were loaded.");

    public IReadOnlyList<CheckResult> Results => _results;

    /// <summary>Returns a path inside the scenario output folder, creating the folder when needed.</summary>
    public string OutputPath(string fileName)
    {
        Directory.CreateDirectory(_outputDirectory);
        return Path.Combine(_outputDirectory, fileName);
    }

    public void Heading(string text) =>
        AnsiConsole.MarkupLine($"{Environment.NewLine}[bold yellow]» {text.EscapeMarkup()}[/]");

    public void Info(string text) =>
        AnsiConsole.MarkupLine($"  [grey]{text.EscapeMarkup()}[/]");

    public void Pass(string name, string? detail = null) => Record(CheckStatus.Passed, name, detail);

    public void Fail(string name, string detail) => Record(CheckStatus.Failed, name, detail);

    public void Skip(string name, string reason) => Record(CheckStatus.Skipped, name, reason);

    public void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            Pass(name, detail);
        }
        else
        {
            Fail(name, detail ?? "condition was false");
        }
    }

    /// <summary>Runs AgentEval assertions; an assertion failure becomes a failed check.</summary>
    public void Check(string name, Action assertions, string? detail = null)
    {
        try
        {
            assertions();
            Pass(name, detail);
        }
        catch (Exception ex) when (IsAssertionFailure(ex))
        {
            Fail(name, FirstLines(ex.Message));
        }
    }

    /// <summary>
    /// Negative control: the assertions are expected to fail. It proves that AgentEval really catches the
    /// problem, and shows what the failure message looks like.
    /// </summary>
    public void CheckFails(string name, Action assertions)
    {
        try
        {
            assertions();
            Fail(name, "the assertion passed, but it was expected to fail");
        }
        catch (Exception ex) when (IsAssertionFailure(ex))
        {
            Pass(name, $"caught as expected: {Summarize(ex.Message)}");
        }
    }

    private void Record(CheckStatus status, string name, string? detail)
    {
        _results.Add(new CheckResult(name, status, detail));

        var (icon, color) = status switch
        {
            CheckStatus.Passed => ("✓", "green"),
            CheckStatus.Failed => ("✗", "red"),
            _ => ("○", "yellow"),
        };

        AnsiConsole.MarkupLine($"  [{color}]{icon}[/] {name.EscapeMarkup()}");
        if (!string.IsNullOrWhiteSpace(detail))
        {
            foreach (var line in detail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AnsiConsole.MarkupLine($"      [grey]{line.EscapeMarkup()}[/]");
            }
        }
    }

    // AgentEval throws a family of dedicated exceptions (tool, response, performance, policy, red team,
    // stochastic...). Matching by name keeps genuine failures (HTTP errors, bugs) out of this bucket.
    private static bool IsAssertionFailure(Exception ex)
    {
        var type = ex.GetType();
        return type.Namespace?.StartsWith("AgentEval", StringComparison.Ordinal) == true
            && (type.Name.Contains("Assertion", StringComparison.Ordinal)
                || type.Name.Contains("Violation", StringComparison.Ordinal)
                || type.Name.Contains("Regression", StringComparison.Ordinal));
    }

    private static string FirstLines(string message, int maxLines = 3) =>
        string.Join('\n', MessageLines(message).Take(maxLines));

    // Behavioural-policy violations describe what the agent did in their "Action:" line; the other
    // assertion types explain themselves in the first line.
    private static string Summarize(string message)
    {
        var lines = MessageLines(message).ToList();
        return lines.FirstOrDefault(line => line.StartsWith("Action:", StringComparison.Ordinal))
            ?? lines.FirstOrDefault()
            ?? message;
    }

    // AgentEval starts some messages with a title line ("❌ Behavioral Policy Violation") that carries no information.
    private static IEnumerable<string> MessageLines(string message) =>
        message
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('❌'));
}
