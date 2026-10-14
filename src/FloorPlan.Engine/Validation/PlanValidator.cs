using System.Globalization;
using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Validation;

/// <summary>
/// Checks a plan from its final geometry only (spaces, doors, windows and the site), independent of how it
/// was generated or edited. A plan is valid when no finding has error severity.
/// </summary>
public static class PlanValidator
{
    /// <summary>Names of the check groups, reported even when they pass.</summary>
    public static readonly IReadOnlyList<string> CheckNames = new[]
    {
        "geometry", "coverage", "room_dimensions", "circulation", "doors", "windows", "reachability", "daylight", "units",
    };

    public static List<Diagnostic> Validate(Plan plan, Brief brief)
    {
        List<Diagnostic> findings = new();
        Site site = plan.Site;
        Dictionary<string, Space> byId = new();
        foreach (Space s in plan.Spaces)
        {
            if (!byId.TryAdd(s.Id, s))
            {
                findings.Add(Diagnostic.Error("geometry.duplicate_id", $"Space id '{s.Id}' is used twice.", s.Id));
            }
        }

        Geometry(plan, site, findings);
        Coverage(plan, site, findings);
        Dimensions(plan, brief, findings);
        Doors(plan, byId, findings);
        Windows(plan, byId, findings);
        Reachability(plan, byId, findings);
        Daylight(plan, brief, findings);
        Units(plan, brief, findings);
        return findings;
    }

