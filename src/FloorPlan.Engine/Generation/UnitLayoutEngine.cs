using System.Collections.Concurrent;
using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>
/// Lays out the rooms of one rectangular unit. Every candidate comes from a zoned template (living column
/// beside a private block of bedrooms over a hall strip and a service row), is sized by a small exhaustive
/// parameter search, checked against the hard rules (minimum widths and areas, door edges, daylight) and
/// scored for architectural quality (preferred areas, proportions, compact circulation, aligned walls).
/// The best candidate wins; ties break deterministically on enumeration order.
/// </summary>
public sealed class UnitLayoutEngine
{
    private const long HallDepth = 1200;
    private const long MinFrontRow = 3000;
    private const long MaxFrontRow = 5800;

    private readonly Brief _brief;
    private readonly long _door;
    private readonly ConcurrentDictionary<string, UnitLayout?> _cache = new();
    private readonly ConcurrentDictionary<string, long?> _minFrontage = new();

    public UnitLayoutEngine(Brief brief)
    {
        _brief = brief;
        _door = brief.DoorWidth;
    }

    /// <summary>The best layout for a program in a frame, or null when no candidate satisfies the hard rules.</summary>
    public UnitLayout? Best(UnitProgram program, UnitContext context, bool coarse = false)
    {
        string key = program + "|" + context.Key + "|" + coarse;
        if (!_cache.TryGetValue(key, out UnitLayout? best))
        {
            best = Ranked(program, context, 1, coarse).FirstOrDefault();
            _cache[key] = best;
        }

        return best;
    }

    /// <summary>Up to <paramref name="count"/> valid layouts, best first, that differ in their room arrangement.</summary>
    public IReadOnlyList<UnitLayout> Ranked(UnitProgram program, UnitContext context, int count, bool coarse = false)
    {
        List<(UnitLayout Layout, string Signature, long Living)> all = Search(program, context, coarse, null);
        if (!coarse && program.PrivateRooms > 0)
        {
            // Coarse-to-fine: a 300 mm sweep of the living column width finds the promising region, then the
            // 100 mm search runs only around the best few widths. Falls back to the full search if needed.
            List<(UnitLayout Layout, string Signature, long Living)> rough = Search(program, context, true, null);
            HashSet<long> focus = rough.OrderBy(a => a.Layout.Penalty).Select(a => a.Living).Distinct().Take(3)
                .SelectMany(l => new[] { l - 200, l - 100, l, l + 100, l + 200 }).ToHashSet();
            all = rough.Count == 0 ? Search(program, context, false, null) : Search(program, context, false, focus);
        }

        List<UnitLayout> top = new();
        HashSet<string> signatures = new();
        foreach ((UnitLayout layout, string signature, long _) in all.OrderBy(a => a.Layout.Penalty))
        {
            if (signatures.Add(signature))
            {
                top.Add(layout);
                if (top.Count == count)
                {
                    break;
                }
            }
        }

        return top;
    }

    private List<(UnitLayout Layout, string Signature, long Living)> Search(UnitProgram program, UnitContext context, bool coarse, HashSet<long>? livingWidths)
    {
        List<(UnitLayout, string, long)> all = new();
        foreach (LayoutDraft draft in Candidates(program, context, coarse, livingWidths))
        {
            double? penalty = Evaluate(draft, program, context);
            if (penalty is double p)
            {
                all.Add((new UnitLayout(draft.Template, draft.Rooms.ToList(), draft.Links.ToList(), draft.EntryKey, p), Signature(draft), draft.Living));
            }
        }

        return all;
    }

    /// <summary>Arrangement signature: room order and sizes rounded to 600 mm, so near-duplicates collapse.</summary>
    private static string Signature(LayoutDraft draft) => string.Join(";", draft.Rooms
        .OrderBy(r => r.U0).ThenBy(r => r.V0)
        .Select(r => $"{r.Type}:{r.U0 / 600},{r.V0 / 600},{r.U1 / 600},{r.V1 / 600}"));

