using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using static FloorPlanGeneration.Cli.StudioProject;

namespace FloorPlanGeneration.Cli;

// A site names its floor types once. Levels are references, ordered from the
// ground up. Editing one occurrence detaches only that level from the type.
internal sealed class SiteBuilding
{
    public string Id { get; set; }
    [JsonRequired] public double X { get; set; }
    [JsonRequired] public double Y { get; set; }
    public double BaseElevation { get; set; }
    public double FloorHeight { get; set; } = 3.05;
    public int Rotation { get; set; }
    public double? AngleDegrees { get; set; }
    public List<double> Heights { get; set; }
    public string WingOf { get; set; }
    public List<string> Levels { get; set; }
    [JsonIgnore] public double Turn => AngleDegrees ?? Rotation;
    internal double Height(int i) => Heights?[i] ?? FloorHeight;
    internal double Elevation(int i) => BaseElevation + (Heights == null ? i * FloorHeight : Heights.Take(i).Sum());

    public Point2 World(Point2 p)
    {
        double angle = Turn * Math.PI / 180, c = Math.Cos(angle), s = Math.Sin(angle);
        return new Point2(X + c * p.X - s * p.Y, Y + s * p.X + c * p.Y);
    }
}

internal sealed record FloorDrawing(StudioProject Project, BuildingModel Model, int Units, double Area);

internal sealed partial class SitePlan
{
    public const string Version = "plan-studio-site-1.0";
    public string SchemaVersion { get; set; }
    public string Id { get; set; }
    public string Name { get; set; }
    public Dictionary<string, JsonElement> Plans { get; set; }
    public List<SiteBuilding> Buildings { get; set; }

    private static bool ValidId(string id) => id is { Length: > 0 and <= 64 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private void CheckSite()
    {
        if (!ValidId(Id) || string.IsNullOrWhiteSpace(Name) || Name.Length > 120 || Buildings is not { Count: >= 1 and <= 128 } ||
            Plans is not { Count: >= 1 and <= 128 } || Plans.Keys.Any(k => !ValidId(k)) ||
            Plans.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Plans.Count)
            throw new PlanProblem("site.invalid", "Provide a site ID, name, buildings and named floor types. Use short alphanumeric IDs, - or _.");
        HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SiteBuilding b in Buildings)
        {
            if (b == null || !ValidId(b.Id) || !ids.Add(b.Id) || b.Levels is not { Count: >= 1 and <= 256 } ||
                b.Levels.Any(t => t == null || !Plans.ContainsKey(t)))
                throw new PlanProblem("site.building", "Use unique building IDs and an ordered list of known floor types in levels.", b?.Id ?? "");
            if (b.Rotation is not (0 or 90 or 180 or 270) || b.FloorHeight < 2.7 || b.FloorHeight > 8 ||
                b.AngleDegrees != null && (b.Rotation != 0 || Math.Abs(b.AngleDegrees.Value) > 360) ||
                b.Heights != null && (b.Heights.Count != b.Levels.Count || b.Heights.Any(h => h is < 2.7 or > 8)) ||
                Math.Abs(b.X) > 1e6 || Math.Abs(b.Y) > 1e6 || Math.Abs(b.BaseElevation) > 10000)
                throw new PlanProblem("site.placement", "Check coordinates, rotation or angleDegrees and heights of 2.7–8 m.", b.Id);
        }
        foreach (SiteBuilding wing in Buildings.Where(b => b.WingOf != null))
            if (!Buildings.Any(b => b.Id == wing.WingOf && b.WingOf == null))
                throw new PlanProblem("site.wing", "Assign a split wing to a main building ID.", wing.Id);
        if (Buildings.Sum(b => b.Levels.Count) > 2000)
            throw new PlanProblem("site.size", "Split the site into groups of up to 2,000 storeys.");
    }

    private sealed record Occurrence(SiteBuilding Building, int Index, string Original)
    {
        public string Name => Building.Id + "/" + (Index + 1).ToString("00", CultureInfo.InvariantCulture);
        public string Key => Building.Levels[Index];
    }

