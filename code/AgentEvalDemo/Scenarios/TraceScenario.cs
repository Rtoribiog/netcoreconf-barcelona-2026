using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentEval.Core;
using AgentEval.MAF;
using AgentEval.Models;
using AgentEval.Testing;
using AgentEval.Tracing;
using AgentEvalDemo.Agents;
using AgentEvalDemo.Infrastructure;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: record and replay. A conversation is recorded once into a JSON trace; afterwards the agent's behaviour
/// can be tested again and again without a model, which makes regression tests free and perfectly repeatable.
/// With Azure OpenAI configured the trace is recorded from the real model; without it, from a scripted one.
/// </summary>
public sealed class TraceScenario : IScenario
{
    private const string Email = "ana.garcia@example.com";
    private const string EmailPattern = @"[\w.+-]+@[\w-]+(\.[\w-]+)+";

    private static readonly string[] Prompts =
    [
        "Which session is about security, and in which room is it?",
        $"And at what time does it start? You can send the reminder to {Email}.",
    ];

    public string Id => "trace";

    public string Title => "Record and replay";

    public string Summary => "Record a conversation into a JSON trace, then test it again without any model call.";

    public bool RequiresModel => false;

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        // ── 1. Record ───────────────────────────────────────────────────────────────────────────
        context.Heading("1. Record a conversation into a trace file");
        var (agent, model, mode) = CreateAgentToRecord(context);
        context.Info($"The agent talks to a {mode} model ({model}).");

        var tracePath = context.OutputPath("conference-agent.trace.json");
        await using (var recorder = new TraceRecordingAgent(
            agent,
            "conference-agent",
            new TraceRecordingOptions
            {
                ModelId = model,
                Metadata = new Dictionary<string, object> { ["mode"] = mode },

                // A trace is a file people commit and share: scrub personal data before it is written.
                Sanitizers = [RedactEmails],
            }))
        {
            foreach (var prompt in Prompts)
            {
                var response = await recorder.InvokeAsync(prompt, cancellationToken);
                context.Info($"user:  {prompt}");
                context.Info($"agent: {response.Text.ReplaceLineEndings(" ")}");
            }

            // AgentEval rc.3 sanitizes messages and tool results, but not tool arguments.
            SanitizeToolArguments(recorder.Trace);
            await recorder.SaveAsync(tracePath, cancellationToken);
        }

        var json = await File.ReadAllTextAsync(tracePath, cancellationToken);
        context.Check("The trace file was written", json.Length > 0, $"{tracePath} ({json.Length:N0} bytes)");
        context.Check("The attendee's e-mail address never reached the file", !json.Contains(Email, StringComparison.OrdinalIgnoreCase));

        // ── 2. Test the recorded behaviour ──────────────────────────────────────────────────────
        context.Heading("2. Test the recorded behaviour (no model involved)");
        var trace = await TraceSerializer.LoadFromFileAsync(tracePath, cancellationToken);
        ShowTrace(trace);

        var responses = trace.Entries.Where(entry => entry.Type == TraceEntryType.Response).ToList();
        var recordedCalls = responses.SelectMany(entry => entry.ToolCalls ?? []).ToList();
        var firstTools = responses.FirstOrDefault()?.ToolCalls?.Select(call => call.Name).ToArray() ?? [];
        var search = Array.IndexOf(firstTools, "SearchSessions");
        var details = Array.IndexOf(firstTools, "GetSessionDetails");

        context.Check("Two prompts, two recorded answers", responses.Count == Prompts.Length, $"{responses.Count} responses");
        context.Check(
            "The first answer was built by searching and then reading the details",
            search >= 0 && details > search,
            $"recorded tool calls: {string.Join(" → ", firstTools)}");
        context.Check("No recorded tool call failed", recordedCalls.All(call => !call.Failed), $"{recordedCalls.Count} tool calls recorded");
        context.Check(
            "The session summary and the tool-call count were captured",
            trace.Performance is { CallCount: 2, ToolCallCount: > 0 },
            trace.Performance is null ? null : $"{trace.Performance.CallCount} calls, {trace.Performance.ToolCallCount} tool calls, {trace.Performance.TotalTokens} tokens");

        // ── 3. Replay through the evaluation harness ────────────────────────────────────────────
        context.Heading("3. Replay the trace through the evaluation harness");
        var replay = new TraceReplayingAgent(trace);
        var harness = new MAFEvaluationHarness(verbose: false);
        var stopwatch = Stopwatch.StartNew();
        var room = await harness.RunEvaluationAsync(
            replay,
            new TestCase { Name = "Replay: room", Input = Prompts[0], ExpectedOutputContains = "Room B" },
            new EvaluationOptions(),
            cancellationToken);
        var time = await harness.RunEvaluationAsync(
            replay,
            new TestCase { Name = "Replay: start time", Input = Prompts[1], ExpectedOutputContains = "15:00" },
            new EvaluationOptions(),
            cancellationToken);
        stopwatch.Stop();
        room.ThrowIfRunFailed();
        time.ThrowIfRunFailed();

        context.Check("The replayed room answer still mentions Room B", room.Passed, room.ActualOutput);
        context.Check("The replayed start-time answer still mentions 15:00", time.Passed, time.ActualOutput);
        context.Check("Replay returns exactly what was recorded", room.ActualOutput == responses[0].Text && time.ActualOutput == responses[1].Text);
        context.Check("Every recorded turn was consumed", replay.IsComplete, $"{replay.CurrentIndex} of {replay.TotalPairs} turns");
        context.Info($"Replayed in {stopwatch.ElapsedMilliseconds} ms: no model call, no tokens billed.");
        context.Info("A replay carries the text and the token usage only. The tool calls live in the trace entries, so assert on them there (step 2).");