    /// <summary>Smallest frontage (multiple of 100 mm) at which the program fits a single-aspect unit of depth d.</summary>
    public long? MinFrontage(UnitProgram program, long depth, long upTo) =>
        _minFrontage.GetOrAdd(program + "|" + depth + "|" + upTo, _ =>
        {
            bool Fits(long w) => Best(program, UnitContext.SingleAspect(w, depth), coarse: true) is not null;
            long start = Math.Max(3000, (program.PrivateRooms * 2700) + 3300 - 600);
            start -= start % 100;
            for (long w = start; w <= upTo; w += 300)
            {
                if (Fits(w))
                {
                    // Step back to the first width that fits.
                    long first = w;
                    for (long b = w - 100; b >= Math.Max(start, w - 200) && Fits(b); b -= 100)
                    {
                        first = b;
                    }

                    return first;
                }
            }

            return Fits(upTo - (upTo % 100)) ? upTo - (upTo % 100) : null;
        });

    // ----------------------------------------------------------------------------------------------
    // Candidate generation
    // ----------------------------------------------------------------------------------------------

    private IEnumerable<LayoutDraft> Candidates(UnitProgram program, UnitContext ctx, bool coarse, HashSet<long>? livingWidths)
    {
        long step = coarse ? 300 : 100;
        long[] serviceDepths = coarse ? new long[] { 2600, 3000, 3400 } : new long[] { 2400, 2600, 2800, 3000, 3200, 3400, 3600 };
        if (program.PrivateRooms == 0)
        {
            foreach (long s in serviceDepths)
            {
                foreach (LayoutDraft d in Studio(program, ctx, s))
                {
                    yield return d;
                }
            }

            yield break;
        }

        long livingMin = _brief.Spec(RoomType.Living).MinWidth;
        long privateMin = PrivateMinWidth(program);
        for (long living = livingMin; living <= ctx.W - privateMin; living += step)
        {
            if (livingWidths is not null && !livingWidths.Contains(living))
            {
                continue;
            }

            foreach (long s in serviceDepths)
            {
                if (program.PrivateRooms == 1 && program.Studies == 0 && program.ExtraLivings == 0)
                {
                    foreach (LayoutDraft d in Straddle(program, ctx, living, s))
                    {
                        yield return d;
                    }
                }

                foreach (bool kitchenInLiving in new[] { true, false })
                {
                    foreach (int entrySlot in new[] { 0, 1, 2 })
                    {
                        foreach (long kitchenDepth in KitchenDepths(s, ctx.D, coarse))
                        {
                            foreach (bool dining in new[] { false, true })
                            {
                                LayoutDraft? d = Zoned(program, ctx, living, s, kitchenInLiving, kitchenDepth, entrySlot, dining);
                                if (d is not null)
                                {
                                    yield return d;
                                }
                            }

                            if (!kitchenInLiving)
                            {
                                break;
                            }
                        }
                    }
                }
            }
        }
    }

    private static IEnumerable<long> KitchenDepths(long s, long depth, bool coarse)
    {
        // Aligning the kitchen with the service row (or the hall strip) keeps the wall grid clean.
        yield return s;
        yield return s + HallDepth;
        if (!coarse)
        {
            foreach (long k in new long[] { 2400, 2800, 3200, 3600 })
            {
                if (k != s && k != s + HallDepth && k < depth - 3000)
                {
                    yield return k;
                }
            }
        }
    }

    private long PrivateMinWidth(UnitProgram program) =>
        (program.Bedrooms * _brief.Spec(RoomType.Bedroom).MinWidth) + (program.Studies * _brief.Spec(RoomType.Study).MinWidth) + (program.ExtraLivings * _brief.Spec(RoomType.Living).MinWidth);

