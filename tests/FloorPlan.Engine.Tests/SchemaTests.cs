using System.Reflection;
using System.Text.Json;
using FloorPlan.Engine.Editing;
using FloorPlan.Engine.Input;
using FloorPlan.Engine.Output;

namespace FloorPlan.Engine.Tests;

/// <summary>The embedded samples parse strictly and the embedded v3 schemas describe exactly the C# contract.</summary>
public sealed class SchemaTests
{
    private const string IdBase = "https://bhaveshy.github.io/floor-plan-generation-engine/schemas/3.0/";

    private static readonly Dictionary<Type, string> InputDefs = new()
    {
        [typeof(ProjectDto)] = "project",
        [typeof(PointDto)] = "point",
        [typeof(PolygonDto)] = "polygon",
        [typeof(LineDto)] = "line",
        [typeof(FloorplateDto)] = "floorplate",
        [typeof(FixedElementDto)] = "fixedElement",
        [typeof(AccessDto)] = "access",
        [typeof(FacadeDto)] = "facade",
        [typeof(FacadeSegmentDto)] = "facadeSegment",
        [typeof(ProgramDto)] = "program",
        [typeof(UnitTypeTargetDto)] = "unitTypeTarget",
        [typeof(RoomTypeRuleDto)] = "roomTypeRule",
        [typeof(DwellingProgramDto)] = "dwellingProgram",
        [typeof(RulesDto)] = "rules",
        [typeof(ScoringWeightsDto)] = "scoringWeights",
        [typeof(GenerationSettingsDto)] = "generationSettings",
    };

    private static readonly Dictionary<Type, string> OutputDefs = new()
    {
        [typeof(EngineOutput)] = "engineOutput",
        [typeof(MetadataOut)] = "metadata",
        [typeof(PointOut)] = "point",
        [typeof(PolygonOut)] = "polygon",
        [typeof(BoundsOut)] = "bounds",
        [typeof(LineOut)] = "line",
        [typeof(DiagnosticOut)] = "diagnostic",
        [typeof(CoreOut)] = "core",
        [typeof(SiteOut)] = "site",
        [typeof(UnitOut)] = "unit",
        [typeof(RoomOut)] = "room",
        [typeof(CorridorOut)] = "corridor",
        [typeof(WallOut)] = "wall",
        [typeof(DoorOut)] = "door",
        [typeof(WindowOut)] = "window",
        [typeof(LabelOut)] = "label",
        [typeof(CheckOut)] = "check",
        [typeof(ValidationOut)] = "validation",
        [typeof(MetricsOut)] = "metrics",
        [typeof(NodeOut)] = "topologyNode",
        [typeof(EdgeOut)] = "topologyEdge",
        [typeof(TopologyOut)] = "topology",
        [typeof(VariantOut)] = "variant",
        [typeof(RangeOut)] = "range",
        [typeof(EditResponse)] = "editResponse",
    };

    public static TheoryData<string> SampleNames()
    {
        TheoryData<string> data = new();
        foreach (string name in Samples.Names)
        {
            data.Add(name);
        }

        return data;
    }

    [Fact]
    public void AllFourSamplesAreEmbedded()
    {
        Assert.Equal(new[] { "rectangular-core", "l-shaped-core", "moderately-irregular-core", "narrow-strip" }, Samples.Names);
        Assert.All(Samples.Names, n => Assert.False(string.IsNullOrEmpty(Samples.Descriptions.GetValueOrDefault(n))));
        Assert.Null(Samples.Json("no-such-sample"));
    }

    [Theory]
    [MemberData(nameof(SampleNames))]
    public void SampleParsesStrictlyAndGenerates(string name)
    {
        string json = Samples.Json(name)!;
        EngineInput? input = EngineJson.ParseInput(json, out string? error);
        Assert.Null(error);
        Assert.NotNull(input);
        Assert.NotNull(input!.Floorplate?.Outer);

        EngineOutput output = FloorPlanEngine.Generate(json);
        Assert.Equal("succeeded", output.Status);
        Assert.DoesNotContain(output.Diagnostics, d => d.Severity == "error");
    }

