using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FloorPlanGeneration.Cli;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FloorPlanGeneration.Tests;

public sealed class ConnectedPlanTests
{
    [Theory]
    [InlineData("rectangular-core")]
    [InlineData("l-shaped-core")]
    [InlineData("moderately-irregular-core")]
    public void EveryRoomHasARouteThatDoesNotPassThroughABathroomOrBedroom(string sample)
    {
        foreach (LayoutVariant plan in Options(Sample(sample)))
        {
            HashSet<string> terminal = plan.Rooms.Where(r => r.RoomType is "bathroom" or "bedroom").Select(r => r.Id).ToHashSet();
            HashSet<string> reached = plan.Corridors.Select(c => c.Id).ToHashSet();
            int before;
            do
            {
                before = reached.Count;
                foreach (DoorOpening door in plan.DoorsOpenings)
                    if (door.ConnectsSpaces.Any(id => reached.Contains(id) && !terminal.Contains(id))) reached.UnionWith(door.ConnectsSpaces);
            } while (reached.Count > before);
            Assert.Empty(plan.Rooms.Select(r => r.Id).Except(reached));
        }
    }

    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

    private static EngineInput Sample(string name = "apartment-120")
    {
        string path = Path.Combine(AppContext.BaseDirectory, "samples", "floor-plan-generation", name + "-input.json");
        return JsonSerializer.Deserialize<EngineInput>(File.ReadAllText(path), Json);
    }

    private static List<LayoutVariant> Options(EngineInput input)
    {
        EngineOutput output = new FloorPlanEngine().Generate(input);
        Assert.True(output.Status == "succeeded", string.Join("\n", output.Diagnostics.Select(d => d.Message)));
        Assert.NotEmpty(output.Variants);
        return output.Variants;
    }

    [Fact]
    public void SeededOptionsMeetTheBriefAndDifferInMoreThanTheirScores()
    {
        List<LayoutVariant> plans = Options(Sample());
        Assert.Equal(5, plans.Count);
        Assert.Equal(JsonSerializer.Serialize(plans, Json), JsonSerializer.Serialize(Options(Sample()), Json));
        Assert.Equal(5, plans.Select(v => JsonSerializer.Serialize(v.Rooms.Select(r => new { r.RoomType, r.Bounds }), Json)).Distinct().Count());
        Assert.True(plans.First().Metrics.Score > plans.Last().Metrics.Score);
        foreach (LayoutVariant plan in plans)
        {
            Assert.True(plan.Validation.Passed);
            UnitLayout apartment = Assert.Single(plan.Units);
            Assert.Equal("three_bed", apartment.Type);
            Assert.Equal(120, apartment.Area, 5);
            Assert.Equal(apartment.Area, plan.Rooms.Sum(r => r.Area), 4);
            Assert.Equal(3, plan.Rooms.Count(r => r.RoomType == "bedroom"));
            Assert.Equal(2, plan.Rooms.Count(r => r.RoomType == "bathroom"));
            RoomLayout living = plan.Rooms.Single(r => r.RoomType == "living");
            RoomLayout hall = plan.Rooms.Single(r => r.RoomType == "foyer");
            Assert.True(hall.Area < apartment.Area * 0.15);
            Assert.Contains(plan.Windows, w => w.RoomId == living.Id && w.Location.Y == 0);
            Assert.All(plan.Rooms.Where(r => r.RoomType == "bedroom"), bed => Assert.Contains(plan.Windows, w => w.RoomId == bed.Id));
            DoorOpening passage = plan.DoorsOpenings.Single(o => o.Kind == "passage");
            Assert.True(passage.Width >= 1.6);
            Assert.Contains(living.Id, passage.ConnectsSpaces);
            Assert.Contains(plan.Rooms.Single(r => r.RoomType == "kitchen").Id, passage.ConnectsSpaces);
            Assert.Contains(hall.Id, plan.DoorsOpenings.Single(d => d.ConnectsSpaces.Contains("outside")).ConnectsSpaces);
            Assert.All(plan.Rooms.Where(r => r.RoomType is "bathroom" or "bedroom"), room =>
            {
                DoorOpening door = Assert.Single(plan.DoorsOpenings.Where(d => d.ConnectsSpaces.Contains(room.Id)));
                Assert.Contains(hall.Id, door.ConnectsSpaces);
            });
            Assert.All(plan.Walls, w => Assert.True(w.Centerline.Start.X == w.Centerline.End.X || w.Centerline.Start.Y == w.Centerline.End.Y));
        }
    }

