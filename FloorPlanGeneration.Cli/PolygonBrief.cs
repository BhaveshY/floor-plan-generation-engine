using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Buffer;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal sealed record FixedZone(string Id, string Kind, List<Point2> Outline, Point2 Entry = null);
internal sealed record WalkSpec(string Id, string Kind, List<Point2> Axis, double Width = 2, List<Point2> Outline = null);
internal sealed record RoomLink(string Id, string Kind, string From, string To, double Width, Point2 At);
internal sealed record BaySpec(string Id, string Type, List<Point2> Outline, Point2 Entry = null, string Template = null,
    List<FixedZone> Rooms = null, bool Generated = false, List<RoomLink> Links = null);
internal sealed record GridSpec(List<double> X = null, List<double> Y = null, double Module = 0, bool Required = false);
internal sealed record AreaBand(double Min, double Max);
internal sealed record BlindEdge(Point2 Start, Point2 End);

internal sealed class PolygonBrief
{
    internal const string Version = "plan-studio-floor-2.0";
    public string SchemaVersion { get; set; }
    public string Id { get; set; }
    public string Name { get; set; }
    public List<Point2> Outline { get; set; }
    public List<List<Point2>> Voids { get; set; } = new();
    public List<FixedZone> Fixed { get; set; } = new();
    public List<WalkSpec> Circulation { get; set; } = new();
    public List<Point2> Entrances { get; set; } = new();
    public List<BlindEdge> BlindEdges { get; set; } = new();
    public Dictionary<string, int> Mix { get; set; } = new();
    public Dictionary<string, AreaBand> AreaM2 { get; set; } = new();
    public List<BaySpec> Bays { get; set; } = new();
    public Dictionary<string, Point2> OpeningLocations { get; set; }
    public GridSpec Grid { get; set; }
    public int Variants { get; set; } = 3;
    public int Seed { get; set; } = 1;
    public double SlabDepth { get; set; } = .35;
    public double ExteriorM { get; set; } = .26;
    public double PartyM { get; set; } = .18;
    public double PartitionM { get; set; } = .10;
    public double DoorM { get; set; } = .90;
    public double NorthDegrees { get; set; }
    public double? MaximumWalkM { get; set; }

    internal AreaBand Band(string kind)
    {
        (double min, double max) = StudyRequest.AreaRange(kind);
        return AreaM2.GetValueOrDefault(kind) ?? new(min, max);
    }