    [Theory]
    [InlineData("input", "floor-plan-engine-input.schema.json")]
    [InlineData("output", "floor-plan-engine-output.schema.json")]
    public void EmbeddedSchemaIsVersion3(string kind, string file)
    {
        string? json = Samples.Schema(kind);
        Assert.NotNull(json);
        using JsonDocument doc = JsonDocument.Parse(json!);
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", doc.RootElement.GetProperty("$schema").GetString());
        Assert.Equal(IdBase + file, doc.RootElement.GetProperty("$id").GetString());
    }

    [Fact]
    public void UnknownSchemaKindIsNull() => Assert.Null(Samples.Schema("bogus"));

    [Fact]
    public void InputSchemaDeclaresExactlyTheInputProperties()
    {
        using JsonDocument doc = JsonDocument.Parse(Samples.Schema("input")!);
        JsonElement root = doc.RootElement;
        AssertProperties(typeof(EngineInput), root, requireNonNullable: false);
        foreach ((Type type, string def) in InputDefs)
        {
            AssertProperties(type, root.GetProperty("$defs").GetProperty(def), requireNonNullable: false);
        }
    }

    [Fact]
    public void OutputSchemaDeclaresExactlyTheOutputProperties()
    {
        using JsonDocument doc = JsonDocument.Parse(Samples.Schema("output")!);
        foreach ((Type type, string def) in OutputDefs)
        {
            AssertProperties(type, doc.RootElement.GetProperty("$defs").GetProperty(def), requireNonNullable: true);
        }
    }

    [Fact]
    public void DeprecatedInputFieldsAreMarked()
    {
        using JsonDocument doc = JsonDocument.Parse(Samples.Schema("input")!);
        JsonElement defs = doc.RootElement.GetProperty("$defs");
        string[] deprecated =
        {
            "rules.corridorSpine", "rules.driftToMargin", "rules.usePortfolioPriors",
            "generationSettings.timeLimitMilliseconds", "generationSettings.weightedVariation",
            "generationSettings.recommendVariant", "generationSettings.critiqueVariants",
            "unitTypeTarget.targetArea", "unitTypeTarget.minFacadeWidth",
            "access.corridorStartPoints", "access.corridorEndPoints", "facade.daylightCapableEdges",
        };
        foreach (string path in deprecated)
        {
            string[] parts = path.Split('.');
            JsonElement property = defs.GetProperty(parts[0]).GetProperty("properties").GetProperty(parts[1]);
            Assert.True(property.TryGetProperty("deprecated", out JsonElement flag) && flag.GetBoolean(), path);
        }

        Assert.True(doc.RootElement.GetProperty("properties").GetProperty("staedtebau").GetProperty("deprecated").GetBoolean());
        Assert.False(defs.GetProperty("rules").GetProperty("properties").GetProperty("gridModule").TryGetProperty("deprecated", out _));
    }

    [Fact]
    public void GeneratedOutputUsesOnlyDeclaredProperties()
    {
        // Every object the writer emits is matched against its $defs entry (properties and required).
        using JsonDocument schema = JsonDocument.Parse(Samples.Schema("output")!);
        JsonElement defs = schema.RootElement.GetProperty("$defs");
        EngineOutput output = FloorPlanEngine.Generate(Samples.Input("narrow-strip")!);
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(output, EngineJson.Write));
        CheckObject(doc.RootElement, defs, "engineOutput", "$");

