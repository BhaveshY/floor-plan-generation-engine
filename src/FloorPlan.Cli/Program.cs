using System.Text.Json;
using FloorPlan.Engine;
using FloorPlan.Engine.Editing;
using FloorPlan.Engine.Input;
using FloorPlan.Engine.Output;

return Cli.Run(args);

/// <summary>
/// Headless entry point. JSON in, JSON out: results go to stdout unless <c>-o</c> names a file, and a
/// one-line summary goes to stderr so the two can be piped separately.
/// Exit codes: 0 success (or partial), 1 usage or invalid input, 2 no valid plan.
/// </summary>
internal static class Cli
{
    private const string Usage = """
        floorplan - EBA floor plan engine {0}

        Usage:
          floorplan generate <input.json|sample|-> [-o out.json] [--seed N] [--variants N] [--best]
          floorplan brief "<text>" [-o input.json] [--generate] [--best]
          floorplan validate <plan.json> [-o out.json]
          floorplan validate <input.json> <variant.json> [-o out.json]
          floorplan samples [<name>]
          floorplan schema input|output
          floorplan --version

        generate  Runs the engine on an input document, a sample name, or stdin ('-'). --best writes only the best
                  variant as a plan document {{input, variant}}: the format the studio, AutoCAD FPIMPORT
                  and Grasshopper read.
        brief     Turns a short written brief into an input document, or generates from it.
        validate  Re-validates an edited plan document (as the studio exports it) or a variant.
        samples   Lists the built-in samples, or prints one.
        schema    Prints the JSON schema of the input or output document.
        """;

    public static int Run(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            Args a = Args.Parse(args);
            if (a.Flags.Contains("--version"))
            {
                Console.WriteLine(FloorPlanEngine.Version);
                return 0;
            }

            return a.Command switch
            {
                "generate" when a.Positional.Count == 1 => Generate(a, Read(a.Positional[0])),
                "brief" when a.Positional.Count >= 1 => Brief(a, string.Join(' ', a.Positional)),
                "validate" when a.Positional.Count is 1 or 2 => Validate(a),
                "samples" when a.Positional.Count == 0 => Lines(Samples.Names.Select(n => $"{n,-28} {Samples.Descriptions.GetValueOrDefault(n, "")}")),
                "samples" when a.Positional.Count == 1 => Text(a, Samples.Json(a.Positional[0]), $"There is no sample named '{a.Positional[0]}'."),
                "schema" when a.Positional.Count == 1 => Text(a, Samples.Schema(a.Positional[0]), "Use 'schema input' or 'schema output'."),
                null or "help" => Help(0),
                _ => Help(1),
            };
        }
        catch (Exception ex) when (ex is UsageException or IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    private static int Generate(Args a, string json)
    {
        EngineInput? input = EngineJson.ParseInput(json, out string? error);
        if (input is null)
        {
            Console.Error.WriteLine("invalid input: " + error);
            return 1;
        }

        return Generate(a, input);
    }

    private static int Generate(Args a, EngineInput input)
    {
        EngineOutput output = FloorPlanEngine.Generate(input, a.Int("--seed"), a.Int("--variants"));
        VariantOut? best = output.Variants.FirstOrDefault(v => v.VariantId == output.BestVariantId);
        object document = a.Flags.Contains("--best") && best is not null ? PlanDocument.Of(output.ProjectName, output.Site, input, best) : output;
        Write(a, document);

        Console.Error.WriteLine($"{output.Status}: {output.ValidVariantCount}/{output.VariantCount} valid"
            + (best is null ? "" : $", best {best.VariantId} (score {best.Score:0.000})"));
        foreach (DiagnosticOut d in output.Diagnostics.Where(d => d.Severity == "error"))
        {
            Console.Error.WriteLine($"  {d.Code}: {d.Message}");
        }

        return output.Status is "failed" or "invalid_input" ? 2 : 0;
    }

    private static int Brief(Args a, string text)
    {
        BriefIntent intent = BriefParser.Parse(text);
        EngineInput input = BriefBuilder.Build(intent);
        Console.Error.WriteLine("understood: " + (intent.Understood.Count == 0 ? "(defaults)" : string.Join(", ", intent.Understood)));
        if (a.Flags.Contains("--generate"))
        {
            return Generate(a, input);
        }

        Write(a, input);
        return 0;
    }

    private static int Validate(Args a)
    {
        JsonElement input, variant;
        JsonElement? site = null;
        if (a.Positional.Count == 1)
        {
            using JsonDocument doc = JsonDocument.Parse(Read(a.Positional[0]));
            if (!doc.RootElement.TryGetProperty("input", out JsonElement i) || !doc.RootElement.TryGetProperty("variant", out JsonElement v))
            {
                throw new UsageException("A plan document needs 'input' and 'variant'; otherwise pass the input and the variant as two files.");
            }

            input = i.Clone();
            variant = v.Clone();
            site = doc.RootElement.TryGetProperty("site", out JsonElement s) ? s.Clone() : null;
        }
        else
        {
            using JsonDocument i = JsonDocument.Parse(Read(a.Positional[0]));
            using JsonDocument v = JsonDocument.Parse(Read(a.Positional[1]));
            input = i.RootElement.Clone();
            variant = v.RootElement.Clone();
        }

        EngineInput? engineInput = EngineJson.ParseInput(input.GetRawText(), out string? error);
        if (engineInput is null)
        {
            Console.Error.WriteLine("invalid input: " + error);
            return 1;
        }

        VariantOut parsed;
        try
        {
            parsed = PlanReader.Parse(variant);
        }
        catch (FormatException ex)
        {
            Console.Error.WriteLine("invalid variant: " + ex.Message);
            return 1;
        }

        EditResponse result = FloorPlanEngine.Edit(engineInput, parsed, new EditCommand { Op = "revalidate" });
        if (!result.Accepted)
        {
            Console.Error.WriteLine("error: " + result.Message);
            return 1;
        }

        Write(a, PlanDocument.Of(engineInput.Project?.Name ?? "Floor plan", site, engineInput, result.Variant));
        Console.Error.WriteLine($"{result.Variant.Status}: score {result.Variant.Score:0.000}, {result.Variant.Validation.ErrorCount} errors, {result.Variant.Validation.WarningCount} warnings");
        foreach (CheckOut c in result.Variant.Validation.Checks.Where(c => c.Severity == "error" && !c.Passed))
        {
            Console.Error.WriteLine($"  {c.Name}: {c.Reason}");
        }

        return result.Variant.Status == "valid" ? 0 : 2;
    }

    private static string Read(string path)
    {
        if (path == "-")
        {
            return Console.In.ReadToEnd();
        }

        // A built-in sample name works wherever a file is expected ("floorplan generate l-shaped-core").
        return File.Exists(path) ? File.ReadAllText(path)
            : Samples.Json(path) is string sample ? sample
            : throw new UsageException($"File not found: {path} (and no sample has that name; see 'floorplan samples').");
    }

    private static void Write(Args a, object document) =>
        Emit(a, JsonSerializer.Serialize(document, EngineJson.WriteIndented));

    private static void Emit(Args a, string text)
    {
        if (a.Options.TryGetValue("-o", out string? path))
        {
            File.WriteAllText(path, text);
            Console.Error.WriteLine("wrote " + Path.GetFullPath(path));
        }
        else
        {
            Console.Out.WriteLine(text);
        }
    }

    private static int Text(Args a, string? text, string missing)
    {
        if (text is null)
        {
            Console.Error.WriteLine("error: " + missing);
            return 1;
        }

        Emit(a, text);
        return 0;
    }

    private static int Lines(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            Console.WriteLine(line);
        }

        return 0;
    }

