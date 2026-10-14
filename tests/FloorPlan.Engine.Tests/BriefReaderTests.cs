using FloorPlan.Engine.Input;
using FloorPlan.Engine.Model;
using FloorPlan.Engine.Output;
using static FloorPlan.Engine.Tests.TestInputs;

namespace FloorPlan.Engine.Tests;

/// <summary>Input reading: units, defaults, clamping and the error paths that make an input invalid.</summary>
public sealed class BriefReaderTests
{
    private static EngineInput Plate(string units, double scale) => new()
    {
        Project = new ProjectDto { Units = units },
        Floorplate = new FloorplateDto { Outer = Rect(0, 0, 42 * scale, 22 * scale) },
        FixedElements = new() { new FixedElementDto { Id = "core-01", Type = "core", Polygon = Rect(18 * scale, 8 * scale, 24 * scale, 14 * scale) } },
        Access = new AccessDto { EntryPoints = new() { P(21 * scale, 0) } },
        Rules = new RulesDto { MinCorridorWidth = 1.6 * scale, DoorWidth = 1.0 * scale, MinUnitArea = 30 * scale * scale },
    };

    private static (Brief? Brief, List<Diagnostic> Diagnostics) Read(EngineInput input)
    {
        List<Diagnostic> diagnostics = new();
        return (BriefReader.Read(input, diagnostics), diagnostics);
    }

    [Theory]
    [InlineData("m", 1)]
    [InlineData("metres", 1)]
    [InlineData("CM", 100)]
    [InlineData("mm", 1000)]
    public void UnitsAreConvertedToMillimetres(string units, double scale)
    {
        (Brief? brief, List<Diagnostic> diagnostics) = Read(Plate(units, scale));
        Assert.NotNull(brief);
        Assert.DoesNotContain(diagnostics, d => d.Severity != Severity.Info);
        Assert.Equal<Geometry.Rect?>(new Geometry.Rect(0, 0, 42_000, 22_000), brief!.Site.Plate.Bounds);
        Assert.Equal(42_000L * 22_000 - (6_000L * 6_000), brief.Site.Usable.Area);
        Assert.Equal((21_000L, 0L), Assert.Single(brief.Site.Entries));
        Assert.Equal(1600, brief.CorridorWidth);
        Assert.Equal(1000, brief.DoorWidth);
        Assert.Equal(30_000_000, brief.MinUnitArea);
    }

    [Fact]
    public void OutputIsInMetresWhateverTheInputUnits()
    {
        EngineOutput cm = FloorPlanEngine.Generate(Plate("cm", 100));
        EngineOutput m = FloorPlanEngine.Generate(Plate("m", 1));
        Assert.Equal("m", cm.Metadata.Units);
        Assert.Equal(924, cm.Site!.GrossArea);
        Assert.Equal(42, cm.Site.Bounds.Width);
        Assert.Equal(m.Variants.Select(v => v.Score), cm.Variants.Select(v => v.Score));
    }

    [Fact]
    public void DefaultsApplyWhenRulesAreMissing()
    {
        (Brief? brief, _) = Read(Floor(Rect(0, 0, 20, 12)));
        Assert.NotNull(brief);
        Assert.Equal(1800, brief!.CorridorWidth);
        Assert.Equal(900, brief.DoorWidth);
        Assert.Equal(100, brief.Grid);
        Assert.Equal(LayoutMode.MultiUnit, brief.Mode);
        Assert.Equal(Strictness.Balanced, brief.Strictness);
        Assert.Equal(new[] { "studio", "one_bed", "two_bed" }, brief.UnitMix.Select(u => u.Type));
        Assert.Equal(1.0, brief.Weights.Efficiency + brief.Weights.NetGross + brief.Weights.UnitMix + brief.Weights.UnitQuality + brief.Weights.Daylight, 9);
    }

