using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>
/// Generates multi-unit floors: corridor network → bays → entrance lobby → units split to the mix → unit
/// interiors → leftover floor turned into storage → circulation doors. Each of the best corridor networks
/// yields one candidate plan.
/// </summary>
internal static class FloorGenerator
{
    public static List<Candidate> Generate(Brief brief, UnitLayoutEngine engine, List<Diagnostic> notes)
    {
        List<Network> networks = CirculationPlanner.Rank(brief, brief.VariantCount + 2);

        if (networks.Count == 0)
        {
            notes.Add(Diagnostic.Error(
                "generation.no_corridor",
                $"No corridor of {brief.CorridorWidth / 1000.0:0.00} m fits the floor plate with units on either side. The plate may be too narrow for a corridor building; try layoutMode 'single_dwelling' or a narrower corridor."));
            return new List<Candidate>();
        }

        // Variants are independent; build them in parallel and keep the network order.
        return networks.AsParallel().AsOrdered().Select((n, i) => Build(brief, engine, n, i)).ToList();
    }

    private static Candidate Build(Brief brief, UnitLayoutEngine engine, Network network, int variantIndex)
    {
        PlanBuilder builder = new(brief);
        foreach (Rect r in network.Corridors.Rects)
        {
            builder.AddCommon(RoomType.Corridor, r, "Corridor");
        }

        List<Bay> bays = network.Partition.Bays.ToList();
        Region leftover = network.Partition.Leftover;
        Entrances(brief, builder, bays, ref leftover);

        List<Bay> ordered = bays.OrderByDescending(b => b.Rect.Area).ThenBy(b => b.Rect.MinY).ThenBy(b => b.Rect.MinX).ToList();
        List<List<(Option Option, long Width)>?> splits = SplitAll(brief, engine, ordered, variantIndex);
        for (int i = 0; i < ordered.Count; i++)
        {
            leftover = FillBay(brief, engine, builder, ordered[i], splits[i], leftover);
        }

        if (builder.Units.Count == 0)
        {
            builder.Note(Diagnostic.Error("generation.no_units", "No unit fits beside the corridor; the bands are too shallow or too narrow for the smallest unit type."));
        }

        Leftovers(brief, builder, leftover);
        CirculationDoors(brief, builder);
        return new Candidate(builder, network.Description);
    }

    // ----------------------------------------------------------------------------------------------
    // Entrances
    // ----------------------------------------------------------------------------------------------

    private static void Entrances(Brief brief, PlanBuilder builder, List<Bay> bays, ref Region leftover)
    {
        Site site = brief.Site;
        foreach ((long X, long Y) entry in site.Entries)
        {
            if (Connect(brief, builder, bays, ref leftover, entry))
            {
                continue;
            }

            // The entry point lands on something that cannot become a lobby (a unit's side, a shaft):
            // move it to the nearest point of a bay facade.
            (long X, long Y)? nearest = bays
                .Select(b => b.Rect.Edge(b.Access.Opposite()))
                .Select(f => ((long X, long Y)?)f.PointAt(Math.Clamp(f.Axis == Axis.X ? entry.X : entry.Y, f.Lo, f.Hi)))
                .OrderBy(p => Math.Abs(p!.Value.X - entry.X) + Math.Abs(p!.Value.Y - entry.Y))
                .FirstOrDefault();
            if (nearest is { } moved && Connect(brief, builder, bays, ref leftover, moved))
            {
                builder.Note(Diagnostic.Info("generation.entry_moved", $"The entrance was moved from ({entry.X / 1000.0:0.0}, {entry.Y / 1000.0:0.0}) to ({moved.X / 1000.0:0.0}, {moved.Y / 1000.0:0.0}) where a lobby can reach the corridor."));
                continue;
            }

            builder.Note(Diagnostic.Warning("generation.entry_unconnected", $"Entry point ({entry.X / 1000.0:0.0}, {entry.Y / 1000.0:0.0}) could not be connected to the corridor or a core."));
        }

        if (site.Cores.Any(c => c.Accessible) || builder.Doors.Any(d => d.From == Door.Outside))
        {
            return;
        }

        // No core and no connected entry: open a corridor end on the facade, else carve a lobby.
        foreach (Space corridor in builder.Spaces.Where(s => s.Type == RoomType.Corridor).ToList())
        {
            foreach ((Side _, Segment edge) in corridor.Rect.Edges())
            {
                if (site.DaylightLength(edge) == edge.Length && edge.Length >= brief.DoorWidth + 100)
                {
                    ExteriorDoor(brief, builder, corridor.Id, corridor.Rect, edge.PointAt(edge.Lo + (edge.Length / 2)));
                    return;
                }
            }
        }

        Bay? largest = bays.OrderByDescending(b => b.Frontage).FirstOrDefault();
        if (largest is not null)
        {
            Segment facade = largest.Rect.Edge(largest.Access.Opposite());
            Connect(brief, builder, bays, ref leftover, facade.PointAt(facade.Lo + (facade.Length / 2)));
        }
    }