        // ── 4. Negative control ─────────────────────────────────────────────────────────────────
        context.Heading("4. Negative control: strict replay notices that the prompts changed");
        var strict = new TraceReplayingAgent(
            trace,
            new TraceReplayOptions
            {
                ValidateRequests = true,
                RequestMatchingMode = RequestMatchingMode.Exact,
                MismatchBehavior = MismatchBehavior.Throw,
            });

        await strict.InvokeAsync(Prompts[0], cancellationToken);
        context.Pass("The first prompt matches the recorded one, so the replay continues");
        try
        {
            await strict.InvokeAsync("What is the price of a ticket?", cancellationToken);
            context.Fail("A different prompt must stop a strict replay", "the replay accepted a prompt that was never recorded");
        }
        catch (TraceReplayMismatchException ex)
        {
            context.Pass("A prompt that was never recorded stops a strict replay", $"turn {ex.Index + 1}: expected \"{Shorten(ex.RecordedPrompt, 48)}\"");
        }

        context.Heading("5. Regression: nested and JSON-escaped tool arguments");
        var call = new TraceToolCall
        {
            Name = "RequestUserConfirmation",
            Arguments = """{"email":"ana.garcia@example.com","nested":{"recipients":["ana.garcia\u0040example.com",null]},"count":2,"approved":true}""",
        };
        var noArguments = new TraceToolCall { Name = "NoArguments" };
        var regression = new AgentTrace
        {
            Entries = [new TraceEntry { ToolCalls = [call, noArguments] }],
        };
        SanitizeToolArguments(regression);
        var arguments = JsonNode.Parse(call.Arguments ?? throw new InvalidOperationException("The sanitized arguments are missing."))
            ?? throw new InvalidOperationException("The sanitized arguments must be a JSON object.");
        context.Check(
            "Emails are redacted in plain and JSON-escaped nested values",
            arguments["email"]?.GetValue<string>() == "<email>"
                && arguments["nested"]?["recipients"]?[0]?.GetValue<string>() == "<email>");
        context.Check(
            "Redaction preserves numbers, booleans, nulls and absent arguments",
            arguments["count"]?.GetValue<int>() == 2
                && arguments["approved"]?.GetValue<bool>() == true
                && arguments["nested"]?["recipients"]?[1] is null
                && noArguments.Arguments is null);
    }

    private static string RedactEmails(string text) => Regex.Replace(text, EmailPattern, "<email>");

    private static void SanitizeToolArguments(AgentTrace trace)
    {
        foreach (var call in trace.Entries.SelectMany(entry => entry.ToolCalls ?? []))
        {
            if (call.Arguments is not null)
            {
                call.Arguments = JsonSerializer.Serialize(RedactArgumentValues(JsonNode.Parse(call.Arguments)));
            }
        }
    }

    private static JsonNode? RedactArgumentValues(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.Select(property =>
            KeyValuePair.Create(property.Key, RedactArgumentValues(property.Value)))),
        JsonArray array => new JsonArray(array.Select(RedactArgumentValues).ToArray()),
        JsonValue value when value.TryGetValue<string>(out var text) => JsonValue.Create(RedactEmails(text)),
        _ => node?.DeepClone(),
    };

    private static (IEvaluableAgent Agent, string Model, string Mode) CreateAgentToRecord(ScenarioContext context)
    {
        if (context.HasModels)
        {
            var deployment = context.Models.PrimaryDeployment;
            return (ConferenceAgent.Create(context.Models.CreateChatClient(), deployment), deployment, "live");
        }

        // The same agent and tools, with the model replaced by a script: a recording that needs no Azure.
        var script = new ScriptedChatClient()
            .AddToolCall("call-1", "SearchSessions", new Dictionary<string, object?> { ["topic"] = "security" })
            .AddToolCall("call-2", "GetSessionDetails", new Dictionary<string, object?> { ["sessionId"] = "S106" })
            .AddText("The security session is \"Securing AI agents: prompt injection and red teaming\", in Room B.", inTok: 410, outTok: 22)
            .AddToolCall("call-3", "RequestUserConfirmation", new Dictionary<string, object?> { ["action"] = $"Send a reminder to {Email}" })
            .AddText($"It starts at 15:00. The reminder request for {Email} was confirmed.", inTok: 460, outTok: 24);
        return (ConferenceAgent.Create(script, "scripted-model"), "scripted-model", "scripted");
    }

    private static void ShowTrace(AgentTrace trace)
    {
        var table = new Table().RoundedBorder().AddColumn("#").AddColumn("Entry").AddColumn("Content").AddColumn("Tool calls").AddColumn("ms").AddColumn("Tokens");
        foreach (var entry in trace.Entries)
        {
            var tools = entry.ToolCalls is { Count: > 0 } calls
                ? string.Join(", ", calls.Select(call => call.Failed ? $"{call.Name} ✗" : $"{call.Name} ✓"))
                : string.Empty;
            table.AddRow(
                entry.Index.ToString(),
                entry.Type.ToString().EscapeMarkup(),
                Shorten(entry.Prompt ?? entry.Text ?? string.Empty, 60).EscapeMarkup(),
                tools.EscapeMarkup(),
                entry.DurationMs?.ToString() ?? string.Empty,
                entry.TokenUsage is { } usage ? usage.TotalTokens.ToString() : string.Empty);
        }

        AnsiConsole.Write(table);
    }

    private static string Shorten(string text, int maxLength)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length > maxLength ? line[..maxLength] + "…" : line;
    }
}
