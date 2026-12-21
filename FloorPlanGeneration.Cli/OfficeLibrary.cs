using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Generation;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using NetTopologySuite.Geometries;
using static FloorPlanGeneration.Cli.StudioProject;

namespace FloorPlanGeneration.Cli;

// A library bay uses local metre coordinates, with the entrance edge on v=0
// and the apartment on v>0. Reuse never rescales approved room dimensions.
internal sealed record LibraryRoom(string Key, string Use, List<Point2> Outline);
internal sealed record LibraryDoor(string Key, string Kind, Point2 At, double Width, string A, string B);
internal sealed record LibraryUnit(string Type, List<Point2> Outline, List<LibraryRoom> Rooms, List<LibraryDoor> Doors)
{
    internal static Axis2 Frame(PlanSpace bay, Point2 entry)
    {
        Polygon region = Geo.Poly(bay.Boundary);
        Axis2 edge = Geo.Sides(bay.Boundary).Where(e => e.Contains(entry, .05)).OrderByDescending(e => e.Length).FirstOrDefault();
        if (edge.A == null) throw new PlanProblem("library.entry", "The entrance must lie on an apartment edge.", bay.Id);
        if (!region.Covers(Geo.Pt(edge.At(edge.Along(entry), .02)))) edge = new Axis2(edge.B, edge.A);
        double min = bay.Boundary.Min(edge.Along), max = bay.Boundary.Max(edge.Along);
        return new Axis2(edge.At(min), edge.At(max));
    }

    private static double N(double n) => Math.Round(n, 12) + 0.0;
    internal static List<Point2> Local(PlanSpace bay, Axis2 edge) => bay.Boundary.Select(p => new Point2(N(edge.Along(p)), N(edge.Offset(p)))).ToList();

    internal static LibraryUnit Capture(BuildingModel model, string id)
    {
        PlanSpace zone = model.Zones.Find(s => s.Id == id);
        List<PlanSpace> rooms = model.Spaces.Where(s => s.UnitId == id).ToList();
        if (zone == null || rooms.Count == 0) throw new PlanProblem("library.unit", "Choose a complete apartment with an ID.", id);
        HashSet<string> ids = rooms.Select(s => s.Id).ToHashSet();
        List<ModelOpening> doors = model.Openings.Where(o => o.Kind != "window" && o.ConnectsSpaces.Any(ids.Contains)).ToList();
        List<ModelOpening> entries = doors.Where(o => o.ConnectsSpaces.Any(s => !ids.Contains(s))).ToList();
        if (entries.Count != 1) throw new PlanProblem("library.entry", "Choose an apartment with one public entrance.", id);
        Axis2 frame = Frame(zone, entries[0].Location);
        string Key(string value) => ids.Contains(value) ? value.StartsWith(id + "-", StringComparison.Ordinal) ? value[(id.Length + 1)..] : value : "@";
        string DoorKey(string value) => value.StartsWith("door-" + id, StringComparison.Ordinal) ? value[(5 + id.Length)..] : "-" + value;
        Point2 Location(Point2 p) => new(N(frame.Along(p)), N(frame.Offset(p)));
        return new LibraryUnit(zone.Kind, Local(zone, frame), rooms.Select(r => new LibraryRoom(Key(r.Id), r.Kind, Local(r, frame))).ToList(),
            doors.Select(o => new LibraryDoor(DoorKey(o.Id), o.Kind, Location(o.Location), o.Width,
                Key(o.ConnectsSpaces[0]), Key(o.ConnectsSpaces[1]))).ToList());
    }