    /// <summary>Connects a facade point to the circulation: a door into a corridor or core, or a carved lobby.</summary>
    private static bool Connect(Brief brief, PlanBuilder builder, List<Bay> bays, ref Region leftover, (long X, long Y) entry)
    {
        Site site = brief.Site;
        Space? corridor = builder.Spaces.FirstOrDefault(s => s.Type.IsCirculation() && OnEdge(s.Rect, entry) && site.OnBoundary(EdgeAt(s.Rect, entry)));
        if (corridor is not null)
        {
            return ExteriorDoor(brief, builder, corridor.Id, corridor.Rect, entry);
        }

        Core? core = site.Cores.FirstOrDefault(c => c.Accessible && c.Region.Rects.Any(r => OnEdge(r, entry)));
        if (core is not null)
        {
            return ExteriorDoor(brief, builder, core.Id, core.Region.Rects.First(r => OnEdge(r, entry)), entry);
        }

        // Through a bay: carve a lobby from the facade to the circulation.
        Bay? bay = bays.FirstOrDefault(b => OnSegment(b.Rect.Edge(b.Access.Opposite()), entry));
        if (bay is not null)
        {
            bays.Remove(bay);
            Axis along = bay.Access.EdgeAxis();
            Axis across = along.Other();
            long at = along == Axis.X ? entry.X : entry.Y;
            long width = Math.Min(Math.Max(brief.CorridorWidth, 2400), bay.Frontage);
            long lo = Math.Clamp(at - (width / 2), bay.Rect.Min(along), bay.Rect.Max(along) - width);
            long hi = lo + width;
            if (lo - bay.Rect.Min(along) < Bays.MinFrontage)
            {
                lo = bay.Rect.Min(along);
            }

            if (bay.Rect.Max(along) - hi < Bays.MinFrontage)
            {
                hi = bay.Rect.Max(along);
            }

            Rect lobby = Rect.FromAxis(along, lo, hi, bay.Rect.Min(across), bay.Rect.Max(across));
            Space space = builder.AddCommon(RoomType.Lobby, lobby, "Entrance lobby");
            if (lo > bay.Rect.Min(along))
            {
                bays.Add(bay with { Rect = Rect.FromAxis(along, bay.Rect.Min(along), lo, bay.Rect.Min(across), bay.Rect.Max(across)) });
            }

            if (hi < bay.Rect.Max(along))
            {
                bays.Add(bay with { Rect = Rect.FromAxis(along, hi, bay.Rect.Max(along), bay.Rect.Min(across), bay.Rect.Max(across)) });
            }

            return ExteriorDoor(brief, builder, space.Id, lobby, entry);
        }

        // Through leftover floor that reaches circulation.
        Region? piece = leftover.Components().FirstOrDefault(p => p.Rects.Any(r => OnEdge(r, entry)));
        if (piece is not null && piece.Rects.Count == 1 && TouchesCirculation(brief, builder, piece.Rects[0]))
        {
            Space space = builder.AddCommon(RoomType.Lobby, piece.Rects[0], "Entrance lobby");
            leftover = leftover.Subtract(piece);
            return ExteriorDoor(brief, builder, space.Id, piece.Rects[0], entry);
        }

        return false;
    }

    private static Segment EdgeAt(Rect r, (long X, long Y) p) => r.Edges().Select(e => e.Edge).First(e => OnSegment(e, p));

    private static bool ExteriorDoor(Brief brief, PlanBuilder builder, string spaceId, Rect rect, (long X, long Y) at)
    {
        Segment edge = rect.Edges().Select(e => e.Edge).First(e => OnSegment(e, at));
        long width = Math.Min(Math.Max(brief.DoorWidth, 1000), edge.Length - 100);
        if (width < 800)
        {
            builder.Note(Diagnostic.Warning("generation.entrance_door_unplaced", "The building entrance door does not fit the facade there.", spaceId));
            return false;
        }

        long center = Openings.ClampCenter(edge, width, edge.Axis == Axis.X ? at.X : at.Y);
        builder.AddDoor(new Door(builder.NextDoorId(), Door.Outside, spaceId, edge.Axis, edge.At, center, width, DoorKind.Exterior));
        return true;
    }