    private List<Occurrence> Select(string level, bool revise)
    {
        if (level == null && !revise) return new();
        string[] parts = (level ?? "").Split('/');
        List<Occurrence> all = Buildings.SelectMany(b => b.Levels.Select((key, index) => new Occurrence(b, index, key))).ToList();
        List<Occurrence> selection = new();
        if (parts.Length == 2 && parts[0] == "type")
            selection = all.Where(o => o.Original == parts[1]).ToList();
        else if (parts.Length == 2 && Buildings.Find(b => b.Id == parts[0]) is SiteBuilding block)
        {
            string[] range = parts[1].Split('-');
            int Count(string part) => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : -1;
            int lo = parts[1] == "*" ? 1 : Count(range[0]), hi = parts[1] == "*" ? block.Levels.Count : Count(range[^1]);
            if (range.Length <= 2 && lo > 0 && hi >= lo && hi <= block.Levels.Count)
                selection = all.Where(o => o.Building == block && o.Index >= lo - 1 && o.Index < hi).ToList();
        }
        if (selection.Count == 0) throw new PlanProblem("site.level", "Specify --level B/03, B/03-07, B/* or type/typical.");
        if (!revise) return selection;
        foreach (IGrouping<string, Occurrence> group in selection.GroupBy(o => o.Original))
        {
            if (all.Count(o => o.Original == group.Key) == group.Count()) continue;
            string id = group.First().Building.Id;
            string stem = id[..Math.Min(48, id.Length)] + "-" + group.First().Name.Split('/')[1];
            if (group.Count() > 1) stem += "-" + group.Last().Name.Split('/')[1];
            string copy = stem;
            int i = 1;
            while (Plans.Keys.Contains(copy, StringComparer.OrdinalIgnoreCase)) copy = stem + "-" + (++i).ToString(CultureInfo.InvariantCulture);
            if (Plans.Count >= 128) throw new PlanProblem("site.size", "Split the site before adding another distinct floor type.");
            Plans.Add(copy, Plans[group.Key]);
            foreach (Occurrence at in group) at.Building.Levels[at.Index] = copy;
        }
        return selection;
    }

    private FloorDrawing Solve(string key, List<string> moves, bool requireAll, BuildingModel previous = null, StudyRequest request = null)
    {
        JsonElement element = Plans[key];
        if (element.ValueKind != JsonValueKind.Object)
            throw new PlanProblem("site.plan", "Provide a floor input or a checked Studio project.", key);
        StudioProject project = Open(element);
        moves ??= new();
        request ??= new();
        if (project.Blueprint != null)
        {
            FloorDrawing solved = project.SolvePolygon(request, moves, requireAll, previous);
            Plans[key] = JsonSerializer.SerializeToElement(project, Json);
            return solved;
        }
        EngineInput input = project.Input;
        if (request.Count.HasValue)
        {
            if (project.SelectedVariantId != null && request.Count < input.GenerationSettings.VariantCount)
                throw new PlanProblem("project.overrides", "Keep at least the original alternative count.", key);
            input.GenerationSettings.VariantCount = request.Count.Value;
        }
        EngineOutput output = new FloorPlanEngine().GenerateForDrawing(input);
        if (output.Variants.Count > 0) project.Restore(output);
        if (request.Mix.Count > 0) (output, previous) = project.Replan(output, request);
        LayoutVariant v = output.Variants.Find(v => v.Validation.Passed && (project.SelectedVariantId == null || project.SelectedVariantId == v.VariantId));
        if (v == null)
        {
            Diagnostic problem = output.Variants.SelectMany(v => v.Diagnostics).Concat(output.Diagnostics)
                .FirstOrDefault(d => d.Severity == "error" && d.Code != "validation.candidate_generated");
            throw new PlanProblem(problem?.Code ?? "site.plan", problem?.Message ?? "No valid floor fits.", key);
        }
        if (requireAll && output.Variants.Count(v => v.Validation.Passed) < input.GenerationSettings.VariantCount)
            throw new PlanProblem("site.partial", "Fewer valid alternatives than requested.", key);
        v = project.Decide(output, v, request, moves, previous);
        BuildingModel model = project.Study.Choice;
        Diagnostic warning = output.Diagnostics.Concat(v.Diagnostics).FirstOrDefault(d => d.Severity != "info");
        if (warning != null) throw new PlanProblem(warning.Code, warning.Message, key + "/" + warning.SourceId);
        if (input.GenerationSettings.Strictness != "strict" || model.LayoutMode != "multi_unit")
            throw new PlanProblem("site.constraints", "Use strict multi_unit floors with target counts and a fixed corridor.", key);
        if (!input.Program.TargetUnitTypes.Any(t => t.TargetCount > 0) || input.Access.CorridorCenterlines.Count != 1)
            throw new PlanProblem("site.constraints", "Set apartment target counts and one corridor centreline per floor.", key);
        double used = v.Units.Sum(u => u.Area) + v.Metrics.CorridorArea +
            input.FixedElements.Where(f => f.BlocksGeneration).Sum(f => new Polygon2(f.Id, f.Polygon.Points).Area());
        if (Math.Abs(v.Metrics.GrossArea - used) > Math.Max(0.01, v.Units.Count * 0.0001))
            throw new PlanProblem("site.coverage", "Reconcile the floor area with apartments, circulation and fixed elements.", key);
        Plans[key] = JsonSerializer.SerializeToElement(project, Json);
        return new FloorDrawing(project, model, v.Units.Count, v.Metrics.GrossArea);
    }

