using dotenv.net;

namespace AgentEvalDemo.Infrastructure;

/// <summary>
/// Azure OpenAI connection settings. Values come from real environment variables first and from an
/// optional <c>.env</c> file second (same convention as the Telemetry demo).
/// </summary>
public sealed record DemoSettings(
    Uri Endpoint,
    string? ApiKey,
    string Deployment,
    string? SecondDeployment,
    string? EmbeddingDeployment)
{
    public bool UsesApiKey => !string.IsNullOrWhiteSpace(ApiKey);

    public string AuthenticationMode => UsesApiKey ? "API key" : "Microsoft Entra ID (DefaultAzureCredential)";

    /// <summary>Loads the settings, or returns the list of problems that prevent the demo from running.</summary>
    public static bool TryLoad(out DemoSettings? settings, out IReadOnlyList<string> problems)
    {
        DotEnv.Fluent()
            .WithTrimValues()
            .WithProbeForEnv(probeLevelsToSearch: 6)
            .WithoutOverwriteExistingVars()
            .Load();

        var issues = new List<string>();

        var endpointText = Read("AOAI_ENDPOINT", "AZURE_OPENAI_ENDPOINT");
        var deployment = Read("AOAI_GPT_MODEL", "AZURE_OPENAI_DEPLOYMENT");

        Uri? endpoint = null;
        if (string.IsNullOrWhiteSpace(endpointText))
        {
            issues.Add("AOAI_ENDPOINT is not set (for example https://my-resource.openai.azure.com/).");
        }
        else if (!Uri.TryCreate(endpointText, UriKind.Absolute, out endpoint))
        {
            issues.Add($"AOAI_ENDPOINT is not a valid absolute URI: '{endpointText}'.");
        }

        if (string.IsNullOrWhiteSpace(deployment))
        {
            issues.Add("AOAI_GPT_MODEL is not set (the name of your chat deployment).");
        }

        if (issues.Count > 0)
        {
            settings = null;
            problems = issues;
            return false;
        }

        settings = new DemoSettings(
            endpoint!,
            Read("AOAI_API_KEY", "AZURE_OPENAI_API_KEY"),
            deployment!,
            Read("AOAI_GPT_MODEL_2", "AZURE_OPENAI_DEPLOYMENT_2"),
            Read("AOAI_EMBEDDING_MODEL", "AZURE_OPENAI_EMBEDDING_DEPLOYMENT"));
        problems = [];
        return true;
    }

    private static string? Read(params string[] names)
    {
        foreach (var name in names)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