    internal void Validate(string name)
    {
        PlanProblem Invalid() => new("library.invalid", "Check approved room boundaries, connectivity and opening widths.", name);
        if (!Key(name) || !Key(Type) || Rooms is not { Count: >= 1 and <= 100 } || Doors is not { Count: >= 1 and <= 256 } ||
            Outline is not { Count: >= 3 and <= 512 } || Rooms.Any(r => r == null || !Key(r.Key) || !Key(r.Use) ||
                r.Outline is not { Count: >= 3 and <= 512 })) throw Invalid();
        HashSet<string> rooms = Rooms.Select(r => r.Key).ToHashSet();
        if (rooms.Count != Rooms.Count || Doors.Any(d => d?.At == null || d.Width is < .5 or > 6 || d.Key == null ||
            d.Key != "" && !Key(d.Key) || d.Kind is not ("door" or "passage") || d.A == d.B ||
            d.A != "@" && !rooms.Contains(d.A) || d.B != "@" && !rooms.Contains(d.B)) ||
            Doors.Count(d => d.A == "@" || d.B == "@") != 1 || Doors.Select(d => d.Key).Distinct().Count() != Doors.Count) throw Invalid();
        Polygon shape = Geo.Poly(Outline);
        List<Polygon> regions = Rooms.Select(r => Geo.Poly(r.Outline)).ToList();
        if (!shape.IsValid || regions.Any(r => !r.IsValid || r.Area < .1) || Math.Abs(regions.Sum(r => r.Area) - shape.Area) > .001 ||
            Geo.Cut(shape, Geo.Merge(regions)).Area > .001) throw Invalid();
    }

    internal static bool Key(string s, int maxLength = 120) =>
        !string.IsNullOrEmpty(s) && s.Length <= maxLength && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal bool Fits(PlanSpace bay, Axis2 frame, bool mirror)
    {
        if (bay.Kind != Type) return false;
        Polygon a = Geo.Poly(Outline), b = Geo.Poly(Local(bay, frame).Select(p => mirror ? new Point2(frame.Length - p.X, p.Y) : p));
        return Math.Abs(a.Area - b.Area) < .001 && Geo.Cut(a, b).Area < .001;
    }
}

internal sealed record FittedBay(string Unit, LibraryUnit Pattern, bool Mirror, string Source);
internal sealed record FittedLayout(string VariantId, List<FittedBay> Bays);

internal sealed partial class OfficeProfile
{
    public Dictionary<string, LibraryUnit> Library { get; set; }
}

internal sealed partial class StudyRequest
{
    internal List<string> Approve { get; } = new();
    internal List<string> Use { get; } = new();
    internal List<string> Mix { get; } = new();

    internal static (string Target, string Value) Pair(string text, string syntax)
    {
        string[] pair = text.Split('=');
        if (pair.Length != 2 || !LibraryUnit.Key(pair[0]) || !LibraryUnit.Key(pair[1].TrimEnd('~')))
            throw new PlanProblem("study.pair", "Use " + syntax + ".", text);
        return (pair[0], pair[1]);
    }
}

internal sealed partial class StudioProject
{
    public List<FittedLayout> Fitted { get; set; }

    internal void Approve(StudyRequest request, BuildingModel source)
    {
        foreach (string text in request.Approve)
        {
            (string unit, string name) = StudyRequest.Pair(text, "--approve unit-id=template-name");
            Office ??= new();
            Office.Library ??= new();
            LibraryUnit template = LibraryUnit.Capture(source, unit);
            template.Validate(name);
            if (!Office.Library.TryAdd(name, template))
                throw new PlanProblem("library.exists", "Choose an unused template name.", name);
        }
    }

    internal FittedBay Lookup(string text)
    {
        (string id, string name) = StudyRequest.Pair(text, "--use unit-id=template-name or unit-id=template-name~ to mirror");
        string key = name.TrimEnd('~');
        if (Office?.Library == null || !Office.Library.TryGetValue(key, out LibraryUnit pattern))
            throw new PlanProblem("library.missing", "Choose an approved type from the office library.", key);
        return new FittedBay(id, pattern, name.EndsWith('~'), key);
    }

    private List<FittedBay> Preserve(BuildingModel source, StudyRequest request)
    {
        List<FittedBay> list = request.Use.Select(Lookup).ToList();
        if (list.Select(b => b.Unit).Distinct().Count() != list.Count) throw new PlanProblem("library.duplicate", "Fit each apartment once.");
        if (Input?.GenerationSettings.LayoutMode == "single_dwelling" || Protected == null) return list;
        foreach (Locked item in Protected)
        {
            string key = source.Spaces.Find(r => r.Id == item.Id)?.UnitId ?? item.Id;
            if (list.Any(u => u.Unit == key) || !source.Spaces.Any(s => s.UnitId == key)) continue;
            list.Add(new FittedBay(key, LibraryUnit.Capture(source, key), false, "retained"));
        }
        return list;
    }