    private static void Geometry(Plan plan, Site site, List<Diagnostic> findings)
    {
        List<Space> spaces = plan.Spaces.ToList();
        foreach (Space s in spaces)
        {
            if (!site.Usable.Contains(s.Rect))
            {
                findings.Add(Diagnostic.Error("geometry.outside_plate", $"{s.Name} ({s.Id}) extends outside the usable floor plate or into a core.", s.Id));
            }
        }

        // Sweep by x to find overlaps without comparing every pair.
        List<Space> sorted = spaces.OrderBy(s => s.Rect.MinX).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            for (int j = i + 1; j < sorted.Count && sorted[j].Rect.MinX < sorted[i].Rect.MaxX; j++)
            {
                if (sorted[i].Rect.Overlaps(sorted[j].Rect))
                {
                    findings.Add(Diagnostic.Error("geometry.overlap", $"{sorted[i].Name} ({sorted[i].Id}) overlaps {sorted[j].Name} ({sorted[j].Id}).", sorted[i].Id));
                }
            }
        }
    }

    private static void Coverage(Plan plan, Site site, List<Diagnostic> findings)
    {
        Region covered = Region.From(plan.Spaces.Select(s => s.Rect));
        Region gap = site.Usable.Subtract(covered);
        foreach (Region piece in gap.Components())
        {
            Rect b = piece.Bounds!.Value;
            findings.Add(Diagnostic.Error(
                "coverage.unassigned_area",
                $"{M2(piece.Area)} m² of the floor plate near ({b.CenterX / 1000:0.0}, {b.CenterY / 1000:0.0}) belongs to no room, corridor or storage."));
        }
    }

    private static void Dimensions(Plan plan, Brief brief, List<Diagnostic> findings)
    {
        foreach (Space s in plan.Spaces)
        {
            if (s.Type == RoomType.Corridor)
            {
                if (s.Rect.ShortSide < brief.CorridorWidth)
                {
                    findings.Add(Diagnostic.Error("room_dimensions.corridor_width", $"{s.Name} is {s.Rect.ShortSide / 1000.0:0.00} m wide; the minimum corridor width is {brief.CorridorWidth / 1000.0:0.00} m.", s.Id));
                }

                continue;
            }

            RoomSpec spec = brief.Spec(s.Type);
            if (s.Rect.ShortSide < spec.MinWidth)
            {
                findings.Add(Diagnostic.Error("room_dimensions.min_width", $"{s.Name} is {s.Rect.ShortSide / 1000.0:0.00} m wide; a {s.Type.Name()} needs at least {spec.MinWidth / 1000.0:0.00} m.", s.Id));
            }

            if (s.Rect.Area < spec.MinArea)
            {
                findings.Add(Diagnostic.Error("room_dimensions.min_area", $"{s.Name} has {M2(s.Rect.Area)} m²; a {s.Type.Name()} needs at least {M2(spec.MinArea)} m².", s.Id));
            }

            if (s.Type == RoomType.Shaft)
            {
                findings.Add(Diagnostic.Warning("room_dimensions.void", $"{M2(s.Rect.Area)} m² near ({s.Rect.CenterX / 1000:0.0}, {s.Rect.CenterY / 1000:0.0}) has no access and is marked as shaft/void.", s.Id));
                continue;
            }

            if (s.Type is not (RoomType.Hall or RoomType.Corridor or RoomType.Lobby or RoomType.Balcony) && s.Rect.Aspect > spec.MaxAspect + 0.05)
            {
                findings.Add(Diagnostic.Warning("room_dimensions.proportion", $"{s.Name} is {s.Rect.Aspect:0.0}:1; {s.Type.Name()} rooms work best up to {spec.MaxAspect:0.0}:1.", s.Id));
            }

            // Common storage rows off the corridor are tenant storage rooms, larger by design.
            double oversize = s.Type == RoomType.Storage && s.UnitId is null ? 4 : 1.5;
            if (s.Rect.Area > spec.PrefMaxArea * oversize)
            {
                findings.Add(Diagnostic.Warning("room_dimensions.oversized", $"{s.Name} has {M2(s.Rect.Area)} m², well above the usual {M2(spec.PrefMaxArea)} m².", s.Id));
            }
        }
    }

    private static void Doors(Plan plan, Dictionary<string, Space> byId, List<Diagnostic> findings)
    {
        Dictionary<string, Core> cores = plan.Site.Cores.ToDictionary(c => c.Id);
        HashSet<string> ids = new();
        foreach (Door door in plan.Doors)
        {
            if (!ids.Add(door.Id))
            {
                findings.Add(Diagnostic.Error("doors.duplicate_id", $"Door id '{door.Id}' is used twice.", door.Id));
            }

            if (door.From == door.To)
            {
                findings.Add(Diagnostic.Error("doors.same_space", $"Door {door.Id} connects a space to itself.", door.Id));
                continue;
            }

            if (door.Width < 600 || (door.Kind != DoorKind.Opening && door.Width > 2500))
            {
                findings.Add(Diagnostic.Error("doors.width", $"Door {door.Id} is {door.Width / 1000.0:0.00} m wide; doors must be 0.60–2.50 m.", door.Id));
            }

            long? hosted = HostLength(door, door.From, byId, cores, plan.Site) is long a && HostLength(door, door.To, byId, cores, plan.Site) is long b ? Math.Min(a, b) : null;
            if (hosted is null)
            {
                findings.Add(Diagnostic.Error("doors.unknown_space", $"Door {door.Id} refers to a space that does not exist.", door.Id));
                continue;
            }

            if (hosted < door.Width)
            {
                findings.Add(Diagnostic.Error("doors.not_on_shared_wall", $"Door {door.Id} does not lie on the wall shared by {Name(door.From, byId)} and {Name(door.To, byId)}.", door.Id));
            }

            if (door.From != Door.Outside && door.To != Door.Outside && byId.TryGetValue(door.From, out Space? f) && byId.TryGetValue(door.To, out Space? t)
                && f.UnitId is not null && t.UnitId is not null && f.UnitId != t.UnitId)
            {
                findings.Add(Diagnostic.Error("doors.between_units", $"Door {door.Id} connects two different units.", door.Id));
            }
        }

        foreach (IGrouping<(Axis, long), Door> line in plan.Doors.GroupBy(d => (d.Axis, d.At)))
        {
            List<Door> list = line.OrderBy(d => d.Span.Lo).ToList();
            for (int i = 0; i + 1 < list.Count; i++)
            {
                if (list[i].Span.Hi > list[i + 1].Span.Lo)
                {
                    findings.Add(Diagnostic.Error("doors.overlap", $"Doors {list[i].Id} and {list[i + 1].Id} overlap.", list[i + 1].Id));
                }
            }
        }
    }

    /// <summary>How much of the door's span lies on the boundary of the given space (null if unknown).</summary>
    private static long? HostLength(Door door, string id, Dictionary<string, Space> byId, Dictionary<string, Core> cores, Site site)
    {
        Segment span = door.Span;
        if (id == Door.Outside)
        {
            return site.Boundary.Sum(b => b.Overlap(span));
        }

        if (byId.TryGetValue(id, out Space? space))
        {
            return space.Rect.Edges().Sum(e => e.Edge.Overlap(span));
        }

        if (cores.TryGetValue(id, out Core? core))
        {
            return core.Region.BoundaryEdges().Sum(e => e.Overlap(span));
        }

        return null;
    }

    private static void Windows(Plan plan, Dictionary<string, Space> byId, List<Diagnostic> findings)
    {
        foreach (Window w in plan.Windows)
        {
            if (!byId.TryGetValue(w.SpaceId, out Space? room))
            {
                findings.Add(Diagnostic.Error("windows.unknown_room", $"Window {w.Id} refers to a room that does not exist.", w.Id));
                continue;
            }

            if (room.Rect.Edges().Sum(e => e.Edge.Overlap(w.Span)) < w.Width)
            {
                findings.Add(Diagnostic.Error("windows.not_on_room", $"Window {w.Id} is not on a wall of {room.Name}.", w.Id));
            }
            else if (plan.Site.DaylightPieces(w.Span).Sum(p => p.Length) < w.Width)
            {
                findings.Add(Diagnostic.Error("windows.not_on_facade", $"Window {w.Id} of {room.Name} is not on a daylight facade.", w.Id));
            }

            if (w.Width < 400)
            {
                findings.Add(Diagnostic.Error("windows.width", $"Window {w.Id} is narrower than 0.40 m.", w.Id));
            }

            if (plan.Doors.Any(d => d.Axis == w.Axis && d.At == w.At && d.Span.Overlap(w.Span) > 0))
            {
                findings.Add(Diagnostic.Error("windows.door_overlap", $"Window {w.Id} overlaps a door.", w.Id));
            }
        }
    }

    private static void Reachability(Plan plan, Dictionary<string, Space> byId, List<Diagnostic> findings)
    {
        Dictionary<string, List<string>> graph = new();
        void Edge(string a, string b)
        {
            (graph.TryGetValue(a, out List<string>? la) ? la : graph[a] = new()).Add(b);
            (graph.TryGetValue(b, out List<string>? lb) ? lb : graph[b] = new()).Add(a);
        }

        foreach (Door d in plan.Doors)
        {
            Edge(d.From, d.To);
        }

        // Circulation spaces that touch along an edge are one open space.
        List<Space> circulation = plan.Spaces.Where(s => s.Type.IsCirculation()).ToList();
        for (int i = 0; i < circulation.Count; i++)
        {
            for (int j = i + 1; j < circulation.Count; j++)
            {
                if (circulation[i].Rect.SharedEdge(circulation[j].Rect) is { Length: >= 900 })
                {
                    Edge(circulation[i].Id, circulation[j].Id);
                }
            }
        }

        // Roots: the outside (building entrances) and every accessible core.
        HashSet<string> reached = Reach(graph, new[] { Door.Outside }.Concat(plan.Site.Cores.Where(c => c.Accessible).Select(c => c.Id)));
        foreach (Space s in plan.Spaces.Where(s => !reached.Contains(s.Id) && s.Type != RoomType.Shaft))
        {
            findings.Add(Diagnostic.Error("reachability.unreachable", $"{s.Name} ({s.Id}) cannot be reached from the stair core or the building entrance.", s.Id));
        }

        bool hasCore = plan.Site.Cores.Any(c => c.Accessible);
        bool hasEntrance = plan.Doors.Any(d => d.From == Door.Outside || d.To == Door.Outside);
        if (!hasCore && !hasEntrance && plan.Spaces.Count > 0)
        {
            findings.Add(Diagnostic.Error("reachability.no_entrance", "The plan has neither a stair core nor an exterior entrance door."));
        }

        // Inside a unit every room must be reachable from its entrance without crossing another unit.
        foreach (Unit unit in plan.Units)
        {
            HashSet<string> rooms = unit.RoomIds.ToHashSet();
            List<string> entrances = plan.Doors
                .Where(d => (rooms.Contains(d.From) && !rooms.Contains(d.To)) || (rooms.Contains(d.To) && !rooms.Contains(d.From)))
                .Select(d => rooms.Contains(d.From) ? d.From : d.To)
                .ToList();
            if (entrances.Count == 0)
            {
                findings.Add(Diagnostic.Error("reachability.no_unit_entrance", $"{unit.Name} {unit.Id} has no entrance door.", unit.Id));
                continue;
            }

            Dictionary<string, List<string>> inner = graph
                .Where(p => rooms.Contains(p.Key))
                .ToDictionary(p => p.Key, p => p.Value.Where(rooms.Contains).ToList());
            HashSet<string> inside = Reach(inner, entrances);
            foreach (string id in rooms.Where(r => !inside.Contains(r)))
            {
                findings.Add(Diagnostic.Error("reachability.room_cut_off", $"{Name(id, byId)} cannot be reached from the entrance of {unit.Id}.", id));
            }
        }
    }

    private static HashSet<string> Reach(Dictionary<string, List<string>> graph, IEnumerable<string> roots)
    {
        HashSet<string> seen = new(roots);
        Queue<string> queue = new(seen);
        while (queue.Count > 0)
        {
            string cur = queue.Dequeue();
            foreach (string next in graph.GetValueOrDefault(cur) ?? new List<string>())
            {
                if (seen.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return seen;
    }

    private static void Daylight(Plan plan, Brief brief, List<Diagnostic> findings)
    {
        HashSet<string> lit = plan.Windows.Select(w => w.SpaceId).ToHashSet();
        foreach (Space s in plan.Spaces.Where(s => s.UnitId is not null && brief.Spec(s.Type).NeedsDaylight))
        {
            bool viaBalcony = plan.Doors.Any(d => (d.From == s.Id || d.To == s.Id) && plan.Space(d.Other(s.Id))?.Type == RoomType.Balcony);
            if (!lit.Contains(s.Id) && !viaBalcony)
            {
                findings.Add(Diagnostic.Error("daylight.missing", $"{s.Name} ({s.Id}) needs daylight but has no window.", s.Id));
            }
        }
    }

    private static void Units(Plan plan, Brief brief, List<Diagnostic> findings)
    {
        Dictionary<string, UnitSpec> specs = brief.UnitMix.ToDictionary(u => u.Type);
        foreach (Unit unit in plan.Units)
        {
            List<Space> rooms = plan.RoomsOf(unit).ToList();
            long area = rooms.Sum(r => r.Rect.Area);
            foreach (RoomType needed in new[] { RoomType.Living, RoomType.Kitchen, RoomType.Bathroom })
            {
                if (!rooms.Any(r => r.Type == needed))
                {
                    findings.Add(Diagnostic.Error("units.missing_room", $"{unit.Name} {unit.Id} has no {needed.Name()}.", unit.Id));
                }
            }

            if (area < brief.MinUnitArea)
            {
                findings.Add(Diagnostic.Error("units.min_area", $"{unit.Name} {unit.Id} has {M2(area)} m²; the minimum unit area is {M2(brief.MinUnitArea)} m².", unit.Id));
            }

            if (brief.Mode == LayoutMode.MultiUnit && specs.TryGetValue(unit.Type, out UnitSpec? spec) && (area < spec.MinArea || area > spec.MaxArea))
            {
                Severity severity = brief.Strictness == Strictness.Strict ? Severity.Error : Severity.Warning;
                findings.Add(new Diagnostic(severity, "units.area_range", $"{unit.Name} {unit.Id} has {M2(area)} m², outside the {M2(spec.MinArea)}–{M2(spec.MaxArea)} m² target for {unit.Type}.", unit.Id));
            }

            int bedrooms = rooms.Count(r => r.Type == RoomType.Bedroom);
            if (Defaults.UnitType(unit.Type) is { } t && t.Bedrooms != bedrooms && brief.Mode == LayoutMode.MultiUnit)
            {
                findings.Add(Diagnostic.Warning("units.bedroom_count", $"{unit.Name} {unit.Id} has {bedrooms} bedroom(s).", unit.Id));
            }
        }
    }

    private static string Name(string id, Dictionary<string, Space> byId) => byId.TryGetValue(id, out Space? s) ? s.Name : id;

    private static string M2(long mm2) => (mm2 / 1e6).ToString("0.0", CultureInfo.InvariantCulture);
}
