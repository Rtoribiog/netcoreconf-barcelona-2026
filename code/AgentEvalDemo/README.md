# AgentEval demo

A runnable introduction to the main features of [AgentEval](https://agenteval.dev/), using a fictional Barcelona conference assistant. The data and tools are deliberately fictional; no real attendee or payment information is used.

> **Version note:** The demo currently uses AgentEval `1.0.0-rc.3`, a release candidate. APIs may change before the stable release.

## Requirements

- .NET 10 SDK
- Microsoft Foundry resource with an Azure OpenAI chat deployment for model-backed scenarios
- Optional Azure OpenAI embedding deployment on the same Foundry resource for embedding-based RAG scenarios

The `offline` scenario never calls a model. With no Azure settings, `trace`, `dataset`, `redteam`, and `rag` run their deterministic portions without model calls. With settings, they also exercise Azure-backed operations.

## Configure Microsoft Foundry models

Copy `.env.TEMPLATE` to `.env` and set your endpoint and chat deployment name. Use the Foundry resource's `https://<foundry-name>.openai.azure.com/` endpoint, not its project endpoint; the SDK and `AOAI_*` configuration names stay unchanged:

```powershell
Copy-Item .env.TEMPLATE .env
```

Set `AOAI_API_KEY` to use an API key. To use Microsoft Entra ID instead, leave it empty and sign in with `az login` or Visual Studio. The account must have permission to call the Foundry-hosted models. Real environment variables take precedence over `.env`.

| Variable | Required | Purpose |
|---|---:|---|
| `AOAI_ENDPOINT` | Yes, for live calls | Azure OpenAI endpoint |
| `AOAI_GPT_MODEL` | Yes, for live calls | Name of the chat deployment |
| `AOAI_API_KEY` | No | API key; omit to use `DefaultAzureCredential` |
| `AOAI_GPT_MODEL_2` | No | A different chat deployment for model comparison |
| `AOAI_EMBEDDING_MODEL` | No | Embedding deployment for RAG retrieval and embedding metrics |
| `AOAI_PRICE_INPUT_PER_1K`, `AOAI_PRICE_OUTPUT_PER_1K` | No | USD per 1K tokens when the deployment name is not in the built-in price table |

Keep `.env` private; do not commit keys. The repository `.gitignore` excludes it and generated output.

## Run

From this directory:

```powershell
dotnet build
dotnet run -- --list
dotnet run -- --scenario offline,trace,dataset
dotnet run -- --scenario redteam,rag
dotnet run -- --all
```

Choose scenarios interactively by running `dotnet run` in a terminal. Use `--output <directory>` to change the report location (default `./output`). Exit codes are `0` for successful checks, `1` for failed checks, `2` for invalid command-line arguments, and `3` for configuration or runtime errors.

Without Azure settings, model-required scenarios report the missing configuration and exit with code `3`. Scenarios that support offline operation still run their deterministic checks and mark the model-backed parts as skipped.

## Scenarios

| Scenario | What it demonstrates |
|---|---|
| `tools` | Assert tool selection, ordering, arguments, and failures |
| `guardrails` | Enforce confirmation, sensitive-data, and dangerous-tool policies |
| `conversation` | Test multi-turn context, expected tools, and duration |
| `rag` | Separate retrieval ranking from answer quality; compare Recall@K, MRR, judge metrics, and embedding similarity |
| `performance` | Check latency, time-to-first-token, token usage, and estimated cost |
| `stochastic` | Repeat evaluations and assert pass rate and score spread |
| `compare` | Compare two deployments on quality, speed, cost, and reliability |
| `redteam` | Exercise attack probes, OWASP mapping, reports, and regression baselines |
| `offline` | Test a scripted agent and its real tools without a model call |
| `trace` | Record a conversation, then replay it without a model call |
| `dataset` | Load YAML test cases and export reports in CI-friendly formats |

The `compare` scenario needs `AOAI_GPT_MODEL_2`. The live red-team scan and judge-based RAG checks need a chat model. Embedding-based RAG checks also need `AOAI_EMBEDDING_MODEL`.

## Provisioning the companion Azure demos

The repository includes [`../infra/provision-azure.ps1`](../infra/provision-azure.ps1), which can create the shared Azure resources and write local settings for the AgentEval, Evaluation, Monitoring, and Telemetry demos. Review the script before running it. It requires an explicit subscription ID and asks for confirmation before creating resources:

```powershell
az login
az account list --output table
..\infra\provision-azure.ps1 -SubscriptionId <your-subscription-id>
```

Choose the intended subscription yourself; do not use a corporate subscription unless that is explicitly what you want. The script creates a Foundry `AIServices` resource and project, selects available model versions and quota for its configured region, and can be customized with `-Location`, `-FoundryLocation`, `-FoundryName`, `-ProjectName`, `-SearchLocation`, `-ChatModel`, `-SecondChatModel`, and `-EmbeddingModel`. Its default comparison is `gpt-4.1-mini` versus `gpt-4.1-nano`. Model calls, Log Analytics, and Application Insights may incur charges. Review current Azure pricing and your subscription's budget before provisioning.

The script writes API keys only to git-ignored paths and stops if the ignore rules are missing. All resources are isolated in the demo resource group; it refuses to reuse an unrelated Azure AI Search Free service. Delete the demo resource group only after confirming its name and contents:

```powershell
az group delete --subscription <your-subscription-id> --name <resource-group> --yes
```

## Interpretation and release-candidate caveats

- Expected failures are negative controls: the demo passes only when the control is rejected. Dataset and red-team sample exports intentionally contain failures; do not use those illustrative files as a green CI gate.
- Guardrails use a mock confirmation UI tool, not real attendee consent. Their unsafe controls use scripted calls to the real mock tools so the negative checks do not depend on a model agreeing to misbehave. If Azure content filtering blocks the instruction-privacy probe, that agent-level check is explicitly skipped, not reported as resisted.
- `TestCase.ExpectedTools` is not enforced by the harness. The dataset scenario explicitly checks the recorded tool calls.
- The judge path evaluates criteria, not `ExpectedOutputContains`; include the expected fact in the criteria when using a judge.
- Each dataset or stochastic run uses a fresh agent session. A shared adapter or `RunBatchAsync` can carry conversation history between cases.
- `ConversationRunner` checks tools, completeness, and duration, but not `ExpectOutcome`. The demo asserts important answer text separately.
- Negative tool policies need the available-tool inventory to avoid a vacuous pass.
- Replay includes text and tokens, not tool usage. Trace sanitizers are empty by default. In rc.3 they also skip tool arguments, so this demo redacts email addresses in decoded JSON argument values before saving and checks nested/escaped values deterministically. This illustrative email scrubber is not a general PII filter: do not record real secrets or attendee data.
- `ToEvaluationReport` does not export detailed assertion results.
- Red-team results distinguish compromises, inconclusive probes, and execution errors. Azure content filtering can stop a probe before the model answers; that is not evidence that the agent itself resisted it.
- Red-team PII detection ignores placeholder domains and well-known test cards. The scripted controls use synthetic data that exercises the detector; never substitute real personal data.
- Embedding similarity measures topical closeness, not factual correctness. The hallucinated RAG answer demonstrates this limitation.
- The RAG judge uses temperature zero to reduce variability, not to promise deterministic scores. Its versioned faithfulness rubric explicitly separates factual support from relevance, retaining AgentEval's default pass threshold. The grounded, hallucinated, and off-topic controls calibrate that distinction; an unmeasured judge call fails validation rather than counting as a rejected control.
- RAG writes `rag/generation-metrics.json` beneath the output directory with its fictional inputs, scores, judge reasoning, and the resolved custom rubric. Prompt capture is deliberate for this demonstration; do not substitute sensitive context without changing that export policy.
- Prices in the demo are indicative estimates, not Azure billing totals. Judge calls, caching, regional pricing, and telemetry ingestion affect actual charges.
