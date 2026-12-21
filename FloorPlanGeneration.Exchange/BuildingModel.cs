using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Exchange;

public sealed record FloorSlab(List<Point2> Outer, List<List<Point2>> Holes, double Depth);
public sealed record PlanSpace(string Id, string Kind, string? UnitId, List<Point2> Boundary, double Area, string? Label);
public sealed record ModelWall(string Id, string Kind, Point2 Start, Point2 End, double Thickness, double Height, string[] SourceIds)
{
    // Centreline coordinates are the stable design dimensions. Signed end
    // extensions describe the material beyond (+) or inside (-) that axis.
    public double StartExtension { get; init; }
    public double EndExtension { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double StartSkew { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double EndSkew { get; init; }
    internal bool Bevel => StartSkew != 0 || EndSkew != 0;
    internal PlanEdge Run => new PlanEdge(Start, End);
    internal PlanEdge Body => new PlanEdge(Run.Vertical, Run.Axis, Run.Lo - StartExtension, Run.Hi + EndExtension);
}

public sealed record ModelOpening(
    string Id, string Kind, string HostWall, Point2 Location, double Width, double Height, double Sill, int Swing, string[] ConnectsSpaces)
{
    // Match the studio's pane divisions. Keep the amount of detail bounded
    // even for an unusually long façade passed directly to the API.
    internal int PaneCount => Kind == "window" ? (int)Math.Clamp(Math.Ceiling(Width / 1.65 - 1e-8), 1, 128) : 0;
}

internal sealed record DrawingRoute(string Kind, double Width, List<Point2> Axis, List<Point2>? Outline)
{
    internal string Layer(int number) => FormattableString.Invariant($"PS-ROUTE-{Kind.ToUpperInvariant()}-{Width * 1000:0.###}-{number + 1}");
}

public sealed record BuildingModel(
    string ProjectId, string ProjectName, string VariantId, string LayoutMode, FloorSlab Slab,
    List<PlanSpace> Spaces, List<PlanSpace> Zones, List<ModelWall> Walls, List<ModelOpening> Openings)
{
    [JsonIgnore] internal List<DrawingRoute> Routes { get; init; } = new();
    [JsonIgnore] internal List<Axis2> Grid { get; init; } = new();
    [JsonIgnore] internal DrawingStandard? Style { get; init; }
    [JsonIgnore] internal IReadOnlyDictionary<string, RoomMeasure>? Measurements { get; init; }
    public string SchemaVersion => "1.0";
    public string Units => "m";
    public double StoreyHeight => 2.7;
}

public sealed class ExchangeException(string message) : Exception(message)
{
    public string UserMessage => string.Concat(Message.Take(360).Select(c => char.IsControl(c) ? ' ' : c));
}

public sealed record ExchangeFile(string Extension, string MediaType, string Text);
public sealed record BuildingStack(string Id, double X, double Y, double BaseElevation, int Rotation,
    double FloorHeight, IReadOnlyList<BuildingModel> Floors)
{
    public IReadOnlyList<double>? Heights { get; init; }
    public double? AngleDegrees { get; init; }
    public string? WingOf { get; init; }
}

public static class PlanExchange
{
    private static readonly JsonSerializerOptions ModelJson = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool Supports(string format) => format is "ifc" or "dxf" or "model" or "svg";

    public static ExchangeFile Export(EngineInput input, LayoutVariant variant, string format) => Render(Build(input, variant), format);

    public static void WriteSite(TextWriter writer, string id, string name, IEnumerable<BuildingStack> buildings) =>
        new IfcWriter(writer, id).WriteSite(name, buildings);

    public static ExchangeFile Render(BuildingModel model, string format)
    {
        return format switch
        {
            "svg" => new ExchangeFile("svg", "image/svg+xml", new SvgWriter(model).Write()),
            "ifc" => new ExchangeFile("ifc", "application/x-step", IfcWriter.Write(model)),
            "dxf" => new ExchangeFile("dxf", "image/vnd.dxf", new DxfWriter(model).Write()),
            "model" => new ExchangeFile("model.json", "application/json", JsonSerializer.Serialize(model, ModelJson).Replace("\r\n", "\n") + "\n"),
            _ => throw new ExchangeException("Choose ifc, dxf, model or svg.")
        };
    }

    // All formats are projections of the same freshly checked drawing, never
    // of a client-supplied validation flag, hypergraph or cached 3D preview.
    public static BuildingModel Build(EngineInput input, LayoutVariant variant)
    {
        if (input == null || variant == null || string.IsNullOrWhiteSpace(variant.VariantId))
            throw new ExchangeException("A project and a selected plan with an ID are required.");
        if (variant.Walls == null || variant.Rooms == null || variant.DoorsOpenings == null || variant.Units == null)
            throw new ExchangeException("The selected plan is missing geometry.");
        if (variant.Walls.Count > 4096 || variant.Rooms.Count > 1024 || variant.DoorsOpenings.Count > 2048 || variant.Units.Count > 512)
            throw new ExchangeException("This plan exceeds the single-storey export limits.");

        EngineOutput review = new FloorPlanEngine().ValidateVariant(input, variant, false);
        if (review.Status != "succeeded")
        {
            string? why = review.Variants.FirstOrDefault()?.Validation.Checks.FirstOrDefault(c => !c.Passed && c.Severity == "error")?.Reason
                ?? review.Diagnostics.FirstOrDefault(d => d.Severity == "error")?.Message;
            throw new ExchangeException(why ?? "Run checks and resolve the blocking issues before exporting.");
        }
        if (!string.Equals(input.Project.Units, "m", StringComparison.OrdinalIgnoreCase))
            throw new ExchangeException("Export requires project coordinates in metres (m).");

        FloorSlab slab = new FloorSlab(Ring(input.Floorplate.Outer), input.Floorplate.Holes.Select(Ring).ToList(), 0.35);
        List<PlanSpace> spaces = variant.Rooms.Select(r => Space(r.Id, r.RoomType, r.UnitId, r.Polygon, r.PlanLabel)).ToList();
        List<PlanSpace> zones = variant.Units.Select(u => Space(u.Id, u.Type, null, u.Polygon)).ToList();
        zones.AddRange(variant.Corridors.Select(c => Space(c.Id, "corridor", null, c.Polygon)));
        zones.AddRange(input.FixedElements.Where(f => f.BlocksGeneration).Select(f => Space(f.Id, f.Type, null, f.Polygon)));
        zones.AddRange(variant.Unoccupied.Select(u => Space(u.Id, "unoccupied", null, u.Polygon)));
        zones.AddRange(variant.Units.SelectMany(u => u.Extras).Select(e => Space(e.Id, e.Kind, null, e.Polygon)));
        BuildingModel model = new BuildingModel(review.ProjectId, input.Project.Name ?? "", variant.VariantId,
            input.GenerationSettings.LayoutMode ?? "multi_unit", slab, spaces, zones, new List<ModelWall>(), new List<ModelOpening>());
        foreach (CorridorLayout hall in variant.Corridors)
        {
            if (hall.Centerline?.Start == null || hall.Centerline.End == null || hall.Width <= 0 ||
                hall.Centerline.Start.EqualsWithin(hall.Centerline.End, 1e-6)) continue;
            model.Routes.Add(new("corridor", hall.Width, new() { hall.Centerline.Start, hall.Centerline.End }, hall.Polygon.Points));
        }

        Unique(spaces.Select(s => s.Id), "room");
        Unique(zones.Select(s => s.Id), "zone");
        Unique(variant.Walls.Select(w => w.Id), "wall");
        if (variant.Walls.Count == 0) throw new ExchangeException("The selected plan has no walls.");
        ILookup<string, ModelWall> hosts = Walls(model, variant);
        foreach (DoorOpening door in variant.DoorsOpenings)
        {
            string kind = door.Kind ?? "door";
            if (kind != "door" && kind != "passage") throw new ExchangeException("Unknown door type.");
            AddOpening(model, hosts, door.Id, kind, door.HostWall, door.Location, door.Width, door.ConnectsSpaces.ToArray());
        }
        foreach (WindowOpening window in variant.Windows)
        {
            AddOpening(model, hosts, window.Id, "window", window.HostWall, window.Location, window.Width, new[] { window.RoomId, "outside" });
        }
        Unique(model.Openings.Select(o => o.Id), "opening");
        JoinEnds(model);
        return model;
    }

    private static bool Continues(ModelWall wall, ModelWall other) =>
        (wall.Height, wall.Thickness, !wall.Run.Vertical).CompareTo((other.Height, other.Thickness, !other.Run.Vertical)) > 0;

    // Stop a partition at the face of the continuing wall at a T. At an
    // L turn, extend the taller/thicker wall across the full corner, using
    // horizontal precedence on ties. Do not disturb a straight change of
    // assembly (e.g. wall to parapet) or trim through a hosted opening.
    private static void JoinEnds(BuildingModel model)
    {
        double Extension(ModelWall wall, Point2 end)
        {
            ModelWall? support = null;
            bool through = false, collinear = false;
            foreach (ModelWall other in model.Walls)
            {
                if (other.Id == wall.Id || !other.Run.Covers(end, 0, 0.000001)) continue;
                if (wall.Run.Vertical == other.Run.Vertical)
                {
                    collinear = true;
                    continue;
                }
                if (support != null || other.Run.Covers(end, 0.00001, 0)) through = true;
                if (support == null || support.Thickness < other.Thickness) support = other;
            }
            if (support == null || collinear && !through) return 0;
            double half = support.Thickness / 2;
            if (!through && Continues(wall, support)) return half;
            if (wall.Run.Length <= 2 * half ||
                model.Openings.Any(o => o.HostWall == wall.Id && end.DistanceTo(o.Location) < half + o.Width * 0.5 - 0.000001))
                return 0;
            return -half;
        }

        for (int i = 0; i < model.Walls.Count; i++)
        {
            ModelWall wall = model.Walls[i];
            model.Walls[i] = wall with { StartExtension = Extension(wall, wall.Start), EndExtension = Extension(wall, wall.End) };
        }
    }

    private static void Unique(IEnumerable<string> ids, string kind)
    {
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        if (ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 240 || !seen.Add(id)))
            throw new ExchangeException($"Each {kind} needs a unique non-empty ID of at most 240 characters.");
    }

    private static List<Point2> Ring(PolygonInput polygon)
    {
        List<Point2> ring = new List<Point2>();
        foreach (Point2 point in polygon.Points)
        {
            if (ring.Count == 0 || !point.EqualsWithin(ring[^1], 0.000001)) ring.Add(point);
        }
        if (ring.Count < 3) throw new ExchangeException("A boundary needs at least three distinct points.");
        if (!ring[0].EqualsWithin(ring[^1], 0.000001)) ring.Add(ring[0]);
        else ring[^1] = ring[0];
        if (new Polygon2("", ring).Area() < 0.000001) throw new ExchangeException("A boundary has no usable area.");
        return ring;
    }

    private static PlanSpace Space(string id, string kind, string? unit, PolygonInput polygon, string? label = null)
    {
        List<Point2> ring = Ring(polygon);
        return new PlanSpace(id, kind, unit, ring, new Polygon2(id, ring).Area(), label);
    }

    // Units may each contribute a copy of the same demising wall. Preserve
    // aliases so doors still find the correct physical wall after merging.
    private static ILookup<string, ModelWall> Walls(BuildingModel model, LayoutVariant variant)
    {
        List<ModelWall> runs = new List<ModelWall>();
        Dictionary<string, PlanEdge> source = new Dictionary<string, PlanEdge>();
        foreach (IGrouping<(string Kind, double Thickness), WallLayout> group in variant.Walls.GroupBy(w => (w.LayerType, w.Thickness)))
        {
            Dictionary<string, PlanEdge> spans = new Dictionary<string, PlanEdge>();
            foreach (WallLayout wall in group)
            {
                LineInput line = wall.Centerline;
                PlanEdge edge = new PlanEdge(line.Start, line.End);
                if (edge.Length < 0.001 || edge.Offset(line.End) > 0.000001 || !(wall.Thickness > 0))
                    throw new ExchangeException($"Wall {wall.Id} needs a horizontal or vertical axis and a positive thickness.");
                spans.Add(wall.Id, edge);
                source.Add(wall.Id, edge);
            }
            foreach (PlanEdge edge in PlanEdge.Union(spans.Values))
            {
                string[] ids = spans.Where(pair => edge.Shared(pair.Value).HasValue).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
                double height = group.Key.Kind == "balcony_guard" ? 1.1 : model.StoreyHeight;
                ModelWall wall = new ModelWall(ids[0], group.Key.Kind, edge.At(edge.Lo), edge.At(edge.Hi), group.Key.Thickness, height, ids);
                if (runs.Any(w => edge.Shared(w.Run).HasValue))
                    throw new ExchangeException($"Wall {wall.Id} overlaps a wall with a different assembly.");
                runs.Add(wall);
            }
        }

        // Merging two collinear partitions from neighbouring apartments can
        // turn two T joints into a cross. Split the thinner run at each true
        // crossing. Its two new ends then stop at opposite faces of the wall.
        foreach (ModelWall wall in runs)
        {
            PlanEdge axis = wall.Run;
            double[] cuts = runs.Where(w => w.Run.Vertical != axis.Vertical && Continues(w, wall))
                .Select(w => w.Run).Where(e => e.Lo + 1e-6 < axis.Axis && axis.Axis < e.Hi - 1e-6 &&
                    axis.Lo + 1e-6 < e.Axis && e.Axis < axis.Hi - 1e-6)
                .Select(e => e.Axis).Order().ToArray();
            if (cuts.Length == 0)
            {
                model.Walls.Add(wall);
                continue;
            }
            double start = axis.Lo;
            int part = 0;
            foreach (double end in cuts.Append(axis.Hi))
            {
                PlanEdge piece = new PlanEdge(axis.Vertical, axis.Axis, start, end);
                string[] aliases = wall.SourceIds.Where(id => piece.Shared(source[id]).HasValue).ToArray();
                string name = aliases.FirstOrDefault(id => source[id].Lo >= start - 1e-6) ?? wall.Id + "-part-" + (++part);
                model.Walls.Add(wall with { Id = name, Start = axis.At(start), End = axis.At(end), SourceIds = aliases });
                start = end;
            }
        }
        Unique(model.Walls.Select(w => w.Id), "wall");
        return model.Walls.SelectMany(w => w.SourceIds.Select(id => (id, w))).ToLookup(pair => pair.id, pair => pair.w, StringComparer.Ordinal);
    }

    private static void AddOpening(BuildingModel model, ILookup<string, ModelWall> hosts, string id, string kind,
        string hostId, Point2 point, double width, string[] spaces)
    {
        ModelWall? host = hosts[hostId].FirstOrDefault(w => w.Run.Covers(point, width, 0.00001));
        if (width <= 0 || host == null)
            throw new ExchangeException($"Opening {id} must fit completely on its host wall.");
        if (host.Kind == "balcony_guard") throw new ExchangeException("An opening cannot be placed in a balcony parapet.");
        if (model.Openings.Any(o => o.HostWall == host.Id && point.DistanceTo(o.Location) < (width + o.Width) * 0.5 - 0.00001))
            throw new ExchangeException($"Opening {id} overlaps another opening.");
        int sign = 0;
        if (kind == "door")
        {
            PlanSpace? room = model.Spaces.Where(s => spaces.Contains(s.Id)).OrderBy(s => s.Kind switch
            {
                "bathroom" or "guest_wc" => 0, "bedroom" => 1,
                "living" or "living_sleeping" or "dining" => 2, "kitchen" => 3, "foyer" or "hall" => 6, _ => 4
            }).FirstOrDefault();
            room ??= model.Zones.FirstOrDefault(z => spaces.Contains(z.Id) && z.Kind is "core" or "stair" or "lift");
            room ??= model.Zones.FirstOrDefault(z => spaces.Contains(z.Id) && z.Kind == "corridor");
            Bounds2 target = new Polygon2("", room?.Boundary ?? model.Slab.Outer).Bounds();
            sign = host.Run.Vertical ? (target.MinX + target.MaxX <= point.X * 2 ? 1 : -1) : (target.MinY + target.MaxY >= point.Y * 2 ? 1 : -1);
        }
        bool glass = kind == "window";
        model.Openings.Add(new ModelOpening(id, kind, host.Id, host.Run.At(host.Run.Along(point)), width, glass ? 1.30 : 2.08, glass ? 0.95 : 0, sign, spaces));
    }
}
