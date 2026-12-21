using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using static FloorPlanGeneration.Cli.StudioProject;

namespace FloorPlanGeneration.Cli;

internal sealed partial class StudyRequest
{
    internal List<string> Keep { get; } = new();
    internal List<string> Release { get; } = new();
    internal bool Preview { get; set; }
    internal string Priority { get; set; }
    internal string VariantId { get; set; }
    internal int? Count { get; set; }
    internal OfficeProfile Office { get; set; }
    internal bool ChangesScope => Priority != null || VariantId != null || Count != null || Office != null ||
        Keep.Count != 0 || Release.Count != 0 || Approve.Count > 0 || Use.Count > 0 || Mix.Count > 0 || Convert.Count > 0;
    internal bool Rank => Priority != null || Office?.Priority != null;

    internal static T Read<T>(string file) where T : class
    {
        using FileStream stream = File.OpenRead(file);
        if (stream.Length > MaxBytes) throw new PlanProblem("project.size", "Choose a design or profile under 4 MB.");
        return JsonSerializer.Deserialize<T>(stream, Json) ?? throw new PlanProblem("project.invalid", "Supply a JSON object.");
    }
}

internal sealed record LimitFailure(string Object, string Rule, double? Actual, double Limit, string Units);

internal sealed partial class OfficeProfile
{
    public const string Version = "plan-studio-office-1.0";
    public string SchemaVersion { get; set; } = Version;
    public string Name { get; set; }
    public string Priority { get; set; }
    public Dictionary<string, double> MinimumClearM { get; set; } = new();
    public Dictionary<string, double> MinimumUsableM2 { get; set; } = new();
    public double? MaximumWalkM { get; set; }
    public double? MaximumShaftGapM { get; set; }
    public double? MinimumGlazingRatio { get; set; }
    public bool RequireFurnitureFit { get; set; }
    public bool RequirePrivacy { get; set; }
    public DrawingStandard Drawing { get; set; }

    internal void Validate()
    {
        if (SchemaVersion != Version || Name is { Length: > 100 } ||
            MinimumClearM == null || MinimumUsableM2 == null || MinimumClearM.Values.Concat(MinimumUsableM2.Values).Any(v => v <= 0) ||
            MaximumWalkM is <= 0 || MaximumShaftGapM is < 0 || MinimumGlazingRatio is < 0 or > 1)
            throw new PlanProblem("office.profile", "Check the office profile version, dimensions in metres and glazing fraction.");
        if (Library != null)
        {
            if (Library.Count > 128 || Library.Values.Any(u => u == null)) throw new PlanProblem("library.size", "Choose up to 128 approved homes.");
            foreach ((string key, LibraryUnit unit) in Library) unit.Validate(key);
        }
        Drawing?.Validate();
        if (Priority != null) DesignStudy.CheckPriority(Priority);
    }

    internal IEnumerable<LimitFailure> Check(FloorMeasures result)
    {
        Measures m = result.Summary;
        if (MaximumWalkM is double walk && (m.LongestM == null || m.LongestM > walk))
            yield return new(result.Routes.MaxBy(r => r.DistanceM)?.Unit ?? m.VariantId, "maximumWalk", m.LongestM, walk, "m");
        if (RequirePrivacy)
            foreach (PrivacyIssue issue in result.Privacy) yield return new(issue.Room, "privacy", 1, 0, "conflicts");
        foreach (RoomMeasure room in result.Rooms)
        {
            if (MinimumClearM.TryGetValue(room.Use, out double limit) && room.ShortM < limit)
                yield return new(room.Id, "minimumClear", room.ShortM, limit, "m");
            if (MinimumUsableM2.TryGetValue(room.Use, out double area) && room.UsableM2 < area)
                yield return new(room.Id, "minimumUsable", room.UsableM2, area, "m²");
            if (MaximumShaftGapM is double gap && FloorMeasures.Wet(room.Use) && (room.ShaftGapM == null || room.ShaftGapM > gap))
                yield return new(room.Id, "maximumShaftGap", room.ShaftGapM, gap, "m");
            if (MinimumGlazingRatio is double ratio && room.Habitable && room.GlassRatio < ratio)
                yield return new(room.Id, "minimumGlazingRatio", room.GlassRatio, ratio, "fraction");
            if (RequireFurnitureFit && room.Fit?.Fits == false)
                yield return new(room.Id, room.Fit.Item, 0, 1, "fit");
        }
    }
}