    /// <summary>
    /// Studio: service row [bath | entry | kitchen] at the access side, living room at the facade. Narrow
    /// studios put the kitchen in a row between entry and living instead.
    /// </summary>
    private IEnumerable<LayoutDraft> Studio(UnitProgram program, UnitContext ctx, long s)
    {
        long w = ctx.W, d = ctx.D;
        if (d - s < MinFrontRow)
        {
            yield break;
        }

        List<RoomType> service = ServiceRooms(program, kitchenInRow: true);
        foreach (int entrySlot in new[] { 0, 1, 2 })
        {
            LayoutDraft draft = new("studio-row");
            if (!PlaceRow(draft, service, entrySlot, 0, w, 0, s, out string entry))
            {
                continue;
            }

            if (Balcony(draft, program, 0, w, d, out long livingTop) is false)
            {
                continue;
            }

            draft.Add("living", RoomType.Living, 0, s, w, livingTop);
            draft.EntryKey = entry;
            draft.Link(entry, UnitLayout.Access, DoorKind.Entrance);
            LinkServiceRow(draft, entry, "living");
            draft.Link(entry, "living", DoorKind.Door);
            foreach (LocalRoom k in draft.Rooms.Where(r => r.Type == RoomType.Kitchen).ToList())
            {
                draft.Link(k.Key, "living", DoorKind.Opening);
            }

            yield return draft;
        }

        // Kitchen row variant: [bath | entry] then a kitchen strip open to entry and living.
        foreach (long kd in new long[] { 2000, 2400 })
        {
            if (d - s - kd < MinFrontRow)
            {
                continue;
            }

            foreach (int entrySlot in new[] { 0, 1 })
            {
                LayoutDraft draft = new("studio-kitchen-row");
                if (!PlaceRow(draft, ServiceRooms(program, kitchenInRow: false), entrySlot, 0, w, 0, s, out string entry))
                {
                    continue;
                }

                if (Balcony(draft, program, 0, w, d, out long livingTop) is false)
                {
                    continue;
                }

                draft.Add("kitchen", RoomType.Kitchen, 0, s, w, s + kd);
                draft.Add("living", RoomType.Living, 0, s + kd, w, livingTop);
                draft.EntryKey = entry;
                draft.Link(entry, UnitLayout.Access, DoorKind.Entrance);
                LinkServiceRow(draft, entry, "kitchen");
                draft.Link(entry, "kitchen", DoorKind.Opening);
                draft.Link("kitchen", "living", DoorKind.Opening);
                yield return draft;
            }
        }
    }

    /// <summary>
    /// One-bedroom without a hall strip: the entry straddles the living/bedroom boundary so both open off it.
    /// Back row [kitchen | entry | bath (| storage)], front row [living | bedroom].
    /// </summary>
    private IEnumerable<LayoutDraft> Straddle(UnitProgram program, UnitContext ctx, long living, long s)
    {
        long w = ctx.W, d = ctx.D;
        long front = d - s;
        if (front < MinFrontRow || front > MaxFrontRow + 600)
        {
            yield break;
        }

        long overlap = _door + 200;
        long kitchen = living - overlap;
        long entryEnd = living + overlap;
        if (kitchen < _brief.Spec(RoomType.Kitchen).MinWidth)
        {
            yield break;
        }

        // Only the bathroom fits beside the entry: every other service room would need a hall.
        if (program.Bathrooms != 1 || program.Wcs + program.Utilities + program.Poojas + program.Stores > 0 || program.Kitchens != 1)
        {
            yield break;
        }

        LayoutDraft draft = new("one-bed-straddle") { Living = living };
        if (!FillRow(draft, new List<RoomType> { RoomType.Bathroom }, entryEnd, w, 0, s, optionalStorage: false))
        {
            yield break;
        }

        if (Balcony(draft, program, 0, living, d, out long livingTop) is false)
        {
            yield break;
        }

        draft.Add("kitchen", RoomType.Kitchen, 0, 0, kitchen, s);
        draft.Add("entry", RoomType.Hall, kitchen, 0, entryEnd, s);
        draft.Add("living", RoomType.Living, 0, s, living, livingTop);
        draft.Add("bed1", RoomType.Bedroom, living, s, w, d);
        draft.EntryKey = "entry";
        draft.Link("entry", UnitLayout.Access, DoorKind.Entrance);
        draft.Link("entry", "living", DoorKind.Door);
        draft.Link("entry", "bed1", DoorKind.Door);
        draft.Link("kitchen", "living", DoorKind.Opening);
        draft.Link("entry", "bathroom1", DoorKind.Door);

        yield return draft;
    }