    private static int Help(int code)
    {
        (code == 0 ? Console.Out : Console.Error).WriteLine(string.Format(Usage, FloorPlanEngine.Version));
        return code;
    }

    /// <summary>One plan with its brief: the file the studio exports and imports, and AutoCAD FPIMPORT draws.</summary>
    private sealed record PlanDocument(string Kind, string SchemaVersion, string Engine, string ProjectName, object? Site, EngineInput Input, VariantOut Variant)
    {
        public static PlanDocument Of(string projectName, object? site, EngineInput input, VariantOut variant) =>
            new("eba-floor-plan", PlanWriter.SchemaVersion, FloorPlanEngine.EngineName, projectName, site, input, variant);
    }

    private sealed class UsageException(string message) : Exception(message);

    private sealed class Args
    {
        private static readonly HashSet<string> ValueOptions = new() { "-o", "--out", "--seed", "--variants" };

        public string? Command { get; private set; }

        public List<string> Positional { get; } = new();

        public Dictionary<string, string> Options { get; } = new();

        public HashSet<string> Flags { get; } = new();

        public static Args Parse(string[] args)
        {
            Args a = new();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (ValueOptions.Contains(arg))
                {
                    if (i + 1 >= args.Length)
                    {
                        throw new UsageException($"{arg} needs a value.");
                    }

                    a.Options[arg == "--out" ? "-o" : arg] = args[++i];
                }
                else if (arg.Length > 1 && arg[0] == '-')
                {
                    a.Flags.Add(arg);
                }
                else if (a.Command is null)
                {
                    a.Command = arg;
                }
                else
                {
                    a.Positional.Add(arg);
                }
            }

            if (a.Flags.Contains("-h") || a.Flags.Contains("--help"))
            {
                a.Command = "help";
            }

            return a;
        }

        public int? Int(string name)
        {
            if (!Options.TryGetValue(name, out string? value))
            {
                return null;
            }

            return int.TryParse(value, out int n) ? n : throw new UsageException($"{name} needs a whole number.");
        }
    }
}
