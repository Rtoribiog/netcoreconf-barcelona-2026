using System.ClientModel;
using AgentEval.Embeddings;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

namespace AgentEvalDemo.Infrastructure;

/// <summary>Creates the Azure OpenAI chat clients and embedding generators used by the scenarios.</summary>
public sealed class ModelFactory
{
    private readonly DemoSettings _settings;
    private readonly AzureOpenAIClient _client;

    public ModelFactory(DemoSettings settings)
    {
        _settings = settings;
        _client = settings.UsesApiKey
            ? new AzureOpenAIClient(settings.Endpoint, new ApiKeyCredential(settings.ApiKey!))
            : new AzureOpenAIClient(settings.Endpoint, new DefaultAzureCredential());
    }

    public string PrimaryDeployment => _settings.Deployment;

    public string? SecondDeployment => _settings.SecondDeployment;

    public bool HasEmbeddings => !string.IsNullOrWhiteSpace(_settings.EmbeddingDeployment);

    public IChatClient CreateChatClient(string? deployment = null) =>
        _client.GetChatClient(deployment ?? _settings.Deployment).AsIChatClient();

    public IAgentEvalEmbeddings CreateEmbeddings()
    {
        if (!HasEmbeddings)
        {
            throw new InvalidOperationException("AOAI_EMBEDDING_MODEL is not configured.");
        }

        return new MEAIEmbeddingAdapter(
            _client.GetEmbeddingClient(_settings.EmbeddingDeployment!).AsIEmbeddingGenerator());
    }
}