    /// <summary>
    /// The general zoned layout. Living column [0, L]: kitchen (optional), dining, living, balcony from access
    /// to facade. Private block [L, W]: service row with the entry, a hall strip, and the bedrooms/studies at
    /// the facade.
    /// </summary>
    private LayoutDraft? Zoned(UnitProgram program, UnitContext ctx, long living, long s, bool kitchenInLiving, long kitchenDepth, int entrySlot, bool extraDining)
    {
        // A dining zone the program did not ask for is only offered where the living column is deep.
        if (extraDining && (program.Dining > 0 || ctx.D - (kitchenInLiving ? kitchenDepth : 0) < 7600))
        {
            return null;
        }

        long w = ctx.W, d = ctx.D;
        long hallTop = s + HallDepth;
        long front = d - hallTop;
        if (front < MinFrontRow)
        {
            return null;
        }

        LayoutDraft draft = new(kitchenInLiving ? "zoned-open-kitchen" : "zoned-closed-kitchen") { Living = living };

        // Private block: service row.
        List<RoomType> service = ServiceRooms(program, kitchenInRow: !kitchenInLiving);
        if (!PlaceRow(draft, service, entrySlot, living, w, 0, s, out string entry, program.OptionalStorage))
        {
            return null;
        }

        draft.Add("hall", RoomType.Hall, living, s, w, hallTop);

        // Private block: rooms at the facade.
        List<(RoomType Type, long Min, long Pref)> privates = new();
        for (int i = 0; i < program.Bedrooms; i++)
        {
            privates.Add((RoomType.Bedroom, MinWidthFor(RoomType.Bedroom, front), i == 0 ? 3600 : 3100));
        }

        for (int i = 0; i < program.Studies; i++)
        {
            privates.Add((RoomType.Study, MinWidthFor(RoomType.Study, front), 2800));
        }

        for (int i = 0; i < program.ExtraLivings; i++)
        {
            privates.Add((RoomType.Living, MinWidthFor(RoomType.Living, front), 4000));
        }

        long[]? widths = Distribute(w - living, privates.Select(p => (p.Min, p.Pref, long.MaxValue)).ToList());
        if (widths is null)
        {
            return null;
        }

        long u = living;
        int bed = 0, study = 0, extra = 0;
        for (int i = 0; i < privates.Count; i++)
        {
            string key = privates[i].Type switch
            {
                RoomType.Bedroom => "bed" + (++bed),
                RoomType.Study => "study" + (++study),
                _ => "living" + (++extra + 1),
            };
            draft.Add(key, privates[i].Type, u, hallTop, u + widths[i], d);
            draft.Link("hall", key, DoorKind.Door);
            u += widths[i];
        }

        // Living column.
        long cursor = 0;
        if (kitchenInLiving)
        {
            if (kitchenDepth >= d - MinFrontRow)
            {
                return null;
            }

            draft.Add("kitchen", RoomType.Kitchen, 0, 0, living, kitchenDepth);
            cursor = kitchenDepth;
        }

        if (Balcony(draft, program, 0, living, d, out long livingTop) is false)
        {
            return null;
        }

        string livingKey = "living";
        bool withDining = program.Dining > 0 || extraDining;
        if (withDining)
        {
            long dining = Math.Clamp(livingTop - cursor - 5000, 2600, 3400);
            if (livingTop - cursor - dining < MinFrontRow)
            {
                return null;
            }

            draft.Add("dining", RoomType.Dining, 0, cursor, living, cursor + dining);
            cursor += dining;
        }

        draft.Add(livingKey, RoomType.Living, 0, cursor, living, livingTop);

        // Links.
        draft.EntryKey = entry;
        draft.Link(entry, UnitLayout.Access, DoorKind.Entrance);
        draft.Link(entry, "hall", DoorKind.Opening);
        foreach (LocalRoom r in draft.Rooms.Where(r => r.V1 == s && r.U0 >= living && r.Key != entry).ToList())
        {
            draft.Link("hall", r.Key, DoorKind.Door);
        }

        // Hall to the living column: the room whose span covers the hall's end edge.
        LocalRoom? target = draft.Rooms
            .Where(r => r.U1 == living && r.V0 < hallTop && r.V1 > s)
            .OrderByDescending(r => Math.Min(r.V1, hallTop) - Math.Max(r.V0, s))
            .FirstOrDefault();
        if (target is null)
        {
            return null;
        }

        draft.Link("hall", target.Key, DoorKind.Door);
        if (withDining)
        {
            draft.Link("dining", livingKey, DoorKind.Opening);
            if (kitchenInLiving)
            {
                draft.Link("kitchen", "dining", DoorKind.Opening);
            }
        }
        else if (kitchenInLiving)
        {
            draft.Link("kitchen", livingKey, DoorKind.Opening);
        }

        return draft;
    }

