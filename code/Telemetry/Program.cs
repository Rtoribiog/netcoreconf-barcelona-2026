using System.ClientModel;
using Azure.AI.OpenAI;
using Azure.Monitor.OpenTelemetry.Exporter;
using dotenv.net;
using Microsoft.Agents.AI;
using OpenAI.Chat;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Spectre.Console;

DotEnv.Load();

var secrets = new
{
    AzureOpenAiEndpoint = Environment.GetEnvironmentVariable("AOAI_ENDPOINT") ?? throw new InvalidOperationException("AOAI_ENDPOINT is not set in environment variables."),
    AzureOpenAiKey = Environment.GetEnvironmentVariable("AOAI_API_KEY") ?? throw new InvalidOperationException("AOAI_API_KEY is not set in environment variables."),
    ChatDeploymentName = Environment.GetEnvironmentVariable("AOAI_GPT_MODEL") ?? throw new InvalidOperationException("AOAI_GPT_MODEL is not set in environment variables."),
    ApplicationInsightsConnectionString = Environment.GetEnvironmentVariable("APP_INSIGHTS_CONNECTION_STRING") ?? ""
};

string sourceName = "Rocketmind.AI.DemoAgent";
var tracerProviderBuilder = Sdk.CreateTracerProviderBuilder()
    .AddSource(sourceName)
    .AddSource("*Microsoft.Extensions.AI") // Listen to the Experimental.Microsoft.Extensions.AI source for chat client telemetry.
    .AddSource("*Microsoft.Extensions.Agents*") // Listen to the Experimental.Microsoft.Extensions.Agents source for agent telemetry.
    .AddConsoleExporter();

if (!string.IsNullOrWhiteSpace(secrets.ApplicationInsightsConnectionString))
{
    tracerProviderBuilder.AddAzureMonitorTraceExporter(
        options => options.ConnectionString = secrets.ApplicationInsightsConnectionString);
}

using TracerProvider tracerProvider = tracerProviderBuilder.Build();

AzureOpenAIClient client = new(new Uri(secrets.AzureOpenAiEndpoint), new ApiKeyCredential(secrets.AzureOpenAiKey));

AIAgent agent = client
    .GetChatClient(secrets.ChatDeploymentName)
    .AsAIAgent(
        name: "AgentWithTelemetry",
        instructions: "You are a helpful assistant that always provides accurate information.")
    .AsBuilder()
    .UseOpenTelemetry(sourceName, options =>
    {
        options.EnableSensitiveData = true; // Log LLM input and output data - be cautious with this in production!
    })
    .Build();

AgentSession session = await agent.CreateSessionAsync();

AnsiConsole.Write(new Rule("[bold blue]Agent with Telemetry Demo[/]").RuleStyle("blue"));
AnsiConsole.WriteLine();

AgentResponse response1 = await agent.RunAsync("Who was the first president of the United States?", session);
WriteResponse("Who was the first president of the United States?", response1);

AgentResponse response2 = await agent.RunAsync("When was the Declaration of Independence signed?", session);
WriteResponse("When was the Declaration of Independence signed?", response2);

AgentResponse response3 = await agent.RunAsync("When was the telephone invented?", session);
WriteResponse("When was the telephone invented?", response3);

AnsiConsole.Write(new Rule("[bold green]Demo Complete[/]").RuleStyle("green"));

static void WriteResponse(string question, AgentResponse response)
{
    AnsiConsole.MarkupLine($"[cyan]Q:[/] {question.EscapeMarkup()}");
    AnsiConsole.MarkupLine($"[green]A:[/] {response.ToString().EscapeMarkup()}");
    AnsiConsole.WriteLine();
}


/********************************************
Azure Monitor KQL:

dependencies
| extend cd = parse_json(customDimensions)
| project
    timestamp,
    id,
    duration,
    InTokens = cd["gen_ai.usage.input_tokens"],
    OutTokens = cd["gen_ai.usage.output_tokens"],
    AgentName = cd["gen_ai.agent.name"],
    AIModel = cd["gen_ai.response.model"],
    InputData = cd["gen_ai.input.messages"],
    OutputData = cd["gen_ai.output.messages"]
********************************************/