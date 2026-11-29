using Ryreap.PackBuilderTool;

return await Cli.RunAsync(args, Console.Out, Console.Error);

public static class Cli
{
    public const string Usage = """
        Usage:
          RyreapPackBuilder <sourceFolder> --id <pack-id> --name "<name>" --version <x.y.z>
                            [--author "<name>"] [--game-build 15313450] [--out <folder>] [--settings <file.json>]

        Builds pack.json and <pack-id>-<version>.zip from every file in <sourceFolder>.
        The pack is checked with Ryreap's own installer before anything is written.
        """;

    /// <summary>Exit codes: 0 = built, 1 = build failed, 2 = bad command line.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args.Any(a => a is "-h" or "--help" or "/?"))
        {
            output.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        string? source = null;
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "--id", "--name", "--version", "--author", "--game-build", "--out", "--settings" };
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (!allowed.Contains(arg)) { error.WriteLine($"Unknown option: {arg}"); error.WriteLine(Usage); return 2; }
                if (i + 1 >= args.Length) { error.WriteLine($"Missing value for {arg}"); return 2; }
                if (!named.TryAdd(arg, args[++i])) { error.WriteLine($"{arg} was given more than once."); return 2; }
            }
            else if (source is null) source = arg;
            else { error.WriteLine($"Unexpected argument: {arg}"); error.WriteLine(Usage); return 2; }
        }

        var missing = new[] { "--id", "--name", "--version" }.Where(k => !named.ContainsKey(k)).ToList();
        if (source is null || missing.Count > 0)
        {
            error.WriteLine(source is null ? "Missing <sourceFolder>." : $"Missing required option(s): {string.Join(", ", missing)}");
            error.WriteLine(Usage);
            return 2;
        }

        var options = new PackBuildOptions(
            SourceFolder: source,
            Id: named["--id"],
            Name: named["--name"],
            Version: named["--version"],
            OutputFolder: named.GetValueOrDefault("--out") ?? Directory.GetCurrentDirectory(),
            Author: named.GetValueOrDefault("--author"),
            GameBuild: named.GetValueOrDefault("--game-build") ?? PackBuilder.DefaultGameBuild,
            SettingsFile: named.GetValueOrDefault("--settings"));

        try
        {
            var result = await PackBuilder.BuildAsync(options);
            foreach (var note in result.Notes) output.WriteLine($"  note: {note}");
            output.WriteLine($"Built {result.Manifest.Name} {result.Manifest.Version} ({result.Manifest.Files.Count} file(s)).");
            output.WriteLine($"  {result.ManifestPath}");
            output.WriteLine($"  {result.ZipPath}");
            output.WriteLine("Self-check passed: the Ryreap installer accepts this pack.");
            return 0;
        }
        catch (PackBuildException exception)
        {
            error.WriteLine($"Error: {exception.Message}");
            return 1;
        }
    }
}