    // ----------------------------------------------------------------------------------------------
    // Rows
    // ----------------------------------------------------------------------------------------------

    private List<RoomType> ServiceRooms(UnitProgram program, bool kitchenInRow)
    {
        List<RoomType> rooms = new();
        rooms.AddRange(Enumerable.Repeat(RoomType.Bathroom, program.Bathrooms));
        rooms.AddRange(Enumerable.Repeat(RoomType.Wc, program.Wcs));
        if (kitchenInRow)
        {
            rooms.Add(RoomType.Kitchen);
        }

        if (program.Kitchens > 1)
        {
            rooms.Add(RoomType.Kitchen);
        }

        rooms.AddRange(Enumerable.Repeat(RoomType.Utility, program.Utilities));
        rooms.AddRange(Enumerable.Repeat(RoomType.Pooja, program.Poojas));
        rooms.AddRange(Enumerable.Repeat(RoomType.Storage, program.Stores));
        return rooms;
    }

    /// <summary>Places a service row with the entry hall inserted at <paramref name="entrySlot"/>.</summary>
    private bool PlaceRow(LayoutDraft draft, List<RoomType> service, int entrySlot, long u0, long u1, long v0, long v1, out string entryKey, bool optionalStorage = false)
    {
        entryKey = "entry";
        int n = service.Count;
        int slot = entrySlot switch
        {
            0 => 0,
            1 => n >= 1 ? 1 : -1,
            _ => n >= 2 ? n : -1,
        };
        if (slot < 0)
        {
            return false;
        }

        List<RoomType> order = new(service);
        order.Insert(slot, RoomType.Hall);
        return FillRow(draft, order, u0, u1, v0, v1, optionalStorage);
    }

    /// <summary>Fills [u0, u1] x [v0, v1] with the given rooms side by side (hall = entry).</summary>
    private bool FillRow(LayoutDraft draft, List<RoomType> order, long u0, long u1, long v0, long v1, bool optionalStorage)
    {
        long depth = v1 - v0;
        List<(long Min, long Pref, long Max)> sizes = order.Select(t => RowSize(t, depth)).ToList();
        long total = u1 - u0;
        if (optionalStorage && sizes.Sum(x => x.Pref) + 1300 <= total)
        {
            order = order.Append(RoomType.Storage).ToList();
            sizes.Add(RowSize(RoomType.Storage, depth));
        }

        long[]? widths = Distribute(total, sizes);
        if (widths is null)
        {
            return false;
        }

        long u = u0;
        Dictionary<RoomType, int> counts = new();
        for (int i = 0; i < order.Count; i++)
        {
            RoomType t = order[i];
            counts[t] = counts.GetValueOrDefault(t) + 1;
            string key = t == RoomType.Hall ? "entry" : KeyOf(t, counts[t], draft);
            draft.Add(key, t, u, v0, u + widths[i], v1);
            u += widths[i];
        }

        return true;
    }

    private static string KeyOf(RoomType type, int n, LayoutDraft draft)
    {
        string key = type.Name() + n;
        while (draft.Has(key))
        {
            key += "b";
        }

        return key;
    }

    private (long Min, long Pref, long Max) RowSize(RoomType type, long depth)
    {
        RoomSpec spec = _brief.Spec(type);
        long min = Math.Max(spec.MinWidth, CeilDiv(spec.MinArea, depth));
        (long pref, long max) = type switch
        {
            RoomType.Hall => (1800L, 2400L),
            RoomType.Bathroom => (2400L, 3000L),
            RoomType.Wc => (1200L, 1600L),
            RoomType.Kitchen => (2800L, 4200L),
            RoomType.Storage => (1500L, 2600L),
            RoomType.Utility => (1800L, 2400L),
            RoomType.Pooja => (1600L, 2200L),
            _ => (2400L, 3200L),
        };
        pref = Math.Max(pref, min);
        return (min, pref, Math.Max(max, pref));
    }

