using System.Reflection;
using System.Text.Json;

namespace FloorPlan.Engine.Input;

/// <summary>The bundled sample briefs (samples/*.json, embedded in the engine).</summary>
public static class Samples
{
    private static readonly Assembly Assembly = typeof(Samples).Assembly;

    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>
    {
        ["rectangular-core"] = "42 × 22 m bar with a central core and a south entrance.",
        ["l-shaped-core"] = "L-shaped plate with the core in the inside corner.",
        ["moderately-irregular-core"] = "Stepped, deep plate: tests corridor networks and leftover storage.",
        ["narrow-strip"] = "12 × 4 m strip: too narrow for a corridor floor, so one studio behind a short entrance corridor.",
    };

    public static IReadOnlyList<string> Names { get; } = Assembly.GetManifestResourceNames()
        .Where(n => n.StartsWith("samples/", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
        .Select(n => n["samples/".Length..^".json".Length])
        .OrderBy(n => n == "rectangular-core" ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal)
        .ToList();

    /// <summary>The raw JSON of a sample, or null when there is no such sample.</summary>
    public static string? Json(string name)
    {
        if (!Names.Contains(name))
        {
            return null;
        }

        using Stream stream = Assembly.GetManifestResourceStream("samples/" + name + ".json")!;
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    public static EngineInput? Input(string name) => Json(name) is string json ? JsonSerializer.Deserialize<EngineInput>(json, EngineJson.Read) : null;

    /// <summary>An embedded JSON schema ("input" or "output").</summary>
    public static string? Schema(string kind)
    {
        string file = kind switch
        {
            "input" => "schemas/floor-plan-engine-input.schema.json",
            "output" => "schemas/floor-plan-engine-output.schema.json",
            _ => string.Empty,
        };
        using Stream? stream = file.Length == 0 ? null : Assembly.GetManifestResourceStream(file);
        if (stream is null)
        {
            return null;
        }

        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>Turns a <see cref="BriefIntent"/> into an engine input (a dwelling, or a scaled building template).</summary>
public static class BriefBuilder
{
    public static EngineInput Build(BriefIntent intent)
    {
        EngineInput input = intent.Dwelling ? Dwelling(intent) : Building(intent);
        input.Project ??= new ProjectDto();
        input.Project.Seed = intent.Seed;
        input.Rules ??= new RulesDto();
        if (intent.DaylightBedrooms is bool db)
        {
            input.Rules.RequireDaylightForBedrooms = db;
        }

        if (intent.DaylightLiving is bool dl)
        {
            input.Rules.RequireDaylightForLiving = dl;
        }

        input.GenerationSettings ??= new GenerationSettingsDto();
        if (intent.Variants is int v)
        {
            input.GenerationSettings.VariantCount = v;
        }

        if (intent.Strictness is string s)
        {
            input.GenerationSettings.Strictness = s;
        }

        return input;
    }

    private static EngineInput Dwelling(BriefIntent i)
    {
        int bedrooms = Math.Clamp(i.Bedrooms, 0, 5);
        int studies = i.Studies ?? 0, extraLivings = Math.Max(0, (i.Livings ?? 1) - 1);
        int baths = i.Bathrooms ?? (bedrooms >= 3 ? 2 : 1);
        int services = (i.Stores ?? 0) + (i.Utilities ?? 0) + (i.Poojas ?? 0) + Math.Max(0, (i.Kitchens ?? 1) - 1);

        // Size the plate so the requested rooms fit at comfortable sizes: the living column beside a
        // block of bedrooms at the facade, with entry, baths and service rooms behind them.
        double living = bedrooms == 0 && studies == 0 ? 5.4 : 4.4;
        double privateBlock = (bedrooms * 3.3) + (studies * 2.8) + (extraLivings * 4.0);
        double serviceRow = bedrooms + studies + extraLivings == 0 ? 0 : 1.8 + (baths * 2.4) + (services * 1.9);
        double width = i.Width ?? Math.Round(Math.Max(living + privateBlock, living + serviceRow) * 2) / 2;
        double depth = i.Depth ?? (bedrooms switch { 0 => 7.0, 1 => 7.6, 2 => 8.4, _ => 9.0 } + (i.Dining is > 0 ? 1.6 : 0) + (i.Balconies is > 0 ? 1.6 : 0));
        width = Math.Clamp(width, 4, 40);
        depth = Math.Clamp(depth, 4, 30);
        return new EngineInput
        {
            Project = new ProjectDto { Id = "single-dwelling", Name = "Apartment Plan", Units = "m" },
            Floorplate = new FloorplateDto { Outer = Rect(0, 0, width, depth) },
            Access = new AccessDto { EntryPoints = new() { new PointDto { X = Math.Round(width / 2, 2), Y = 0 } } },
            Program = new ProgramDto
            {
                Dwelling = new DwellingProgramDto
                {
                    Bedrooms = bedrooms,
                    Bathrooms = baths,
                    Kitchens = i.Kitchens ?? 1,
                    Livings = i.Livings ?? 1,
                    Study = studies,
                    Dining = i.Dining ?? 0,
                    Store = i.Stores ?? 0,
                    Utility = i.Utilities ?? 0,
                    Pooja = i.Poojas ?? 0,
                    Balcony = i.Balconies ?? 0,
                },
            },
            Rules = new RulesDto { DoorWidth = 0.9 },
            GenerationSettings = new GenerationSettingsDto { VariantCount = 4, LayoutMode = "single_dwelling", Strictness = "balanced" },
        };
    }

    private static EngineInput Building(BriefIntent i)
    {
        EngineInput input = Samples.Input(i.Template) ?? Samples.Input("rectangular-core")!;
        List<PointDto> outer = input.Floorplate!.Outer!.Points!;
        double minX = outer.Min(p => p.X), minY = outer.Min(p => p.Y), maxX = outer.Max(p => p.X), maxY = outer.Max(p => p.Y);
        double sx = i.Width is double w ? Math.Clamp(w, 8, 300) / (maxX - minX) : 1;
        double sy = i.Depth is double d ? Math.Clamp(d, 8, 300) / (maxY - minY) : 1;
        if (sx != 1 || sy != 1)
        {
            void Scale(IEnumerable<PointDto>? points)
            {
                foreach (PointDto p in points ?? Enumerable.Empty<PointDto>())
                {
                    p.X = Math.Round((p.X - minX) * sx, 2);
                    p.Y = Math.Round((p.Y - minY) * sy, 2);
                }
            }

            Scale(outer);
            foreach (PolygonDto hole in input.Floorplate.Holes ?? new())
            {
                Scale(hole.Points);
            }

            foreach (FixedElementDto f in input.FixedElements ?? new())
            {
                Scale(f.Polygon?.Points);
            }

            Scale(input.Access?.EntryPoints);
            Scale(input.Access?.VerticalCoreAccess);
        }

        if (i.Mix.Count > 0)
        {
            input.Program ??= new ProgramDto();
            List<UnitTypeTargetDto> targets = input.Program.TargetUnitTypes ?? new();
            foreach ((string type, double ratio) in i.Mix)
            {
                if (!targets.Any(t => t.Type == type))
                {
                    targets.Add(new UnitTypeTargetDto { Type = type });
                }
            }

            foreach (UnitTypeTargetDto t in targets)
            {
                t.TargetRatio = i.Mix.TryGetValue(t.Type ?? string.Empty, out double r) ? r : 0;
                t.TargetCount = null;
            }

            input.Program.TargetUnitTypes = targets.Where(t => t.TargetRatio > 0).ToList();
        }

        input.Rules ??= new RulesDto();
        if (i.Corridor is double c)
        {
            input.Rules.MinCorridorWidth = c;
        }

        if (i.MinUnitArea is double m)
        {
            input.Rules.MinUnitArea = m;
        }

        return input;
    }

    private static PolygonDto Rect(double x0, double y0, double x1, double y1) => new()
    {
        Id = "floorplate-01",
        Points = new() { new PointDto { X = x0, Y = y0 }, new PointDto { X = x1, Y = y0 }, new PointDto { X = x1, Y = y1 }, new PointDto { X = x0, Y = y1 } },
    };
}