    internal void Validate()
    {
        if (SchemaVersion != Version || !LibraryUnit.Key(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length > 120 ||
            Voids is not { Count: <= 64 } || Circulation is not { Count: <= 64 } || Fixed is not { Count: <= 256 } ||
            Bays is not { Count: <= 256 } || Entrances is not { Count: <= 128 } || Mix is not { Count: <= 5 } || AreaM2 == null ||
            BlindEdges is not { Count: <= 256 } || Variants is < 1 or > 20 || SlabDepth is < .10 or > .65 || MaximumWalkM is <= 0 ||
            ExteriorM is < .08 or > .7 || PartyM is < .08 or > .6 || PartitionM is < .06 or > .4 || DoorM is < .65 or > 1.5 ||
            Math.Abs(NorthDegrees) > 360)
            throw new PlanProblem("floor.brief", "Check the floor ID, name, wall dimensions, variant count and polygon floor schema.");
        if (Grid != null && (Grid.Module is < 0 or > 100 || Grid.Module is > 0 and < .05 ||
            (Grid.X?.Count ?? 0) + (Grid.Y?.Count ?? 0) > 1024 || Grid.Module == 0 && Grid.X?.Count is not > 0 && Grid.Y?.Count is not > 0))
            throw new PlanProblem("floor.grid", "Supply X/Y grid coordinates or a module of at least 0.05 m.");
        foreach ((string kind, AreaBand band) in AreaM2)
        {
            _ = StudyRequest.AreaRange(kind);
            if (band == null || band.Min < 16 || band.Max < band.Min || band.Max > 2000)
                throw new PlanProblem("floor.area", "Check the minimum and maximum apartment areas in m².", kind);
        }
        foreach ((string kind, int count) in Mix)
        {
            _ = StudyRequest.AreaRange(kind);
            if (count < 0 || count > 256) throw new PlanProblem("floor.mix", "Use nonnegative whole apartment counts up to 256.", kind);
        }
        int countAll = Mix.Count == 0 ? Bays.Count : Mix.Values.Sum();
        if (countAll is < 1 or > 256) throw new PlanProblem("floor.mix", "Specify 1–256 apartments per floor in mix or bays.");
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase) { "outside", "outline", "facade", "cores", "grid", "circulation" };
        bool Valid(string id) => LibraryUnit.Key(id) && id.Length <= 64 && ids.Add(id);
        foreach (FixedZone zone in Fixed)
            if (!Valid(zone?.Id) || zone.Kind is not ("core" or "stair" or "lift" or "shaft" or "column" or "service"))
                throw new PlanProblem("floor.fixed", "Use distinct IDs for cores, stairs, lifts, shafts, columns or service areas.", zone?.Id);
        foreach (WalkSpec walk in Circulation)
            if (!Valid(walk?.Id) || walk.Kind is not ("corridor" or "landing" or "gallery") ||
                walk.Width is < .9 or > 12 || walk.Axis is not { Count: >= 2 and <= 128 } || walk.Axis.Any(p => !ValidPoint(p)))
                throw new PlanProblem("floor.circulation", "Give each hall a unique ID, kind, axis polyline and width in metres.", walk?.Id);
        foreach (BaySpec bay in Bays)
        {
            if (!Valid(bay?.Id) || bay.Rooms is { Count: > 80 } || bay.Template != null && bay.Rooms != null)
                throw new PlanProblem("floor.bay", "Check bay IDs. Choose an approved type or specify rooms.", bay?.Id);
            // Up to 256 approved doors and passages, plus one window per habitable room.
            if (bay.Links is { } links && (bay.Rooms is not { Count: > 0 } || bay.Entry == null || links.Count is < 1 or > 336 ||
                links.Any(l => l == null || !LibraryUnit.Key(l.Id, 189) || !LibraryUnit.Key(l.From) || !LibraryUnit.Key(l.To) || l.From == l.To ||
                    l.Kind is not ("door" or "passage" or "window") || l.Width is < .5 or > 6 || !ValidPoint(l.At)) ||
                links.Select(l => l.Id).Distinct().Count() != links.Count))
                throw new PlanProblem("floor.links", "Check the saved doors, passages and windows for this apartment.", bay.Id);
            _ = StudyRequest.AreaRange(bay.Type);
        }
        if (OpeningLocations is { Count: > 2048 } || OpeningLocations?.Any(p => !LibraryUnit.Key(p.Key) || !ValidPoint(p.Value)) == true)
            throw new PlanProblem("floor.openings", "Specify opening centre points in local metres by opening ID.");
        if (Entrances.Any(p => !ValidPoint(p)) || Fixed.Any(z => z.Entry != null && !ValidPoint(z.Entry)) ||
            Bays.Any(z => z.Entry != null && !ValidPoint(z.Entry)) ||
            BlindEdges.Any(e => e == null || !ValidPoint(e.Start) || !ValidPoint(e.End) || e.Start.DistanceTo(e.End) < .001))
            throw new PlanProblem("floor.point", "Provide finite local coordinates in metres.");
    }

    private static bool ValidPoint(Point2 p) => p != null && Math.Abs(p.X) <= 1e6 && Math.Abs(p.Y) <= 1e6;
}