    private long MinWidthFor(RoomType type, long depth)
    {
        RoomSpec spec = _brief.Spec(type);
        long byArea = CeilDiv(spec.MinArea, depth);
        // Keep proportions: a room may not be narrower than depth / max aspect.
        long byAspect = (long)Math.Ceiling(depth / spec.MaxAspect);
        return Math.Max(spec.MinWidth, Math.Max(byArea, byAspect));
    }

    private void LinkServiceRow(LayoutDraft draft, string entry, string fallback)
    {
        LocalRoom e = draft.Get(entry);
        foreach (LocalRoom r in draft.Rooms.Where(r => r.V0 == e.V0 && r.V1 == e.V1 && r.Key != entry && r.Type != RoomType.Kitchen).ToList())
        {
            // Adjacent to the entry: door from the entry; otherwise from the room in front.
            draft.Link(r.U1 == e.U0 || r.U0 == e.U1 ? entry : fallback, r.Key, DoorKind.Door);
        }
    }

    /// <summary>Adds a balcony strip at the facade of [u0, u1] when the program asks for one.</summary>
    private static bool? Balcony(LayoutDraft draft, UnitProgram program, long u0, long u1, long d, out long livingTop)
    {
        livingTop = d;
        if (program.Balconies == 0)
        {
            return null;
        }

        const long depth = 1600;
        livingTop = d - depth;
        draft.Add("balcony1", RoomType.Balcony, u0, livingTop, u1, d);
        draft.Link("living", "balcony1", DoorKind.Door);
        return true;
    }

    /// <summary>
    /// Splits <paramref name="total"/> into parts within their minimums: start from the preferred sizes,
    /// shrink toward the minimums or grow (the last part absorbs what the maximums cannot), snapped to 100 mm.
    /// </summary>
    internal static long[]? Distribute(long total, IReadOnlyList<(long Min, long Pref, long Max)> parts)
    {
        int n = parts.Count;
        if (n == 0)
        {
            return total == 0 ? Array.Empty<long>() : null;
        }

        if (parts.Sum(p => p.Min) > total)
        {
            return null;
        }

        double[] size = parts.Select(p => (double)p.Pref).ToArray();
        double diff = total - size.Sum();
        if (diff < 0)
        {
            double slack = parts.Sum(p => (double)(p.Pref - p.Min));
            for (int i = 0; i < n; i++)
            {
                size[i] -= slack <= 0 ? 0 : -diff * (parts[i].Pref - parts[i].Min) / slack;
            }
        }
        else if (diff > 0)
        {
            double room = parts.Sum(p => (double)Math.Max(0, p.Max - p.Pref));
            double grow = Math.Min(diff, room);
            for (int i = 0; i < n; i++)
            {
                size[i] += room <= 0 ? 0 : grow * Math.Max(0, parts[i].Max - parts[i].Pref) / room;
            }

            double left = diff - grow;
            if (left > 0)
            {
                // Beyond every maximum: spread evenly so no single room balloons.
                for (int i = 0; i < n; i++)
                {
                    size[i] += left / n;
                }
            }
        }

        long[] result = new long[n];
        long used = 0;
        for (int i = 0; i < n - 1; i++)
        {
            result[i] = Math.Max(parts[i].Min, (long)Math.Round(size[i] / 100.0) * 100);
            used += result[i];
        }

        result[n - 1] = total - used;
        if (result[n - 1] < parts[n - 1].Min)
        {
            // Take the shortfall from the earlier parts that have slack.
            long need = parts[n - 1].Min - result[n - 1];
            for (int i = n - 2; i >= 0 && need > 0; i--)
            {
                long give = Math.Min(need, result[i] - parts[i].Min);
                give -= give % 100;
                result[i] -= give;
                need -= give;
            }

            if (need > 0)
            {
                return null;
            }

            result[n - 1] = total - result.Take(n - 1).Sum();
        }

        return result;
    }

    // ----------------------------------------------------------------------------------------------
    // Evaluation
    // ----------------------------------------------------------------------------------------------

