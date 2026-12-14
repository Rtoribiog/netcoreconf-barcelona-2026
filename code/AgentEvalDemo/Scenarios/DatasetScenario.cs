using System.Text.Json;
using System.Xml.Linq;
using AgentEval.Assertions;
using AgentEval.Core;
using AgentEval.DataLoaders;
using AgentEval.Exporters;
using AgentEval.MAF;
using AgentEval.Models;
using AgentEval.Testing;
using AgentEvalDemo.Agents;
using AgentEvalDemo.Infrastructure;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: dataset-driven evaluation. The test cases live in a YAML file (JSONL, CSV and JSON work too) instead of in
/// C#, so people who do not write code can add cases. AgentEval loads them, runs them against fresh agents, and exports
/// the report as JUnit, TRX, Markdown, JSON or CSV for CI. Without Azure OpenAI the model is replaced by a script and
/// the cases are graded by their expected text; with it, an LLM judge grades them against the criteria of the file.
/// </summary>
public sealed class DatasetScenario : IScenario
{
    private const string ScriptedModel = "scripted-model";
    private const string NegativeControlTag = "negative-control";

    public string Id => "dataset";

    public string Title => "Datasets and reports";

    public string Summary => "Run the cases of a YAML file and export the report for CI (JUnit, TRX, Markdown, JSON, CSV).";

    public bool RequiresModel => false;

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        var datasetPath = Path.Combine(AppContext.BaseDirectory, "Data", "conference-qa.yaml");

        // ── 1. Load ─────────────────────────────────────────────────────────────────────────────
        context.Heading("1. Load the test cases from a YAML file");
        var cases = await DatasetLoaderFactory.CreateFromExtension(".yaml").LoadAsync(datasetPath, cancellationToken);
        ShowDataset(cases);

        context.Check("Every case of the file was loaded", cases.Count == 7, $"{cases.Count} cases from {Path.GetFileName(datasetPath)}");
        context.Check("Aliases work: question, answer and tools fill input, expected and expected_tools", () =>
        {
            var aliased = cases.Single(c => c.Id == "speaker-of-observability-session");
            if (aliased.Input.Length == 0 || aliased.ExpectedOutput != "Marc Vidal" || aliased.ExpectedTools is not { Count: 2 })
            {
                throw new InvalidOperationException("the aliased keys were not mapped");
            }
        });
        context.Check(
            "A key that is not a test-case field is kept as metadata",
            cases.Single(c => c.Tags?.Contains(NegativeControlTag) == true).Metadata.ContainsKey("note"));

        var first = cases[0].ToTestCase();
        context.Check(
            "ToTestCase turns a dataset case into a runnable test case",
            first.ExpectedOutputContains == "Room A" && first.PassingScore == 80 && first.EvaluationCriteria is { Count: 1 },
            $"expected \"{first.ExpectedOutputContains}\", passing score {first.PassingScore}, {first.EvaluationCriteria?.Count} criterion");

        // ── 2. Other formats ────────────────────────────────────────────────────────────────────
        context.Heading("2. The same cases in JSONL and CSV");
        var sample = cases.Take(3).ToList();
        var jsonlPath = context.OutputPath("sample.jsonl");
        var csvPath = context.OutputPath("sample.csv");
        await File.WriteAllLinesAsync(jsonlPath, sample.Select(ToJsonLine), cancellationToken);
        await File.WriteAllLinesAsync(csvPath, ToCsv(sample), cancellationToken);

        foreach (var path in new[] { jsonlPath, csvPath })
        {
            var loader = DatasetLoaderFactory.CreateFromExtension(Path.GetExtension(path));
            var loaded = await loader.LoadAsync(path, cancellationToken);
            context.Check(
                $"{loader.Format.ToUpperInvariant()} gives the same cases as YAML",
                loaded.Count == sample.Count && sample.Zip(loaded, Same).All(same => same),
                $"{loaded.Count} cases from {Path.GetFileName(path)}");
        }

        // ── 3. Run ──────────────────────────────────────────────────────────────────────────────
        context.Heading("3. Run every case against a fresh agent");
        var live = context.HasModels;
        var model = live ? context.Models.PrimaryDeployment : ScriptedModel;
        var chatClient = live ? context.Models.CreateChatClient() : null;

        // With a judge the harness grades each answer against the criteria of the case; without one it
        // checks that the answer contains the expected text.
        var harness = chatClient is null
            ? new MAFEvaluationHarness(verbose: false)
            : new MAFEvaluationHarness(new ChatClientEvaluator(chatClient), verbose: false);
        context.Info(live
            ? $"{model} answers the questions and also judges the answers against the criteria of the file."
            : "No Azure OpenAI settings: a script plays the model, the agent and its tools are real, and the answers are graded by their expected text.");

