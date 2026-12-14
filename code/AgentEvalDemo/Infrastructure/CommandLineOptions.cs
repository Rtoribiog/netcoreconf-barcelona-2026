namespace AgentEvalDemo.Infrastructure;

/// <summary>Command-line options of the demo. Kept dependency-free on purpose.</summary>
public sealed record CommandLineOptions(
    bool ShowHelp,
    bool ListScenarios,
    bool RunAll,
    IReadOnlyList<string> ScenarioIds,
    string OutputDirectory,
    string? Error)
{
    public static CommandLineOptions Parse(IReadOnlyList<string> args)
    {
        var showHelp = false;
        var list = false;
        var all = false;
        var ids = new List<string>();
        var output = Path.Combine(Directory.GetCurrentDirectory(), "output");
        string? error = null;

        for (var i = 0; i < args.Count && error is null; i++)
        {
            switch (args[i])
            {
                case "-h" or "--help" or "/?":
                    showHelp = true;
                    break;
                case "-l" or "--list":
                    list = true;
                    break;
                case "-a" or "--all":
                    all = true;
                    break;
                case "-s" or "--scenario":
                    if (i + 1 >= args.Count)
                    {
                        error = $"{args[i]} needs a scenario id.";
                        break;
                    }

                    ids.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    break;
                case "-o" or "--output":
                    if (i + 1 >= args.Count)
                    {
                        error = $"{args[i]} needs a directory.";
                        break;
                    }

                    output = Path.GetFullPath(args[++i]);
                    break;
                default:
                    error = $"Unknown argument '{args[i]}'.";
                    break;
            }
        }

        return new CommandLineOptions(showHelp, list, all, ids, output, error);
    }
}
