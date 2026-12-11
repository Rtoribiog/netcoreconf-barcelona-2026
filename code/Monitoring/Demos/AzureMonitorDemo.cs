using System.Diagnostics;
using Azure;
using Azure.AI.OpenAI;
using Microsoft.ApplicationInsights;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monitoring.Options;
using OpenAI.Chat;
using Spectre.Console;

namespace Monitoring.Demos;

public class AzureMonitorDemo : IDemo
{
    private readonly ILogger _logger;
    private readonly OpenAiOptions _openAiOptions;
    private readonly TelemetryClient _telemetry;

    public string Name => "Azure Monitor Demo";

    public AzureMonitorDemo(ILogger<AzureMonitorDemo> logger,
        IOptions<OpenAiOptions> openAiOptions,
        TelemetryClient telemetry)
    {
        _logger = logger;
        _openAiOptions = openAiOptions.Value;
        _telemetry = telemetry;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _logger.LogInformation("Demo starting.");

        using var activity = Telemetry.ActivitySource.StartActivity("Azure OpenAI ChatCompletion", ActivityKind.Client);

        activity?.SetTag("ai.system", "azure_openai");
        activity?.SetTag("ai.operation", "chat_completions");
        activity?.SetTag("ai.model", _openAiOptions.ChatModelName);
        activity?.SetTag("server.address", new Uri(_openAiOptions.ApiEndpoint).Host);

        activity?.AddEvent(new ActivityEvent("client.created"));

        _telemetry.TrackEvent("client.created", new Dictionary<string, string>
        {
            ["demo.name"] = Name,
            ["ai.model"] = _openAiOptions.ChatModelName
        });

        try
        {
            var question = "What's the best mobile if we just focus on its camera (be very concise)?";

            var messages = new ChatMessage[]
            {
                new SystemChatMessage("You are a helpful assistant that talks like a geek."),
                new UserChatMessage("Hi, can you help me?"),
                new AssistantChatMessage("Sure thing! Ask me any question about techie gadgets?"),
                new UserChatMessage(question),
            };

            var systemText = messages.OfType<SystemChatMessage>().FirstOrDefault()?.Content?.ToString() ?? "";
            var systemPreview = Preview(systemText, 120);
            var userPreview = Preview(question, 200);

            activity?.SetTag("ai.prompt.system_preview", systemPreview);
            activity?.SetTag("ai.prompt.user_preview", userPreview);
            activity?.SetTag("ai.prompt.message_count", messages.Length);

            _logger.LogInformation("Calling Azure OpenAI. MessageCount={MessageCount}", messages.Length);

            activity?.AddEvent(new ActivityEvent("request.sent"));
            _telemetry.TrackEvent("request.sent", new Dictionary<string, string>
            {
                ["demo.name"] = Name,
                ["ai.model"] = _openAiOptions.ChatModelName,
                ["message_count"] = messages.Length.ToString()
            });

            using var callActivity = Telemetry.ActivitySource.StartActivity("AOAI SDK call", ActivityKind.Internal);

            AzureOpenAIClient azureClient = new(
                new Uri(_openAiOptions.ApiEndpoint),
                new AzureKeyCredential(_openAiOptions.ApiKey));

            ChatClient chatClient = azureClient.GetChatClient(_openAiOptions.ChatModelName);

            var completion = await chatClient.CompleteChatAsync(messages, cancellationToken: ct);

            activity?.AddEvent(new ActivityEvent("response.received"));
            _telemetry.TrackEvent("response.received", new Dictionary<string, string>
            {
                ["demo.name"] = Name,
                ["ai.model"] = _openAiOptions.ChatModelName
            });

            var usage = completion.Value.Usage;

            activity?.SetTag("ai.usage.prompt_tokens", usage.InputTokenCount);
            activity?.SetTag("ai.usage.completion_tokens", usage.OutputTokenCount);
            activity?.SetTag("ai.usage.total_tokens", usage.TotalTokenCount);

            _logger.LogInformation(
                "AOAI completed. Tokens: Total={Total}, Prompt={Prompt}, Completion={Completion}",
                usage.TotalTokenCount, usage.InputTokenCount, usage.OutputTokenCount);

            var answer = completion.Value.Content[0].Text;
            var roleName = completion.Value.Role.ToString();

            AnsiConsole.Write(new Rule("[bold yellow]Azure OpenAI Demo[/]").LeftJustified());
            AnsiConsole.MarkupLine($"[bold cyan]Question:[/] {Markup.Escape(question)}");

            var responsePanel = new Panel(Markup.FromInterpolated($"[white]{Markup.Escape(answer)}[/]"))
                .Header($"[bold green]{Markup.Escape(roleName)}[/]")
                .Border(BoxBorder.Rounded)
                .Expand();
            AnsiConsole.Write(responsePanel);

            var tokensTable = new Table()
                .Border(TableBorder.Rounded)
                .Title("[bold]Token usage[/]");

            tokensTable.AddColumn(new TableColumn("[grey]Type[/]").Centered());
            tokensTable.AddColumn(new TableColumn("[grey]Tokens[/]").Centered());
            tokensTable.AddRow("Total", usage.TotalTokenCount.ToString());
            tokensTable.AddRow("Prompt", usage.InputTokenCount.ToString());
            tokensTable.AddRow("Completion", usage.OutputTokenCount.ToString());

            AnsiConsole.Write(tokensTable);
            AnsiConsole.WriteLine();

            activity?.SetStatus(ActivityStatusCode.Ok);
            _logger.LogInformation("Demo finished successfully.");
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);

            activity?.AddException(ex);

            _telemetry.TrackException(ex);
            _logger.LogError(ex, "Demo failed.");
            throw;
        }
    }

    private static string Preview(string text, int max)
        => string.IsNullOrEmpty(text) ? "" : (text.Length <= max ? text : text[..max] + "…");
}
