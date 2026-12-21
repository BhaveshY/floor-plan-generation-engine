using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Cli;

internal sealed class PlanProblem(string code, string message, string field = "") : Exception(message)
{
    public string Code => code;
    public string SourceId => field ?? "";
}

// This is the same document the browser saves. A change targets the exact
// original geometry, not just a variant number which might be reused later.
internal sealed class StudioProject
{
    public const string Version = "floor-plan-project-1.0";
    public const int EditVersion = 3;
    public const int MaxBytes = 4 * 1024 * 1024;
    public string SchemaVersion { get; set; }
    public EngineInput Input { get; set; }
    public string Brief { get; set; }
    public string SelectedVariantId { get; set; }
    public int EditsVersion { get; set; }
    public List<PlanChange> Changes { get; set; }
    [JsonIgnore] public BuildingModel Before { get; private set; }
    [JsonIgnore] public Revision Delta { get; private set; }

    public static StudioProject Create(EngineInput input, string brief = "") => new StudioProject
    {
        SchemaVersion = Version, Input = input, Brief = brief ?? "", EditsVersion = EditVersion, Changes = new List<PlanChange>()
    };

    public static readonly JsonSerializerOptions Json = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                type =>
                {
                    if (type.Type != typeof(Point2) && type.Type != typeof(LineInput)) return;
                    foreach (JsonPropertyInfo property in type.Properties)
                        if (property.Name is "x" or "y" or "start" or "end") property.IsRequired = true;
                }
            }
        }
    };

    public void CheckFormat()
    {
        if (SchemaVersion != Version || EditsVersion != EditVersion || Input == null || string.IsNullOrWhiteSpace(SelectedVariantId) ||
            Changes == null || Changes.Count > 20 || Changes.Any(c => c?.Edits == null || string.IsNullOrEmpty(c.VariantId)) ||
            Changes.Select(c => c.VariantId).Distinct().Count() != Changes.Count)
            throw new PlanProblem("project.invalid", "Open a Studio project with its original input, selection and edit version.", "changes");
    }

    public string SaveBundle(string folder, LayoutVariant selected, EngineOutput output)
    {
        SelectedVariantId = selected.VariantId;
        BuildingModel model = PlanExchange.Build(Input, selected);
        return Publish(folder, (pending, destination) =>
        {
            WriteFiles(pending, model, true);
            Review.Single(pending, this, model);
            return JsonSerializer.Serialize(new
            {
                status = "succeeded", directory = destination, review = "index.html", sketch = "plan.svg", selectedVariantId = SelectedVariantId,
                edited = Changes.Any(c => c.VariantId == SelectedVariantId), checksPassed = selected.Validation.Passed,
                areaM2 = selected.Metrics.GrossArea, units = selected.Units.Count, delta = Delta,
                rooms = selected.Rooms.GroupBy(r => r.RoomType).ToDictionary(g => g.Key, g => g.Count()),
                requested = Input.GenerationSettings.VariantCount,
                alternatives = output.Variants.Where(v => v.Validation.Passed).Select(v => new
                {
                    v.VariantId, v.Metrics.Score,
                    hallM2 = Math.Round(v.Metrics.CorridorArea + v.Rooms.Where(r => r.RoomType is "foyer" or "hall").Sum(r => r.Area), 2),
                    livingM2 = Math.Round(v.Rooms.Where(r => r.RoomType.StartsWith("living", StringComparison.Ordinal)).Sum(r => r.Area), 2)
                }),
                diagnostics = output.Diagnostics.Concat(selected.Diagnostics).Where(d => d.Severity != "info").DistinctBy(d => (d.Code, d.SourceId))
            }, Json);
        });
    }

    public void WriteFiles(string folder, BuildingModel model, bool includeIfc)
    {
        byte[] project = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (project.Length > MaxBytes || JsonSerializer.SerializeToUtf8Bytes(Input, Json).Length > 256 * 1024)
            throw new ExchangeException("The design exceeds Studio's project or input limit.");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "design.plan.json"), project);
        foreach (string format in new[] { "svg", "model", "dxf", "ifc" })
        {
            if (format == "ifc" && !includeIfc) continue;
            ExchangeFile file = PlanExchange.Render(model, format);
            File.WriteAllText(Path.Combine(folder, "plan." + file.Extension), file.Text);
        }
    }

    public static string Publish(string folder, Func<string, string, string> write)
    {
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new PlanProblem("bundle.exists", "Choose a new folder. The previous design was left intact.");
        string pending = Path.Combine(Path.GetDirectoryName(destination), ".plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pending);
        try
        {
            string report = write(pending, destination);
            Directory.Move(pending, destination);
            return report;
        }
        finally
        {
            if (Directory.Exists(pending)) Directory.Delete(pending, true);
        }
    }

    public void Restore(EngineOutput output)
    {
        if (SelectedVariantId != null && !output.Variants.Any(v => v.VariantId == SelectedVariantId))
            throw new PlanProblem("project.selection", "The saved alternative cannot be regenerated.", "selectedVariantId");
        foreach (PlanChange change in Changes)
        {
            LayoutVariant v = output.Variants.Find(choice => choice.VariantId == change.VariantId);
            if (v == null || string.IsNullOrWhiteSpace(change.Basis) || !JsonNode.DeepEquals(GeometryBasis(v), JsonNode.Parse(change.Basis)))
                throw new PlanProblem("project.stale_edits", "These edits belong to a different layout. Use the original input and engine.", change.VariantId);
            change.Edits.Apply(v);
            CheckEdit(v);
        }
    }

    public void Revise(LayoutVariant plan, IEnumerable<string> moves)
    {
        BuildingModel before = PlanExchange.Build(Input, plan);
        PlanChange change = Changes.Find(c => c.VariantId == plan.VariantId);
        if (change == null)
        {
            change = new PlanChange(plan.VariantId, GeometryBasis(plan).ToJsonString(Json), new GeometryEdits());
            Changes.Add(change);
        }
        foreach (string move in moves)
        {
            PartitionMove.Apply(plan, change.Edits, move);
            change.Edits.Apply(plan);
        }
        CheckEdit(plan);
        CompareWith(before, plan);
    }

    public void CompareWith(BuildingModel before, LayoutVariant plan)
    {
        Before = before;
        Delta = Revision.Compare(before, plan);
    }

    private void CheckEdit(LayoutVariant plan)
    {
        plan.Diagnostics.RemoveAll(d => d.Code.StartsWith("validation.", StringComparison.Ordinal));
        EngineOutput check = new FloorPlanEngine().ValidateVariant(Input, plan, false);
        if (check.Status != "succeeded")
        {
            ValidationCheck error = plan.Validation.Checks.LastOrDefault(c => !c.Passed && c.Severity == "error");
            throw new PlanProblem("project.invalid_edit", error?.Reason ?? "The edit did not validate.", error?.SourceId ?? plan.VariantId);
        }
    }

    // Mirror geometryBasis() in project-file.js. Compare JSON values, not
    // formatted text, so both runtimes can use their native number formats.
    public static JsonNode GeometryBasis(LayoutVariant v) => JsonSerializer.SerializeToNode(new object[]
    {
        v.Units.Select(u => new object[] { u.Id, u.Polygon.Points }),
        v.Rooms.Select(r => new object[] { r.Id, r.RoomType, r.Polygon.Points }),
        v.Corridors.Select(c => new object[] { c.Id, c.Polygon.Points }),
        v.Walls.Select(w => new object[] { w.Id, w.Centerline, w.Thickness }),
        v.DoorsOpenings.Select(d => new object[] { d.Id, d.Location, d.Width, d.HostWall })
    }, Json);
}