    private static bool OnEdge(Rect r, (long X, long Y) p) => r.Edges().Any(e => OnSegment(e.Edge, p));

    private static bool OnSegment(Segment s, (long X, long Y) p) =>
        s.Axis == Axis.X ? p.Y == s.At && p.X >= s.Lo && p.X <= s.Hi : p.X == s.At && p.Y >= s.Lo && p.Y <= s.Hi;

    private static bool TouchesCirculation(Brief brief, PlanBuilder builder, Rect r) =>
        builder.Spaces.Any(s => s.Type.IsCirculation() && r.SharedEdge(s.Rect) is { Length: >= 1000 })
        || brief.Site.Cores.Any(c => c.Accessible && c.Region.Rects.Any(cr => r.SharedEdge(cr) is { Length: >= 1000 }));

    // ----------------------------------------------------------------------------------------------
    // Units
    // ----------------------------------------------------------------------------------------------

    private sealed record Option(UnitSpec Spec, UnitProgram Program, long MinW, long MaxW);

    /// <summary>
    /// Splits every bay into units. Each bay is cut by dynamic programming over 100 mm steps; the mix across
    /// all bays is balanced by iterating per-type weights (raised for types below their target share, lowered
    /// for types above it) and keeping the iteration whose mix is closest to the brief.
    /// </summary>
    private static List<List<(Option Option, long Width)>?> SplitAll(Brief brief, UnitLayoutEngine engine, List<Bay> bays, int variantIndex)
    {
        List<List<Option>> options = bays.Select(b => OptionsFor(brief, engine, b)).ToList();
        Dictionary<string, double> weight = brief.UnitMix.ToDictionary(u => u.Type, _ => 0.0);
        List<List<(Option, long)>?>? best = null;
        double bestError = double.MaxValue;
        for (int iteration = 0; iteration < 16; iteration++)
        {
            List<List<(Option, long)>?> splits = new();
            for (int i = 0; i < bays.Count; i++)
            {
                int seed = unchecked(brief.Seed + (variantIndex * 7919) + (i * 104729));
                splits.Add(options[i].Count == 0 ? null : Split(bays[i].Frontage, bays[i].Depth, options[i], weight, seed));
            }

            List<string> types = splits.Where(s => s is not null).SelectMany(s => s!.Select(u => u.Item1.Spec.Type)).ToList();
            double total = Math.Max(1, types.Count);
            double error = brief.UnitMix.Sum(u => Math.Abs((types.Count(t => t == u.Type) / total) - u.Ratio));
            if (error < bestError - 1e-9)
            {
                bestError = error;
                best = splits;
            }

            foreach (UnitSpec u in brief.UnitMix)
            {
                weight[u.Type] += 0.6 * (u.Ratio - (types.Count(t => t == u.Type) / total));
            }
        }

        return best ?? bays.Select(_ => (List<(Option, long)>?)null).ToList();
    }

    private static List<Option> OptionsFor(Brief brief, UnitLayoutEngine engine, Bay bay)
    {
        List<Option> options = new();
        foreach (UnitSpec spec in brief.UnitMix)
        {
            UnitProgram program = UnitProgram.For(spec.Type, spec.Bedrooms);
            if (engine.MinFrontage(program, bay.Depth, Math.Min(bay.Frontage, 24000)) is not long minW)
            {
                continue;
            }

            long maxW = Math.Max(minW, spec.MaxArea / bay.Depth / 100 * 100);
            options.Add(new Option(spec, program, minW, maxW));
        }

        return options;
    }

