using System.Diagnostics;
using AgentEvalDemo.Infrastructure;
using AgentEvalDemo.Scenarios;
using Spectre.Console;

// Exit codes: 0 = everything passed, 1 = at least one check failed, 2 = bad usage, 3 = configuration or runtime error.
Console.OutputEncoding = System.Text.Encoding.UTF8;
var options = CommandLineOptions.Parse(args);
var scenarios = ScenarioCatalog.All;

AnsiConsole.Write(new Rule("[bold blue]AgentEval demo - NetCoreConf Barcelona 2026[/]").RuleStyle("blue"));
AnsiConsole.WriteLine();

if (options.Error is not null)
{
    AnsiConsole.MarkupLine($"[red]{options.Error.EscapeMarkup()}[/]");
    PrintUsage();
    return 2;
}

if (options.ShowHelp)
{
    PrintUsage();
    return 0;
}

if (options.ListScenarios)
{
    PrintScenarioTable(scenarios);
    return 0;
}

var selected = SelectScenarios(options, scenarios, out var selectionError);
if (selectionError is not null)
{
    AnsiConsole.MarkupLine($"[red]{selectionError.EscapeMarkup()}[/]");
    PrintUsage();
    return 2;
}

var hasSettings = DemoSettings.TryLoad(out var settings, out var problems);
if (!hasSettings)
{
    var needsModel = selected.Any(scenario => scenario.RequiresModel);
    var color = needsModel ? "red" : "yellow";
    AnsiConsole.MarkupLine($"[{color}]The Azure OpenAI settings are incomplete:[/]");
    foreach (var problem in problems)
    {
        AnsiConsole.MarkupLine($"  [{color}]-[/] {problem.EscapeMarkup()}");
    }

    if (needsModel)
    {
        AnsiConsole.MarkupLine("[grey]Copy .env.TEMPLATE to .env and fill it in (see README.md).[/]");
        return 3;
    }

    AnsiConsole.MarkupLine("[yellow]Running offline: only the steps that do not call a model will execute.[/]");
}

ModelFactory? models = null;
if (hasSettings)
{
    models = new ModelFactory(settings!);
    if (!DemoPricing.Register(settings!.Deployment))
    {
        AnsiConsole.MarkupLine(
            $"[yellow]No list price known for '{settings.Deployment.EscapeMarkup()}': cost checks will be skipped. " +
            "Set AOAI_PRICE_INPUT_PER_1K and AOAI_PRICE_OUTPUT_PER_1K to enable them.[/]");
    }

    if (settings.SecondDeployment is not null)
    {
        DemoPricing.Register(settings.SecondDeployment, useOverrides: false);
    }

    AnsiConsole.MarkupLine($"[grey]Endpoint:[/]    {settings.Endpoint.Host.EscapeMarkup()}");
    AnsiConsole.MarkupLine($"[grey]Deployment:[/]  {settings.Deployment.EscapeMarkup()}");
    AnsiConsole.MarkupLine($"[grey]Auth:[/]        {settings.AuthenticationMode.EscapeMarkup()}");
}

AnsiConsole.MarkupLine($"[grey]Output:[/]      {options.OutputDirectory.EscapeMarkup()}");

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

var summary = new List<(IScenario Scenario, ScenarioContext Context, TimeSpan Elapsed, Exception? Error)>();
foreach (var scenario in selected)
{
    AnsiConsole.WriteLine();
    AnsiConsole.Write(new Rule($"[bold]{scenario.Id.EscapeMarkup()}[/] - {scenario.Title.EscapeMarkup()}").LeftJustified().RuleStyle("blue"));
    AnsiConsole.MarkupLine($"[grey]{scenario.Summary.EscapeMarkup()}[/]");

    var context = new ScenarioContext(models, Path.Combine(options.OutputDirectory, scenario.Id));
    var stopwatch = Stopwatch.StartNew();
    Exception? error = null;
    try
    {
        await scenario.RunAsync(context, cancellation.Token);
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
        summary.Add((scenario, context, stopwatch.Elapsed, null));
        break;
    }
    catch (Exception ex)
    {
        error = ex;
        AnsiConsole.MarkupLine($"[red]The scenario stopped with an unexpected error:[/] {ex.GetType().Name.EscapeMarkup()}");
        AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
    }

    summary.Add((scenario, context, stopwatch.Elapsed, error));
}

return PrintSummary(summary);

