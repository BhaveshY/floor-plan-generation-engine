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

internal sealed class PlanProblem(string code, string message, string sourceId = "") : Exception(message)
{
    public string Code => code;
    public object Evidence { get; init; }
    public string SourceId { get; } = sourceId ?? "";
}

// This is the same document the browser saves. A change targets the exact
// original geometry, not just a variant number which might be reused later.
internal sealed partial class StudioProject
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
    public List<string> Ancestors { get; set; }
    private string _loadedBasis;
    private DrawingStandard _loadedStyle;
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
        if (SchemaVersion != Version || EditsVersion != EditVersion || (Input == null) == (Blueprint == null) || string.IsNullOrWhiteSpace(SelectedVariantId) ||
            Blueprint != null && (Fitted != null || Changes?.Count != 0) ||
            Changes == null || Changes.Count > 20 || Changes.Any(c => c?.Edits == null || string.IsNullOrEmpty(c.VariantId)) ||
            Changes.Select(c => c.VariantId).Distinct().Count() != Changes.Count)
            throw new PlanProblem("project.invalid", "Open a Studio project with its original input, selection and edit version.", "changes");
        if (Ancestors is { Count: > 32 } || Ancestors?.Any(a => a == null || a.Length != 64 || !a.All(char.IsAsciiHexDigit)) == true)
            throw new PlanProblem("project.history", "Use the unmodified revision history of a saved project.");
        _loadedBasis = FloorBasis();
        _loadedStyle = Office?.Drawing;
    }

    // Take the basis on load, before any changes to the brief, locks, fitted homes or chosen option.
    internal string FloorBasis() => Locked.Hash(Blueprint != null
        ? JsonSerializer.Serialize(new { Blueprint, SelectedVariantId, Protected, Office }, Json)
        : JsonSerializer.Serialize(new { Input, SelectedVariantId, Changes, Fitted, Protected, Office }, Json));

    private void SaveSelection(string variantId)
    {
        SelectedVariantId = variantId;
        if (_loadedBasis != null && _loadedBasis != FloorBasis())
            Ancestors = (Ancestors ?? new()).Append(_loadedBasis).TakeLast(32).ToList();
    }

    public string SaveBundle(string folder, LayoutVariant selected, EngineOutput output, Action<object> browser = null)
    {
        SelectedVariantId = selected.VariantId;
        BuildingModel model = Study.Choice;
        return Publish(folder, (pending, destination) =>
        {
            WriteFiles(pending, model, true, browser != null);
            Review.Single(pending, this, model, browser);
            return JsonSerializer.Serialize(new
            {
                status = "succeeded", directory = destination, review = "index.html", sketch = "plan.svg", assessment = "assessment.json",
                selectedVariantId = SelectedVariantId,
                edited = Delta != null || Changes.Any(c => c.VariantId == SelectedVariantId) || Fitted?.Any(f => f.VariantId == SelectedVariantId) == true,
                checksPassed = selected.Validation.Passed,
                areaM2 = selected.Metrics.GrossArea, units = selected.Units.Count, delta = Delta,
                rooms = selected.Rooms.GroupBy(r => r.RoomType).ToDictionary(g => g.Key, g => g.Count()),
                requested = Input.GenerationSettings.VariantCount,
                Study.Priority, Study.Feasible, Study.Options, kept = Protected?.Select(p => p.Id),
                alternatives = output.Variants.Where(v => Study.All.Any(p => p.Feasible && p.Model.VariantId == v.VariantId)).Select(v => new
                {
                    v.VariantId, v.Metrics.Score,
                    hallM2 = Math.Round(v.Metrics.CorridorArea + v.Rooms.Where(r => r.RoomType is "foyer" or "hall").Sum(r => r.Area), 2),
                    livingM2 = Math.Round(v.Rooms.Where(r => r.RoomType.StartsWith("living", StringComparison.Ordinal)).Sum(r => r.Area), 2)
                }),
                diagnostics = output.Diagnostics.Concat(selected.Diagnostics).Where(d => d.Severity != "info").DistinctBy(d => (d.Code, d.SourceId))
            }, Json);
        });
    }

    public void WriteFiles(string folder, BuildingModel model, bool includeIfc, bool preview = false)
    {
        byte[] project = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (project.Length > MaxBytes || JsonSerializer.SerializeToUtf8Bytes(Input, Json).Length > 256 * 1024)
            throw new ExchangeException("The design exceeds Studio's project or input limit.");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "design.plan.json"), project);
        if (Office != null) File.WriteAllBytes(Path.Combine(folder, "office.json"), JsonSerializer.SerializeToUtf8Bytes(Office, Json));
        File.WriteAllBytes(Path.Combine(folder, "moves.json"), JsonSerializer.SerializeToUtf8Bytes(MoveGuide.For(model, Blueprint != null), Json));
        if (Study != null)
        {
            File.WriteAllBytes(Path.Combine(folder, "assessment.json"), JsonSerializer.SerializeToUtf8Bytes(Study, Json));
            foreach (TestedPlan alternative in Study.Shortlist.Skip(1))
            {
                string name = alternative.Model.VariantId;
                if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) throw new ExchangeException("Invalid variant ID.");
                File.WriteAllText(Path.Combine(folder, name + ".svg"), PlanExchange.Render(alternative.Model, "svg").Text);
            }
        }
        foreach (string format in new[] { "svg", "model", "dxf", "ifc" })
        {
            if (format == "ifc" && !includeIfc || preview && format != "svg") continue;
            ExchangeFile file = PlanExchange.Render(model, format);
            File.WriteAllText(Path.Combine(folder, "plan." + file.Extension), file.Text);
            if (format != "svg") continue;
            (string print, SheetReport report) = SheetReport.Print(file.Text, model.Style ?? new());
            File.WriteAllText(Path.Combine(folder, "print.svg"), print);
            File.WriteAllBytes(Path.Combine(folder, "print.json"), JsonSerializer.SerializeToUtf8Bytes(report, Json));
            if (Before == null) continue;
            string original = PlanExchange.Render(Before, "svg").Text;
            File.WriteAllText(Path.Combine(folder, "previous.svg"), original);
            File.WriteAllText(Path.Combine(folder, "changes.svg"), RevisionSheet.Draw(Before, original, model, file.Text));
            File.WriteAllBytes(Path.Combine(folder, "changes.json"), JsonSerializer.SerializeToUtf8Bytes(Delta, Json));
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
        RestoreFits(output);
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
        CompareWith(before, PlanExchange.Build(Input, plan));
    }

    public void CompareWith(BuildingModel before, BuildingModel plan)
    {
        Before = before with
        {
            Style = before.Style ?? _loadedStyle,
            Measurements = before.Measurements ?? FloorMeasures.Evaluate(before).Rooms.ToDictionary(r => r.Id)
        };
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
    public List<string> Added { get; } = new();
    public List<string> Removed { get; } = new();
    public List<string> Modified { get; } = new();
    public static Revision Compare(BuildingModel before, BuildingModel plan)
    {
        Revision result = new Revision(new List<ChangedRoom>(), new List<ChangedDoor>());
        static Dictionary<string, string> Objects(BuildingModel model) =>
            model.Spaces.Concat(model.Zones).Select(r => (Id: r.Id, Key: Locked.Space(r)))
                .Concat(model.Walls.Select(w => (w.Id, Locked.Wall(w))))
                .Concat(model.Openings.Select(o => (o.Id, Locked.Opening(o)))).ToDictionary(x => x.Item1, x => x.Item2);
        Dictionary<string, string> a = Objects(before), b = Objects(plan);
        result.Added.AddRange(b.Keys.Except(a.Keys));
        result.Removed.AddRange(a.Keys.Except(b.Keys));
        result.Modified.AddRange(b.Keys.Where(k => a.TryGetValue(k, out string old) && old != b[k]));
        Dictionary<string, PlanSpace> spaces = before.Spaces.ToDictionary(s => s.Id);
        foreach (PlanSpace room in plan.Spaces)
        {
            spaces.TryGetValue(room.Id, out PlanSpace original);
            if (original == null || Locked.Space(original) != Locked.Space(room))
                result.Rooms.Add(new ChangedRoom(room.Id, room.UnitId, room.Label, Math.Round(original?.Area ?? 0, 4), Math.Round(room.Area, 4)));
        }
        foreach (PlanSpace room in before.Spaces.Where(r => !b.ContainsKey(r.Id)))
            result.Rooms.Add(new ChangedRoom(room.Id, room.UnitId, room.Label, Math.Round(room.Area, 4), 0));
        Dictionary<string, ModelOpening> openings = before.Openings.ToDictionary(o => o.Id);
        foreach (ModelOpening door in plan.Openings.Where(o => o.Kind != "window"))
        {
            if (!openings.TryGetValue(door.Id, out ModelOpening old) || old.Location.EqualsWithin(door.Location, .000001)) continue;
            string room = door.ConnectsSpaces.FirstOrDefault(spaces.ContainsKey);
            result.Doors.Add(new ChangedDoor(door.Id, room == null ? null : spaces[room].UnitId, old.Location, door.Location));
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