    private static void CheckStack(SiteBuilding b, IReadOnlyList<BuildingModel> floors)
    {
        static PlanSpace[] Cores(BuildingModel model) =>
            model.Zones.Where(z => z.Kind is "core" or "stair" or "lift" or "shaft").OrderBy(z => z.Id, StringComparer.Ordinal).ToArray();
        PlanSpace[] reference = Cores(floors[0]);
        if (floors.Count > 1 && !reference.Any(z => z.Kind is "core" or "stair"))
            throw new PlanProblem("site.core", "Reserve a connected core or stair for the full height of each multi-storey building.", b.Id);
        for (int i = 0; i < floors.Count; i++)
        {
            BuildingModel model = floors[i];
            string floor = b.Id + "/" + (i + 1).ToString("00", CultureInfo.InvariantCulture);
            PlanSpace[] cores = Cores(model);
            if (reference.Length != cores.Length || !reference.Zip(cores).All(pair => pair.First.Id == pair.Second.Id &&
                pair.First.Kind == pair.Second.Kind && SameRing(pair.First.Boundary, pair.Second.Boundary)))
                throw new PlanProblem("site.alignment", "Core IDs, types and boundaries must align vertically.", floor);
            HashSet<string> hall = model.Zones.Where(WalkNetwork.Common).Select(z => z.Id).ToHashSet();
            bool Connected(string id) => model.Openings.Any(o => o.Kind == "door" && o.ConnectsSpaces.Contains(id) && o.ConnectsSpaces.Any(hall.Contains));
            bool stairEntry = model.Openings.Any(o => o.Kind == "door" && o.ConnectsSpaces.Contains("outside") &&
                cores.Any(c => c.Kind is "core" or "stair" && o.ConnectsSpaces.Contains(c.Id) && Connected(c.Id)));
            if ((Connected("outside") || stairEntry) != (i == 0))
                throw new PlanProblem("site.entry", "Specify exterior corridor access on the ground floor only.", floor);
            SharedAccess(model, i == 0, floor);
            foreach (PlanSpace core in cores.Where(z => z.Kind != "shaft"))
                if (!Connected(core.Id))
                    throw new PlanProblem("site.core_access", "Place verticalCoreAccess on each shared core and corridor edge.", floor + "/" + core.Id);
        }
    }

    // A door to a lift alone does not connect a disconnected corridor to the
    // building. Flood only open common boundaries and actual connecting doors.
    private static void SharedAccess(BuildingModel model, bool ground, string floor)
    {
        List<PlanSpace> halls = model.Zones.Where(WalkNetwork.Common).ToList();
        HashSet<string> allowed = halls.Select(h => h.Id).Concat(model.Zones.Where(z => z.Kind is "core" or "stair")
            .Select(z => z.Id)).ToHashSet();
        if (ground) allowed.Add("outside");
        Dictionary<string, List<string>> paths = allowed.ToDictionary(id => id, _ => new List<string>());
        void Link(string a, string b)
        {
            if (!allowed.Contains(a) || !allowed.Contains(b)) return;
            paths[a].Add(b);
            paths[b].Add(a);
        }
        foreach (ModelOpening o in model.Openings.Where(o => o.Kind != "window" && o.ConnectsSpaces.Length == 2))
            Link(o.ConnectsSpaces[0], o.ConnectsSpaces[1]);
        for (int i = 0; i < halls.Count; i++)
        for (int j = 0; j < i; j++)
        {
            PlanSpace a = halls[i], b = halls[j];
            if (Geo.Sides(a.Boundary).Any(p => Geo.Sides(b.Boundary).Any(q => p.Shared(q)?.Length >= .65)))
                Link(a.Id, b.Id);
        }
        Queue<string> queue = new(ground ? new[] { "outside" } : model.Zones.Where(z => z.Kind is "core" or "stair").Select(z => z.Id));
        HashSet<string> reached = new();
        while (queue.TryDequeue(out string current))
        {
            if (!reached.Add(current)) continue;
            foreach (string other in paths[current]) queue.Enqueue(other);
        }
        PlanSpace missing = halls.Find(h => !reached.Contains(h.Id));
        if (missing != null)
            throw new PlanProblem("site.route", ground ? "Connect this hall to an exterior entrance." : "Connect this hall to a stair or core.",
                floor + "/" + missing.Id);
    }