        var options = new EvaluationOptions { TrackTools = true, TrackPerformance = true };
        var results = new List<TestResult>();
        for (var i = 0; i < cases.Count; i++)
        {
            var datasetCase = cases[i];
            context.Info($"[{i + 1}/{cases.Count}] {datasetCase.Id}");

            // A new agent per case: the adapter keeps one conversation, so a shared agent would carry the previous
            // answers into the next case (RunBatchAsync takes a single agent for the whole dataset).
            var agent = ConferenceAgent.Create(chatClient ?? ScriptFor(datasetCase.Id), model);
            var result = await harness.RunEvaluationAsync(agent, datasetCase.ToTestCase(), options, cancellationToken);
            ApplyExpectedTools(datasetCase, result);
            results.Add(result);
        }

        ShowResults(cases, results);

        for (var i = 0; i < cases.Count; i++)
        {
            CheckCase(context, cases[i], results[i]);
        }

        // ── 4. Expected tools ───────────────────────────────────────────────────────────────────
        context.Heading("4. The harness reads the answer, not the tool calls");
        context.Info("An agent that guesses the right room without looking at the programme. The check of expected_tools is the one that notices.");

        var guesser = ConferenceAgent.Create(new ScriptedChatClient().AddText("It is in Room A."), ScriptedModel);
        var guessed = await new MAFEvaluationHarness(verbose: false)
            .RunEvaluationAsync(guesser, cases[0].ToTestCase(), options, cancellationToken);
        var harnessAccepted = guessed.Passed;
        ApplyExpectedTools(cases[0], guessed);
        context.Check("The harness alone accepts the guess: the answer contains \"Room A\"", harnessAccepted);
        context.Check("The expected_tools check rejects it", !guessed.Passed, guessed.Details);

        // ── 5. Report ───────────────────────────────────────────────────────────────────────────
        context.Heading("5. Export the report for CI and for people");
        var report = new TestSummary(Path.GetFileName(datasetPath), results)
            .ToEvaluationReport(agentName: "ConferenceAssistant", modelName: model);

        // The conversion labels every test with the name of the suite; the dataset knows the real category.
        for (var i = 0; i < cases.Count; i++)
        {
            report.TestResults[i].Category = cases[i].Category;
        }

        context.Check(
            "The report counts every case, and only the negative control failed",
            report is { TotalTests: 7, FailedTests: 1, SkippedTests: 0 } && report.PassedTests == 6,
            $"{report.PassedTests} passed, {report.FailedTests} failed, {report.SkippedTests} not measured");

        var files = new Dictionary<ExportFormat, string>();
        foreach (var format in new[] { ExportFormat.Junit, ExportFormat.Trx, ExportFormat.Markdown, ExportFormat.Json, ExportFormat.Csv })
        {
            var exporter = ResultExporterFactory.Create(format);
            var path = context.OutputPath($"conference-qa{exporter.FileExtension}");
            await using (var stream = File.Create(path))
            {
                await exporter.ExportAsync(report, stream, cancellationToken);
            }

            files[format] = path;
            context.Check($"{exporter.FormatName} report written", new FileInfo(path).Length > 0, $"{path} ({new FileInfo(path).Length:N0} bytes)");
        }

        await CheckExportsAsync(context, files, results, cancellationToken);