    [Theory]
    [InlineData("west", 0, 5)]
    [InlineData("east", 12, 5)]
    [InlineData("south", 6, 0)]
    [InlineData("north", 6, 10)]
    public void PinnedEntranceAndClosedKitchenSurviveRotationAndTranslation(string side, double x, double y)
    {
        EngineInput input = Sample();
        input.Program.Dwelling.EntrySide = side;
        input.Program.Dwelling.LivingSide = "auto";
        input.Program.Dwelling.OpenKitchen = false;
        foreach (Point2 point in input.Floorplate.Outer.Points) { point.X -= 29; point.Y += 17; }
        input.Access = new AccessInput { EntryPoints = new List<Point2> { new Point2(x - 29, y + 17) } };
        foreach (LayoutVariant plan in Options(input))
        {
            DoorOpening entry = plan.DoorsOpenings.Single(d => d.ConnectsSpaces.Contains("outside"));
            Assert.Equal(x - 29, entry.Location.X, 6);
            Assert.Equal(y + 17, entry.Location.Y, 6);
            Assert.DoesNotContain(plan.DoorsOpenings, d => d.Kind == "passage");
        }
    }

    [Theory]
    [InlineData(true, "dwelling.area_shortfall")]
    [InlineData(false, "dwelling.ensuite_bedroom")]
    public void PreflightRejectsImpossibleRoomProgramsBeforeTheAgentGenerates(bool tiny, string code)
    {
        EngineInput input = Sample();
        FloorPlanEngine engine = new FloorPlanEngine();
        Assert.Equal("validated", engine.Validate(input).Status);
        if (tiny)
        {
            foreach (Point2 point in input.Floorplate.Outer.Points) { point.X *= 0.5; point.Y *= 0.5; }
        }
        else
        {
            input.Program.Dwelling.Bedrooms = 0;
            input.Program.Dwelling.Ensuite = true;
        }
        EngineOutput preflight = engine.Validate(input);
        Assert.Equal("failed", preflight.Status);
        Assert.Empty(preflight.Variants);
        Diagnostic reason = Assert.Single(preflight.Diagnostics.Where(d => d.Code == code));
        Assert.Contains(engine.Generate(input).Diagnostics, d => d.Code == code && d.Message == reason.Message);
    }

    [Fact]
    public void ImpossibleBriefAndInvalidPinsDoNotDropRoomsOrReturnABuilding()
    {
        EngineInput input = Sample();
        foreach (Point2 p in input.Floorplate.Outer.Points) { p.X *= 0.5; p.Y *= 0.5; }
        EngineOutput result = new FloorPlanEngine().Generate(input);
        Assert.Empty(result.Variants);
        Assert.Contains(result.Diagnostics, d => d.Code == "dwelling.area_shortfall");

        input = Sample();
        input.Access = new AccessInput { EntryPoints = new List<Point2> { new Point2(4, 5) } };
        Assert.Contains(new FloorPlanEngine().Generate(input).Diagnostics, d => d.Code == "dwelling.entry_position");
        input = Sample();
        input.Program.Dwelling.Bedrooms = 5;
        Assert.Contains(new FloorPlanEngine().Generate(input).Diagnostics, d => d.Code == "input.dwelling_counts");
        input = Sample();
        input.Floorplate.Outer.Points[1].X = 8;
        Assert.Contains(new FloorPlanEngine().Generate(input).Diagnostics, d => d.Code == "dwelling.rectangle_required");
    }

