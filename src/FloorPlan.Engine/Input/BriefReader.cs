using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Input;

/// <summary>Shared JSON settings: camelCase, strict about unknown input properties.</summary>
public static class EngineJson
{
    public static readonly JsonSerializerOptions Read = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static readonly JsonSerializerOptions Write = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static readonly JsonSerializerOptions WriteIndented = new(Write) { WriteIndented = true };

    /// <summary>Parses an input document; returns null and a message when the JSON is malformed.</summary>
    public static EngineInput? ParseInput(string json, out string? error)
    {
        try
        {
            error = null;
            EngineInput? input = JsonSerializer.Deserialize<EngineInput>(json, Read);
            if (input is null)
            {
                error = "The input document is empty.";
            }

            return input;
        }
        catch (JsonException ex)
        {
            error = "Input JSON is invalid" + (ex.Path is { Length: > 0 } ? " at " + ex.Path : string.Empty) + ": " + FirstSentence(ex.Message);
            return null;
        }
    }

    private static string FirstSentence(string message)
    {
        int dot = message.IndexOf(". ", StringComparison.Ordinal);
        return dot > 0 ? message[..(dot + 1)] : message;
    }
}

/// <summary>Turns an <see cref="EngineInput"/> into a normalised <see cref="Brief"/> (or input errors).</summary>
public static class BriefReader
{
    private static readonly HashSet<string> AccessibleTypes = new(StringComparer.OrdinalIgnoreCase) { "core", "stair", "stairs", "staircase", "elevator", "lift", "vertical_access" };

    public static Brief? Read(EngineInput input, List<Diagnostic> diagnostics)
    {
        int errorsBefore = diagnostics.Count(d => d.Severity == Severity.Error);
        double scale = Scale(input.Project?.Units, diagnostics);
        long tolerance = Math.Max(1, (long)Math.Round((input.Project?.Tolerance ?? 0.01) * scale));

        long Mm(double value) => (long)Math.Round(value * scale, MidpointRounding.AwayFromZero);
        (long X, long Y) P(PointDto p) => (Mm(p.X), Mm(p.Y));

        // Floor plate.
        Region? plate = null;
        List<(long X, long Y)>? outer = Ring(input.Floorplate?.Outer, "floorplate.outer", tolerance, P, diagnostics);
        if (outer is not null)
        {
            plate = Region.FromRings(new[] { outer });
            foreach ((PolygonDto hole, int i) in (input.Floorplate?.Holes ?? new()).Select((h, i) => (h, i)))
            {
                List<(long X, long Y)>? ring = Ring(hole, $"floorplate.holes[{i}]", tolerance, P, diagnostics);
                if (ring is null)
                {
                    continue;
                }

                Region h = Region.FromRings(new[] { ring });
                if (!plate.Contains(h))
                {
                    diagnostics.Add(Diagnostic.Error("input.hole_outside", $"floorplate.holes[{i}] is not inside the outer outline."));
                    continue;
                }

                plate = plate.Subtract(h);
            }

            if (plate.Area < 9_000_000)
            {
                diagnostics.Add(Diagnostic.Error("input.plate_too_small", "The floor plate is smaller than 9 m²."));
            }
        }

        // Fixed elements.
        List<Core> cores = new();
        foreach ((FixedElementDto element, int i) in (input.FixedElements ?? new()).Select((e, i) => (e, i)))
        {
            string id = string.IsNullOrWhiteSpace(element.Id) ? $"fixed-{i + 1}" : element.Id!.Trim();
            if (element.BlocksGeneration == false)
            {
                diagnostics.Add(Diagnostic.Info("input.fixed_element_ignored", $"Fixed element '{id}' does not block generation and is ignored.", id));
                continue;
            }

            List<(long X, long Y)>? ring = Ring(element.Polygon, $"fixedElements[{i}].polygon", tolerance, P, diagnostics);
            if (ring is null || plate is null)
            {
                continue;
            }

            Region region = Region.FromRings(new[] { ring }).Intersect(plate);
            if (region.IsEmpty)
            {
                diagnostics.Add(Diagnostic.Warning("input.fixed_element_outside", $"Fixed element '{id}' lies outside the floor plate and is ignored.", id));
                continue;
            }

            if (cores.Any(c => c.Region.Intersect(region).Area > 0))
            {
                diagnostics.Add(Diagnostic.Error("input.fixed_elements_overlap", $"Fixed element '{id}' overlaps another fixed element.", id));
                continue;
            }

            if (cores.Any(c => c.Id == id))
            {
                id += "-" + (i + 1).ToString(CultureInfo.InvariantCulture);
            }

            string type = string.IsNullOrWhiteSpace(element.Type) ? "core" : element.Type!.Trim().ToLowerInvariant();
            cores.Add(new Core(id, type, region, AccessibleTypes.Contains(type), Array.Empty<(long, long)>()));
        }

        // Access points: snap onto core boundaries; they mark preferred core doors.
        foreach (PointDto p in input.Access?.VerticalCoreAccess ?? new())
        {
            (long X, long Y) pt = P(p);
            int best = -1;
            long bestDistance = long.MaxValue;
            for (int c = 0; c < cores.Count; c++)
            {
                long d = DistanceToBoundary(cores[c].Region, pt);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = c;
                }
            }

            if (best >= 0 && bestDistance <= 2000)
            {
                cores[best] = cores[best] with { AccessPoints = cores[best].AccessPoints.Append(pt).ToList() };
            }
            else
            {
                diagnostics.Add(Diagnostic.Warning("input.core_access_unmatched", $"Core access point ({p.X}, {p.Y}) is not on a core and is ignored."));
            }
        }