    /// <summary>Places the units of one bay (or hands the bay back as leftover floor).</summary>
    private static Region FillBay(Brief brief, UnitLayoutEngine engine, PlanBuilder builder, Bay bay, List<(Option Option, long Width)>? split, Region leftover)
    {
        List<Option> options = OptionsFor(brief, engine, bay);
        if (split is null)
        {
            // One oversized unit of the largest type that fits, or give the bay up as leftover floor.
            Option? single = options.Where(o => o.MinW <= bay.Frontage).OrderByDescending(o => o.Spec.Bedrooms).FirstOrDefault();
            if (single is null)
            {
                builder.Note(Diagnostic.Warning("generation.bay_unused", $"A {bay.Frontage / 1000.0:0.0} x {bay.Depth / 1000.0:0.0} m band is too small for any unit type and became storage."));
                return leftover.Union(bay.Rect);
            }

            split = new List<(Option, long)> { (single, bay.Frontage) };
        }

        Axis along = bay.Access.EdgeAxis(), across = along.Other();
        long cursor = bay.Rect.Min(along);
        for (int i = 0; i < split.Count; i++)
        {
            (Option option, long width) = split[i];
            Rect unitRect = Rect.FromAxis(along, cursor, cursor + width, bay.Rect.Min(across), bay.Rect.Max(across));
            cursor += width;
            if (!PlaceUnit(brief, engine, builder, unitRect, bay.Access, i % 2 == 1, option, options))
            {
                builder.Note(Diagnostic.Warning("generation.unit_unplaced", $"No valid layout for a {width / 1000.0:0.0} x {bay.Depth / 1000.0:0.0} m unit; the area became storage."));
                leftover = leftover.Union(unitRect);
            }
        }

        return leftover;
    }

    private static List<(Option Option, long Width)>? Split(long frontage, long depth, List<Option> options, Dictionary<string, double> weight, int seed)
    {
        // Positions: every 100 mm, plus the exact end (the last unit absorbs the remainder).
        List<long> positions = new();
        for (long p = 0; p < frontage; p += 100)
        {
            positions.Add(p);
        }

        positions.Add(frontage);
        Dictionary<long, int> index = positions.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
        double[] best = Enumerable.Repeat(double.NegativeInfinity, positions.Count).ToArray();
        (int From, Option? Option)[] back = new (int, Option?)[positions.Count];
        best[0] = 0;
        Random noise = new(seed);
        Dictionary<string, double> jitter = options.ToDictionary(o => o.Spec.Type, _ => noise.NextDouble() * 0.1);
        for (int i = 0; i < positions.Count; i++)
        {
            if (double.IsNegativeInfinity(best[i]))
            {
                continue;
            }

            long p = positions[i];
            foreach (Option o in options)
            {
                long target = Math.Clamp(o.Spec.TargetArea / depth, o.MinW, o.MaxW);
                for (long w = o.MinW; w <= o.MaxW && p + w <= frontage; w += 100)
                {
                    // A unit ending less than 100 mm short of the bay end takes the remainder too.
                    long end = frontage - (p + w) < 100 ? frontage : p + w;
                    if (!index.TryGetValue(end, out int j))
                    {
                        continue;
                    }

                    // Fit is valued per metre of frontage (so many small units are not favoured) and falls below
                    // zero well before the type's maximum, so units gravitate to their target size. The mix weight
                    // is valued per unit, at the type's target width, so it adds units of a type instead of
                    // stretching them.
                    long width = end - p;
                    double fit = Math.Max(-1, 1 - (2.0 * Math.Abs(width - target) / target));
                    double value = best[i] + (fit * width / 1000.0) + ((weight[o.Spec.Type] + jitter[o.Spec.Type]) * target / 1000.0);
                    if (value > best[j] + 1e-9)
                    {
                        best[j] = value;
                        back[j] = (i, o);
                    }
                }
            }
        }

        int last = positions.Count - 1;
        if (double.IsNegativeInfinity(best[last]))
        {
            return null;
        }

        List<(Option, long)> result = new();
        for (int j = last; j > 0;)
        {
            (int from, Option? o) = back[j];
            result.Add((o!, positions[j] - positions[from]));
            j = from;
        }

        result.Reverse();
        return result;
    }

    private static bool PlaceUnit(Brief brief, UnitLayoutEngine engine, PlanBuilder builder, Rect rect, Side access, bool mirror, Option option, List<Option> options)
    {
        // Try the chosen type (both orientations), then smaller types that fit the same frame.
        IEnumerable<Option> tries = new[] { option }.Concat(options.Where(o => o.Spec.Bedrooms < option.Spec.Bedrooms).OrderByDescending(o => o.Spec.Bedrooms));
        foreach (Option o in tries)
        {
            foreach (bool m in new[] { mirror, !mirror })
            {
                Frame frame = new(rect, access, m);
                UnitLayout? layout = engine.Best(o.Program, frame.Context(brief.Site, dwelling: false));
                if (layout is null)
                {
                    continue;
                }

                Unit unit = builder.AddUnit(o.Spec.Type, frame, layout);
                if (!builder.AddEntrance(unit, $"{unit.Id}-{layout.EntryKey}", null))
                {
                    builder.Note(Diagnostic.Warning("generation.entrance_unplaced", $"{unit.Name} {unit.Id} has no entrance door.", unit.Id));
                }

                if (o != option)
                {
                    builder.Note(Diagnostic.Info("generation.unit_downgraded", $"A {PlanBuilder.UnitName(option.Spec.Type)} did not fit; {unit.Id} became a {PlanBuilder.UnitName(o.Spec.Type)}.", unit.Id));
                }

                return true;
            }
        }

        return false;
    }