    [Fact]
    public void FacadeConstraintClipsGlazingAndRejectsAnUnlitExposure()
    {
        EngineInput input = Sample();
        input.Facade = new FacadeInput();
        foreach (PlanEdge edge in PlanEdge.Ring(input.Floorplate.Outer))
        {
            input.Facade.Segments.Add(new FacadeSegmentInput
            {
                Id = "side-" + input.Facade.Segments.Count.ToString(CultureInfo.InvariantCulture),
                Start = edge.At(edge.Lo + 0.6), End = edge.At(edge.Hi - 0.6)
            });
        }
        foreach (WindowOpening w in Options(input).SelectMany(v => v.Windows))
        {
            Assert.Contains(input.Facade.Segments, s => new PlanEdge(s.Start, s.End).Covers(w.Location, w.Width, 0.00001));
        }
        input.Facade.Segments[0].DaylightCapable = false;
        Assert.Contains(new FloorPlanEngine().Generate(input).Diagnostics, d => d.Code == "dwelling.living_facade");
    }

    [Theory]
    [InlineData(6.4, 5.5, 0, "west", "east")]
    [InlineData(15, 11, 4, "north", "south")]
    [InlineData(15, 11, 4, "south", "north")]
    [InlineData(13, 10, 2, "north", "west")]
    public void ShortAndTransversePlansKeepAllRoomsConnected(double width, double depth, int bedrooms, string entry, string living)
    {
        EngineInput input = Sample();
        foreach (Point2 point in input.Floorplate.Outer.Points) { point.X *= width / 12; point.Y *= depth / 10; }
        input.Program.Dwelling.Bedrooms = bedrooms;
        input.Program.Dwelling.EntrySide = entry;
        input.Program.Dwelling.LivingSide = living;
        input.Program.Dwelling.Bathrooms = bedrooms == 0 ? 1 : 2;
        input.Program.TargetUnitTypes.First().Type = bedrooms == 0 ? "studio" : bedrooms == 4 ? "four_bed" : "two_bed";
        input.Program.TargetUnitTypes.First().MinArea = 20;
        input.Program.TargetUnitTypes.First().MaxArea = 200;
        foreach (LayoutVariant plan in Options(input))
        {
            Assert.True(plan.Validation.Passed);
            Assert.Equal(bedrooms, plan.Rooms.Count(r => r.RoomType == "bedroom"));
            Assert.Equal(width * depth, plan.Rooms.Sum(r => r.Area), 3);
            Assert.Equal(plan.Rooms.Count, plan.DoorsOpenings.Count);
            if (bedrooms == 0) Assert.Contains(plan.Rooms, r => r.RoomType == "living_sleeping");
            if (bedrooms == 4)
            {
                RoomLayout hall = Assert.Single(plan.Rooms.Where(r => r.RoomType == "hall"));
                DoorOpening link = Assert.Single(plan.DoorsOpenings.Where(d => d.Kind == "passage" && d.ConnectsSpaces.Contains(hall.Id)));
                Assert.True(link.Width >= 1.2);
                link.Width = 1.05;
                Assert.Throws<ExchangeException>(() => PlanExchange.Build(input, plan));
            }
        }
    }

    [Fact]
    public void BalconyOpensToTheExteriorAndRemainsAccessibleFromItsApartment()
    {
        EngineInput input = Sample();
        input.Program.Dwelling.Balcony = 1;
        foreach (LayoutVariant plan in Options(input))
        {
            RoomLayout balcony = Assert.Single(plan.Rooms.Where(r => r.RoomType == "balcony"));
            DoorOpening access = Assert.Single(plan.DoorsOpenings.Where(d => d.ConnectsSpaces.Contains(balcony.Id)));
            Assert.Contains(plan.Rooms, r => (r.RoomType is "bedroom" or "living") && access.ConnectsSpaces.Contains(r.Id));
            BuildingModel model = PlanExchange.Build(input, plan);
            Assert.Contains(model.Walls, w => w.Kind == "balcony_guard" && w.Height == 1.1 &&
                PlanEdge.Ring(balcony.Polygon).Any(e => e.Shared(new PlanEdge(w.Start, w.End)).HasValue));
            plan.Walls.First(w => w.LayerType == "balcony_guard").LayerType = "unit_demising";
            Assert.Throws<ExchangeException>(() => PlanExchange.Build(input, plan));
        }
    }