internal sealed record TestedPlan(BuildingModel Model, FloorMeasures Evidence, List<LimitFailure> Misses, string Conflict)
{
    internal Measures Metrics => Evidence.Summary;
    internal bool Feasible => Misses.Count == 0 && Conflict == null;
}
internal sealed record OptionSummary(string VariantId, string Reason, Measures Metrics, double? ChangeInWalkM,
    double? ChangeInFamilyWalkM, double ChangeInUsableM2, int ChangeInFitMisses, int ChangeInPrivacyConflicts);

internal sealed class DesignStudy
{
    internal static readonly string[] Goals =
    {
        "balanced", "family-access", "access", "daylight", "usable-area", "furniture", "privacy", "services", "simplicity", "circulation"
    };
    public string Priority { get; }
    public FloorMeasures Selected { get; }
    public List<OptionSummary> Options { get; } = new();
    public int Tested => All.Count;
    public int Feasible => All.Count(p => p.Feasible);
    public IEnumerable<object> Candidates => All.Select(p => new { p.Metrics, p.Feasible, p.Conflict, violations = p.Misses.Take(32) });
    [JsonIgnore] internal List<TestedPlan> All { get; }
    [JsonIgnore] internal BuildingModel Choice { get; }
    [JsonIgnore] internal List<TestedPlan> Shortlist { get; } = new();

    internal static void CheckPriority(string goal)
    {
        if (!Goals.Contains(goal)) throw new PlanProblem("study.priority", "Choose " + string.Join(", ", Goals) + ".", "priority");
    }

    private static (double, double, double) Sort(Measures m, string goal)
    {
        const double none = double.PositiveInfinity;
        return goal switch
        {
            "family-access" => (m.FamilyAccessM ?? none, m.AccessM ?? none, m.LongestM ?? none),
            "access" => (m.AccessM ?? none, m.LongestM ?? none, m.FamilyAccessM ?? none),
            "daylight" => (m.UnlitRooms, -(m.LeastGlazing ?? -1), -m.UsableM2),
            "usable-area" => (-m.UsableM2, m.CirculationM2, m.PartitionM),
            "furniture" => (m.FitMisses, m.PrivacyConflicts, -m.UsableM2),
            "privacy" => (m.PrivacyConflicts, m.FitMisses, m.CirculationM2),
            "services" => (m.ShaftGapM ?? none, -m.SharedWetM, m.PartitionM),
            "simplicity" => (m.PartitionM, m.WallRuns, -m.SharedWetM),
            "circulation" => (m.CirculationM2, m.LongestM ?? none, m.AccessM ?? none),
            _ => (m.UnlitRooms, m.PrivacyConflicts, m.FitMisses)
        };
    }

    private static string Why(string goal) => goal switch
    {
        "family-access" => "Shortest mean walk for homes with three or more bedrooms",
        "access" => "Shortest mean walk for all homes",
        "daylight" => "Fewest unglazed habitable rooms, then strongest minimum glazing ratio",
        "usable-area" => "Most usable room area inside wall faces",
        "furniture" => "Fewest failed furniture tests",
        "privacy" => "Fewest private access conflicts",
        "services" => "Shortest mean shaft gap where available, then most shared wet walls",
        "simplicity" => "Least internal partition length",
        "circulation" => "Least common and internal hall area",
        "balanced" => "Fewest unglazed rooms, then privacy conflicts and furniture misses",
        "selected" => "Current selection",
        _ => "Another feasible layout"
    };

