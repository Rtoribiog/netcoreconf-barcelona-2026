using AgentEval.Assertions;
using AgentEval.Models;
using Spectre.Console;

namespace AgentEvalDemo.Infrastructure;

/// <summary>Console views shared by the scenarios.</summary>
public static class RunView
{
    /// <summary>Prints what the agent answered and the tool calls AgentEval recorded for that run.</summary>
    public static void ShowRun(ScenarioContext context, TestResult result)
    {
        var answer = result.ActualOutput ?? string.Empty;
        AnsiConsole.MarkupLine($"  [cyan]Answer:[/] {answer.ReplaceLineEndings(" ").EscapeMarkup()}");

        if (result.Timeline is { TotalToolCalls: > 0 } timeline)
        {
            AnsiConsole.MarkupLine($"  [cyan]Tool timeline:[/] {timeline.ToCompactSummary().EscapeMarkup()}");
        }
        else
        {
            context.Info("(no tool calls were recorded)");
        }
    }

    /// <summary>Prints every outcome an <see cref="AgentEvalScope"/> collected: passed, failed or inconclusive.</summary>
    public static void ShowScope(AgentEvalScope scope)
    {
        var table = new Table().RoundedBorder().AddColumn("Outcome").AddColumn("Assertion");
        foreach (var outcome in scope.Results)
        {
            var color = outcome.Outcome.ToString() switch
            {
                "Passed" => "green",
                "Failed" => "red",
                _ => "yellow",
            };
            table.AddRow($"[{color}]{outcome.Outcome.ToString().EscapeMarkup()}[/]", outcome.Assertion.EscapeMarkup());
        }

        AnsiConsole.Write(table);
    }
}