    [Fact]
    public void EnsuiteReplacesOneHallDoorAndGuestWcStaysPublic()
    {
        EngineInput input = Sample();
        input.Program.Dwelling.Ensuite = true;
        input.Program.Dwelling.GuestWc = true;
        foreach (LayoutVariant plan in Options(input))
        {
            Assert.True(plan.Validation.Passed);
            Dictionary<string, string> rooms = plan.Rooms.ToDictionary(r => r.Id, r => r.RoomType);
            Assert.Equal(2, rooms.Values.Count(t => t == "bathroom"));
            Assert.Single(rooms.Values.Where(t => t == "guest_wc"));
            bool Connects(DoorOpening d, string type) => d.ConnectsSpaces.Any(id => rooms.GetValueOrDefault(id) == type);
            bool Hall(DoorOpening d) => Connects(d, "foyer") || Connects(d, "hall");
            DoorOpening ensuite = Assert.Single(plan.DoorsOpenings.Where(d => Connects(d, "bathroom") && Connects(d, "bedroom")));
            Assert.Single(plan.DoorsOpenings.Where(d => Connects(d, "bathroom") && Hall(d)));
            Assert.Single(plan.DoorsOpenings.Where(d => Connects(d, "guest_wc") && Hall(d)));
            BuildingModel model = PlanExchange.Build(input, plan);
            ModelOpening door = model.Openings.Single(o => o.Id == ensuite.Id);
            ModelWall wall = model.Walls.Single(w => w.Id == door.HostWall);
            RoomLayout bath = plan.Rooms.Single(r => ensuite.ConnectsSpaces.Contains(r.Id) && r.RoomType == "bathroom");
            double normal = wall.Start.X == wall.End.X
                ? door.Location.X - (bath.Bounds.MinX + bath.Bounds.MaxX) / 2
                : (bath.Bounds.MinY + bath.Bounds.MaxY) / 2 - door.Location.Y;
            Assert.Equal(Math.Sign(normal), door.Swing);

            input.Program.Dwelling.Ensuite = false;
            Assert.Throws<ExchangeException>(() => PlanExchange.Export(input, plan, "model"));
            input.Program.Dwelling.Ensuite = true;
        }
    }

    [Fact]
    public void StudioCannotSilentlyDiscardAnEnsuite()
    {
        EngineInput input = Sample();
        input.Program.Dwelling.Bedrooms = 0;
        input.Program.Dwelling.Ensuite = true;
        EngineOutput output = new FloorPlanEngine().Generate(input);
        Assert.Empty(output.Variants);
        Assert.Contains(output.Diagnostics, d => d.Code == "dwelling.ensuite_bedroom");
    }

    [Fact]
    public void ExplicitExclusionsTakePrecedenceOverAllowedDaylight()
    {
        EngineInput input = Sample();
        input.Facade = new FacadeInput { NonDaylightEdges = new List<string> { "south" } };
        Assert.Contains(new FloorPlanEngine().Generate(input).Diagnostics, d => d.Code == "dwelling.living_facade");
        input.Facade.NonDaylightEdges[0] = "unknown";
        Assert.Contains(new FloorPlanEngine().Generate(input).Diagnostics, d => d.Code == "dwelling.facade_ref");
        input.Facade = new FacadeInput();
        foreach (PlanEdge edge in PlanEdge.Ring(input.Floorplate.Outer))
            input.Facade.Segments.Add(new FacadeSegmentInput { Id = "side-" + input.Facade.Segments.Count, Start = edge.At(edge.Lo), End = edge.At(edge.Hi) });
        input.Facade.Segments.Add(new FacadeSegmentInput { Id = "pier", Start = new Point2(1.7, 0), End = new Point2(2.4, 0) });
        input.Facade.NonDaylightEdges.Add("pier");
        PlanEdge pier = new PlanEdge(false, 0, 1.7, 2.4);
        foreach (WindowOpening w in Options(input).SelectMany(p => p.Windows).Where(w => w.Location.Y == 0))
            Assert.Null(pier.Shared(new PlanEdge(false, 0, w.Location.X - w.Width / 2, w.Location.X + w.Width / 2)));
        input.Facade.Segments.Last().End.Y = 1;
        Assert.Contains(new FloorPlanEngine().Generate(input).Diagnostics, d => d.Code == "dwelling.facade_segment");
    }