    internal DesignStudy(IEnumerable<BuildingModel> designs, string wanted, string goal, OfficeProfile profile,
        Func<BuildingModel, string> conflict, IReadOnlyList<Axis2> axes = null, double rotation = 0)
    {
        Priority = goal ?? "selected";
        if (goal != null) CheckPriority(goal);
        profile?.Validate();
        All = new();
        foreach (BuildingModel model in designs)
        {
            FloorMeasures measured = FloorMeasures.Evaluate(model, axes, rotation);
            BuildingModel drawing = model with { Style = profile?.Drawing, Measurements = measured.Rooms.ToDictionary(r => r.Id) };
            All.Add(new TestedPlan(drawing, measured, profile?.Check(measured).ToList() ?? new(), conflict(model)));
        }
        List<TestedPlan> valid = All.Where(p => p.Feasible).ToList();
        TestedPlan first = wanted == null ? null : All.Find(p => p.Model.VariantId == wanted);
        if (wanted != null && first == null) throw new PlanProblem("study.choice", "That alternative is unavailable.", wanted);
        PlanProblem Explain(PlanProblem problem, TestedPlan rejected)
        {
            List<Measures> alternatives = valid.OrderBy(p => Sort(p.Metrics, goal)).Take(3).Select(p => p.Metrics).ToList();
            return new PlanProblem(problem.Code, problem.Message, problem.SourceId)
            {
                Evidence = new
                {
                    requested = rejected.Metrics, rejected.Conflict, limits = rejected.Misses.Take(32), feasibleFloorOptions = alternatives
                }
            };
        }
        if (first?.Conflict != null || first == null && All.All(p => p.Conflict != null))
        {
            TestedPlan blocked = first ?? All[0];
            throw Explain(Locked.Conflict(blocked.Conflict), blocked);
        }
        if (first is { Feasible: false } || valid.Count == 0)
        {
            TestedPlan closest = first ?? All.Where(p => p.Conflict == null).OrderBy(p => p.Misses.Count).First();
            LimitFailure f = closest.Misses.First();
            string actual = f.Actual?.ToString("0.####", CultureInfo.InvariantCulture) ?? "unmeasured";
            string other = valid.Count == 0 ? "" : " Try " + valid.First().Model.VariantId + ".";
            throw Explain(new PlanProblem("study.requirement",
                $"{closest.Model.VariantId} misses {f.Rule} at {f.Object} ({actual}, limit {f.Limit} {f.Units})." + other, f.Object), closest);
        }
        IEnumerable<TestedPlan> Rank(string by) => valid.OrderBy(p => Sort(p.Metrics, by));
        if (first == null && goal is "family-access" or "access" && double.IsInfinity(Sort(Rank(goal).First().Metrics, goal).Item1))
            throw new PlanProblem("study.no_routes", "Provide a connected hall, core doors and homes matching the chosen priority.", goal);
        first ??= goal == null ? valid[0] : Rank(goal).First();
        Selected = first.Evidence;
        Choice = first.Model;
        Measures selected = Selected.Summary;
        static double? Diff(double? a, double? b) => a.HasValue && b.HasValue ? Math.Round(a.Value - b.Value, 4) : null;
        static bool Similar(Measures a, Measures b) =>
            Math.Abs(a.UsableM2 - b.UsableM2) < .1 && Math.Abs((a.AccessM ?? -1) - (b.AccessM ?? -1)) < .1 &&
            Math.Abs((a.FamilyAccessM ?? -1) - (b.FamilyAccessM ?? -1)) < .1 && Math.Abs(a.CirculationM2 - b.CirculationM2) < .1 &&
            a.FitMisses == b.FitMisses && a.PrivacyConflicts == b.PrivacyConflicts && a.UnlitRooms == b.UnlitRooms &&
            Math.Abs((a.LeastGlazing ?? 0) - (b.LeastGlazing ?? 0)) < .005 && Math.Abs(a.PartitionM - b.PartitionM) < .1 &&
            Math.Abs(a.SharedWetM - b.SharedWetM) < .1 && Math.Abs((a.ShaftGapM ?? -1) - (b.ShaftGapM ?? -1)) < .1;
        void Nominate(TestedPlan p, string reason)
        {
            Measures m = p.Metrics;
            if (Shortlist.Count == 3 || Shortlist.Any(other => Similar(other.Metrics, m))) return;
            Shortlist.Add(p);
            Options.Add(new(m.VariantId, Why(reason), m, Diff(m.AccessM, selected.AccessM), Diff(m.FamilyAccessM, selected.FamilyAccessM),
                Math.Round(m.UsableM2 - selected.UsableM2, 4), m.FitMisses - selected.FitMisses, m.PrivacyConflicts - selected.PrivacyConflicts));
        }
        Nominate(first, wanted == null ? Priority : "selected");
        foreach (string by in Goals.Skip(1))
        {
            TestedPlan best = Rank(by).First();
            if (by is "family-access" or "access" && double.IsInfinity(Sort(best.Metrics, by).Item1)) continue;
            if (Sort(best.Metrics, by).CompareTo(Sort(selected, by)) < 0) Nominate(best, by);
        }
        foreach (TestedPlan candidate in valid) Nominate(candidate, "");
    }
}