        // Entrances: snap to the plate boundary.
        List<(long X, long Y)> entries = new();
        if (plate is not null)
        {
            foreach (PointDto p in input.Access?.EntryPoints ?? new())
            {
                (long X, long Y)? snapped = SnapToBoundary(plate, P(p), 1500);
                if (snapped is { } s)
                {
                    entries.Add(s);
                }
                else
                {
                    diagnostics.Add(Diagnostic.Warning("input.entry_not_on_facade", $"Entry point ({p.X}, {p.Y}) is not on the floor plate outline and is ignored."));
                }
            }
        }

        if ((input.Access?.CorridorStartPoints?.Count ?? 0) + (input.Access?.CorridorEndPoints?.Count ?? 0) > 0)
        {
            diagnostics.Add(Diagnostic.Info("input.corridor_points_ignored", "access.corridorStartPoints/EndPoints are not used; draw corridorCenterlines to fix a corridor."));
        }

        // Facade daylight.
        List<Segment> blind = new();
        FacadeDto? facade = input.Facade;
        if (facade?.Segments is { Count: > 0 })
        {
            HashSet<string> nonDaylight = new(facade.NonDaylightEdges ?? new(), StringComparer.Ordinal);
            foreach (FacadeSegmentDto seg in facade.Segments)
            {
                bool isBlind = seg.DaylightCapable == false || (seg.Id is not null && nonDaylight.Contains(seg.Id));
                if (!isBlind || seg.Start is null || seg.End is null)
                {
                    continue;
                }

                (long X, long Y) a = P(seg.Start), b = P(seg.End);
                if (a.X == b.X)
                {
                    blind.Add(new Segment(Axis.Y, a.X, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y)));
                }
                else if (a.Y == b.Y)
                {
                    blind.Add(new Segment(Axis.X, a.Y, Math.Min(a.X, b.X), Math.Max(a.X, b.X)));
                }
                else
                {
                    diagnostics.Add(Diagnostic.Warning("input.facade_segment_diagonal", $"Facade segment '{seg.Id}' is not axis-aligned and is ignored."));
                }
            }
        }

        // Rules.
        RulesDto rules = input.Rules ?? new RulesDto();
        long corridor = Range(rules.MinCorridorWidth, 1.8, 0.9, 4.0, "rules.minCorridorWidth", diagnostics, scale);
        long door = Range(rules.DoorWidth, 0.9, 0.7, 1.5, "rules.doorWidth", diagnostics, scale);
        long grid = Range(rules.GridModule, 0.1, 0.05, 1.25, "rules.gridModule", diagnostics, scale);
        long minUnitArea = (long)Math.Round(Math.Max(0, rules.MinUnitArea ?? 0) * scale * scale);
        foreach ((bool? flag, string name) in new[] { (rules.CorridorSpine, "corridorSpine"), (rules.DriftToMargin, "driftToMargin"), (rules.UsePortfolioPriors, "usePortfolioPriors") })
        {
            if (flag is not null)
            {
                diagnostics.Add(Diagnostic.Info("input.option_ignored", $"rules.{name} is not used by engine v3 (the generator always plans corridors and margins itself)."));
            }
        }

        Dictionary<RoomType, RoomSpec> specs = Defaults.RoomSpecs();
        long habitableMin = (long)Math.Round(Math.Max(rules.MinRoomWidth ?? 0, rules.MinRoomDepth ?? 0) * scale);
        if (habitableMin > 0)
        {
            foreach (RoomType t in new[] { RoomType.Living, RoomType.Bedroom, RoomType.Study, RoomType.Dining })
            {
                specs[t] = specs[t] with { MinWidth = Math.Max(specs[t].MinWidth, habitableMin) };
            }
        }

        if (rules.ApplyFurnitureMinimums == false)
        {
            specs[RoomType.Bedroom] = specs[RoomType.Bedroom] with { MinWidth = Math.Min(specs[RoomType.Bedroom].MinWidth, 2400) };
        }

        specs[RoomType.Bedroom] = specs[RoomType.Bedroom] with { NeedsDaylight = rules.RequireDaylightForBedrooms ?? true };
        specs[RoomType.Living] = specs[RoomType.Living] with { NeedsDaylight = rules.RequireDaylightForLiving ?? true };
        foreach (RoomTypeRuleDto rule in input.Program?.RoomTypes ?? new())
        {
            if (!RoomTypes.TryParse(rule.Type, out RoomType t) || t.IsCirculation())
            {
                diagnostics.Add(Diagnostic.Warning("input.room_type_unknown", $"Room type '{rule.Type}' is not known and its rule is ignored."));
                continue;
            }

            RoomSpec s = specs[t];
            long width = (long)Math.Round(Math.Max(rule.MinWidth ?? 0, rule.MinDepth ?? 0) * scale);
            long area = (long)Math.Round((rule.MinArea ?? 0) * scale * scale);
            long maxArea = rule.MaxArea is double max ? (long)Math.Round(max * scale * scale) : s.PrefMaxArea;
            specs[t] = s with
            {
                MinWidth = width > 0 ? width : s.MinWidth,
                MinArea = area > 0 ? area : s.MinArea,
                PrefMinArea = Math.Max(s.PrefMinArea, area),
                PrefMaxArea = Math.Max(maxArea, Math.Max(s.PrefMinArea, area)),
                MaxAspect = rule.MaxAspect is double a && a >= 1 ? a : s.MaxAspect,
                NeedsDaylight = rule.RequiresDaylight ?? s.NeedsDaylight,
                Wet = rule.IsWet ?? s.Wet,
            };
        }

        // Generation settings.
        GenerationSettingsDto settings = input.GenerationSettings ?? new GenerationSettingsDto();
        LayoutMode mode = LayoutMode.MultiUnit;
        switch ((settings.LayoutMode ?? "multi_unit").Trim().ToLowerInvariant())
        {
            case "multi_unit":
            case "":
                break;
            case "single_dwelling":
                mode = LayoutMode.SingleDwelling;
                break;
            case "staedtebau_v2":
                diagnostics.Add(Diagnostic.Warning("input.mode_removed", "layoutMode 'staedtebau_v2' was removed in engine v3; the floor is generated as a multi-unit plan."));
                break;
            default:
                diagnostics.Add(Diagnostic.Error("input.layout_mode", $"Unknown layoutMode '{settings.LayoutMode}'. Use 'multi_unit' or 'single_dwelling'."));
                break;
        }

        if (input.Staedtebau is not null)
        {
            diagnostics.Add(Diagnostic.Info("input.option_ignored", "The 'staedtebau' block is not used by engine v3."));
        }

        Strictness strictness = (settings.Strictness ?? "balanced").ToLowerInvariant() switch
        {
            "relaxed" => Strictness.Relaxed,
            "strict" => Strictness.Strict,
            _ => Strictness.Balanced,
        };
        ScoringWeightsDto w = settings.ScoringWeights ?? new ScoringWeightsDto();
        double[] raw = { Math.Max(0, w.Efficiency ?? 0.25), Math.Max(0, w.NetGrossRatio ?? 0.15), Math.Max(0, w.UnitMixMatch ?? 0.2), Math.Max(0, w.UnitQuality ?? 0.3), Math.Max(0, w.Daylight ?? 0.1) };
        double sum = raw.Sum() <= 0 ? 1 : raw.Sum();
        ScoreWeights weights = new(raw[0] / sum, raw[1] / sum, raw[2] / sum, raw[3] / sum, raw[4] / sum);

        IReadOnlyList<UnitSpec> mix = UnitMix(input.Program?.TargetUnitTypes, scale, diagnostics);
        DwellingProgram? dwelling = Dwelling(input.Program?.Dwelling, input.Program?.TargetUnitTypes, mode);

        List<Rect> forced = new();
        foreach (LineDto line in input.Access?.CorridorCenterlines ?? new())
        {
            if (line.Start is null || line.End is null || plate is null)
            {
                continue;
            }

            (long X, long Y) a = P(line.Start), b = P(line.End);
            Rect? rect = a.Y == b.Y && a.X != b.X
                ? new Rect(Math.Min(a.X, b.X), a.Y - (corridor / 2), Math.Max(a.X, b.X), a.Y - (corridor / 2) + corridor)
                : a.X == b.X && a.Y != b.Y ? new Rect(a.X - (corridor / 2), Math.Min(a.Y, b.Y), a.X - (corridor / 2) + corridor, Math.Max(a.Y, b.Y)) : null;
            if (rect is not Rect r || !plate.Contains(r))
            {
                diagnostics.Add(Diagnostic.Warning("input.corridor_centerline_ignored", $"Corridor centreline '{line.Id}' is diagonal or leaves the floor plate and is ignored."));
                continue;
            }

            forced.Add(r);
        }

        if (diagnostics.Count(d => d.Severity == Severity.Error) > errorsBefore || plate is null)
        {
            return null;
        }

        Site site = new(plate, cores, entries, blind);
        return new Brief
        {
            ProjectId = string.IsNullOrWhiteSpace(input.Project?.Id) ? "project" : input.Project!.Id!.Trim(),
            ProjectName = string.IsNullOrWhiteSpace(input.Project?.Name) ? "Floor plan" : input.Project!.Name!.Trim(),
            Site = site,
            Mode = mode,
            UnitMix = mix,
            Rooms = specs,
            Dwelling = dwelling,
            CorridorWidth = corridor,
            DoorWidth = door,
            MinUnitArea = minUnitArea,
            Grid = grid,
            Seed = input.Project?.Seed ?? 1,
            VariantCount = Math.Clamp(settings.VariantCount ?? 4, 1, 20),
            Strictness = strictness,
            Weights = weights,
            WetAdjacencyPreferred = rules.WetRoomAdjacencyPreferred ?? true,
            ForcedCorridors = forced,
        };
    }

    private static double Scale(string? units, List<Diagnostic> diagnostics)
    {
        switch ((units ?? "m").Trim().ToLowerInvariant())
        {
            case "m":
            case "meter":
            case "meters":
            case "metre":
            case "metres":
            case "":
                return 1000;
            case "cm":
                return 10;
            case "mm":
                return 1;
            default:
                diagnostics.Add(Diagnostic.Error("input.units", $"Unsupported project.units '{units}'. Use 'm', 'cm' or 'mm'."));
                return 1000;
        }
    }

    private static long Range(double? value, double fallback, double min, double max, string name, List<Diagnostic> diagnostics, double scale)
    {
        // Limits are in metres whatever the project units are.
        double v = value is double x ? x * scale / 1000 : fallback;
        if (double.IsNaN(v) || v < min || v > max)
        {
            diagnostics.Add(Diagnostic.Warning("input.value_clamped", $"{name} = {v.ToString(CultureInfo.InvariantCulture)} m is outside [{min}, {max}] m and was clamped."));
            v = double.IsNaN(v) ? fallback : Math.Clamp(v, min, max);
        }

        return (long)Math.Round(v * 1000);
    }

    private static List<(long X, long Y)>? Ring(PolygonDto? polygon, string name, long tolerance, Func<PointDto, (long X, long Y)> toMm, List<Diagnostic> diagnostics)
    {
        if (polygon?.Points is not { Count: > 0 } points)
        {
            diagnostics.Add(Diagnostic.Error("input.polygon_missing", $"{name} has no points."));
            return null;
        }

        if (points.Any(p => double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y) || Math.Abs(p.X) > 1e6 || Math.Abs(p.Y) > 1e6))
        {
            diagnostics.Add(Diagnostic.Error("input.coordinate_invalid", $"{name} has a coordinate that is not a finite number within ±1000 km."));
            return null;
        }

        List<(long X, long Y)>? ring = Rings.Clean(points.Select(toMm).ToList(), tolerance, out string? error);
        if (ring is null)
        {
            diagnostics.Add(Diagnostic.Error("input.polygon_invalid", $"{name}: {error}."));
        }

        return ring;
    }

    private static IReadOnlyList<UnitSpec> UnitMix(List<UnitTypeTargetDto>? targets, double scale, List<Diagnostic> diagnostics)
    {
        if (targets is not { Count: > 0 })
        {
            return Defaults.UnitMix();
        }

        List<UnitSpec> mix = new();
        foreach (UnitTypeTargetDto t in targets)
        {
            string type = (t.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (Defaults.UnitType(type) is not { } d)
            {
                diagnostics.Add(Diagnostic.Warning("input.unit_type_unknown", $"Unit type '{t.Type}' is not known (use studio, one_bed, two_bed, three_bed, four_bed) and is ignored."));
                continue;
            }

            long min = t.MinArea is double a ? (long)Math.Round(a * scale * scale) : d.MinArea;
            long max = t.MaxArea is double b ? (long)Math.Round(b * scale * scale) : d.MaxArea;
            if (max < min)
            {
                diagnostics.Add(Diagnostic.Warning("input.unit_area_range", $"Unit type '{type}' has maxArea below minArea; the values were swapped."));
                (min, max) = (max, min);
            }

            double ratio = Math.Max(0, t.TargetRatio ?? (t.Weight ?? 1));
            mix.Add(new UnitSpec(type, d.Bedrooms, min, max, ratio, t.TargetCount is int c && c > 0 ? c : null));
        }

        if (mix.Count == 0)
        {
            return Defaults.UnitMix();
        }

        double total = mix.Sum(m => m.Ratio);
        return mix.Select(m => m with { Ratio = total > 0 ? m.Ratio / total : 1.0 / mix.Count }).ToList();
    }

    private static DwellingProgram? Dwelling(DwellingProgramDto? d, List<UnitTypeTargetDto>? targets, LayoutMode mode)
    {
        if (mode != LayoutMode.SingleDwelling)
        {
            return null;
        }

        int bedrooms = d?.Bedrooms ?? -1;
        if (bedrooms < 0)
        {
            string? type = targets?.FirstOrDefault()?.Type?.Trim().ToLowerInvariant();
            bedrooms = type is not null && Defaults.UnitType(type) is { } u ? u.Bedrooms : 1;
        }

        return new DwellingProgram(
            bedrooms,
            d?.Bathrooms ?? (bedrooms >= 3 ? 2 : 1),
            d?.Kitchens ?? 1,
            d?.Livings ?? 1,
            d?.Study ?? 0,
            d?.Dining ?? 0,
            d?.Store ?? 0,
            d?.Utility ?? 0,
            d?.Pooja ?? 0,
            d?.Balcony ?? 0);
    }

    private static long DistanceToBoundary(Region region, (long X, long Y) p) =>
        region.BoundaryEdges().Min(e => SegmentDistance(e, p));

    private static (long X, long Y)? SnapToBoundary(Region region, (long X, long Y) p, long maxDistance)
    {
        (long X, long Y)? best = null;
        long bestDistance = long.MaxValue;
        foreach (Segment e in region.BoundaryEdges())
        {
            long along = Math.Clamp(e.Axis == Axis.X ? p.X : p.Y, e.Lo, e.Hi);
            (long X, long Y) q = e.PointAt(along);
            long d = Math.Abs(q.X - p.X) + Math.Abs(q.Y - p.Y);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = q;
            }
        }

        return bestDistance <= maxDistance ? best : null;
    }

    private static long SegmentDistance(Segment e, (long X, long Y) p)
    {
        long along = Math.Clamp(e.Axis == Axis.X ? p.X : p.Y, e.Lo, e.Hi);
        (long X, long Y) q = e.PointAt(along);
        return Math.Abs(q.X - p.X) + Math.Abs(q.Y - p.Y);
    }
}