    // ----------------------------------------------------------------------------------------------
    // Leftover floor and circulation doors
    // ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Floor no unit could use becomes storage: common storage off the corridor where it touches circulation,
    /// otherwise a storage room of the neighbouring unit.
    /// </summary>
    private static void Leftovers(Brief brief, PlanBuilder builder, Region leftover)
    {
        long need = brief.DoorWidth + 100;
        foreach (Rect r in leftover.Components().SelectMany(c => Pieces(brief, builder, c, need)).ToList())
        {
            // Thin strips widen a neighbour (corridor first) when the union stays rectangular.
            if (r.ShortSide < brief.Spec(RoomType.Storage).MinWidth)
            {
                Space? host = builder.Spaces
                    .Where(s => Union(s.Rect, r) is not null)
                    .OrderBy(s => s.Type switch { RoomType.Corridor => 0, RoomType.Lobby => 1, RoomType.Storage => 2, RoomType.Hall => 3, _ => 4 })
                    .FirstOrDefault();
                if (host is not null)
                {
                    builder.Resize(host.Id, Union(host.Rect, r)!.Value);
                    continue;
                }

                // Too thin for anything: in practice a thickened wall or service void.
                builder.AddCommon(RoomType.Shaft, r, "Wall void");
                continue;
            }

            Space? circulation = builder.Spaces
                .Where(s => s.Type.IsCirculation() && r.SharedEdge(s.Rect) is { } e && e.Length >= need)
                .OrderByDescending(s => r.SharedEdge(s.Rect)!.Value.Length)
                .FirstOrDefault();
            if (circulation is not null)
            {
                // Large storage along a corridor becomes a row of storage rooms, each with its own door.
                Segment edge = r.SharedEdge(circulation.Rect)!.Value;
                long depth = r.Extent(edge.Axis.Other());
                int cells = edge.Length == r.Extent(edge.Axis) && r.Area > 12_000_000 && depth <= 6000
                    ? (int)Math.Max(1, Math.Round(edge.Length / 2800.0))
                    : 1;
                long[] widths = cells == 1
                    ? new[] { r.Extent(edge.Axis) }
                    : UnitLayoutEngine.Distribute(edge.Length, Enumerable.Repeat((1200L, edge.Length / cells, long.MaxValue), cells).ToList()) ?? new[] { r.Extent(edge.Axis) };
                long at = r.Min(edge.Axis);
                foreach (long width in widths)
                {
                    Rect cell = Rect.FromAxis(edge.Axis, at, at + width, r.Min(edge.Axis.Other()), r.Max(edge.Axis.Other()));
                    at += width;
                    Space storage = builder.AddCommon(RoomType.Storage, cell, depth > 6000 ? "Plant / storage" : "Storage");
                    AddDoor(brief, builder, circulation, storage);
                }

                continue;
            }

            Space? neighbour = builder.Spaces
                .Where(s => s.UnitId is not null && r.SharedEdge(s.Rect) is { } e && e.Length >= need)
                .OrderBy(s => s.Type switch { RoomType.Hall => 0, RoomType.Storage => 1, RoomType.Bedroom => 2, RoomType.Living => 3, _ => 4 })
                .ThenByDescending(s => r.SharedEdge(s.Rect)!.Value.Length)
                .FirstOrDefault();
            if (neighbour is not null)
            {
                Space storage = builder.AddRoomToUnit(neighbour.UnitId!, RoomType.Storage, r);
                AddDoor(brief, builder, neighbour, storage);
                continue;
            }

            // No door fits: grow a neighbouring corridor, storage or hall over it, else mark it as a shaft.
            Space? grow = builder.Spaces
                .Where(s => s.Type is RoomType.Corridor or RoomType.Lobby or RoomType.Storage or RoomType.Hall && Union(s.Rect, r) is not null)
                .OrderBy(s => s.Type)
                .FirstOrDefault();
            if (grow is not null)
            {
                builder.Resize(grow.Id, Union(grow.Rect, r)!.Value);
                continue;
            }

            builder.AddCommon(RoomType.Shaft, r, "Shaft / void");
        }
    }