    [Fact]
    public void OutOfRangeValuesAreClampedWithAWarning()
    {
        EngineInput input = Floor(Rect(0, 0, 20, 12), variants: 99);
        input.Rules = new RulesDto { MinCorridorWidth = 10, DoorWidth = 0.2 };
        (Brief? brief, List<Diagnostic> diagnostics) = Read(input);
        Assert.Equal(4000, brief!.CorridorWidth);
        Assert.Equal(700, brief.DoorWidth);
        Assert.Equal(20, brief.VariantCount);
        Assert.Equal(2, diagnostics.Count(d => d.Code == "input.value_clamped" && d.Severity == Severity.Warning));
    }

    [Fact]
    public void UnitMixRatiosAreNormalisedAndUnknownTypesIgnored()
    {
        EngineInput input = Floor(Rect(0, 0, 30, 14));
        input.Program = new ProgramDto
        {
            TargetUnitTypes = new()
            {
                new UnitTypeTargetDto { Type = "One_Bed", TargetRatio = 3 },
                new UnitTypeTargetDto { Type = "two_bed", Weight = 1, MinArea = 90, MaxArea = 70 },
                new UnitTypeTargetDto { Type = "penthouse", TargetRatio = 5 },
            },
        };
        (Brief? brief, List<Diagnostic> diagnostics) = Read(input);
        Assert.Equal(new[] { ("one_bed", 0.75), ("two_bed", 0.25) }, brief!.UnitMix.Select(u => (u.Type, u.Ratio)));
        Assert.Equal((70_000_000L, 90_000_000L), (brief.UnitMix[1].MinArea, brief.UnitMix[1].MaxArea));
        Assert.Contains(diagnostics, d => d.Code == "input.unit_type_unknown");
        Assert.Contains(diagnostics, d => d.Code == "input.unit_area_range");
    }

    [Fact]
    public void DeprecatedOptionsAreReportedAsIgnored()
    {
        EngineInput input = Floor(Rect(0, 0, 20, 12));
        input.Rules = new RulesDto { CorridorSpine = true, DriftToMargin = false };
        input.Staedtebau = System.Text.Json.JsonDocument.Parse("{}").RootElement;
        (Brief? brief, List<Diagnostic> diagnostics) = Read(input);
        Assert.NotNull(brief);
        Assert.Equal(3, diagnostics.Count(d => d.Code == "input.option_ignored" && d.Severity == Severity.Info));
    }

    [Theory]
    [InlineData("single_dwelling", null)]
    [InlineData(" Multi_Unit ", null)]
    [InlineData("staedtebau_v2", "input.mode_removed")]
    public void LayoutModesAreAccepted(string mode, string? warning)
    {
        EngineInput input = Floor(Rect(0, 0, 12, 9));
        input.GenerationSettings = new GenerationSettingsDto { LayoutMode = mode };
        (Brief? brief, List<Diagnostic> diagnostics) = Read(input);
        Assert.NotNull(brief);
        Assert.Equal(mode == "single_dwelling" ? LayoutMode.SingleDwelling : LayoutMode.MultiUnit, brief!.Mode);
        if (warning is not null)
        {
            Assert.Contains(diagnostics, d => d.Code == warning && d.Severity == Severity.Warning);
        }
    }

