using AgentEval.Models;

namespace AgentEvalDemo.Infrastructure;

/// <summary>
/// Teaches AgentEval how much a deployment costs. AgentEval prices runs by model name, but an Azure OpenAI
/// deployment can have any name, so the demo registers the deployment name with indicative list prices.
/// </summary>
public static class DemoPricing
{
    // USD per 1K tokens (input, output). Most specific family first: the first match wins.
    private static readonly (string Family, decimal Input, decimal Output)[] ListPrices =
    [
        ("gpt-4.1-nano", 0.0001m, 0.0004m),
        ("gpt-4.1-mini", 0.0004m, 0.0016m),
        ("gpt-4.1", 0.0020m, 0.0080m),
        ("gpt-4o-mini", 0.00015m, 0.0006m),
        ("gpt-4o", 0.0025m, 0.0100m),
        ("gpt-5-nano", 0.00005m, 0.0004m),
        ("gpt-5-mini", 0.00025m, 0.0020m),
        ("gpt-5", 0.00125m, 0.0100m),
    ];

    /// <summary>
    /// Registers the deployment with AgentEval. Returns false when the price is unknown.
    /// The AOAI_PRICE_* overrides describe the primary deployment, so a second deployment must opt out of them.
    /// </summary>
    public static bool Register(string deployment, bool useOverrides = true)
    {
        var input = useOverrides ? ReadPrice("AOAI_PRICE_INPUT_PER_1K") : null;
        var output = useOverrides ? ReadPrice("AOAI_PRICE_OUTPUT_PER_1K") : null;
        if (input is not null && output is not null)
        {
            ModelPricing.SetPricing(deployment, input.Value, output.Value);
            return true;
        }

        foreach (var (family, inputPrice, outputPrice) in ListPrices)
        {
            if (deployment.Contains(family, StringComparison.OrdinalIgnoreCase))
            {
                ModelPricing.SetPricing(deployment, inputPrice, outputPrice);
                return true;
            }
        }

        return false;
    }

    private static decimal? ReadPrice(string name) =>
        decimal.TryParse(
            Environment.GetEnvironmentVariable(name),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value)
            ? value
            : null;
}
