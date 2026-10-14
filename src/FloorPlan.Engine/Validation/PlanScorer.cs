using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Validation;

/// <summary>Plan metrics and the weighted score (0..1), computed from the final geometry.</summary>
public sealed record PlanMetrics(
    long GrossArea,
    long NetArea,
    long CirculationArea,
    long CoreArea,
    long CommonStorageArea,
    int UnitCount,
    int RoomCount,
    IReadOnlyDictionary<string, int> UnitMix,
    double NetGross,
    double Efficiency,
    double MixMatch,
    double UnitQuality,
    double Daylight,
    double Score);

public static class PlanScorer
{
    public static PlanMetrics Score(Plan plan, Brief brief, IReadOnlyList<Diagnostic> findings)
    {
        long gross = plan.Site.Plate.Area;
        long core = plan.Site.Blocked.Area;
        long net = plan.Spaces.Where(s => s.UnitId is not null).Sum(s => s.Rect.Area);
        long circulation = plan.Spaces.Where(s => s.Type.IsCirculation()).Sum(s => s.Rect.Area);
        long storage = plan.Spaces.Where(s => s.UnitId is null && !s.Type.IsCirculation()).Sum(s => s.Rect.Area);
        Dictionary<string, int> mix = plan.Units.GroupBy(u => u.Type).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());

        double netGross = gross > 0 ? (double)net / gross : 0;
        double efficiency = gross - core > 0 ? (double)net / (gross - core) : 0;
        double mixMatch = MixMatch(plan, brief);
        double quality = plan.Units.Count == 0 ? 0 : plan.Units.Average(u => UnitQuality(plan, brief, u));

        List<Space> needLight = plan.Spaces.Where(s => s.UnitId is not null && brief.Spec(s.Type).Habitable).ToList();
        HashSet<string> lit = plan.Windows.Select(w => w.SpaceId).ToHashSet();
        double daylight = needLight.Count == 0 ? 1 : needLight.Count(s => lit.Contains(s.Id)) / (double)needLight.Count;

        ScoreWeights w = brief.Weights;
        // Efficiency is judged against a realistic ceiling (a corridor building rarely exceeds ~85 %).
        double eff = Math.Min(1, efficiency / 0.85);
        double ng = Math.Min(1, netGross / 0.8);
        double score = (w.Efficiency * eff) + (w.NetGross * ng) + (w.UnitMix * mixMatch) + (w.UnitQuality * quality) + (w.Daylight * daylight);
        int errors = findings.Count(f => f.Severity == Severity.Error);
        int warnings = findings.Count(f => f.Severity == Severity.Warning);
        score *= errors > 0 ? 0.5 : 1.0;
        score -= Math.Min(0.1, warnings * 0.005);
        return new PlanMetrics(gross, net, circulation, core, storage, plan.Units.Count, plan.Spaces.Count(s => s.UnitId is not null), mix, netGross, efficiency, mixMatch, quality, daylight, Math.Round(Math.Max(0, score), 4));
    }

    private static double MixMatch(Plan plan, Brief brief)
    {
        if (brief.Mode == LayoutMode.SingleDwelling || plan.Units.Count == 0)
        {
            return 1;
        }

        double total = plan.Units.Count;
        double diff = brief.UnitMix.Sum(spec => Math.Abs((plan.Units.Count(u => u.Type == spec.Type) / total) - spec.Ratio));
        diff += plan.Units.Count(u => brief.UnitMix.All(s => s.Type != u.Type)) / total;
        return Math.Max(0, 1 - (diff / 2));
    }

    /// <summary>Quality of one unit in 0..1 from its rooms' areas and proportions.</summary>
    public static double UnitQuality(Plan plan, Brief brief, Unit unit)
    {
        List<Space> rooms = plan.RoomsOf(unit).ToList();
        if (rooms.Count == 0)
        {
            return 0;
        }

        double penalty = 0;
        long area = rooms.Sum(r => r.Rect.Area);
        foreach (Space r in rooms)
        {
            RoomSpec spec = brief.Spec(r.Type);
            double a = r.Rect.Area;
            if (spec.PrefMinArea > 0 && a < spec.PrefMinArea)
            {
                penalty += (spec.PrefMinArea - a) / spec.PrefMinArea;
            }

            if (a > spec.PrefMaxArea)
            {
                penalty += (a - spec.PrefMaxArea) / spec.PrefMaxArea;
            }

            if (r.Type is not (RoomType.Hall or RoomType.Balcony) && r.Rect.Aspect > spec.MaxAspect)
            {
                penalty += 1.5 * (r.Rect.Aspect - spec.MaxAspect);
            }
        }

        double hallShare = rooms.Where(r => r.Type == RoomType.Hall).Sum(r => (double)r.Rect.Area) / area;
        penalty += Math.Max(0, hallShare - 0.12) * 5;
        return Math.Exp(-penalty / 2.5);
    }
}
