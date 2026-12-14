# Testing the demos and viewing the results in Azure

This guide explains how to run the four demos, what a successful run looks like, and where to find each demo's data in the Azure portal.

| Demo | Azure services it calls | Where to see it in Azure | Local results |
|---|---|---|---|
| [Telemetry](Telemetry/README.md) | Azure OpenAI `gpt-4.1-mini` | Application Insights, role `unknown_service:Telemetry`; Azure OpenAI metrics | Console spans |
| [Monitoring](Monitoring/README.md) | Azure OpenAI `gpt-4.1-mini` | Application Insights, role `RocketMind.Monitoring.Demos`; Azure OpenAI metrics | Console spans |
| [Evaluation](Evaluation/Abyx.AI.EvaluationTests/README.md) | Azure OpenAI `gpt-4.1-mini` and `text-embedding-3-small`; Azure AI Search | Azure OpenAI and Azure AI Search metrics | TRX results, HTML report |
| [AgentEval](AgentEvalDemo/README.md) | Azure OpenAI `gpt-4.1-mini`, `gpt-4.1-nano`, and `text-embedding-3-small` | Azure OpenAI metrics | Markdown, JSON, SARIF, JUnit, and TRX reports |

Only Telemetry and Monitoring export telemetry to Application Insights. Evaluation and AgentEval write their results locally; in Azure, their model and search traffic is visible as resource metrics.

## 1. Before you start

Run every command from this `code` directory in PowerShell.

1. Install the .NET 10 SDK and the Azure CLI. [`global.json`](global.json) searches `["$host$", ".dotnet"]`, so if .NET 10 is installed only in `%LOCALAPPDATA%\Microsoft\dotnet` alongside a .NET 10+ system host, link `code\.dotnet` once (git-ignored) instead of modifying `PATH` in every terminal:

   ```powershell
   if (-not (Test-Path .dotnet)) {
       New-Item -ItemType Junction -Path .dotnet -Target (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')
   }
   ```

   If the system `dotnet` host itself is older than .NET 10, prepend `%LOCALAPPDATA%\Microsoft\dotnet` to `PATH` (`$env:DOTNET_ROOT = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'; $env:PATH = "$env:DOTNET_ROOT;$env:PATH"`).

2. Sign in with the account that owns the demo subscription, then confirm the account:

   ```powershell
   az login
   az account list --output table
   az account show --subscription <subscription-id> --query user.name --output tsv
   ```