    /// <summary>Hard checks then a quality penalty (lower is better); null when a hard rule fails.</summary>
    private double? Evaluate(LayoutDraft draft, UnitProgram program, UnitContext ctx)
    {
        long w = ctx.W, d = ctx.D;
        if (draft.Rooms.Sum(r => r.Area) != w * d || draft.EntryKey.Length == 0)
        {
            return null;
        }

        foreach (LocalRoom r in draft.Rooms)
        {
            if (r.U0 < 0 || r.V0 < 0 || r.U1 > w || r.V1 > d || r.Width <= 0 || r.Depth <= 0)
            {
                return null;
            }

            RoomSpec spec = _brief.Spec(r.Type);
            if (Math.Min(r.Width, r.Depth) < spec.MinWidth || r.Area < spec.MinArea)
            {
                return null;
            }

            // Strip rooms are never acceptable, whatever else they score.
            double ratio = (double)Math.Max(r.Width, r.Depth) / Math.Min(r.Width, r.Depth);
            if (r.Type is not (RoomType.Hall or RoomType.Balcony) && ratio > spec.MaxAspect + 0.5)
            {
                return null;
            }

            if (r.Area > 2 * spec.PrefMaxArea)
            {
                return null;
            }
        }

        // Required counts.
        int Count(RoomType t) => draft.Rooms.Count(r => r.Type == t);
        if (Count(RoomType.Bedroom) != program.Bedrooms || Count(RoomType.Bathroom) < program.Bathrooms || Count(RoomType.Kitchen) < 1 || Count(RoomType.Living) < 1)
        {
            return null;
        }

        // Door and opening edges.
        foreach (LocalLink link in draft.Links)
        {
            long need = link.Kind == DoorKind.Opening ? 800 : _door + 100;
            long length = link.B == UnitLayout.Access
                ? (draft.Get(link.A).V0 == 0 ? draft.Get(link.A).Width : 0)
                : Shared(draft.Get(link.A), draft.Get(link.B));
            if (length < need)
            {
                return null;
            }
        }

        if (!Reachable(draft))
        {
            return null;
        }

        // Daylight.
        double penalty = 0;
        foreach (LocalRoom r in draft.Rooms)
        {
            RoomSpec spec = _brief.Spec(r.Type);
            long light = Daylight(r, ctx);
            bool viaBalcony = r.Type == RoomType.Living && draft.Rooms.Any(b => b.Type == RoomType.Balcony && Shared(b, r) >= 1200);
            if (spec.NeedsDaylight && light < 900 && !viaBalcony)
            {
                return null;
            }

            if (r.Type == RoomType.Kitchen && light >= 900)
            {
                penalty -= 0.15;
            }

            if (r.Type == RoomType.Living && light < 3000 && !viaBalcony)
            {
                penalty += (3000 - light) / 1000.0;
            }
        }

        // Room quality.
        long unitArea = w * d;
        foreach (LocalRoom r in draft.Rooms)
        {
            RoomSpec spec = _brief.Spec(r.Type);
            double area = r.Area;
            double aspect = (double)Math.Max(r.Width, r.Depth) / Math.Min(r.Width, r.Depth);
            double weight = spec.Habitable ? 1.0 : 0.6;
            if (spec.PrefMinArea > 0 && area < spec.PrefMinArea)
            {
                penalty += weight * 2.5 * (spec.PrefMinArea - area) / spec.PrefMinArea;
            }

            if (area > spec.PrefMaxArea)
            {
                penalty += weight * 2.0 * (area - spec.PrefMaxArea) / spec.PrefMaxArea;
            }

            if (r.Type != RoomType.Hall && r.Type != RoomType.Balcony)
            {
                if (aspect > spec.MaxAspect)
                {
                    penalty += 3.0 * (aspect - spec.MaxAspect);
                }

                penalty += weight * 0.15 * (aspect - 1.0);
            }
        }

        double hall = draft.Rooms.Where(r => r.Type == RoomType.Hall).Sum(r => (double)r.Area);
        double hallShare = hall / unitArea;
        if (hallShare > 0.10)
        {
            penalty += 8.0 * (hallShare - 0.10);
        }

        // Master bedroom of at least 12 m2.
        if (program.Bedrooms > 0 && draft.Rooms.Where(r => r.Type == RoomType.Bedroom).Max(r => r.Area) < 12_000_000)
        {
            penalty += 0.4;
        }

        // Wet rooms back to back (bath against kitchen or another bath) share a shaft.
        List<LocalRoom> wet = draft.Rooms.Where(r => _brief.Spec(r.Type).Wet).ToList();
        if (wet.Count > 1 && _brief.WetAdjacencyPreferred)
        {
            bool clustered = wet.All(a => wet.Any(b => b != a && Shared(a, b) > 0));
            penalty += clustered ? -0.2 : 0.2;
        }

        // Clean structure: count distinct internal wall lines.
        HashSet<long> vLines = new(draft.Rooms.SelectMany(r => new[] { r.V0, r.V1 }));
        HashSet<long> uLines = new(draft.Rooms.SelectMany(r => new[] { r.U0, r.U1 }));
        penalty += 0.04 * (vLines.Count + uLines.Count);

        if (program.OptionalStorage && Count(RoomType.Storage) == 0)
        {
            penalty += 0.25;
        }

        // Wet rooms and bedrooms should open off a hall, not off the living spaces.
        foreach (LocalLink l in draft.Links.Where(l => l.Kind == DoorKind.Door && l.B != UnitLayout.Access))
        {
            RoomType a = draft.Get(l.A).Type, b = draft.Get(l.B).Type;
            bool living = a is RoomType.Living or RoomType.Kitchen or RoomType.Dining || b is RoomType.Living or RoomType.Kitchen or RoomType.Dining;
            if (living && (a is RoomType.Bathroom or RoomType.Wc || b is RoomType.Bathroom or RoomType.Wc))
            {
                penalty += 0.8;
            }

            if (living && (a is RoomType.Bedroom || b is RoomType.Bedroom))
            {
                penalty += 1.0;
            }
        }

        if (ctx.Dwelling && draft.Template.StartsWith("zoned-closed", StringComparison.Ordinal))
        {
            penalty += 0.1;
        }

        return penalty;
    }