    // Rebuild every affected partition and opening from its new bay, then run
    // the same room, population, access and façade checks as a generated floor.
    private void Fit(LayoutVariant plan, FittedBay fit)
    {
        if (fit?.Pattern == null || string.IsNullOrEmpty(fit.Unit) || plan.Corridors.Count != 1 || Input.GenerationSettings.LayoutMode == "single_dwelling")
            throw new PlanProblem("library.bay", "Use an apartment on a multi-unit floor.");
        string id = fit.Unit;
        fit.Pattern.Validate(fit.Source);
        UnitLayout unit = plan.Units.Find(u => u.Id == id) ?? throw new PlanProblem("library.unit", "Choose an existing bay.", id);
        CorridorLayout hall = plan.Corridors.Single();
        HashSet<string> previous = unit.Rooms.Select(r => r.Id).ToHashSet();
        DoorOpening entry = plan.DoorsOpenings.Find(d => d.ConnectsSpaces.Contains(hall.Id) && d.ConnectsSpaces.Any(previous.Contains));
        if (entry == null) throw new PlanProblem("library.entry", "A shared access door is required.", id);
        PlanSpace bay = new(id, unit.Type, null, unit.Polygon.Points, unit.Area, null);
        Axis2 frame = LibraryUnit.Frame(bay, entry.Location);
        if (!fit.Pattern.Fits(bay, frame, fit.Mirror)) throw new PlanProblem("library.fit", "Type or footprint differs from the approved home.", id);
        Point2 Place(Point2 point)
        {
            Point2 p = frame.At(fit.Mirror ? frame.Length - point.X : point.X, point.Y);
            double Snap(double a, double low, double high) => Math.Abs(a - low) < 1e-6 ? low : Math.Abs(a - high) < 1e-6 ? high : a;
            return new(Snap(p.X, unit.Bounds.MinX, unit.Bounds.MaxX), Snap(p.Y, unit.Bounds.MinY, unit.Bounds.MaxY));
        }
        string RoomId(string suffix) => suffix == "@" ? hall.Id : id + "-" + suffix;
        CorridorStrategy corridor = new()
        {
            Id = hall.Id, Width = hall.Width, MinX = hall.Bounds.MinX, MinY = hall.Bounds.MinY, MaxX = hall.Bounds.MaxX, MaxY = hall.Bounds.MaxY,
            Orientation = hall.Bounds.Width > hall.Bounds.Height ? CorridorOrientation.Horizontal : CorridorOrientation.Vertical
        };
        RoomTemplateGenerator template = new(new CleanedInput { Source = Input, Tolerance = Input.Project.Tolerance });
        HashSet<string> walls = template.CreateUnitWalls(unit, corridor).Select(w => w.Id).ToHashSet();
        plan.Walls.RemoveAll(w => walls.Contains(w.Id));
        plan.Rooms.RemoveAll(r => previous.Contains(r.Id));
        plan.DoorsOpenings.RemoveAll(d => d.ConnectsSpaces.Any(previous.Contains));
        plan.Labels.RemoveAll(l => l.TargetId == unit.Id || previous.Contains(l.TargetId));
        unit.Rooms = new();
        foreach (LibraryRoom room in fit.Pattern.Rooms)
        {
            List<Point2> points = room.Outline.Select(Place).ToList();
            if (!points[0].EqualsWithin(points[^1], .000001)) points.Add(points[0]);
            Bounds2 box = Bounds2.FromPoints(points);
            string key = RoomId(room.Key);
            double area = Geo.Poly(points).Area;
            if (Math.Abs(box.Area - area) > .001) throw new PlanProblem("library.shape", "Use the polygon floor solver for irregular rooms.", key);
            unit.Rooms.Add(new RoomLayout
            {
                Id = key, UnitId = id, RoomType = room.Use, Polygon = new PolygonInput { Id = key, Points = points },
                Area = Math.Round(box.Area, 6), Bounds = box, Dimensions = new SpaceDimensions { Width = box.Width, Depth = box.Height },
                Daylight = room.Use is "bedroom" or "living" or "living_sleeping"
            });
        }
        plan.Rooms.AddRange(unit.Rooms);
        List<WallLayout> built = template.CreateUnitWalls(unit, corridor).ToList();
        plan.Walls.AddRange(built);
        foreach (LibraryDoor door in fit.Pattern.Doors)
        {
            Point2 at = Place(door.At);
            WallLayout host = built.Find(w => new Axis2(w.Centerline.Start, w.Centerline.End).Contains(at, door.Width / 2));
            if (host == null) throw new PlanProblem("library.door", "The opening has no host at this position.", id);
            plan.DoorsOpenings.Add(new DoorOpening
            {
                HostWall = host.Id, Kind = door.Kind == "door" ? null : door.Kind, Width = door.Width, Id = "door-" + id + door.Key,
                Location = at, ConnectsSpaces = new() { RoomId(door.A), RoomId(door.B) }
            });
        }
        plan.Labels.AddRange(template.CreateLabels(unit));
        FloorPlanEngine.AssignExternalIds(plan, Input.Project.Id);
    }