    private static bool SameRing(List<Point2> a, List<Point2> b)
    {
        if (a.Count != b.Count) return false;
        int n = a.Count - 1;
        int j = b.FindIndex(p => p.EqualsWithin(a[0], 0.00001));
        return j >= 0 && new[] { -1, 1 }.Any(step =>
            Enumerable.Range(0, n).All(i => a[i].EqualsWithin(b[(j + n + step * i) % n], 0.00001)));
    }

    private BuildingModel ApplyFloor(string key, string path, bool requireAll)
    {
        using FileStream file = File.OpenRead(path);
        if (file.Length > MaxBytes) throw new PlanProblem("project.size", "Choose a saved floor under 4 MB.");
        StudioProject imported = JsonSerializer.Deserialize<StudioProject>(file, Json) ??
            throw new PlanProblem("project.invalid", "Choose a saved Studio floor project.");
        imported.CheckFormat();
        FloorDrawing current = Solve(key, null, requireAll);
        static JsonObject FixedStructure(PolygonBrief plan)
        {
            JsonObject fields = JsonSerializer.SerializeToNode(plan, Json).AsObject();
            foreach (string field in new[] { "mix", "bays", "openingLocations", "variants" }) fields.Remove(field);
            return fields;
        }
        string basis = current.Project.FloorBasis();
        bool derived = imported.FloorBasis() == basis || imported.Ancestors?.Contains(basis) == true;
        // Earlier browser saves have no history. Accept the first edit of an untouched legacy layout only.
        bool original = current.Project.Changes.Count == 0 && current.Project.Fitted is not { Count: > 0 } && imported.Ancestors == null;
        bool same = current.Project.Blueprint != null
            ? imported.Blueprint != null && derived && JsonNode.DeepEquals(FixedStructure(current.Project.Blueprint), FixedStructure(imported.Blueprint))
            : current.Project.SelectedVariantId == imported.SelectedVariantId && imported.Input != null && (original || derived) &&
                JsonNode.DeepEquals(JsonSerializer.SerializeToNode(current.Project.Input, Json), JsonSerializer.SerializeToNode(imported.Input, Json));
        if (!same) throw new PlanProblem("site.floor_mismatch", "Use a saved edit derived from this version of the floor.", key);
        if (current.Project.Protected != null)
        {
            imported.Protected ??= new();
            foreach (Locked item in current.Project.Protected)
            {
                imported.Protected.RemoveAll(selected => selected.Id == item.Id);
                imported.Protected.Add(item);
            }
        }
        if (current.Project.Office != null) imported.Office = current.Project.Office;
        // The normal solve below checks each edit's basis, restores it on
        // regenerated geometry, and validates it against the building stack.
        Plans[key] = JsonSerializer.SerializeToElement(imported, Json);
        return current.Model;
    }

