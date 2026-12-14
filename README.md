# netcoreconf-barcelona-2026

## Evaluación y Logging en Aplicaciones de IA: Mejores Prácticas y Herramientas

**Descripción**

Has implementado IA en tu aplicación, ¡felicidades! Pero, ¿y ahora qué? Aquí viene la parte divertida: asegurarte de que todo funcione como debe. En esta sesión vamos a hablar de cómo evaluar y monitorear el rendimiento de tus modelos de IA, y te contaremos algunos trucos para gestionar registros de actividad sin volverte loco. También exploraremos las mejores herramientas para mantener todo en orden, como Azure Monitor y Application Insights, que son como tener un asistente personal vigilando que tu IA no se desvíe del camino. Porque ya sabes, lo último que quieres es que tu IA empiece a hacer cosas raras cuando nadie la está mirando.

## Demos

The code samples in [`code/`](code/) cover Azure evaluation, observability, and AgentEval:

- **[Evaluation](code/Evaluation/Abyx.AI.EvaluationTests/README.md)** — evaluate RAG answers with `Microsoft.Extensions.AI.Evaluation`.
- **[Monitoring](code/Monitoring/README.md)** — instrument an Azure OpenAI call with Azure Monitor and Application Insights.
- **[Telemetry](code/Telemetry/README.md)** — trace an agent and its model calls with OpenTelemetry and Azure Monitor.
- **[AgentEval](code/AgentEvalDemo/README.md)** — exercise tool assertions, guardrails, multi-turn conversations, RAG metrics, performance and cost budgets, stochastic tests, model comparisons, red-team scans, traces, and datasets.

See **[code/TESTING.md](code/TESTING.md)** for step-by-step test instructions, expected results, and where to view each demo's data in the Azure portal.

### Build

Install the .NET 10 SDK, then build all four demos:

```powershell
cd code
dotnet build NetCoreConf2026.sln
```

[`code/global.json`](code/global.json) pins `.NET 10.0.100+` with `sdk.paths` set to `["$host$", ".dotnet"]`. If .NET 10 is installed per-user in `%LOCALAPPDATA%\Microsoft\dotnet` while `C:\Program Files\dotnet` has an older SDK, link `code\.dotnet` once (git-ignored) so `dotnet` resolves SDK 10 automatically when the system host is .NET 10+, or prepend `%LOCALAPPDATA%\Microsoft\dotnet` to `PATH` when the system host is older:

```powershell
New-Item -ItemType Junction -Path .dotnet -Target (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')
```

### Configure and run

Each demo has a local configuration template. Copy the relevant template to the local filename shown below, then fill in the Azure endpoints, deployment names, and credentials:

| Demo | Template | Local configuration |
|---|---|---|
| AgentEval | [`code/AgentEvalDemo/.env.TEMPLATE`](code/AgentEvalDemo/.env.TEMPLATE) | `code/AgentEvalDemo/.env` |
| Evaluation | [`code/Evaluation/Abyx.AI.EvaluationTests/testsettings.template.json`](code/Evaluation/Abyx.AI.EvaluationTests/testsettings.template.json) | `testsettings.json` in the same directory |
| Monitoring | [`code/Monitoring/hostsettings.TEMPLATE.json`](code/Monitoring/hostsettings.TEMPLATE.json) | `code/Monitoring/hostsettings.json` |
| Telemetry | [`code/Telemetry/.env.TEMPLATE`](code/Telemetry/.env.TEMPLATE) | `code/Telemetry/.env` |

These local settings files are git-ignored; never commit API keys or connection strings. The AgentEval demo has offline scenarios that can run without Azure. See [`code/AgentEvalDemo/README.md`](code/AgentEvalDemo/README.md) for scenario commands, configuration, and notes on AgentEval `1.0.0-rc.3`.

An optional Azure provisioning script is available at [`code/infra/provision-azure.ps1`](code/infra/provision-azure.ps1). Review it, select the subscription explicitly, and check its resource-group output before creating or deleting Azure resources. Azure resources and model calls may incur charges.

From `code`, provision and test all four demos:

```powershell
az login
az account list --output table
.\infra\provision-azure.ps1 -SubscriptionId <your-subscription-id>
.\infra\test-demos.ps1
```

The provisioning script defaults to a Microsoft Foundry resource (`Microsoft.CognitiveServices/accounts`, kind `AIServices`, S0) and the `netcoreconf-demos` project in Sweden Central. It deploys `gpt-4.1-mini`, `gpt-4.1-nano`, and `text-embedding-3-small`, reuses or creates Free Azure AI Search in West Europe, and connects workspace-based Application Insights to the Foundry project. It discovers model versions and available quota at runtime and excludes models that no longer accept new deployments. Use `-Location`, `-FoundryLocation`, and `-SearchLocation` if your subscription requires different regions.

The existing Azure OpenAI SDKs and configuration keys remain unchanged: they use the Foundry resource's `https://<foundry-name>.openai.azure.com/` model endpoint. This URL belongs to the new Foundry resource, not a separate OpenAI account. The project endpoint (`https://<foundry-name>.services.ai.azure.com/api/projects/<project-name>`) is for project APIs, not the chat/embedding clients used here.

Rerun provisioning with the same parameters to reuse these demo resources and refresh local settings. For another Foundry resource, supply `-FoundryName <account-name>`, its `-FoundryLocation`, and optionally `-ProjectName`. The older `-OpenAiName` and `-OpenAiLocation` parameter names remain aliases, but the target resource must be kind `AIServices`. An account still in `Creating` must finish before model deployments can be added. Existing standalone OpenAI resources are not converted or deleted automatically.

All newly provisioned resources are in `rg-netcoreconf2026-demos` by default. An unrelated Free search service is never reused automatically. Model deployments use pay-per-token capacity, not provisioned throughput. Log Analytics has a 0.5 GB daily ingestion cap; this is not a hard monetary spending limit. Review current prices and delete the demo resources when finished:

```powershell
az group delete --subscription <your-subscription-id> --name rg-netcoreconf2026-demos --yes
```

The verification script saves console logs, VSTest TRX results, and a summary under `code\output\verification`; AgentEval reports go under `code\output\agenteval`. A successful local run proves the calls completed, not that telemetry was ingested: use the portal views and KQL queries in [code/TESTING.md](code/TESTING.md) to confirm ingestion.