        EngineOutput invalid = FloorPlanEngine.Generate("{\"floorplate\":{\"outer\":{\"points\":[]}}}");
        using JsonDocument bad = JsonDocument.Parse(JsonSerializer.Serialize(invalid, EngineJson.Write));
        CheckObject(bad.RootElement, defs, "engineOutput", "$");
        Assert.False(bad.RootElement.TryGetProperty("site", out _));
        Assert.False(bad.RootElement.TryGetProperty("bestVariantId", out _));
    }

    [Fact]
    public void EditResponseMatchesItsDefinition()
    {
        using JsonDocument schema = JsonDocument.Parse(Samples.Schema("output")!);
        EngineInput input = Samples.Input("narrow-strip")!;
        VariantOut variant = FloorPlanEngine.Generate(input).Variants[0];
        WallOut wall = variant.Walls.First(w => w.LayerType != "exterior");
        EditResponse range = FloorPlanEngine.Edit(input, variant, new EditCommand { Op = "wall_range", WallId = wall.Id });
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(range, EngineJson.Write));
        CheckObject(doc.RootElement, schema.RootElement.GetProperty("$defs"), "editResponse", "$");
    }

    private static void AssertProperties(Type type, JsonElement def, bool requireNonNullable)
    {
        NullabilityInfoContext nullability = new();
        PropertyInfo[] properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        HashSet<string> expected = properties.Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).ToHashSet();
        HashSet<string> declared = def.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.True(expected.SetEquals(declared), $"{type.Name}: C# [{string.Join(", ", expected.Order())}] vs schema [{string.Join(", ", declared.Order())}]");
        Assert.False(def.GetProperty("additionalProperties").GetBoolean(), type.Name + " must forbid additional properties");

        if (requireNonNullable)
        {
            HashSet<string> required = def.TryGetProperty("required", out JsonElement r) ? r.EnumerateArray().Select(e => e.GetString()!).ToHashSet() : new();
            HashSet<string> nonNullable = properties
                .Where(p => p.PropertyType.IsValueType ? Nullable.GetUnderlyingType(p.PropertyType) is null : nullability.Create(p).ReadState == NullabilityState.NotNull)
                .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
                .ToHashSet();
            Assert.True(nonNullable.SetEquals(required), $"{type.Name}: non-null [{string.Join(", ", nonNullable.Order())}] vs required [{string.Join(", ", required.Order())}]");
        }
    }

    private static void CheckObject(JsonElement value, JsonElement defs, string defName, string path)
    {
        JsonElement def = defs.GetProperty(defName);
        Assert.Equal(JsonValueKind.Object, value.ValueKind);
        JsonElement properties = def.GetProperty("properties");
        foreach (JsonProperty p in value.EnumerateObject())
        {
            Assert.True(properties.TryGetProperty(p.Name, out JsonElement propertySchema), $"{path}.{p.Name} is not declared in {defName}");
            CheckValue(p.Value, propertySchema, defs, $"{path}.{p.Name}");
        }

        if (def.TryGetProperty("required", out JsonElement required))
        {
            foreach (JsonElement name in required.EnumerateArray())
            {
                Assert.True(value.TryGetProperty(name.GetString()!, out _), $"{path} misses required '{name.GetString()}' ({defName})");
            }
        }
    }

    private static void CheckValue(JsonElement value, JsonElement schema, JsonElement defs, string path)
    {
        if (schema.TryGetProperty("$ref", out JsonElement reference))
        {
            string name = reference.GetString()!["#/$defs/".Length..];
            if (defs.GetProperty(name).TryGetProperty("properties", out _))
            {
                CheckObject(value, defs, name, path);
            }
            else
            {
                CheckValue(value, defs.GetProperty(name), defs, path);
            }

            return;
        }

        if (schema.TryGetProperty("enum", out JsonElement values))
        {
            Assert.Contains(value.GetString(), values.EnumerateArray().Select(v => v.GetString()));
        }

        if (schema.TryGetProperty("items", out JsonElement items) && value.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (JsonElement item in value.EnumerateArray().Take(50))
            {
                CheckValue(item, items, defs, $"{path}[{i++}]");
            }
        }
    }
}