    /// <summary>
    /// Cuts one leftover component into rectangles that can be served: horizontal or vertical slabs, whichever
    /// gives more floor a door onto circulation, and a piece served by corridors on two opposite sides is
    /// halved so each half opens onto its own corridor (no unreachable strip in the middle).
    /// </summary>
    private static IEnumerable<Rect> Pieces(Brief brief, PlanBuilder builder, Region component, long need)
    {
        static Rect Flip(Rect r) => new(r.MinY, r.MinX, r.MaxY, r.MaxX);
        List<Space> circulation = builder.Spaces.Where(s => s.Type.IsCirculation()).ToList();
        long minWidth = brief.Spec(RoomType.Storage).MinWidth;
        bool Served(Rect r) => r.ShortSide >= minWidth && circulation.Any(s => r.SharedEdge(s.Rect) is { } e && e.Length >= need);
        long ServedArea(IReadOnlyList<Rect> rects) => rects.Where(Served).Sum(r => r.Area);

        IReadOnlyList<Rect> horizontal = component.Rects;
        IReadOnlyList<Rect> vertical = Region.From(component.Rects.Select(Flip)).Rects.Select(Flip).ToList();
        long h = ServedArea(horizontal), v = ServedArea(vertical);
        IReadOnlyList<Rect> chosen = v > h || (v == h && vertical.Count < horizontal.Count) ? vertical : horizontal;

        foreach (Rect r in chosen)
        {
            Rect[]? halves = null;
            foreach (Axis across in new[] { Axis.X, Axis.Y })
            {
                long depth = r.Extent(across);
                bool low = circulation.Any(s => r.SharedEdge(s.Rect) is { } e && e.Axis == across.Other() && e.At == r.Min(across) && e.Length >= need);
                bool high = circulation.Any(s => r.SharedEdge(s.Rect) is { } e && e.Axis == across.Other() && e.At == r.Max(across) && e.Length >= need);
                if (low && high && depth >= 2 * Math.Max(minWidth, 2000))
                {
                    long mid = r.Min(across) + (depth / 200 * 100);
                    Axis along = across.Other();
                    halves = new[]
                    {
                        Rect.FromAxis(along, r.Min(along), r.Max(along), r.Min(across), mid),
                        Rect.FromAxis(along, r.Min(along), r.Max(along), mid, r.Max(across)),
                    };
                    break;
                }
            }

            foreach (Rect piece in halves ?? new[] { r })
            {
                yield return piece;
            }
        }
    }

    /// <summary>The union of two rectangles when it is itself a rectangle (they share a full side).</summary>
    private static Rect? Union(Rect a, Rect b)
    {
        if (a.SharedEdge(b) is not Segment e)
        {
            return null;
        }

        bool fullA = e.Length == a.Extent(e.Axis), fullB = e.Length == b.Extent(e.Axis);
        return fullA && fullB ? Rect.Bounds(new[] { a, b }) : null;
    }

    private static void AddDoor(Brief brief, PlanBuilder builder, Space from, Space to)
    {
        Door? door = Openings.Place(builder.NextDoorId(), from.Id, from.Rect, to.Id, to.Rect, DoorKind.Door, brief.DoorWidth, null);
        if (door is not null)
        {
            builder.AddDoor(door);
        }
    }

    private static void CirculationDoors(Brief brief, PlanBuilder builder)
    {
        foreach (Space space in builder.Spaces.Where(s => s.Type.IsCirculation()).ToList())
        {
            foreach (Core core in brief.Site.Cores.Where(c => c.Accessible))
            {
                Segment? edge = core.Region.Rects
                    .Select(r => space.Rect.SharedEdge(r))
                    .Where(e => e is { } s && s.Length >= brief.DoorWidth + 100)
                    .OrderByDescending(e => e!.Value.Length)
                    .FirstOrDefault();
                if (edge is not Segment b)
                {
                    continue;
                }

                // A marked core door position wins; otherwise the middle of the shared wall.
                long at = b.Lo + (b.Length / 2);
                foreach ((long X, long Y) p in core.AccessPoints.Where(p => OnSegment(b, p)))
                {
                    at = b.Axis == Axis.X ? p.X : p.Y;
                }

                long width = Math.Min(Math.Max(brief.DoorWidth, 1000), b.Length - 100);
                builder.AddDoor(new Door(builder.NextDoorId(), space.Id, core.Id, b.Axis, b.At, Openings.ClampCenter(b, width, at), width, DoorKind.Circulation, SwingIntoTo: false));
            }
        }
    }
}