// Keep the agent's report proportional to the edit, even on a large site.
internal sealed record ChangedRoom(string Id, string UnitId, string Label, double PreviousAreaM2, double AreaM2);
internal sealed record ChangedDoor(string Id, string UnitId, Point2 Previous, Point2 Location);
internal sealed record Revision(List<ChangedRoom> Rooms, List<ChangedDoor> Doors)
{
    public static Revision Compare(BuildingModel before, LayoutVariant plan)
    {
        Revision result = new Revision(new List<ChangedRoom>(), new List<ChangedDoor>());
        Dictionary<string, PlanSpace> spaces = before.Spaces.ToDictionary(s => s.Id);
        foreach (RoomLayout room in plan.Rooms)
        {
            PlanSpace original = spaces[room.Id];
            if (!original.Boundary.Zip(room.Polygon.Points).All(p => p.First.EqualsWithin(p.Second, 0.000001)))
                result.Rooms.Add(new ChangedRoom(room.Id, room.UnitId, room.PlanLabel, Math.Round(original.Area, 4), Math.Round(room.Area, 4)));
        }
        Dictionary<string, ModelOpening> openings = before.Openings.ToDictionary(o => o.Id);
        foreach (DoorOpening door in plan.DoorsOpenings)
        {
            Point2 previous = openings[door.Id].Location;
            if (!previous.EqualsWithin(door.Location, 0.000001))
            {
                string room = door.ConnectsSpaces.FirstOrDefault(spaces.ContainsKey);
                result.Doors.Add(new ChangedDoor(door.Id, room == null ? null : spaces[room].UnitId, previous, door.Location));
            }
        }
        return result;
    }
}

