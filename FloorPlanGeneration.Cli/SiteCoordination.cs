using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal sealed record ServiceLink(string Room, string Below, double Fraction, double? GapToShaftM);
internal sealed record FloorLink(string Lower, string Upper, bool? GridMatches, double? WetOverlap, List<ServiceLink> Rooms);

internal sealed partial class SitePlan
{
    public double? MinimumWetOverlap { get; set; }
    public bool RequireSharedGrid { get; set; }

    private static FloorLink Services(string lower, string upper, Dictionary<string, FloorDrawing> drawings)
    {
        FloorDrawing a = drawings[lower], b = drawings[upper];
        string first = a.Project.GridSignature, second = b.Project.GridSignature;
        bool? aligned = first == null && second == null ? null : first != null && first == second;
        static List<PlanSpace> Wet(BuildingModel m) => m.Spaces.Where(s => FloorMeasures.Wet(s.Kind)).ToList();
        Dictionary<string, Polygon> previous = Wet(a.Model).ToDictionary(s => s.Id, s => Geo.Poly(s.Boundary));
        Dictionary<string, RoomMeasure> rooms = b.Project.Study.Selected.Rooms.ToDictionary(r => r.Id);
        List<ServiceLink> links = new();
        double covered = 0, total = 0;
        foreach (PlanSpace room in Wet(b.Model))
        {
            Polygon current = Geo.Poly(room.Boundary);
            double best = 0, sum = 0;
            string match = null;
            foreach ((string id, Polygon shape) in previous)
            {
                if (!shape.EnvelopeInternal.Intersects(current.EnvelopeInternal)) continue;
                double area = Geo.Clip(current, shape).Area;
                sum += area;
                if (area > best) (best, match) = (area, id);
            }
            links.Add(new(room.Id, match, Math.Round(Math.Min(1, sum / current.Area), 5), rooms[room.Id].ShaftGapM));
            total += current.Area;
            covered += sum;
        }
        return new(lower, upper, aligned, total > 0 ? Math.Round(Math.Min(1, covered / total), 5) : null, links);
    }

    private Dictionary<(string, string), FloorLink> CheckCoordination(Dictionary<string, FloorDrawing> drawings)
    {
        if (MinimumWetOverlap is < 0 or > 1)
            throw new PlanProblem("site.wet", "Use a minimum wet-area overlap fraction between zero and one.");
        Dictionary<(string, string), FloorLink> pairs = new();
        foreach (SiteBuilding b in Buildings)
        for (int i = 0; i < b.Levels.Count; i++)
        {
            string location = b.Id + "/" + (i + 1).ToString("00", CultureInfo.InvariantCulture);
            string key = b.Levels[i], above = b.Levels[Math.Min(b.Levels.Count - 1, i + 1)];
            double clear = b.Height(i) - drawings[above].Model.Slab.Depth;
            if (drawings[key].Model.Openings.Any(o => o.Sill + o.Height >= clear - .01))
                throw new PlanProblem("site.height", "An opening would run into the slab above.", location);
            if (i == 0) continue;
            string below = b.Levels[i - 1];
            if (!pairs.TryGetValue((below, key), out FloorLink link))
                pairs[(below, key)] = link = Services(below, key, drawings);
            if (RequireSharedGrid && link.GridMatches != true)
                throw new PlanProblem("site.grid", "Use one explicit structural grid on adjacent levels.", location);
            if (MinimumWetOverlap != null && (link.WetOverlap == null || link.WetOverlap < MinimumWetOverlap))
                throw new PlanProblem("site.services",
                    $"Wet rooms overlap the wet area below by {link.WetOverlap:P1}. Target {MinimumWetOverlap:P1}.", location);
        }
        return pairs;
    }

    private static object SiteChecks(List<FloorDrawing> all, Dictionary<string, FloorDrawing> drawings, IEnumerable<FloorLink> links)
    {
        List<Measures> plans = all.Select(d => d.Project.Study.Selected.Summary).ToList();
        return new
        {
            mix = plans.SelectMany(p => p.Mix).GroupBy(k => k.Key).ToDictionary(g => g.Key, g => g.Sum(k => k.Value)),
            usableM2 = Math.Round(plans.Sum(p => p.UsableM2), 2),
            homesMeasured = plans.Sum(p => p.HomesMeasured), fitChecks = plans.Sum(p => p.FitChecks), fitMisses = plans.Sum(p => p.FitMisses),
            unlitRooms = plans.Sum(p => p.UnlitRooms), privacyConflicts = plans.Sum(p => p.PrivacyConflicts),
            lowestWetOverlap = links.Min(l => l.WetOverlap),
            reviewFloorTypes = drawings.Where(pair =>
            {
                Measures m = pair.Value.Project.Study.Selected.Summary;
                return m.FitMisses + m.PrivacyConflicts + m.UnlitRooms > 0;
            }).Select(pair => pair.Key).ToArray()
        };
    }

    private void WriteCoordination(string folder, Dictionary<string, FloorDrawing> drawings, Dictionary<(string, string), FloorLink> pairs,
        object checks)
    {
        static string Cardinal(double angle) => new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }[(int)Math.Floor((angle + 22.5) / 45) % 8];
        List<object> positions = new();
        HashSet<(string Key, double Angle)> used = new();
        List<object> levels = new();
        foreach (SiteBuilding b in Buildings)
        for (int i = 0; i < b.Levels.Count; i++)
        {
            string key = b.Levels[i];
            FloorDrawing d = drawings[key];
            FloorMeasures study = d.Project.Study.Selected;
            if (used.Add((key, b.Turn)))
            {
                IEnumerable<Glass> glass = study.Rooms.SelectMany(r => r.Glazing);
                positions.Add(new
                {
                    floorType = key, rotation = b.Turn,
                    glazingM2 = glass.GroupBy(g => Cardinal((g.BearingDegrees - b.Turn + 720) % 360))
                        .ToDictionary(g => g.Key, g => Math.Round(g.Sum(v => v.AreaM2), 3)),
                    windows = glass.Select(g => new { g.Opening, g.AreaM2, bearingDegrees = Math.Round((g.BearingDegrees - b.Turn + 720) % 360, 4) })
                });
            }
            levels.Add(new
            {
                address = b.Id + "/" + (i + 1).ToString("00", CultureInfo.InvariantCulture), building = b.WingOf ?? b.Id,
                floorType = key, below = i == 0 ? null : b.Levels[i - 1], b.X, b.Y, rotation = b.Turn,
                elevationM = Math.Round(b.Elevation(i), 5), floorToFloorM = b.Height(i),
                d.Units, study.Summary.Mix, study.Summary.UsableM2, study.Summary.GrossM2,
                hasDedicatedShaft = d.Model.Zones.Any(z => z.Kind == "shaft"), study.Summary.ShaftGapM,
                study.Summary.AccessM, study.Summary.LongestM, study.Summary.FitChecks, study.Summary.FitMisses,
                study.Summary.UnlitRooms, study.Summary.PrivacyConflicts
            });
        }
        string[] unverified =
        {
            "Regulated egress and accessibility", "Daylight and overshadowing simulation", "Structure and plumbing design",
            "Routes between split-level wings", "Native BIM application reload"
        };
        object report = new { checks, levels, orientations = positions, transitions = pairs.Values, unverified };
        File.WriteAllBytes(Path.Combine(folder, "coordination.json"), JsonSerializer.SerializeToUtf8Bytes(report, StudioProject.Json));
    }
}