    [Theory]
    [InlineData("{\"floorplate\":{\"outer\":{\"points\":[{\"x\":0,\"y\":0},{\"x\":10,\"y\":0},{\"x\":10,\"y\":8},{\"x\":2,\"y\":10}]}}}", "input.polygon_invalid")]
    [InlineData("{\"floorplate\":{\"outer\":{\"points\":[{\"x\":0,\"y\":0},{\"x\":10,\"y\":0},{\"x\":10,\"y\":8}]}}}", "input.polygon_invalid")]
    [InlineData("{\"floorplate\":{}}", "input.polygon_missing")]
    [InlineData("{}", "input.polygon_missing")]
    [InlineData("{\"floorplate\":{\"outer\":{\"points\":[{\"x\":0,\"y\":0},{\"x\":2,\"y\":0},{\"x\":2,\"y\":2},{\"x\":0,\"y\":2}]}}}", "input.plate_too_small")]
    [InlineData("{\"project\":{\"units\":\"ft\"},\"floorplate\":{\"outer\":{\"points\":[{\"x\":0,\"y\":0},{\"x\":10,\"y\":0},{\"x\":10,\"y\":8},{\"x\":0,\"y\":8}]}}}", "input.units")]
    [InlineData("{\"floorplate\":{\"outer\":{\"points\":[{\"x\":0,\"y\":0},{\"x\":10,\"y\":0},{\"x\":10,\"y\":8},{\"x\":0,\"y\":8}]}},\"generationSettings\":{\"layoutMode\":\"tower\"}}", "input.layout_mode")]
    [InlineData("{\"floorplate\":{\"outer\":{\"points\":[{\"x\":0,\"y\":0},{\"x\":10,\"y\":0},{\"x\":10,\"y\":8},{\"x\":0,\"y\":8}]},\"holes\":[{\"points\":[{\"x\":8,\"y\":2},{\"x\":12,\"y\":2},{\"x\":12,\"y\":4},{\"x\":8,\"y\":4}]}]}}", "input.hole_outside")]
    public void InvalidGeometryIsAnInputError(string json, string code)
    {
        EngineOutput output = FloorPlanEngine.Generate(json);
        Assert.Equal("invalid_input", output.Status);
        Assert.Empty(output.Variants);
        Assert.Null(output.Site);
        Assert.Contains(output.Diagnostics, d => d.Code == code && d.Severity == "error");
    }

    [Theory]
    [InlineData("{\"floorplate\":{\"outer\":{\"points\":[]}},\"bogus\":1}", "bogus")]
    [InlineData("{\"floorplate\":{\"outer\":{\"points\":[]}},\"rules\":{\"minCoridorWidth\":2}}", "minCoridorWidth")]
    [InlineData("{\"$schema\":\"x\",\"floorplate\":{}}", "$schema")]
    public void UnknownPropertiesAreRejected(string json, string property)
    {
        EngineOutput output = FloorPlanEngine.Generate(json);
        Assert.Equal("invalid_input", output.Status);
        DiagnosticOut d = Assert.Single(output.Diagnostics);
        Assert.Equal("input.json", d.Code);
        Assert.Equal("error", d.Severity);
        Assert.Contains(property, d.Message);
    }

    [Fact]
    public void MalformedJsonIsAnInputError()
    {
        EngineOutput output = FloorPlanEngine.Generate("{\"floorplate\": ");
        Assert.Equal("invalid_input", output.Status);
        Assert.Equal("input.json", Assert.Single(output.Diagnostics).Code);
    }

    [Fact]
    public void PropertyNamesAreCaseInsensitiveAndCommentsAllowed()
    {
        string json = "{ /* plate */ \"Floorplate\": {\"Outer\": {\"points\": [{\"x\":0,\"y\":0},{\"x\":12,\"y\":0},{\"x\":12,\"y\":9},{\"x\":0,\"y\":9},]}}}";
        Assert.NotEqual("invalid_input", FloorPlanEngine.Generate(json).Status);
    }

    [Fact]
    public void EntriesOffTheFacadeAreIgnored()
    {
        EngineInput input = Floor(Rect(0, 0, 20, 12), entries: new[] { (10.0, 1.0), (10.0, 6.0) });
        (Brief? brief, List<Diagnostic> diagnostics) = Read(input);
        Assert.Equal((10_000L, 0L), Assert.Single(brief!.Site.Entries));
        Assert.Contains(diagnostics, d => d.Code == "input.entry_not_on_facade");
    }

    [Fact]
    public void OverlappingFixedElementsAreAnError()
    {
        EngineInput input = Floor(Rect(0, 0, 30, 14), new[] { Rect(5, 5, 10, 10), Rect(8, 5, 12, 10) });
        (Brief? brief, List<Diagnostic> diagnostics) = Read(input);
        Assert.Null(brief);
        Assert.Contains(diagnostics, d => d.Code == "input.fixed_elements_overlap" && d.Severity == Severity.Error);
    }
}