3. Make sure the four git-ignored settings files exist: `Telemetry\.env`, `Monitoring\hostsettings.json`, `Evaluation\Abyx.AI.EvaluationTests\testsettings.json`, and `AgentEvalDemo\.env`. [`infra\provision-azure.ps1`](infra/provision-azure.ps1) creates the Azure resources and writes these files; see [Configure and run](../README.md#configure-and-run) for its options.

## 2. Run all four demos

```powershell
.\infra\test-demos.ps1
```

The script builds the solution, then runs Telemetry, Monitoring, Evaluation, and AgentEval. It continues after a failed demo and fails at the end if any demo failed. A full run takes about three minutes after the build and consumes Azure OpenAI tokens.

A successful run ends with output similar to:

```text
Demo       Passed ExitCode Seconds
----       ------ -------- -------
Telemetry    True        0       7
Monitoring   True        0       6
Evaluation   True        0    48.2
AgentEval    True        0    89.1

All four demos passed. Reports: ...\code\output\verification
```

The script writes `summary.json`, one log per demo, and `evaluation.trx` under `output\verification`, and AgentEval reports under `output\agenteval`. A successful exit code shows that the demos ran; to confirm that their telemetry reached Azure, use the [Application Insights queries](#application-insights-queries) below.

## 3. Run one demo at a time

### Telemetry

```powershell
cd Telemetry
dotnet run
```

Expected result: three questions and answers, followed by console output for three `invoke_agent AgentWithTelemetry(...)` spans and three `chat gpt-4.1-mini` spans. When `APP_INSIGHTS_CONNECTION_STRING` is set, the same six spans are sent to Application Insights. If it is empty, tracing is console-only.

### Monitoring

```powershell
cd Monitoring
dotnet run
```

Expected result: the model's answer, its token usage, and console spans. The demo sends one request (`Demo: Azure Monitor Demo`), its Azure OpenAI dependency spans, three custom events (`client.created`, `request.sent`, and `response.received`), and log traces to Application Insights. They all share one operation ID.

### Evaluation

```powershell
cd Evaluation\Abyx.AI.EvaluationTests
dotnet test
```

Expected result: `Passed! - Failed: 0, Passed: 10, Skipped: 0, Total: 10`. Then generate and open the HTML report:

```powershell
dotnet tool restore
dotnet aieval report -p ..\..\output\evaluation -o ..\..\output\evaluation\report.html --open
```

This report path matches the settings written by the provisioning script; if you configured the project by hand, pass your `StorageRootPath` to `-p`. The report intentionally shows one red equivalence metric: question 10 is a negative control with a wrong reference answer, and its test passes only when the evaluator rejects it.

### AgentEval

```powershell
cd AgentEvalDemo
dotnet run -- --list                                      # list the scenarios
dotnet run -- --all --output ..\output\agenteval          # run all 11 scenarios
dotnet run -- --scenario rag,redteam --output ..\output\agenteval
dotnet run -- --scenario offline                          # no Azure calls
```

Expected result: a summary table with every scenario `passed`, followed by `All checks passed.` The `guardrails` scenario can report one skipped check: when the Azure content filter rejects the instruction-privacy probe, the demo reports a skip rather than counting it as successful resistance.

Exit codes are `0` for success, `1` for a failed check, `2` for invalid arguments, and `3` for a configuration or runtime error.

## 4. Find the results in the Azure portal

1. Open <https://portal.azure.com> and sign in with the same account you used for `az login`.
2. If you use several accounts or tenants, check the directory in the account menu (top right) and use **Switch directory** if necessary. If the subscription is missing from resource lists, open **Settings** (gear icon) → **Directories + subscriptions** and include it in the default subscription filter.
3. Search for **Resource groups** and open `rg-netcoreconf2026-demos`.

The provisioning script creates these resources by default:

| Resource | Default name | Used by |
|---|---|---|
| Application Insights | `ncc2026-appi` | Telemetry and Monitoring |
| Log Analytics workspace | `ncc2026-law` | Stores the Application Insights data |
| Microsoft Foundry (`AIServices`, S0) | `ncc2026-foundry-<suffix>` | Model deployments for all four demos |
| Foundry project | `netcoreconf-demos` | Project organization and the Application Insights connection |
| Azure AI Search | `ncc2026-search-<suffix>` | Evaluation |

`<suffix>` is derived from the subscription ID and resource group name. If you passed `-FoundryName` or `-ProjectName`, use those names instead. Application Insights also creates a `Failure Anomalies - ncc2026-appi` alert rule automatically.

Telemetry usually appears within a few minutes. Set each view's time range so that it covers your run, for example **Last 30 minutes**.

### Application Insights: Telemetry and Monitoring

Open `ncc2026-appi`:

| Portal location | What to look for |
|---|---|
| **Agents (Preview)** | The Telemetry demo's `AgentWithTelemetry` agent, its model, and its token consumption. This view is in preview; if it is empty, use **Logs**. |
| **Investigate** → **Transaction search** | Filter by event type (**Request**, **Dependency**, **Custom Event**, or **Trace**). Select an item to open **End-to-end transaction details** for its whole operation. |
| **Investigate** → **Performance** → **Dependencies** | Durations of `invoke_agent AgentWithTelemetry(...)`, `chat gpt-4.1-mini`, `Azure OpenAI ChatCompletion`, and `POST /openai/deployments/gpt-4.1-mini/chat/completions`. |
| **Investigate** → **Failures** | Failed requests and dependencies. After a successful run, it should be empty. |
| **Investigate** → **Application map** | The `RocketMind.Monitoring.Demos` and `unknown_service:Telemetry` roles and their outgoing calls. |
| **Monitoring** → **Logs** | Run the queries below. If the editor opens in **Simple mode**, switch it to **KQL mode**. |

#### Application Insights queries

Everything received recently, by table and application:

```kusto
union requests, dependencies, customEvents, traces
| where timestamp > ago(30m)
| summarize Count = count(), LastSeen = max(timestamp) by itemType, cloud_RoleName
| order by LastSeen desc
```

Telemetry demo: agent and model spans with token usage:

```kusto
dependencies
| where timestamp > ago(30m)
| where cloud_RoleName == "unknown_service:Telemetry"
| project timestamp, name, duration, operation_Id,
    Agent = tostring(customDimensions["gen_ai.agent.name"]),
    Model = tostring(customDimensions["gen_ai.response.model"]),
    InputTokens = toint(customDimensions["gen_ai.usage.input_tokens"]),
    OutputTokens = toint(customDimensions["gen_ai.usage.output_tokens"])
| order by timestamp desc
```

Only the `invoke_agent` spans carry the agent name; the `chat` spans carry the model and token counts.

Telemetry demo: prompts and responses. The demo deliberately sets `EnableSensitiveData = true`; do not do this in production without approval.

```kusto
dependencies
| where timestamp > ago(30m)
| where name startswith "invoke_agent"
| project timestamp,
    Input = customDimensions["gen_ai.input.messages"],
    Output = customDimensions["gen_ai.output.messages"]
```

Token usage and average latency by model:

```kusto
dependencies
| where timestamp > ago(30m)
| where name startswith "chat "
| summarize Calls = count(),
    InputTokens = sum(toint(customDimensions["gen_ai.usage.input_tokens"])),
    OutputTokens = sum(toint(customDimensions["gen_ai.usage.output_tokens"])),
    AvgDurationMs = round(avg(duration), 0)
    by Model = tostring(customDimensions["gen_ai.response.model"])
```

Monitoring demo: the three custom events:

```kusto
customEvents
| where timestamp > ago(30m)
| where tostring(customDimensions["demo.name"]) == "Azure Monitor Demo"
| project timestamp, name, operation_Id, customDimensions
| order by timestamp desc
```

Expect `client.created`, `request.sent`, and `response.received`. The same names also appear in `traces` as span events, but only `customEvents` proves that `TelemetryClient.TrackEvent` worked; see the [Monitoring guide](Monitoring/README.md).

Monitoring demo: everything recorded for its latest run, in order:

```kusto
let latestOperation = toscalar(
    customEvents
    | where timestamp > ago(30m)
    | where tostring(customDimensions["demo.name"]) == "Azure Monitor Demo"
    | top 1 by timestamp desc
    | project operation_Id);
union requests, dependencies, customEvents, traces
| where operation_Id == latestOperation
| project timestamp, itemType, name, message, duration
| order by timestamp asc
```

### Log Analytics workspace

Application Insights stores the same records in the `ncc2026-law` workspace. Open its **Logs** to query them with the workspace table and column names:

| Application Insights | Log Analytics workspace |
|---|---|
| `requests`, `dependencies`, `customEvents`, `traces` | `AppRequests`, `AppDependencies`, `AppEvents`, `AppTraces` |
| `timestamp`, `cloud_RoleName`, `operation_Id`, `customDimensions` | `TimeGenerated`, `AppRoleName`, `OperationId`, `Properties` |

```kusto
AppEvents
| where TimeGenerated > ago(30m)
| where tostring(Properties["demo.name"]) == "Azure Monitor Demo"
| project TimeGenerated, Name, OperationId, AppRoleName
| order by TimeGenerated desc
```

### Microsoft Foundry: all four demos

Open <https://ai.azure.com>, select the correct directory/subscription, and open the `netcoreconf-demos` project under `ncc2026-foundry-<suffix>`. Open the model deployments view (called **Models + endpoints** in the classic portal) to inspect the three deployments or use their playgrounds. The project has an Application Insights connection to `ncc2026-appi`; use its tracing view where available, or the Application Insights queries above.

The demos still call `https://<foundry-name>.openai.azure.com/` through the Azure OpenAI SDK. This is a supported endpoint on the `AIServices` resource; do not replace it with the project's `/api/projects/...` endpoint. Local Evaluation and AgentEval reports are not automatically uploaded into Foundry Evaluations, and connecting Application Insights does not automatically instrument AgentEval.

In the Azure portal, open the `ncc2026-foundry-<suffix>` resource, then **Monitoring** → **Metrics**. Set the time range to **Last hour**, select a metric, and use **Apply splitting** by **ModelDeploymentName** to separate `gpt-4.1-mini` (all demos), `gpt-4.1-nano` (the AgentEval `compare` scenario), and `text-embedding-3-small` (Evaluation and the AgentEval `rag` scenario).

| Metric | What it shows |
|---|---|
| **Azure OpenAI Requests** | Calls per deployment. Split by **StatusCode** to find throttling (`429`) or other errors. |
| **Input Tokens**, **Output Tokens**, **Total Tokens** | Token consumption during the runs. |
| **Time to Response** | Model latency. |

These metrics count traffic but not evaluation results. In our tests, neither **Azure OpenAI Requests** nor **Blocked Volume** reflected the content-filter rejection behind the AgentEval `guardrails` skip; use the AgentEval console output and reports for that.

### Azure AI Search: Evaluation

Open the `ncc2026-search-<suffix>` service:

- **Monitoring** → **Metrics** → **Search queries per second** shows the retrieval queries made by the Evaluation tests.
- **Search management** → **Indexes** shows `rag-evaluation-demo` only while the Evaluation tests are running; the test fixture deletes the index when it finishes. To inspect its fictional documents, open the index during a run and use **Search explorer**.

## 5. Local reports

These outputs are git-ignored.

| File or folder | Contents |
|---|---|
| `output\verification\summary.json` | Result, exit code, and duration of each demo from `test-demos.ps1` |
| `output\verification\*.log`, `evaluation.trx` | Console output of each demo and the Evaluation VSTest results |
| `output\evaluation\report.html` | Evaluation report generated by `dotnet aieval report` |
| `output\agenteval\redteam\` | Red-team results in Markdown, JSON, SARIF, and JUnit, plus an OWASP compliance summary |
| `output\agenteval\compare\model-comparison.md` | Comparison of `gpt-4.1-mini` and `gpt-4.1-nano` |
| `output\agenteval\dataset\` | Dataset results in JSON, CSV, Markdown, TRX, and JUnit XML |
| `output\agenteval\rag\generation-metrics.json` | RAG scores, judge reasoning, and the judge prompt used |
| `output\agenteval\trace\conference-agent.trace.json` | Recorded agent trace used for replay |

The red-team and dataset reports intentionally include failing negative controls, so they are not green CI reports. Passing scenario checks are not a security certification.

## 6. Check from the terminal

`az monitor app-insights query` requires the `application-insights` Azure CLI extension. When you pass KQL through `az` on Windows, keep the query on one line and use single-quoted KQL strings; the Azure CLI wrapper can drop double quotes and line breaks.

```powershell
az monitor app-insights query --subscription <subscription-id> `
  --resource-group rg-netcoreconf2026-demos --app ncc2026-appi `
  --analytics-query "customEvents | where timestamp > ago(30m) | where tostring(customDimensions['demo.name']) == 'Azure Monitor Demo' | project timestamp, name, operation_Id"
```

Foundry-hosted OpenAI token usage per deployment for the last hour:

```powershell
$foundryId = az cognitiveservices account show --subscription <subscription-id> `
  --resource-group rg-netcoreconf2026-demos --name <foundry-resource-name> --query id --output tsv
az monitor metrics list --subscription <subscription-id> --resource $foundryId --metric TotalTokens --interval PT5M `
  --aggregation Total --filter "ModelDeploymentName eq '*'" --output table
```

## 7. Troubleshooting

| Symptom | What to check |
|---|---|
| No data in Application Insights | Wait a few minutes and widen the time range. Confirm the portal directory and subscription filter. Confirm that `APP_INSIGHTS_CONNECTION_STRING` (Telemetry) or `ApplicationInsights:ConnectionString` (Monitoring) is set. |
| Monitoring event names appear in `traces` but not in `customEvents` | These are span events; check `customEvents` with the query above and see the [Monitoring guide](Monitoring/README.md). |
| **Agents (Preview)** is empty | Use **Logs** and the queries above; the view is in preview. |
| `429` responses or slow runs | Check **Azure OpenAI Requests** split by **StatusCode**. Run fewer AgentEval scenarios or increase the deployment capacity. |
| The resource group is not visible | Check the directory and subscription filter in the portal. |
| `rag-evaluation-demo` is not in Azure AI Search | Expected after the tests finish; the fixture deletes it. |
| `Missing configuration` from `test-demos.ps1` | Run `infra\provision-azure.ps1` or fill in the demo's settings template. |
| `dotnet build` succeeds, but VS Code reports `System.Object is not defined` or `NETSDK1045` | VS Code's C# Dev Kit `BuildHost` cached an older system SDK before `global.json` or `dotnet.projectSdkPath` was configured. Ensure `code\.dotnet` points to `%LOCALAPPDATA%\Microsoft\dotnet` (or `dotnet.projectSdkPath` is set in VS Code User settings), then run **Ctrl+Shift+P → Developer: Reload Window** so C# Dev Kit restarts its `BuildHost` on .NET 10. |

Azure resources and model calls can incur charges. To delete the demo resources when you finish, follow the cleanup command in the [root README](../README.md#configure-and-run).