    [Theory]
    [InlineData("passage")]
    [InlineData("entrance")]
    [InlineData("partition")]
    [InlineData("edge")]
    [InlineData("side")]
    [InlineData("width")]
    public void ExportRevalidatesGeometryEvenIfTheSubmittedReportSaysPassed(string edit)
    {
        EngineInput input = Sample();
        LayoutVariant v = Options(input)[0];
        switch (edit)
        {
            case "passage": v.DoorsOpenings.Single(d => d.Kind == "passage").Kind = null; break;
            case "entrance": v.DoorsOpenings.Single(d => d.Id == "door-entry").Location = new Point2(6, 5); break;
            case "partition": v.Walls.RemoveAt(0); break;
            case "edge": v.Walls.First().Centerline.End.X -= 0.5; break;
            case "side": input.Program.Dwelling.EntrySide = "north"; input.Access.EntryPoints.Add(new Point2(5, 0)); break;
            case "width": input.Rules.MinCorridorWidth = 2.4; break;
        }
        v.Validation.Passed = true;
        Assert.Throws<ExchangeException>(() => PlanExchange.Export(input, v, "ifc"));
    }

    [Theory]
    [InlineData("apartment-120")]
    [InlineData("rectangular-core")]
    [InlineData("l-shaped-core")]
    [InlineData("moderately-irregular-core")]
    [InlineData("staedtebau-v2")]
    public void EachDrawingModeHasOnePhysicalWallPerAxisAndStableFiles(string sample)
    {
        EngineInput input = Sample(sample);
        input.GenerationSettings.VariantCount = 1;
        LayoutVariant v = Options(input)[0];
        v.Windows = new List<WindowOpening> { new WindowOpening { Id = "untrusted", Width = 990 } };
        BuildingModel model = PlanExchange.Build(input, v);
        Assert.DoesNotContain(model.Openings, o => o.Id == "untrusted");
        Assert.Equal(v.Walls.Count, model.Walls.SelectMany(w => w.SourceIds).Distinct().Count());
        foreach (ModelOpening opening in model.Openings)
        {
            ModelWall wall = model.Walls.Single(w => w.Id == opening.HostWall);
            Assert.True(new PlanEdge(wall.Start, wall.End).Covers(opening.Location, opening.Width, 0.00001));
        }
        string ifc = PlanExchange.Export(input, v, "ifc").Text;
        Assert.Equal(ifc, PlanExchange.Export(input, v, "ifc").Text);
        Assert.Equal(model.Walls.Count, ifc.Split("=IFCWALLSTANDARDCASE(").Length - 1);
        Assert.Equal(model.Spaces.Count, ifc.Split("=IFCSPACE(").Length - 1);
        Assert.Equal(model.Openings.Count, ifc.Split("=IFCRELVOIDSELEMENT(").Length - 1);
        Assert.Equal(model.Openings.Count(o => o.Kind != "passage"), ifc.Split("=IFCRELFILLSELEMENT(").Length - 1);
        int panes = model.Openings.Sum(o => o.Kind == "window" ? (int)Math.Ceiling(o.Width / 1.65 - 1e-8) : 0);
        if (panes > 0) Assert.Contains("IFCSURFACESTYLE('Glazing',.BOTH.", ifc, StringComparison.Ordinal);
        int doors = model.Openings.Count(o => o.Kind == "door");
        int windows = model.Openings.Count(o => o.Kind == "window");
        Assert.Equal(4 * doors + 3 * windows + 2 * panes, ifc.Split("=IFCSTYLEDITEM(").Length - 1);
        string dxf = PlanExchange.Export(input, v, "dxf").Text;
        Assert.Contains("$INSUNITS\r\n70\r\n6\r\n", dxf);
        Assert.Equal(model.Openings.Count(o => o.Kind == "door"), dxf.Split("\r\nARC\r\n").Length - 1);
    }

