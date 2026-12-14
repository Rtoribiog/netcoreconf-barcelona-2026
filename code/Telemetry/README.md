# Agent telemetry demo

Runs three questions through a Microsoft Agent Framework agent backed by Azure OpenAI. OpenTelemetry spans are printed to the console and, when configured, exported to Application Insights.

## Run

Requires the .NET 10 SDK and an Azure OpenAI chat deployment on a Microsoft Foundry resource. Use the resource's `https://<foundry-name>.openai.azure.com/` endpoint in `AOAI_ENDPOINT`, not its project endpoint.

From this directory:

```powershell
Copy-Item .env.TEMPLATE .env
# Fill in the endpoint, deployment, and API key.
dotnet run
```

Set `APP_INSIGHTS_CONNECTION_STRING` to enable the Azure Monitor exporter. Leaving it empty enables console-only tracing. The shared [`..\infra\provision-azure.ps1`](../infra/provision-azure.ps1) script creates the resources and writes this git-ignored file automatically.

## Verify ingestion

Allow a few minutes for ingestion, then use Application Insights **Logs**:

```kusto
dependencies
| where timestamp > ago(30m)
| extend AgentName = tostring(customDimensions["gen_ai.agent.name"])
| where AgentName == "AgentWithTelemetry"
| project timestamp, name, duration, operation_Id,
    AgentName,
    Model = customDimensions["gen_ai.response.model"],
    InputTokens = customDimensions["gen_ai.usage.input_tokens"],
    OutputTokens = customDimensions["gen_ai.usage.output_tokens"]
| order by timestamp desc
```

Agent spans can appear in `requests` rather than `dependencies`, depending on their activity kind. Use `union requests, dependencies` to inspect both.

**Privacy:** `EnableSensitiveData = true` is deliberate for this educational demo: prompts and responses may be exported. Turn it off for production unless you have explicitly approved the data collection.
