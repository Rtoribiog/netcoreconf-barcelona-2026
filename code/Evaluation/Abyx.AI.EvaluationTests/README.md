# AI Evaluation Tests

This project demonstrates how to evaluate RAG (Retrieval-Augmented Generation) responses using Microsoft.Extensions.AI.Evaluation.

## Prerequisites

- .NET 10.0 SDK
- Microsoft Foundry resource with Azure OpenAI chat and embedding deployments
- Azure AI Search resource

## Configuration

1. Copy `testsettings.template.json` to `testsettings.json`:

```powershell
Copy-Item testsettings.template.json testsettings.json
```

2. Update `testsettings.json` with your Azure resources:

```json
{
  "StorageRootPath": "./evaluation-reports",
  "KernelMemory": {
    "Services": {
      "AzureOpenAIEmbedding": {
        "Auth": "ApiKey",
        "Endpoint": "https://<your-resource>.openai.azure.com/",
        "APIKey": "<your-api-key>",
        "Deployment": "text-embedding-3-small"
      },
      "AzureOpenAIText": {
        "Auth": "ApiKey",
        "Endpoint": "https://<your-resource>.openai.azure.com/",
        "APIKey": "<your-api-key>",
        "Deployment": "gpt-4.1-mini",
        "MaxTokenTotal": 16384,
        "MaxRetries": 10
      },
      "AzureAISearch": {
        "Auth": "ApiKey",
        "Endpoint": "https://<your-resource>.search.windows.net",
        "APIKey": "<your-api-key>"
      }
    }
  }
}
```

### Configuration Options

| Setting | Description |
|---------|-------------|
| `StorageRootPath` | Directory where evaluation results are stored |
| `KernelMemory:Services:AzureOpenAIEmbedding` | Azure OpenAI embedding model configuration |
| `KernelMemory:Services:AzureOpenAIText` | Azure OpenAI text generation model configuration |
| `KernelMemory:Services:AzureAISearch` | Azure AI Search configuration for RAG retrieval |

## Running Tests

```powershell
# Run all evaluation tests
dotnet test

# Run with minimal output (no stack traces)
dotnet test -v minimal

# Run a specific test
dotnet test --filter "EvaluateQuestion"
```

## Generating Evaluation Reports

The dataset includes an explicit negative control: question 10 deliberately gives the wrong reference answer and sets `expect_equivalence` to `false`. Its test passes only when the equivalence evaluator measures and rejects that reference. Groundedness and relevance must still pass. All other questions require equivalence to pass.

Consequently, a successful test run still contains an intentionally red equivalence metric in the evaluation report. Do not interpret that control as an unexpected application failure or change the reference answer to make the report entirely green.

After running the tests, evaluation results are stored in the `StorageRootPath` directory. Use the `dotnet aieval` CLI tool to generate HTML reports:

```powershell
# Restore the version pinned in the existing tool manifest
dotnet tool restore

# Generate an HTML report
dotnet aieval report -p <path-to-evaluation-reports> -o .\report.html --open
```

### Example

```powershell
# When configured by the provisioning script (run from this project directory)
dotnet aieval report -p ..\..\output\evaluation -o ..\..\output\evaluation\report.html --open
```

The `--open` flag automatically opens the generated report in your default browser.

## Evaluators Used

This project uses the following evaluators from `Microsoft.Extensions.AI.Evaluation.Quality`:

- **EquivalenceEvaluator** - Measures semantic similarity between the response and ground truth
- **GroundednessEvaluator** - Checks if the response is grounded in the provided context
- **RelevanceTruthAndCompletenessEvaluator** - Evaluates relevance, truthfulness, and completeness

## Shared Azure setup

[`..\..\infra\provision-azure.ps1`](../../infra/provision-azure.ps1) creates a Foundry resource and project with Azure OpenAI chat and embedding deployments and a dedicated Free Azure AI Search service, then writes the git-ignored `testsettings.json`. The Azure OpenAI settings use the Foundry resource's `https://<foundry-name>.openai.azure.com/` endpoint, not its project endpoint. Reports from this setup use an absolute path under `code\output\evaluation`; when configuring by hand, a relative `StorageRootPath` is resolved from the test process's working directory.

The test project uses xUnit v2 on VSTest, not Microsoft.Testing.Platform. Use `--logger trx` for test reports. The shared [`..\..\infra\test-demos.ps1`](../../infra/test-demos.ps1) runs this project alongside the three console demos.

The fixture imports the fictional story into the `rag-evaluation-demo` index and deletes that index when the test class is finished. Use a demo-only search service; do not point it at an index containing real data. Model calls consume Azure OpenAI tokens, including the evaluator calls.