    [Theory]
    [InlineData("apartment-120", "")]
    [InlineData("courtyard", "typical")]
    [InlineData("garden-district", "terrace-ground")]
    public void WallBodiesMeetAtCornersAndAtPartitionEndsWithoutChangingDesignAxes(string sample, string floor)
    {
        PlanEdge Body(ModelWall wall)
        {
            PlanEdge axis = new PlanEdge(wall.Start, wall.End);
            return new PlanEdge(axis.Vertical, axis.Axis, axis.Lo - wall.StartExtension, axis.Hi + wall.EndExtension);
        }

        bool Overlaps(ModelWall a, ModelWall b) =>
            Body(a).Lo < Body(b).Axis + b.Thickness / 2 - 0.00001 && Body(a).Hi > Body(b).Axis - b.Thickness / 2 + 0.00001;

        EngineInput input;
        if (floor.Length == 0) input = Sample(sample);
        else
        {
            using StringWriter json = new StringWriter();
            Assert.Equal(0, CliApplication.Run(new[] { "--write-sample", sample }, TextReader.Null, json, TextWriter.Null));
            using JsonDocument doc = JsonDocument.Parse(json.ToString());
            input = doc.RootElement.GetProperty("plans").GetProperty(floor).Deserialize<EngineInput>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        foreach (LayoutVariant plan in Options(input))
        {
            BuildingModel model = PlanExchange.Build(input, plan);
            Assert.Equal(plan.Walls.Count, model.Walls.SelectMany(w => w.SourceIds).Distinct().Count());
            foreach (ModelWall wall in model.Walls)
            {
                PlanEdge body = Body(wall);
                Assert.True(body.Length > 0);
                if (floor.Length == 0 && wall.Kind == "unit_demising")
                {
                    Assert.Equal(body.Vertical ? 10 : 12, wall.Start.DistanceTo(wall.End), 5);
                    Assert.Equal(body.Vertical ? 9.8 : 12.2, body.Length, 5);
                }
                foreach (ModelOpening cut in model.Openings.Where(o => o.HostWall == wall.Id))
                    Assert.True(body.Covers(cut.Location, cut.Width, 0.00001));
                foreach (ModelWall other in model.Walls.Where(o => Body(o).Vertical != body.Vertical))
                    Assert.False(Overlaps(wall, other) && Overlaps(other, wall), wall.Id + " intersects " + other.Id);
            }
        }
    }

    [Fact]
    public void RoomNamesFollowTheDoorAndRemainConsistentInEveryDrawing()
    {
        EngineInput input = Sample();
        input.Program.Dwelling.Ensuite = true;
        input.Program.Dwelling.GuestWc = true;
        LayoutVariant v = Options(input)[0];
        RoomLayout bedroom = v.Rooms.First(r => r.RoomType == "bedroom");
        Assert.Equal("BEDROOM 1", bedroom.PlanLabel);
        bedroom.PlanLabel = "stale";
        BuildingModel model = PlanExchange.Build(input, v);
        Assert.Contains(model.Spaces, s => s.Id == bedroom.Id && s.Label == "BEDROOM 1");
        Assert.Equal(model.Spaces.Count, model.Spaces.Select(s => s.Label).Distinct().Count());
        Assert.Contains(model.Spaces, s => s.Label == "GUEST WC");
        PlanSpace suite = Assert.Single(model.Spaces.Where(s => s.Label == "EN SUITE"));
        Assert.Contains(model.Openings, o => o.ConnectsSpaces.Contains(suite.Id) &&
            model.Spaces.Any(s => s.Kind == "bedroom" && o.ConnectsSpaces.Contains(s.Id)));
        string dxf = PlanExchange.Export(input, v, "dxf").Text;
        string ifc = PlanExchange.Export(input, v, "ifc").Text;
        foreach (PlanSpace room in model.Spaces)
        {
            Assert.Contains("\r\n1\r\n" + room.Label + "\r\n", dxf);
            Assert.Contains("'" + room.Label + "',.ELEMENT.", ifc);
        }
        Assert.Equal(model.Spaces.Count, dxf.Split(" sq m\r\n").Length - 1);
        Assert.Contains("A-SPACE\r\n70\r\n0\r\n62\r\n-9\r\n", dxf);
    }

    [Fact]
    public void FourBedroomTargetWorksWhenAnAgentOmitsTheBedroomCount()
    {
        EngineInput input = Sample();
        input.Program.Dwelling.Bedrooms = -1;
        input.Program.TargetUnitTypes.First().Type = "four_bed";
        foreach (Point2 point in input.Floorplate.Outer.Points) point.X *= 1.25;
        foreach (LayoutVariant plan in Options(input))
            Assert.Equal(4, plan.Rooms.Count(room => room.RoomType == "bedroom"));
    }

    [Fact]
    public void StepStringsAreEscapedAndNumbersUseInvariantCulture()
    {
        EngineInput input = Sample();
        input.Project.Name = "Süd 'Wohnung'\\West\nENDSEC;";
        LayoutVariant v = Options(input)[0];
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            string step = PlanExchange.Export(input, v, "ifc").Text;
            Assert.Contains(@"S\X2\00FC\X0\d ''Wohnung''\X2\005C\X0\West\X2\000A\X0\ENDSEC;", step);
            Assert.Contains(",2.7)", step);
            Assert.Equal(2, step.Split("\nENDSEC;").Length - 1);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData("ifc")]
    [InlineData("dxf")]
    [InlineData("model")]
    [InlineData("svg")]
    public async Task BrowserAndCliAgreeOnSelectedVariant(string format)
    {
        using WebApplicationFactory<global::Program> app = new WebApplicationFactory<global::Program>();
        using HttpClient client = app.CreateClient();
        EngineInput input = Sample();
        LayoutVariant v = Options(input)[1];
        using HttpResponseMessage response = await client.PostAsJsonAsync("/api/export/" + format, new { input, variant = v });
        response.EnsureSuccessStatusCode();
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        StringWriter stdout = new StringWriter();
        StringWriter stderr = new StringWriter();
        string[] args = { "--sample", "apartment-120", "--export", format, "--variant-id", v.VariantId };
        Assert.Equal(0, CliApplication.Run(args, TextReader.Null, stdout, stderr));
        Assert.Equal(stdout.ToString(), await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task BadRequestsNeverBecomeDrawingDownloads()
    {
        using WebApplicationFactory<global::Program> app = new WebApplicationFactory<global::Program>();
        using HttpClient client = app.CreateClient();
        EngineInput input = Sample();
        LayoutVariant v = Options(input)[0];
        v.Walls.Clear();
        using HttpResponseMessage invalid = await client.PostAsJsonAsync("/api/export/dxf", new { input, variant = v });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Null(invalid.Content.Headers.ContentDisposition);
        using HttpResponseMessage unknown = await client.PostAsJsonAsync("/api/export/invalid", new { input, variant = v });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using StringContent text = new StringContent("{}", Encoding.UTF8, "text/plain");
        using HttpResponseMessage unsupported = await client.PostAsync("/api/export/model", text);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupported.StatusCode);
        StringWriter stdout = new StringWriter();
        Assert.Equal(2, CliApplication.Run(new[] { "--sample", "infeasible-narrow", "--export", "ifc" }, TextReader.Null, stdout, TextWriter.Null));
        Assert.Equal("", stdout.ToString());
    }
}