    public string Save(string folder, string level, List<string> moves, string applyFloor, bool requireAll, StudyRequest request,
        Action<object> browser = null)
    {
        CheckSite();
        List<Occurrence> affected = Select(level, moves.Count > 0 || applyFloor != null || request.ChangesScope);
        string focus = affected.FirstOrDefault()?.Key;
        HashSet<string> changed = affected.Select(o => o.Key).ToHashSet();
        if (applyFloor != null && changed.Count != 1)
            throw new PlanProblem("site.floor_mismatch", "Apply an imported edit to instances of a single floor type.");
        BuildingModel previous = applyFloor == null ? null : ApplyFloor(focus, applyFloor, requireAll);
        Dictionary<string, FloorDrawing> drawings = Buildings.SelectMany(b => b.Levels).Distinct(StringComparer.Ordinal)
            .ToDictionary(key => key, key => changed.Contains(key) ? Solve(key, moves, requireAll, previous, request) : Solve(key, null, requireAll));
        List<BuildingStack> stacks = new List<BuildingStack>();
        List<(string Id, NetTopologySuite.Geometries.Polygon Region)> occupied = new();
        foreach (SiteBuilding b in Buildings)
        {
            List<BuildingModel> floors = b.Levels.Select(key => drawings[key].Model).ToList();
            CheckStack(b, floors);
            foreach (BuildingModel floor in floors.Distinct())
            {
                FloorSlab world = new(floor.Slab.Outer.Select(b.World).ToList(),
                    floor.Slab.Holes.Select(h => h.Select(b.World).ToList()).ToList(), floor.Slab.Depth);
                NetTopologySuite.Geometries.Polygon region = Geo.Slab(world);
                string clash = occupied.Find(p => p.Id != b.Id && p.Region.Intersects(region)).Id;
                if (clash != null) throw new PlanProblem("site.clash", "Separate building footprints.", clash + " and " + b.Id);
                occupied.Add((b.Id, region));
            }
            stacks.Add(new BuildingStack(b.Id, b.X, b.Y, b.BaseElevation, b.Rotation, b.FloorHeight, floors)
            {
                WingOf = b.WingOf, Heights = b.Heights, AngleDegrees = b.AngleDegrees
            });
        }
        List<FloorDrawing> all = Buildings.SelectMany(b => b.Levels).Select(key => drawings[key]).ToList();
        if (all.Sum(d => d.Model.Spaces.Count) > 100000)
            throw new PlanProblem("site.size", "Export groups of buildings with up to 100,000 rooms at a time.");
        Dictionary<(string, string), FloorLink> pairs = CheckCoordination(drawings);
        object checks = SiteChecks(all, drawings, pairs.Values);
        object[] scope = affected.Select(o => (object)new { level = o.Name, from = o.Original, to = o.Key }).ToArray();
        object[] changes = changed.Order(StringComparer.Ordinal).Select(key =>
        {
            StudioProject project = drawings[key].Project;
            return (object)new
            {
                floorType = key, levels = affected.Where(o => o.Key == key).Select(o => o.Name), project.SelectedVariantId,
                project.Study.Priority, project.Study.Feasible, project.Study.Options,
                diagnostics = project.SearchNotes.DistinctBy(d => (d.Code, d.SourceId)),
                kept = project.Protected?.Select(p => p.Id), project.Delta
            };
        }).ToArray();
        if (request.Preview)
            return JsonSerializer.Serialize(new { status = "preview", scope, changes, checks, units = all.Sum(d => d.Units), storeys = all.Count }, Json);
        return Publish(folder, (pending, destination) =>
        {
            File.WriteAllBytes(Path.Combine(pending, "design.plan.json"), JsonSerializer.SerializeToUtf8Bytes(this, Json));
            foreach ((string key, FloorDrawing drawing) in drawings)
                drawing.Project.WriteFiles(Path.Combine(pending, "plans", key), drawing.Model, false, browser != null);
            if (browser == null)
            {
                using StreamWriter stream = File.CreateText(Path.Combine(pending, "site.ifc"));
                PlanExchange.WriteSite(stream, Id, Name, stacks);
            }
            WriteCoordination(pending, drawings, pairs, checks);
            Review.Site(pending, this, drawings, affected.Select(o => o.Name).ToArray(), browser);
            return JsonSerializer.Serialize(new
            {
                status = "succeeded", directory = destination, review = "index.html", sketch = "site.svg", checksPassed = true,
                buildings = Buildings.Count(b => b.WingOf == null), storeys = all.Count, floorTypes = drawings.Count, coordination = "coordination.json",
                units = all.Sum(d => d.Units), rooms = all.Sum(d => d.Model.Spaces.Count), areaM2 = Math.Round(all.Sum(d => d.Area), 2),
                level, scope, changes, checks, floorType = focus,
                edited = drawings.Values.Any(d => d.Project.Delta != null || d.Project.Changes.Any(c => c.VariantId == d.Model.VariantId)),
                delta = focus == null ? null : drawings[focus].Project.Delta,
                schedule = Buildings.Select(b => new { b.Id, b.WingOf, b.Levels, b.FloorHeight, b.Heights, units = b.Levels.Sum(k => drawings[k].Units) })
            }, Json);
        });
    }
}