internal sealed partial class PolygonSolver
{
    private readonly PolygonBrief _brief;
    private readonly OfficeProfile _office;
    private readonly Polygon _plate;
    private readonly List<PlanSpace> _fixed = new();
    private readonly List<PlanSpace> _walks = new();
    private readonly List<Axis2> _fronts = new();
    private readonly List<Axis2> _faces = new();
    private readonly Shape _remaining;
    private readonly Dictionary<string, int> _counts;
    private readonly List<PlanSpace> _bays = new();
    internal List<Axis2> Axes { get; } = new();
    internal FloorSlab Slab { get; }
    private static string Number(int n) => n.ToString("00", CultureInfo.InvariantCulture);

    internal static Polygon Region(List<Point2> points, string id)
    {
        if (points is not { Count: >= 3 and <= 512 }) throw new PlanProblem("floor.polygon", "Supply 3–512 boundary points.", id);
        Polygon shape = Geo.Poly(points);
        if (!shape.IsValid || shape.Area < .01) throw new PlanProblem("floor.polygon", "Repair the crossing or empty boundary.", id);
        return shape;
    }

    private static List<Point2> Clean(Polygon p)
    {
        List<Point2> points = Geo.Outline(p);
        points.RemoveAt(points.Count - 1);
        for (int i = points.Count - 1; i >= 0 && points.Count > 3; i--)
        {
            Axis2 chord = new(points[(i + points.Count - 1) % points.Count], points[(i + 1) % points.Count]);
            if (chord.Length > Geo.Eps && chord.Contains(points[i], 0, .000012)) points.RemoveAt(i);
        }
        points.Add(points[0]);
        return points;
    }

    internal static PlanSpace Space(string id, string kind, Polygon p, string unit = null, string label = null) =>
        new(id, kind, unit, Clean(p), p.Area, label);

