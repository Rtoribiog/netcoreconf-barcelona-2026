# Azure Monitor demo

Runs one Azure OpenAI chat request, displays its answer and token usage, and sends application events and OpenTelemetry spans to Application Insights. The console also displays the spans.

The Application Insights SDK supplies the Azure exporter. This short-lived demo explicitly uses 100% trace sampling and enables informational application events. Before shutdown it awaits telemetry flushing with a 30-second timeout and reports a failed flush as an error. Adjust sampling and logging volume before using this configuration in production.

Trace-based log sampling is disabled deliberately. The pinned exporter's [log filter](https://github.com/Azure/azure-sdk-for-net/blob/73d5a6f970a6b0903522c8965ec948be4bef609c/sdk/monitor/Azure.Monitor.OpenTelemetry.Exporter/src/Internals/LogFilteringProcessor.cs) compares trace flags for exact equality; .NET 10 records can also carry `RandomTraceId`, causing otherwise recorded logs to be discarded. With this demo's 100% sampling, keeping all application events is the intended behavior.

## Run

Requires the .NET 10 SDK, an Azure OpenAI chat deployment on a Microsoft Foundry resource, and workspace-based Application Insights. Use the resource's `https://<foundry-name>.openai.azure.com/` endpoint in `OpenAi:ApiEndpoint`, not its project endpoint.

From this directory:

```powershell
Copy-Item hostsettings.TEMPLATE.json hostsettings.json
# Fill in ApplicationInsights:ConnectionString and the OpenAi settings.
dotnet run
```

Alternatively, [`..\infra\provision-azure.ps1`](../infra/provision-azure.ps1) creates the shared demo resources and writes the git-ignored configuration. `EmbeddingsModelName` is part of the shared settings but this demo only calls the chat deployment.

## Verify ingestion

Allow a few minutes for ingestion, then use Application Insights **Logs**:

```kusto
customEvents
| where timestamp > ago(30m)
| where tostring(customDimensions["demo.name"]) == "Azure Monitor Demo"
| project timestamp, name, operation_Id, customDimensions
| order by timestamp desc
```

The expected event names are `client.created`, `request.sent`, and `response.received`. If the model call fails, the demo logs the exception and exits unsuccessfully rather than showing a successful result.

The same names also appear as span events in `traces`, without the custom `demo.name` property. Those span events alone do not prove that `TelemetryClient.TrackEvent` works; check `customEvents` with the query above.

To inspect the correlated spans:

```kusto
union requests, dependencies
| where timestamp > ago(30m)
| where cloud_RoleName == "RocketMind.Monitoring.Demos"
| project timestamp, name, operation_Id, duration, success
| order by timestamp desc
```

Successful flushing means the SDK processed its buffers; verify ingestion with these queries rather than assuming a successful console run proves the data reached Azure.

The sample records a short prompt preview. Use only fictional/non-sensitive prompts; review what you export before adapting it for production.