    private static bool Reachable(LayoutDraft draft)
    {
        HashSet<string> seen = new() { draft.EntryKey };
        Queue<string> queue = new(seen);
        while (queue.Count > 0)
        {
            string cur = queue.Dequeue();
            foreach (LocalLink l in draft.Links)
            {
                string? next = l.A == cur ? l.B : l.B == cur ? l.A : null;
                if (next is not null && next != UnitLayout.Access && seen.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return draft.Rooms.All(r => seen.Contains(r.Key));
    }

    internal static long Shared(LocalRoom a, LocalRoom b) => a.Rect.SharedEdge(b.Rect)?.Length ?? 0;

    private static long Daylight(LocalRoom r, UnitContext ctx)
    {
        long total = 0;
        if (r.V0 == 0)
        {
            total += Overlap(ctx.BackDaylight, r.U0, r.U1);
        }

        if (r.V1 == ctx.D)
        {
            total += Overlap(ctx.FrontDaylight, r.U0, r.U1);
        }

        if (r.U0 == 0)
        {
            total += Overlap(ctx.LeftDaylight, r.V0, r.V1);
        }

        if (r.U1 == ctx.W)
        {
            total += Overlap(ctx.RightDaylight, r.V0, r.V1);
        }

        return total;
    }

    private static long Overlap(IReadOnlyList<Interval> list, long lo, long hi) =>
        list.Sum(i => Math.Max(0, Math.Min(i.Hi, hi) - Math.Max(i.Lo, lo)));

    private static long CeilDiv(long a, long b) => b <= 0 ? 0 : (a + b - 1) / b;

    private sealed class LayoutDraft
    {
        private readonly Dictionary<string, LocalRoom> _byKey = new();

        public LayoutDraft(string template) => Template = template;

        public string Template { get; }

        public List<LocalRoom> Rooms { get; } = new();

        public List<LocalLink> Links { get; } = new();

        public string EntryKey { get; set; } = string.Empty;

        /// <summary>Living column width the draft was built with (0 for studios).</summary>
        public long Living { get; init; }

        public bool Has(string key) => _byKey.ContainsKey(key);

        public LocalRoom Get(string key) => _byKey[key];

        public void Add(string key, RoomType type, long u0, long v0, long u1, long v1)
        {
            LocalRoom room = new(key, type, u0, v0, u1, v1);
            Rooms.Add(room);
            _byKey[key] = room;
        }

        public void Link(string a, string b, DoorKind kind)
        {
            if (!Links.Any(l => (l.A == a && l.B == b) || (l.A == b && l.B == a)))
            {
                Links.Add(new LocalLink(a, b, kind));
            }
        }
    }
}