internal sealed record PlanChange(string VariantId, string Basis, GeometryEdits Edits);

internal sealed class GeometryEdits
{
    public Dictionary<string, List<Point2>> Room { get; set; } = new();
    public Dictionary<string, List<Point2>> Unit { get; set; } = new();
    public Dictionary<string, List<Point2>> Corridor { get; set; } = new();
    public Dictionary<string, LineInput> Wall { get; set; } = new();
    public Dictionary<string, Point2> Door { get; set; } = new();

    internal void Apply(LayoutVariant v)
    {
        if (Room == null || Unit == null || Corridor == null || Wall == null || Door == null) throw Invalid(v.VariantId);
        foreach ((string id, List<Point2> points) in Room)
        {
            RoomLayout room = v.Rooms.Find(r => r.Id == id) ?? throw Invalid(id);
            (room.Bounds, room.Area) = Replace(room.Polygon, points);
            room.Dimensions = new SpaceDimensions { Width = room.Bounds.Width, Depth = room.Bounds.Height };
        }
        foreach ((string id, List<Point2> points) in Unit)
        {
            UnitLayout unit = v.Units.Find(u => u.Id == id) ?? throw Invalid(id);
            (unit.Bounds, unit.Area) = Replace(unit.Polygon, points);
        }
        Dictionary<string, RoomLayout> byId = v.Rooms.ToDictionary(r => r.Id);
        foreach (UnitLayout unit in v.Units)
            unit.Rooms = unit.Rooms.Select(r => byId[r.Id]).ToList();
        foreach ((string id, List<Point2> points) in Corridor)
        {
            CorridorLayout corridor = v.Corridors.Find(c => c.Id == id) ?? throw Invalid(id);
            (Bounds2 bounds, _) = Replace(corridor.Polygon, points);
            corridor.Bounds = bounds;
            corridor.Width = Math.Min(bounds.Width, bounds.Height);
            Point2 center = bounds.Center();
            bool horizontal = bounds.Width >= bounds.Height;
            corridor.Centerline = new LineInput
            {
                Start = horizontal ? new Point2(bounds.MinX, center.Y) : new Point2(center.X, bounds.MinY),
                End = horizontal ? new Point2(bounds.MaxX, center.Y) : new Point2(center.X, bounds.MaxY)
            };
        }
        foreach ((string id, LineInput line) in Wall)
        {
            WallLayout wall = v.Walls.Find(w => w.Id == id) ?? throw Invalid(id);
            if (!Valid(line?.Start) || !Valid(line.End)) throw Invalid(id);
            wall.Centerline.Start = line.Start;
            wall.Centerline.End = line.End;
        }
        foreach ((string id, Point2 location) in Door)
        {
            DoorOpening door = v.DoorsOpenings.Find(d => d.Id == id) ?? throw Invalid(id);
            if (!Valid(location)) throw Invalid(id);
            door.Location = location;
        }
    }

    private static bool Valid(Point2 p) => p != null && Math.Abs(p.X) < 1e6 && Math.Abs(p.Y) < 1e6;

    private static (Bounds2, double) Replace(PolygonInput polygon, List<Point2> points)
    {
        if (points == null || polygon.Points.Count != points.Count || points.Count < 4 || !points.All(Valid) || !points[0].EqualsWithin(points[^1], 0))
            throw Invalid(polygon.Id);
        polygon.Points = points;
        Polygon2 shape = new Polygon2(polygon.Id, points);
        return (shape.Bounds(), Math.Round(shape.Area(), 6));
    }

    private static PlanProblem Invalid(string id) =>
        new PlanProblem("project.invalid_edit", "Check edited element IDs, closed boundaries and coordinates.", id);
}
