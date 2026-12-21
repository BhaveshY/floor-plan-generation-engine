using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloorPlanGeneration.Cli;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using Xunit;

namespace FloorPlanGeneration.Tests;

// Exercise the same entry point, JSON streams and saved files used by agents.
public sealed class HeadlessTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("plan-studio-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, true);
    private string Dir(string name) => Path.Combine(_root, name);
    private string Read(string name) => File.ReadAllText(Dir(name));
    private static JsonNode Run(string input, int code, params string[] args)
    {
        using StringWriter stdout = new StringWriter();
        using StringWriter stderr = new StringWriter();
        int result = CliApplication.Run(args, new StringReader(input), stdout, stderr);
        Assert.True(result == code, "Exit " + result + " " + stderr + " " + stdout.ToString()[..Math.Min(800, stdout.GetStringBuilder().Length)]);
        return JsonNode.Parse(stdout.ToString());
    }

    private static JsonNode Sample(string name) => Run("", 0, "--write-sample", name);
    private JsonNode Bundle(string name, string input, params string[] args) =>
        Run(input, 0, args.Concat(new[] { "--bundle", Dir(name) }).ToArray());

    private void Rejected(string input, string reason, params string[] args)
    {
        JsonNode failure = Run(input, 2, args.Concat(new[] { "--bundle", Dir("invalid") }).ToArray());
        Assert.Equal("failed", failure["status"].ToString());
        Assert.Contains(failure["diagnostics"].AsArray(), d => d["code"].ToString() == reason);
        Assert.False(Directory.Exists(Dir("invalid")));
        Assert.Empty(Directory.GetDirectories(_root, ".plan-*"));
    }

    [Fact]
    public void HeadlessEditAndReopenPreserveTheSelectedPlanAndItsDrawings()
    {
        JsonNode first = Bundle("first", "", "--sample", "apartment-120");
        Assert.True((bool)first["checksPassed"]);
        Assert.Equal(3, (int)first["rooms"]["bedroom"]);
        Assert.Equal(5, first["alternatives"].AsArray().Count);
        string previous = Read("first/design.plan.json");
        JsonNode edit = Bundle("edit", previous, "--move", "Bedroom 1.east=0.30");
        Assert.True((bool)edit["edited"]);
        Assert.Equal((string)first["selectedVariantId"], (string)edit["selectedVariantId"]);
        Assert.Equal(previous, Read("first/design.plan.json"));
        Assert.NotEqual(Read("first/plan.model.json"), Read("edit/plan.model.json"));
        Assert.Contains("16.43", Read("edit/plan.svg"), StringComparison.Ordinal);
        Assert.Contains("data-room", Read("edit/index.html"), StringComparison.Ordinal);
        JsonNode opened = Bundle("opened", Read("edit/design.plan.json"));
        Assert.True((bool)opened["edited"]);
        foreach (string file in new[] { "design.plan.json", "plan.model.json", "plan.dxf", "plan.ifc", "plan.svg" })
            Assert.Equal(Read("edit/" + file), Read("opened/" + file));
        JsonNode refused = Run(previous, 2, "--bundle", Dir("edit"));
        Assert.Equal("bundle.exists", (string)refused["diagnostics"][0]["code"]);
        Assert.Equal(Read("opened/plan.model.json"), Read("edit/plan.model.json"));
        Bundle("other", Read("edit/design.plan.json"), "--variant-id", "variant-02");
        Bundle("back", Read("other/design.plan.json"), "--variant-id", "variant-01");
        Assert.Equal(Read("edit/plan.model.json"), Read("back/plan.model.json"));
    }

    [Theory]
    [InlineData("Bedroom 1.east=0.9", "project.invalid_edit")]
    [InlineData("Bedroom 1.east=10", "move.crossing")]
    [InlineData("Bedroom 1.west=0.30", "move.locked")]
    [InlineData("Bedroom 1.north=0.20", "project.invalid_edit")]
    [InlineData("Bedroom 1.east=NaN", "move.format")]
    [InlineData("Unknown room.south=0.1", "move.room")]
    [InlineData("door-entry=12", "project.invalid_edit")]
    public void UnsafeMovesNeverLeaveDrawings(string move, string error) =>
        Rejected("", error, "--sample", "apartment-120", "--move", move);

    [Fact]
    public void DoorMovementSurvivesReopeningAndDoesNotTouchTheRooms()
    {
        Bundle("first", "", "--sample", "apartment-120");
        const string door = "door-unit-dwelling-01-bathroom-05";
        JsonNode moved = Bundle("next", Read("first/design.plan.json"), "--move", door + "=0.1");
        Assert.Empty(moved["delta"]["rooms"].AsArray());
        Assert.Equal(door, (string)Assert.Single(moved["delta"]["doors"].AsArray())["id"]);
        Bundle("again", Read("next/design.plan.json"));
        JsonNode first = JsonNode.Parse(Read("first/plan.model.json"));
        JsonNode next = JsonNode.Parse(Read("again/plan.model.json"));
        Assert.True(JsonNode.DeepEquals(first["spaces"], next["spaces"]));
        Assert.True(JsonNode.DeepEquals(first["walls"], next["walls"]));
        double X(JsonNode plan) => (double)plan["openings"].AsArray().Single(o => (string)o["id"] == door)["location"]["x"];
        Assert.Equal(X(first) + 0.1, X(next), 6);
    }

    [Fact]
    public void RejectsUnknownIdsMissingCoordinatesStaleGeometryAndPartialResults()
    {
        Bundle("edit", "", "--sample", "apartment-120", "--move", "Bedroom 1.east=0.3");
        JsonNode doc = JsonNode.Parse(Read("edit/design.plan.json"));
        JsonNode edited = doc["changes"][0];
        JsonObject rooms = edited["edits"]["room"].AsObject();
        rooms.Add("typo", rooms.First().Value.DeepClone());
        Rejected(doc.ToJsonString(), "project.invalid_edit");
        rooms.Remove("typo");
        string basis = (string)edited["basis"];
        edited["basis"] = "[]";
        Rejected(doc.ToJsonString(), "project.stale_edits");
        edited["basis"] = basis;
        rooms.First().Value[0].AsObject().Remove("x");
        Rejected(doc.ToJsonString(), "cli.invalid_json");
        JsonNode limited = Sample("apartment-120");
        limited["generationSettings"]["timeLimitMilliseconds"] = 50;
        Run(limited.ToJsonString(), 3, "--fail-on-partial", "--bundle", Dir("partial"));
        Assert.False(Directory.Exists(Dir("partial")));
        Rejected("null", "cli.empty_input");
    }

    [Fact]
    public void OneSiteRevisionDoesNotPropagateAcrossRepeatedStoreys()
    {
        JsonNode baseSite = Bundle("first", "", "--sample", "courtyard");
        Assert.Equal(4, (int)baseSite["buildings"]);
        Assert.Equal(25, (int)baseSite["storeys"]);
        Assert.Equal(400, (int)baseSite["units"]);
        Assert.Equal(1500, (int)baseSite["rooms"]);
        Assert.Equal(27000, (double)baseSite["areaM2"]);
        Assert.Equal(2, (int)baseSite["floorTypes"]);
        string input = Read("first/design.plan.json");
        JsonNode edit = Bundle("next", input, "--level", "B/03", "--move", "unit-north-08-bedroom-3.west=0.30");
        Assert.Equal(3, (int)edit["floorTypes"]);
        Assert.Equal(2, edit["delta"]["rooms"].AsArray().Count);
        Assert.Equal(14.56, (double)edit["delta"]["rooms"][0]["previousAreaM2"]);
        Assert.Equal(16.12, (double)edit["delta"]["rooms"][0]["areaM2"]);
        Assert.Equal("unit-north-08", (string)Assert.Single(edit["delta"]["doors"].AsArray())["unitId"]);
        Assert.Equal("B-03", (string)edit["floorType"]);
        Assert.Equal("B-03", (string)edit["schedule"][1]["levels"][2]);
        Assert.Single(edit["schedule"].AsArray().SelectMany(b => b["levels"].AsArray()).Where(l => (string)l == "B-03"));
        foreach (string kind in new[] { "typical", "ground" })
            Assert.Equal(Read($"first/plans/{kind}/plan.model.json"), Read($"next/plans/{kind}/plan.model.json"));
        JsonArray rooms = JsonNode.Parse(Read("next/plans/B-03/plan.model.json"))["spaces"].AsArray();
        Assert.Equal(16.12, (double)rooms.Single(r => (string)r["id"] == "unit-north-08-bedroom-3")["area"], 6);
        Assert.True(File.Exists(Dir("next/site.svg")));
        Bundle("again", Read("next/design.plan.json"));
        Assert.True(File.ReadAllBytes(Dir("next/site.ifc")).AsSpan().SequenceEqual(File.ReadAllBytes(Dir("again/site.ifc"))));
        Assert.Equal(input, Read("first/design.plan.json"));
        JsonNode imported = Bundle("imported", input, "--level", "B/03", "--apply-floor", Dir("next/plans/B-03/design.plan.json"));
        Assert.True(JsonNode.DeepEquals(edit["delta"], imported["delta"]));
        Assert.True(File.ReadAllBytes(Dir("next/site.ifc")).AsSpan().SequenceEqual(File.ReadAllBytes(Dir("imported/site.ifc"))));
        Rejected(input, "site.floor_mismatch", "--level", "B/03", "--apply-floor", Dir("first/plans/ground/design.plan.json"));
    }

    [Theory]
    [InlineData("clash")]
    [InlineData("entry")]
    [InlineData("core_access")]
    [InlineData("alignment")]
    [InlineData("building")]
    [InlineData("placement")]
    public void RejectsInvalidBuildingArrangements(string error)
    {
        JsonNode site = Sample("courtyard");
        JsonNode b = site["buildings"][1];
        JsonNode typical = site["plans"]["typical"];
        switch (error)
        {
            case "clash": b["x"] = 20; break;
            case "entry": b["levels"][0] = "typical"; break;
            case "core_access": typical["access"]["verticalCoreAccess"].AsArray().RemoveAt(0); break;
            case "alignment": typical["fixedElements"][0]["id"] = "other-core"; break;
            case "building": b["id"] = "a"; break;
            case "placement": b["rotation"] = 37; break;
        }
        Rejected(site.ToJsonString(), "site." + error);
    }

    [Fact]
    public void StrictFloorChecksOpeningsExclusionsAndFixedEntranceLocations()
    {
        JsonNode input = Sample("courtyard")["plans"]["ground"];
        Rejected(input.ToJsonString(), "project.invalid_edit", "--move", "door-common-07=0.1");
        Rejected(input.ToJsonString(), "project.invalid_edit", "--move", "door-unit-north-08=2.1");
        input["facade"]["nonDaylightEdges"] = new JsonArray("north");
        Rejected(input.ToJsonString(), "validation.room_exterior_opening");
    }

    [Fact]
    public void SiteRequiresAnExplicitTargetAndAnExactFit()
    {
        const string move = "unit-north-08-bedroom-3.west=0.30";
        Rejected("", "site.level", "--sample", "courtyard", "--move", move);
        Rejected("", "site.level", "--sample", "courtyard", "--level", "A/00", "--move", move);
        JsonNode site = Sample("courtyard");
        site["plans"]["typical"]["program"]["targetUnitTypes"][0]["targetCount"] = 80;
        Rejected(site.ToJsonString(), "generation.unit_distribution");
    }

    [Fact]
    public void LargeCoordinatesPreserveRoomDimensionsAndAnnotationPositions()
    {
        const double x = 966482.1931578781, y = 900080.001, width = 3.1678421219, depth = 2.8;
        Polygon2 room = Polygon2.Rectangle("room", x, y, x + width, y + depth);
        Assert.Equal(width * depth, room.Area(), 7);
        Assert.Equal(x + width / 2, room.Centroid().X, 7);
        Assert.Equal(y + depth / 2, room.Centroid().Y, 7);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FamilyUnitsKeepTheRequestedMixWindowsAndPrivateCirculation(int turns)
    {
        JsonNode ground = Sample("garden-district")["plans"]["terrace-ground"];
        EngineInput input = ground.Deserialize<EngineInput>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        TransformFloor(input, turns, -83.5, 192.25);
        EngineOutput output = new FloorPlanEngine().GenerateForDrawing(input);
        Assert.True(output.Status == "succeeded", JsonSerializer.Serialize(output.Diagnostics.Concat(output.Variants.SelectMany(v => v.Diagnostics))));
        Assert.NotEmpty(output.Variants);
        foreach (LayoutVariant v in output.Variants)
        {
            Assert.True(v.Validation.Passed);
            Assert.Equal(16, v.Units.Count);
            foreach (UnitTypeTarget target in input.Program.TargetUnitTypes)
                Assert.Equal(target.TargetCount, v.Units.Count(u => u.Type == target.Type));
            foreach (UnitLayout home in v.Units.Where(u => u.Type is "three_bed" or "four_bed"))
            {
                RoomLayout hall = Assert.Single(home.Rooms.Where(r => r.RoomType == "hall"));
                RoomLayout foyer = Assert.Single(home.Rooms.Where(r => r.RoomType == "foyer"));
                Assert.Contains(v.DoorsOpenings, d => d.Kind == "passage" && d.ConnectsSpaces.Contains(hall.Id) && d.ConnectsSpaces.Contains(foyer.Id));
                Assert.Equal(2, home.Rooms.Count(r => r.RoomType == "bathroom"));
                RoomLayout[] bedrooms = home.Rooms.Where(r => r.RoomType == "bedroom").ToArray();
                Assert.Equal(home.Type == "three_bed" ? 3 : 4, bedrooms.Length);
                foreach (RoomLayout bedroom in bedrooms)
                {
                    Assert.Contains(v.Windows, w => w.RoomId == bedroom.Id);
                    DoorOpening door = Assert.Single(v.DoorsOpenings.Where(d => d.ConnectsSpaces.Contains(bedroom.Id)));
                    Assert.Contains(hall.Id, door.ConnectsSpaces);
                }
            }
        }
    }

    [Theory]
    [InlineData(0, -0.01, -0.01)]
    [InlineData(1, 0.0001, -0.0042)]
    [InlineData(2, 0.01, 0.01)]
    [InlineData(3, -0.01, 0)]
    [InlineData(3, 966478.311, 900070.001)]
    public void SurveyOriginCannotMoveWallsOffTheFixedEntrances(int turns, double x, double y)
    {
        EngineInput input = Sample("courtyard")["plans"]["ground"].Deserialize<EngineInput>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        TransformFloor(input, turns, x, y);
        AccessInput access = input.Access;
        EngineOutput output = new FloorPlanEngine().GenerateForDrawing(input);
        Assert.Equal("succeeded", output.Status);
        foreach (LayoutVariant v in output.Variants)
        {
            Assert.Equal(1080, v.Metrics.GrossArea, 6);
            Assert.Equal(16, v.Units.Count);
            foreach (Point2 pin in access.EntryPoints.Concat(access.VerticalCoreAccess))
                Assert.Single(v.DoorsOpenings.Where(d => d.Location.EqualsWithin(pin, 0.000001)));
            foreach (RoomLayout room in v.Rooms)
            {
                LabelLayout label = v.Labels.Single(l => l.TargetId == room.Id);
                Assert.True(label.Location.EqualsWithin(room.Bounds.Center(), 0.000001));
            }
        }
    }

    private static void TransformFloor(EngineInput input, int turns, double x, double y)
    {
        AccessInput access = input.Access;
        LineInput hall = access.CorridorCenterlines.Single();
        foreach (Point2 p in input.Floorplate.Outer.Points.Concat(input.FixedElements.SelectMany(f => f.Polygon.Points))
            .Concat(access.VerticalCoreAccess).Concat(access.EntryPoints).Append(hall.Start).Append(hall.End))
        {
            for (int i = 0; i < turns; i++) (p.X, p.Y) = (-p.Y, p.X);
            p.X += x;
            p.Y += y;
        }
    }

    [Fact]
    public void DrawingModePreservesGeometryWithoutDenseMatricesAndCanExceedFiftyHomes()
    {
        JsonNode input = Sample("courtyard")["plans"]["typical"].DeepClone();
        FloorPlanEngine engine = new FloorPlanEngine();
        EngineInput ReadInput() => input.Deserialize<EngineInput>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        LayoutVariant full = engine.Generate(ReadInput()).Variants.First();
        LayoutVariant simple = engine.GenerateForDrawing(ReadInput()).Variants.First();
        Assert.NotNull(full.Topology.Hypergraph);
        Assert.Null(simple.Topology.Hypergraph);
        Assert.True(simple.Validation.Passed);
        Assert.Equal(JsonSerializer.Serialize(full.Rooms), JsonSerializer.Serialize(simple.Rooms));
        Assert.Equal(JsonSerializer.Serialize(full.DoorsOpenings), JsonSerializer.Serialize(simple.DoorsOpenings));
        input["floorplate"]["outer"]["points"][1]["x"] = 600;
        input["floorplate"]["outer"]["points"][2]["x"] = 600;
        input["fixedElements"].AsArray().Clear();
        input["access"]["verticalCoreAccess"].AsArray().Clear();
        input["access"]["corridorCenterlines"][0]["end"]["x"] = 600;
        JsonArray targets = input["program"]["targetUnitTypes"].AsArray();
        targets[0]["targetCount"] = 60;
        targets[1]["targetCount"] = 80;
        targets[2]["targetCount"] = 40;
        EngineOutput large = engine.GenerateForDrawing(ReadInput());
        Assert.Equal(180, large.Variants.First().Units.Count);
        Assert.True(large.Variants.First().Validation.Passed);
        EngineOutput bounded = engine.Generate(ReadInput());
        Assert.Equal("failed", bounded.Status);
        Assert.Contains(bounded.Diagnostics, d => d.Code == "generation.graph_budget");
    }
}