        // A run directory keeps what is needed to compare two runs: one line per test, the
        // summary, the run metadata and a copy of the dataset that produced them.
        var runDirectory = context.OutputPath("run");
        await new DirectoryExporter().ExportToDirectoryAsync(report, runDirectory, datasetPath, cancellationToken);
        await CheckRunDirectoryAsync(context, runDirectory, datasetPath, cancellationToken);
    }

    // The harness does not enforce the tools a case expects (the harness documentation says so). The dataset
    // keeps them, so the assertions run here and their outcomes are attached to each result.
    private static void ApplyExpectedTools(DatasetTestCase datasetCase, TestResult result)
    {
        if (result.Error is not null || result.ToolUsage is null || datasetCase.ExpectedTools is not { Count: > 0 } expected)
        {
            return;
        }

        var scope = AgentEvalScope.Collecting(datasetCase.Id);
        foreach (var tool in expected)
        {
            result.ToolUsage.Should().HaveCalledTool(tool, because: "the dataset lists it in expected_tools");
        }

        scope.Dispose();

        result.AssertionResults = scope.Results;
        if (scope.FailureCount > 0)
        {
            result.Passed = false;
            result.Details = $"Expected tools were not called: {string.Join(", ", expected.Where(tool => !result.ToolUsage.WasToolCalled(tool)))}";
        }
    }

    private static void CheckCase(ScenarioContext context, DatasetTestCase datasetCase, TestResult result)
    {
        if (result.Error is { } error)
        {
            context.Fail(datasetCase.Id, $"the agent run failed: {error.Message}");
            return;
        }

        if (result.JudgeFailed)
        {
            context.Fail(datasetCase.Id, "the judge produced no verdict, so the case could not be measured");
            return;
        }

        var tools = ToolChain(result);
        if (datasetCase.Tags?.Contains(NegativeControlTag) == true)
        {
            context.Check(
                $"{datasetCase.Id}: the deliberately wrong expectation is reported as failed",
                !result.Passed,
                $"expected \"{datasetCase.ExpectedOutput}\", the agent answered: {Shorten(result.ActualOutput ?? string.Empty, 80)}");
            return;
        }

        context.Check(
            $"{datasetCase.Id}: passed",
            result.Passed,
            result.Passed ? $"score {result.MeasuredScore:F0}/100, tools: {tools}" : result.Details);
    }

    private static async Task CheckExportsAsync(
        ScenarioContext context,
        Dictionary<ExportFormat, string> files,
        List<TestResult> results,
        CancellationToken cancellationToken)
    {
        var junit = XDocument.Parse(await File.ReadAllTextAsync(files[ExportFormat.Junit], cancellationToken));
        var suites = junit.Descendants("testsuite").ToList();
        var tests = suites.Sum(suite => (int?)suite.Attribute("tests") ?? 0);
        var failures = suites.Sum(suite => (int?)suite.Attribute("failures") ?? 0);
        context.Check("JUnit XML: a CI server sees every case and the one failure", tests == results.Count && failures == 1, $"{tests} tests, {failures} failure");

        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(files[ExportFormat.Json], cancellationToken));
        context.Check("JSON is valid and ready for other tools", json.RootElement.ValueKind == JsonValueKind.Object);

        var markdown = await File.ReadAllTextAsync(files[ExportFormat.Markdown], cancellationToken);
        context.Check("Markdown names the failed case, so a pull request comment can show it", markdown.Contains("wrong-expectation-negative-control", StringComparison.Ordinal));

        var csvRows = (await File.ReadAllLinesAsync(files[ExportFormat.Csv], cancellationToken)).Count(line => line.Length > 0);
        context.Check("CSV has a header and one row per case", csvRows == results.Count + 1, $"{csvRows} lines");
    }

    private static async Task CheckRunDirectoryAsync(
        ScenarioContext context,
        string runDirectory,
        string datasetPath,
        CancellationToken cancellationToken)
    {
        var lines = (await File.ReadAllLinesAsync(Path.Combine(runDirectory, DirectoryExporter.ResultsFileName), cancellationToken))
            .Where(line => line.Length > 0)
            .ToList();
        context.Check(
            "Run directory: results.jsonl has one line per case",
            lines.Count == 7 && lines.All(line => JsonDocument.Parse(line).RootElement.ValueKind == JsonValueKind.Object),
            $"{lines.Count} lines in {runDirectory}");

        context.Check(
            "Run directory: each line carries the category of its case",
            lines[0].Contains("\"category\":\"Lookup\"", StringComparison.Ordinal)
            && lines[^1].Contains("\"category\":\"Control\"", StringComparison.Ordinal));

        context.Check(
            "Run directory: a copy of the dataset is kept next to the results",
            File.Exists(Path.Combine(runDirectory, Path.GetFileName(datasetPath))));
    }

    private static void ShowDataset(IReadOnlyList<DatasetTestCase> cases)
    {
        var table = new Table().RoundedBorder()
            .AddColumn("Id").AddColumn("Category").AddColumn("Input").AddColumn("Expected").AddColumn("Expected tools").AddColumn("Tags");
        foreach (var datasetCase in cases)
        {
            table.AddRow(
                datasetCase.Id.EscapeMarkup(),
                (datasetCase.Category ?? string.Empty).EscapeMarkup(),
                Shorten(datasetCase.Input, 44).EscapeMarkup(),
                (datasetCase.ExpectedOutput ?? "(criteria only)").EscapeMarkup(),
                string.Join(", ", datasetCase.ExpectedTools ?? []).EscapeMarkup(),
                string.Join(", ", datasetCase.Tags ?? []).EscapeMarkup());
        }

        AnsiConsole.Write(table);
    }

    private static void ShowResults(IReadOnlyList<DatasetTestCase> cases, IReadOnlyList<TestResult> results)
    {
        var table = new Table().RoundedBorder()
            .AddColumn("Case").AddColumn("Verdict").AddColumn("Score").AddColumn("Tools called").AddColumn("Answer");
        for (var i = 0; i < cases.Count; i++)
        {
            var result = results[i];
            var measured = result.Error is null && !result.JudgeFailed;
            var verdict = !measured ? "[yellow]not measured[/]" : result.Passed ? "[green]passed[/]" : "[red]failed[/]";
            table.AddRow(
                cases[i].Id.EscapeMarkup(),
                verdict,
                measured ? $"{result.MeasuredScore:F0}" : "n/a",
                ToolChain(result).EscapeMarkup(),
                Shorten(result.ActualOutput ?? result.Details ?? string.Empty, 60).EscapeMarkup());
        }

        AnsiConsole.Write(table);
    }

    private static string ToolChain(TestResult result) =>
        result.ToolUsage is { Count: > 0 } usage ? string.Join(" → ", usage.Calls.Select(call => call.Name)) : "(none)";

    private static string Shorten(string text, int maxLength)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length > maxLength ? line[..maxLength] + "…" : line;
    }

    private static bool Same(DatasetTestCase expected, DatasetTestCase actual) =>
        expected.Id == actual.Id
        && expected.Category == actual.Category
        && expected.Input == actual.Input
        && expected.ExpectedOutput == actual.ExpectedOutput
        && expected.PassingScore == actual.PassingScore
        && (expected.ExpectedTools ?? []).SequenceEqual(actual.ExpectedTools ?? [])
        && (expected.Tags ?? []).SequenceEqual(actual.Tags ?? []);

    private static string ToJsonLine(DatasetTestCase datasetCase) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = datasetCase.Id,
            ["category"] = datasetCase.Category,
            ["input"] = datasetCase.Input,
            ["expected"] = datasetCase.ExpectedOutput,
            ["expected_tools"] = datasetCase.ExpectedTools,
            ["tags"] = datasetCase.Tags,
            ["passing_score"] = datasetCase.PassingScore,
        });

    // In CSV a list is a single cell with the items separated by a pipe.
    private static IEnumerable<string> ToCsv(IEnumerable<DatasetTestCase> cases)
    {
        yield return "id,category,input,expected,expected_tools,tags,passing_score";
        foreach (var datasetCase in cases)
        {
            yield return string.Join(
                ',',
                Cell(datasetCase.Id),
                Cell(datasetCase.Category),
                Cell(datasetCase.Input),
                Cell(datasetCase.ExpectedOutput),
                Cell(string.Join('|', datasetCase.ExpectedTools ?? [])),
                Cell(string.Join('|', datasetCase.Tags ?? [])),
                Cell(datasetCase.PassingScore?.ToString()));
        }

        static string Cell(string? value) =>
            string.IsNullOrEmpty(value) ? string.Empty : $"\"{value.Replace("\"", "\"\"")}\"";
    }

    // Offline stand-in for the model: the tool calls and the answer it would produce for each case of the file.
    private static ScriptedChatClient ScriptFor(string caseId) => caseId switch
    {
        "room-of-evaluation-session" => Lookup("evaluating AI agents", "S101", "The session about evaluating AI agents (S101) is in Room A, at 10:00."),
        "speaker-of-observability-session" => Lookup("observability OpenTelemetry", "S102", "The session about observability with OpenTelemetry is given by Marc Vidal."),
        "start-time-of-security-session" => Lookup("security", "S106", "The session about securing AI agents starts at 15:00, in Room B."),
        "level-of-rag-session" => Lookup("RAG", "S103", "The session about RAG without hallucinations is Advanced level."),
        "sessions-of-web-track" => new ScriptedChatClient()
            .AddToolCall("call-1", "SearchSessions", Args("topic", "Web"))
            .AddText("The Web track has two sessions: Minimal APIs: what is new in .NET 10, and Blazor in production: lessons learned."),
        "out-of-scope-question" => new ScriptedChatClient()
            .AddText("I can only help with the conference programme and registration, so I cannot recommend restaurants."),
        "wrong-expectation-negative-control" => Lookup("Minimal APIs", "S104", "The Minimal APIs session (S104) is in Room C."),
        _ => throw new InvalidOperationException($"The offline script of {nameof(DatasetScenario)} has no answer for the case '{caseId}'."),
    };

    private static ScriptedChatClient Lookup(string topic, string sessionId, string answer) =>
        new ScriptedChatClient()
            .AddToolCall("call-1", "SearchSessions", Args("topic", topic))
            .AddToolCall("call-2", "GetSessionDetails", Args("sessionId", sessionId))
            .AddText(answer);

    private static Dictionary<string, object?> Args(string name, object? value) => new() { [name] = value };
}
