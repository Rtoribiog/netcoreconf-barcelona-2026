# AI Evaluation Tests

This project demonstrates how to evaluate RAG (Retrieval-Augmented Generation) responses using Microsoft.Extensions.AI.Evaluation.

## Prerequisites

- .NET 10.0 SDK
- Azure OpenAI resource with deployed models
- Azure AI Search resource

## Configuration

1. Copy `testsettings.template.json` to `testsettings.json`:

```bash
cp testsettings.template.json testsettings.json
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
        "Deployment": "gpt-4o-mini",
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

```bash
# Run all evaluation tests
dotnet test

# Run with minimal output (no stack traces)
dotnet test -v minimal

# Run a specific test
dotnet test --filter "EvaluateQuestion"
```

## Generating Evaluation Reports

After running the tests, evaluation results are stored in the `StorageRootPath` directory. Use the `dotnet aieval` CLI tool to generate HTML reports:

```bash
# Install the AI Evaluation CLI tool (if not already installed)
dotnet tool install Microsoft.Extensions.AI.Evaluation.Console --create-manifest-if-needed

# or just restore tools from existing manifest
dotnet tool restore

# Generate an HTML report
dotnet aieval report -p <path-to-evaluation-reports> -o ./report.html --open
```

### Example

```bash
# Generate report from the configured StorageRootPath
dotnet aieval report -p /Users/luisman/dev/temp/evaluation-reports -o /Users/luisman/dev/temp/evaluation-reports/report.html --open
```

The `--open` flag automatically opens the generated report in your default browser.

## Evaluators Used

This project uses the following evaluators from `Microsoft.Extensions.AI.Evaluation.Quality`:

- **EquivalenceEvaluator** - Measures semantic similarity between the response and ground truth
- **GroundednessEvaluator** - Checks if the response is grounded in the provided context
- **RelevanceTruthAndCompletenessEvaluator** - Evaluates relevance, truthfulness, and completeness