    internal PolygonSolver(PolygonBrief brief, OfficeProfile office)
    {
        brief.Validate();
        _brief = brief;
        _office = office;
        List<Point2> outer = Clean(Region(brief.Outline, "outline"));
        Slab = new(outer, brief.Voids.Select(v => Clean(Region(v, "voids"))).ToList(), brief.SlabDepth);
        _plate = Geo.Slab(Slab);
        if (!_plate.IsValid || _plate.Area < 20 || _plate.Area > 200000 || _plate.Length > 20000)
            throw new PlanProblem("floor.plate", "Check the outer ring, internal voids and area. Use a single local floor in metres.");
        _faces.AddRange(Geo.Sides(outer).Concat(Slab.Holes.SelectMany(Geo.Sides)));
        foreach (BlindEdge edge in brief.BlindEdges)
            if (!_faces.Any(f => f.Contains(edge.Start) && f.Contains(edge.End)))
                throw new PlanProblem("floor.blind", "Place both ends on one exterior wall.");
        foreach (FixedZone zone in brief.Fixed)
            _fixed.Add(Space(zone.Id, zone.Kind, Region(zone.Outline, zone.Id)));
        foreach (BaySpec bay in brief.Bays)
            _bays.Add(Space(bay.Id, bay.Type, Region(bay.Outline, bay.Id)));
        List<Polygon> reserved = _fixed.Concat(_bays).Select(z => Geo.Poly(z.Boundary)).ToList();
        Shape taken = Geo.Merge(reserved);
        if (Math.Abs(reserved.Sum(r => r.Area) - taken.Area) > .0005 || Geo.Cut(taken, _plate).Area > .0005)
            throw new PlanProblem("floor.overlap", "Fixed objects and assigned bays must be disjoint and inside the floor.");
        Shape shared = Geo.Factory.CreatePolygon();
        foreach (WalkSpec walk in brief.Circulation.Count == 0 ? new[] { DefaultWalk() }.AsEnumerable() : brief.Circulation)
        {
            for (int i = 1; i < walk.Axis.Count; i++)
            {
                Axis2 segment = new(walk.Axis[i - 1], walk.Axis[i]);
                if (segment.Length < .05) throw new PlanProblem("floor.axis", "Remove repeated or tiny circulation segments.", walk.Id);
                Axes.Add(segment);
            }
            LineString path = Geo.Factory.CreateLineString(walk.Axis.Select(Geo.C).ToArray());
            Polygon band = walk.Outline == null
                ? (Polygon)BufferOp.Buffer(path, walk.Width / 2, new BufferParameters(1, EndCapStyle.Flat, JoinStyle.Mitre, 3))
                : Region(walk.Outline, walk.Id);
            Shape clipped = Geo.Clip(band, _plate);
            if (clipped.Area < .5 || !clipped.Buffer(.00005).Covers(path))
                throw new PlanProblem("floor.axis", "Keep each circulation axis inside its walkable outline.", walk.Id);
            if (Geo.Clip(taken, clipped).Area > .0005)
                throw new PlanProblem("floor.overlap", "A circulation route runs through a fixed object or assigned home.", walk.Id);
            int n = 0;
            foreach (Polygon part in Geo.Regions(Geo.Cut(clipped, shared)).SelectMany(SimpleParts))
            {
                _walks.Add(Space(++n == 1 ? walk.Id : walk.Id + "-" + Number(n), walk.Kind, part));
                _fronts.AddRange(Geo.Sides(Clean(part)));
            }
            shared = Geo.Merge(new[] { shared, clipped });
        }
        if (Axes.Count > 256 || _walks.Count == 0) throw new PlanProblem("floor.routes", "Use 1–256 route segments.");
        _remaining = Geo.Cut(_plate, Geo.Merge(new[] { taken, shared }));
        _counts = brief.Mix.Count == 0 ? _bays.GroupBy(b => b.Kind).ToDictionary(g => g.Key, g => g.Count()) : new(brief.Mix);
        foreach (PlanSpace bay in _bays)
        {
            if (!_counts.TryGetValue(bay.Kind, out int n) || n < 1) throw new PlanProblem("floor.mix", "Count assigned bays in the total mix.", bay.Id);
            _counts[bay.Kind]--;
            AreaBand range = brief.Band(bay.Kind);
            if (bay.Area < range.Min - .001 || bay.Area > range.Max + .001)
                throw new PlanProblem("floor.area", $"Assigned bay has {bay.Area:0.##} m². Its range is {range.Min}–{range.Max} m².", bay.Id);
        }
        double min = _counts.Sum(k => k.Value * brief.Band(k.Key).Min), max = _counts.Sum(k => k.Value * brief.Band(k.Key).Max);
        if (_remaining.Area < min - .001 || _remaining.Area > max + .001)
            throw new PlanProblem("floor.area", $"The remaining {_remaining.Area:0.##} m² lies outside the {min:0.##}–{max:0.##} m² mix.", "mix");
    }

    private WalkSpec DefaultWalk()
    {
        Envelope box = _plate.EnvelopeInternal;
        double x = box.Centre.X, y = box.Centre.Y;
        return new("auto-hall", "corridor", box.Width >= box.Height ? new() { new(box.MinX, y), new(box.MaxX, y) } :
            new() { new(x, box.MinY), new(x, box.MaxY) });
    }

    private static IEnumerable<Polygon> SimpleParts(Polygon p)
    {
        if (p.NumInteriorRings == 0) { yield return p; yield break; }
        Envelope box = p.EnvelopeInternal;
        double x = p.GetInteriorRingN(0).EnvelopeInternal.Centre.X;
        Polygon left = Geo.Box(box.MinX - 1, box.MinY - 1, x, box.MaxY + 1);
        foreach (Polygon q in Geo.Regions(Geo.Clip(p, left)).Concat(Geo.Regions(Geo.Cut(p, left))))
        {
            if (q.NumInteriorRings >= p.NumInteriorRings) throw new PlanProblem("floor.holes", "Split this walk into simpler strips.");
            foreach (Polygon simple in SimpleParts(q)) yield return simple;
        }
    }
}