    private void RestoreFits(EngineOutput output)
    {
        if (Fitted == null) return;
        if (Fitted.Count > 20 || Fitted.Any(f => f?.Bays == null || f.Bays.Count > 512) ||
            Fitted.Select(f => f.VariantId).Distinct().Count() != Fitted.Count)
            throw new PlanProblem("library.saved", "Restore the original approved units.");
        foreach (FittedLayout layout in Fitted)
        {
            LayoutVariant target = output.Variants.Find(v => v.VariantId == layout.VariantId && v.Validation.Passed);
            if (target == null) throw new PlanProblem("library.saved", "The original apartment bay is unavailable.", layout.VariantId);
            foreach (FittedBay fit in layout.Bays) Fit(target, fit);
            CheckEdit(target);
        }
    }

    private Dictionary<string, List<FittedBay>> Adapt(List<LayoutVariant> plans, List<BuildingModel> models,
        BuildingModel original, StudyRequest request)
    {
        Dictionary<string, List<FittedBay>> applied = new();
        if (request.Use.Count == 0 && Protected == null) return applied;
        List<FittedBay> choices = Preserve(original, request);
        if (choices.Count == 0) return applied;
        for (int i = 0; i < plans.Count; i++)
        {
            BuildingModel existing = models[i];
            if (request.Use.Count > 0 && existing.VariantId != (request.VariantId ?? original.VariantId)) continue;
            List<FittedBay> needed = choices.Where(f => f.Source != "retained" ||
                Locked.Sign(existing, f.Unit, GridSignature) != Locked.Sign(original, f.Unit, GridSignature)).ToList();
            if (needed.Count == 0) continue;
            if (Changes.Any(c => c.VariantId == existing.VariantId))
            {
                if (request.Use.Count > 0 && existing.VariantId == original.VariantId)
                    throw new PlanProblem("library.edited", "Choose an unedited floor before fitting a new apartment type.", existing.VariantId);
                continue;
            }
            LayoutVariant copy = JsonSerializer.Deserialize<LayoutVariant>(JsonSerializer.SerializeToUtf8Bytes(plans[i], Json), Json);
            try
            {
                foreach (FittedBay fit in needed) Fit(copy, fit);
                CheckEdit(copy);
                models[i] = PlanExchange.Build(Input, copy);
                plans[i] = copy;
                applied[copy.VariantId] = needed;
            }
            catch (PlanProblem) when (request.Use.Count == 0) { }
        }
        return applied;
    }

    private void Remember(string variant, Dictionary<string, List<FittedBay>> applied)
    {
        if (!applied.TryGetValue(variant, out List<FittedBay> changes)) return;
        Fitted ??= new();
        FittedLayout layout = Fitted.Find(f => f.VariantId == variant);
        if (layout == null) Fitted.Add(layout = new FittedLayout(variant, new()));
        foreach (FittedBay fit in changes)
        {
            layout.Bays.RemoveAll(b => b.Unit == fit.Unit);
            layout.Bays.Add(fit);
        }
    }
}
