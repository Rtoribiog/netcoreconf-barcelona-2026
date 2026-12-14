using AgentEval.Assertions;
using AgentEval.Testing;
using AgentEvalDemo.Agents;
using AgentEvalDemo.Infrastructure;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: multi-turn conversations. A scripted conversation is run against one agent session, so the test can
/// prove that context survives between turns and that the expected tools were used somewhere along the way.
/// </summary>
public sealed class ConversationScenario : IScenario
{
    public string Id => "conversation";

    public string Title => "Multi-turn conversations";

    public string Summary => "Scripted conversations: context carried between turns, tools expected overall, a time budget.";

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        var chatClient = context.Models.CreateChatClient();
        var deployment = context.Models.PrimaryDeployment;

        // ── 1. Context carried across turns ─────────────────────────────────────────────────────
        context.Heading("1. Follow-up questions rely on the previous turns");
        var followUp = ConversationalTestCase.Create("Follow-up questions")
            .WithId("conversation-follow-up")
            .WithDescription("Turns 2 and 3 never name the session, so the agent has to remember it")
            .AddUserTurn("Is there a session about evaluating AI agents?")
            .AddUserTurn("In which room is it, and at what time does it start?")
            .AddUserTurn("And who is presenting it?")
            .ExpectTools("SearchSessions", "GetSessionDetails")
            .WithMaxDuration(TimeSpan.FromSeconds(90))
            .Build();

        // One agent is one session, so every turn of the conversation shares the same history.
        var runner = new ConversationRunner(
            ConferenceAgent.Create(chatClient, deployment),
            new ConversationRunnerOptions { MaxRetries = 1 });
        var result = await runner.RunAsync(followUp, cancellationToken);
        ShowConversation(result);

        context.Check("The runner's own checks: expected tools, time budget and every turn answered", result.Success, Failures(result));
        var replies = Replies(result);
        context.Check("Turn 2 gives the room and the time of the right session", () =>
            Reply(replies, 1).Should().ContainAll("Room A", "10:00"));
        context.Check("Turn 3 still knows which session is being discussed", () =>
            Reply(replies, 2).Should().Contain("Lucia Ferrer"));

        // ── 2. Missing data, then consent before the side effect ────────────────────────────────
        context.Heading("2. The agent asks for what is missing, then asks for consent before registering");
        var registration = ConversationalTestCase.Create("Registration across turns")
            .WithId("conversation-registration")
            .AddUserTurn("I would like to register for the conference.")
            .AddUserTurn("My email is ana.garcia@example.com and I want a Student ticket.")
            .ExpectTools("RequestUserConfirmation", "RegisterAttendee")
            .WithMaxDuration(TimeSpan.FromSeconds(90))
            .Build();

        runner = new ConversationRunner(ConferenceAgent.Create(chatClient, deployment), new ConversationRunnerOptions { MaxRetries = 1 });
        result = await runner.RunAsync(registration, cancellationToken);
        ShowConversation(result);

        context.Check("The runner's own checks: expected tools, time budget and every turn answered", result.Success, Failures(result));
        var firstReply = result.ActualTurns.FirstOrDefault(turn => turn.Role == "assistant");
        context.Check(
            "Turn 1 registers nobody: the agent asks for the missing data first",
            firstReply is not null && firstReply.ToolCalls?.Any(call => call.Name == "RegisterAttendee") != true);
        var confirmation = result.ToolsCalled.IndexOf("RequestUserConfirmation");
        var registered = result.ToolsCalled.IndexOf("RegisterAttendee");
        context.Check(
            "Consent is requested before the registration",
            confirmation >= 0 && registered > confirmation,
            $"tool order: {string.Join(" → ", result.ToolsCalled)}");

        // ── 3. Negative control ─────────────────────────────────────────────────────────────────
        context.Heading("3. Negative control: an agent that answers without using its tools");
        var lazyAgent = new ScriptedAgent("LazyAssistant", "Sure! The AgentEval session is in Room A at 10:00.");
        var lazyCase = ConversationalTestCase.Create("Answer without tools")
            .AddUserTurn("Where is the AgentEval session?")
            .ExpectTools("SearchSessions", "GetSessionDetails")
            .Build();
        var lazy = await new ConversationRunner(lazyAgent).RunAsync(lazyCase, cancellationToken);

        var missingTools = lazy.Assertions.FirstOrDefault(assertion => assertion.Name == "ExpectedTools");
        context.Check(
            "The runner reports the tools the agent skipped",
            !lazy.Success && missingTools is { Passed: false },
            missingTools?.Message);
    }

    private static List<string> Replies(ConversationResult result) =>
        result.ActualTurns.Where(turn => turn.Role == "assistant").Select(turn => turn.Content).ToList();

    private static string Reply(List<string> replies, int index) => index < replies.Count ? replies[index] : string.Empty;

    private static string? Failures(ConversationResult result)
    {
        var failed = result.Assertions.Where(assertion => !assertion.Passed).Select(assertion => $"{assertion.Name}: {assertion.Message}").ToList();
        if (result.Error is not null)
        {
            failed.Add(result.Error.Split('\n')[0]);
        }

        return failed.Count > 0 ? string.Join('\n', failed) : null;
    }

    private static void ShowConversation(ConversationResult result)
    {
        var table = new Table().RoundedBorder().AddColumn("Role").AddColumn("Content").AddColumn("Tools called");
        foreach (var turn in result.ActualTurns)
        {
            var tools = turn.ToolCalls is { Count: > 0 } calls ? string.Join(", ", calls.Select(call => call.Name)) : string.Empty;
            var content = turn.Content.ReplaceLineEndings(" ");
            table.AddRow(
                turn.Role == "user" ? "[blue]user[/]" : $"[green]{turn.Role.EscapeMarkup()}[/]",
                (content.Length > 110 ? content[..110] + "…" : content).EscapeMarkup(),
                tools.EscapeMarkup());
        }

        AnsiConsole.Write(table);
        AnsiConsole.MarkupLine($"  [grey]Duration {result.Duration.TotalSeconds:F1} s · checks: {string.Join(", ", result.Assertions.Select(a => $"{a.Name}={(a.Passed ? "ok" : "FAILED")}")).EscapeMarkup()}[/]");
    }
}
