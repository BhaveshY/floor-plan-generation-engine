using FloorPlan.Engine.Input;

namespace FloorPlan.Engine.Tests;

/// <summary>The deterministic written-brief reader and the inputs it builds.</summary>
public sealed class BriefParserTests
{
    [Fact]
    public void ADwellingBriefBecomesASingleDwellingProgram()
    {
        BriefIntent intent = BriefParser.Parse("2 BHK apartment with a study and a balcony");
        Assert.True(intent.Dwelling);
        Assert.Equal(2, intent.Bedrooms);
        Assert.Equal(1, intent.Studies);
        Assert.Equal(1, intent.Balconies);
        Assert.Null(intent.Bathrooms);
        Assert.Empty(intent.Mix);
        Assert.Equal(new[] { "single dwelling · 2 bedrooms", "study", "balcony" }, intent.Understood);

        EngineInput input = BriefBuilder.Build(intent);
        Assert.Equal("single_dwelling", input.GenerationSettings!.LayoutMode);
        Assert.Equal(2, input.Program!.Dwelling!.Bedrooms);
        Assert.Equal(1, input.Program.Dwelling.Study);
        Assert.Equal(1, input.Program.Dwelling.Balcony);
        Assert.Equal(1, input.Program.Dwelling.Bathrooms);
        Assert.Equal("succeeded", FloorPlanEngine.Generate(input).Status);
    }

    [Theory]
    [InlineData("1 RK", 0)]
    [InlineData("a 3bhk flat with 2 bathrooms", 3)]
    [InlineData("one bedroom apartment with a kitchen", 1)]
    public void BedroomCountsAreRead(string text, int bedrooms)
    {
        BriefIntent intent = BriefParser.Parse(text);
        Assert.True(intent.Dwelling);
        Assert.Equal(bedrooms, intent.Bedrooms);
    }

    [Fact]
    public void ABuildingBriefKeepsTheMultiUnitPipeline()
    {
        BriefIntent intent = BriefParser.Parse("42 x 22 m floor, mostly one-beds, 1.8 m corridor");
        Assert.False(intent.Dwelling);
        Assert.Equal(42, intent.Width);
        Assert.Equal(22, intent.Depth);
        Assert.Equal(1.8, intent.Corridor);
        Assert.Equal(0.6, intent.Mix["one_bed"], 6);
        Assert.Equal(0.2, intent.Mix["studio"], 6);
        Assert.Equal(0.2, intent.Mix["two_bed"], 6);

        EngineInput input = BriefBuilder.Build(intent);
        Assert.Null(input.GenerationSettings!.LayoutMode);
        Assert.Equal(1.8, input.Rules!.MinCorridorWidth);
        Assert.Equal(0.6, input.Program!.TargetUnitTypes!.Single(t => t.Type == "one_bed").TargetRatio!.Value, 6);
        Assert.Equal(42, input.Floorplate!.Outer!.Points!.Max(p => p.X));
        Assert.Equal(22, input.Floorplate.Outer.Points!.Max(p => p.Y));
    }

    [Theory]
    [InlineData("studios and two-beds", "studio", 0.5)]
    [InlineData("60% one-bed units and studios", "one_bed", 0.6)]
    [InlineData("a block of mainly 2 bedroom flats", "two_bed", 0.6)]
    public void UnitMixReadsPluralsHyphensAndShares(string brief, string type, double share)
    {
        BriefIntent intent = BriefParser.Parse(brief);
        Assert.False(intent.Dwelling);
        Assert.Equal(share, intent.Mix[type], 6);
        Assert.Equal(1.0, intent.Mix.Values.Sum(), 6);
    }

    [Fact]
    public void PlateSizeScalesTheTemplate()
    {
        EngineInput input = BriefBuilder.Build(BriefParser.Parse("60 by 18 building with studios and 2 bed flats"));
        Assert.Equal(60, input.Floorplate!.Outer!.Points!.Max(p => p.X));
        Assert.Equal(18, input.Floorplate.Outer.Points!.Max(p => p.Y));
        Assert.Equal(new[] { "studio", "two_bed" }, input.Program!.TargetUnitTypes!.Select(t => t.Type).Order());
        Assert.All(input.Program.TargetUnitTypes!, t => Assert.Equal(0.5, t.TargetRatio));
    }

    [Theory]
    [InlineData("narrow corridor block", 1.4)]
    [InlineData("generous corridors please, 30 units", 2.0)]
    [InlineData("9 m corridor", 2.6)]
    public void CorridorWidthsAreClamped(string text, double width) => Assert.Equal(width, BriefParser.Parse(text).Corridor);

    [Fact]
    public void SettingsAndTemplatesAreRecognised()
    {
        BriefIntent intent = BriefParser.Parse("L-shaped block, strict rules, 6 variants, interior bedrooms ok");
        Assert.Equal("l-shaped-core", intent.Template);
        Assert.Equal("strict", intent.Strictness);
        Assert.Equal(6, intent.Variants);
        Assert.False(intent.DaylightBedrooms);
        Assert.Equal("moderately-irregular-core", BriefParser.Parse("an irregular plate").Template);
    }

    [Fact]
    public void SeedsAreStableAndAnotherWalksThem()
    {
        Assert.Equal(BriefParser.Parse("2 bhk flat").Seed, BriefParser.Parse("2 BHK flat").Seed);
        Assert.NotEqual(BriefParser.Parse("2 bhk flat").Seed, BriefParser.Parse("2 bhk house").Seed);
        Assert.Equal(BriefParser.Seed(BriefParser.Normalize("another 2 bhk flat")) + 7919, BriefParser.Parse("another 2 bhk flat").Seed);
    }

    [Fact]
    public void NormalizeDegluesNumbersAndWords()
    {
        Assert.Equal(" 2 bhk flat ", BriefParser.Normalize("2BHKflat"));
        Assert.Equal(" 40 x 22 floor plan ", BriefParser.Normalize("40x22 Floorplan!"));
        Assert.Equal(" 3 bhk ", BriefParser.Normalize("3 BK"));
    }

    [Fact]
    public void AnEmptyBriefFallsBackToTheTemplate()
    {
        BriefIntent intent = BriefParser.Parse(null);
        Assert.False(intent.Dwelling);
        Assert.Empty(intent.Understood);
        EngineInput input = BriefBuilder.Build(intent);
        Assert.Equal("rectangular-core-sample", input.Project!.Id);
    }
}