static void PrintUsage()
{
    AnsiConsole.MarkupLine("""
        [bold]Usage[/]
          dotnet run -- [grey]--list[/]                      list the scenarios
          dotnet run -- [grey]--scenario tools,redteam[/]    run one or more scenarios
          dotnet run -- [grey]--all[/]                       run every scenario
          dotnet run                                  pick the scenarios interactively

        [bold]Options[/]
          -l, --list              list the scenarios and exit
          -s, --scenario <ids>    comma separated scenario ids (can be repeated)
          -a, --all               run every scenario
          -o, --output <dir>      folder for the generated reports (default: ./output)
          -h, --help              show this help
        """);
}

static void PrintScenarioTable(IReadOnlyList<IScenario> scenarios)
{
    var table = new Table().RoundedBorder().AddColumn("Id").AddColumn("Scenario").AddColumn("AgentEval feature");
    foreach (var scenario in scenarios)
    {
        table.AddRow(
            $"[bold]{scenario.Id.EscapeMarkup()}[/]",
            scenario.Title.EscapeMarkup(),
            scenario.Summary.EscapeMarkup());
    }

    AnsiConsole.Write(table);
}

static List<IScenario> SelectScenarios(CommandLineOptions options, IReadOnlyList<IScenario> scenarios, out string? error)
{
    error = null;

    if (options.RunAll)
    {
        return [.. scenarios];
    }

    if (options.ScenarioIds.Count > 0)
    {
        var chosen = new List<IScenario>();
        foreach (var id in options.ScenarioIds)
        {
            var match = scenarios.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                error = $"Unknown scenario '{id}'. Use --list to see the available ids.";
                return [];
            }

            if (!chosen.Contains(match))
            {
                chosen.Add(match);
            }
        }

        return chosen;
    }

    if (!AnsiConsole.Profile.Capabilities.Interactive)
    {
        error = "Nothing to run: pass --scenario <ids> or --all when the console is not interactive.";
        return [];
    }

    return AnsiConsole.Prompt(
        new MultiSelectionPrompt<IScenario>()
            .Title("Which scenarios do you want to run? [grey](space = toggle, enter = run)[/]")
            .Required()
            .PageSize(15)
            .UseConverter(scenario => $"{scenario.Id} - {scenario.Title}".EscapeMarkup())
            .AddChoices(scenarios));
}

static int PrintSummary(List<(IScenario Scenario, ScenarioContext Context, TimeSpan Elapsed, Exception? Error)> summary)
{
    AnsiConsole.WriteLine();
    AnsiConsole.Write(new Rule("[bold blue]Summary[/]").RuleStyle("blue"));

    var table = new Table()
        .RoundedBorder()
        .AddColumn("Scenario")
        .AddColumn(new TableColumn("Passed").RightAligned())
        .AddColumn(new TableColumn("Failed").RightAligned())
        .AddColumn(new TableColumn("Skipped").RightAligned())
        .AddColumn(new TableColumn("Time").RightAligned())
        .AddColumn("Status");

    var failed = 0;
    var errors = 0;
    foreach (var (scenario, context, elapsed, error) in summary)
    {
        var passed = context.Results.Count(r => r.Status == CheckStatus.Passed);
        var failures = context.Results.Count(r => r.Status == CheckStatus.Failed);
        var skipped = context.Results.Count(r => r.Status == CheckStatus.Skipped);

        failed += failures;
        var status = error is not null
            ? "[red]error[/]"
            : failures > 0
                ? "[red]failed[/]"
                : passed == 0 && skipped > 0 ? "[yellow]skipped[/]" : "[green]passed[/]";
        if (error is not null)
        {
            errors++;
        }

        table.AddRow(
            scenario.Id.EscapeMarkup(),
            passed.ToString(),
            failures > 0 ? $"[red]{failures}[/]" : "0",
            skipped.ToString(),
            $"{elapsed.TotalSeconds:F1}s",
            status);
    }

    AnsiConsole.Write(table);

    if (errors > 0)
    {
        AnsiConsole.MarkupLine($"[red]{errors} scenario(s) stopped with an error.[/]");
        return 3;
    }

    if (failed > 0)
    {
        AnsiConsole.MarkupLine($"[red]{failed} check(s) failed.[/]");
        return 1;
    }

    AnsiConsole.MarkupLine("[green]All checks passed.[/]");
    return 0;
}
