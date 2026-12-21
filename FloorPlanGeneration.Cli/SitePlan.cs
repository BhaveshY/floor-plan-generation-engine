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
    public List<string> Levels { get; set; }

    public Point2 World(Point2 p) => Rotation switch
    {
        90 => new Point2(X - p.Y, Y + p.X),
        180 => new Point2(X - p.X, Y - p.Y),
        270 => new Point2(X + p.Y, Y - p.X),
        _ => new Point2(X + p.X, Y + p.Y)
    };
}

internal sealed record FloorDrawing(StudioProject Project, BuildingModel Model, int Units, double Area);

internal sealed class SitePlan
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
                Math.Abs(b.X) > 1e6 || Math.Abs(b.Y) > 1e6 || Math.Abs(b.BaseElevation) > 10000)
                throw new PlanProblem("site.placement", "Check coordinates, quarter turns and a floor-to-floor height of 2.7–8 m.", b.Id);
        }
        if (Buildings.Sum(b => b.Levels.Count) > 2000)
            throw new PlanProblem("site.size", "Split the site into groups of up to 2,000 storeys.");
    }

    private string Select(string level, bool revise)
    {
        if (level == null && !revise) return null;
        string[] parts = (level ?? "").Split('/');
        SiteBuilding b = Buildings.Find(b => b.Id == parts[0]);
        if (b == null || parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int n) ||
            n < 1 || n > b.Levels.Count)
            throw new PlanProblem("site.level", "Specify the building and floor to change, for example --level B/03.");
        string key = b.Levels[n - 1];
        if (!revise || Buildings.SelectMany(t => t.Levels).Count(t => t == key) == 1) return key;
        string stem = b.Id[..Math.Min(48, b.Id.Length)] + "-" + n.ToString("00", CultureInfo.InvariantCulture);
        string copy = stem;
        int i = 1;
        while (Plans.Keys.Contains(copy, StringComparer.OrdinalIgnoreCase)) copy = stem + "-" + (++i).ToString(CultureInfo.InvariantCulture);
        if (Plans.Count >= 128) throw new PlanProblem("site.size", "Split the site before adding another distinct floor type.");
        Plans.Add(copy, Plans[key]);
        b.Levels[n - 1] = copy;
        return copy;
    }

    private FloorDrawing Solve(string key, List<string> moves, bool requireAll, BuildingModel previous = null)
    {
        JsonElement element = Plans[key];
        if (element.ValueKind != JsonValueKind.Object)
            throw new PlanProblem("site.plan", "Provide a floor input or a checked Studio project.", key);
        StudioProject project;
        if (element.TryGetProperty("schemaVersion", out _))
        {
            project = element.Deserialize<StudioProject>(Json);
            project.CheckFormat();
        }
        else project = Create(element.Deserialize<EngineInput>(Json));
        EngineInput input = project.Input;
        EngineOutput output = new FloorPlanEngine().GenerateForDrawing(input);
        if (output.Variants.Count > 0) project.Restore(output);
        LayoutVariant v = output.Variants.Find(v => v.Validation.Passed && (project.SelectedVariantId == null || project.SelectedVariantId == v.VariantId));
        if (v == null)
        {
            Diagnostic problem = output.Variants.SelectMany(v => v.Diagnostics).Concat(output.Diagnostics)
                .FirstOrDefault(d => d.Severity == "error" && d.Code != "validation.candidate_generated");
            throw new PlanProblem(problem?.Code ?? "site.plan", problem?.Message ?? "No valid floor fits.", key);
        }
        if (requireAll && output.Variants.Count(v => v.Validation.Passed) < input.GenerationSettings.VariantCount)
            throw new PlanProblem("site.partial", "Fewer valid alternatives than requested.", key);
        if (moves?.Count > 0) project.Revise(v, moves);
        if (previous != null) project.CompareWith(previous, v);
        project.SelectedVariantId = v.VariantId;
        BuildingModel model = PlanExchange.Build(input, v);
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
            HashSet<string> hall = model.Zones.Where(z => z.Kind == "corridor").Select(z => z.Id).ToHashSet();
            bool Connected(string id) => model.Openings.Any(o => o.Kind == "door" && o.ConnectsSpaces.Contains(id) && o.ConnectsSpaces.Any(hall.Contains));
            if (Connected("outside") != (i == 0))
                throw new PlanProblem("site.entry", "Specify exterior corridor access on the ground floor only.", floor);
            foreach (PlanSpace core in cores.Where(z => z.Kind != "shaft"))
                if (!Connected(core.Id))
                    throw new PlanProblem("site.core_access", "Place verticalCoreAccess on each shared core and corridor edge.", floor + "/" + core.Id);
        }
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
        if (current.Project.SelectedVariantId != imported.SelectedVariantId ||
            !JsonNode.DeepEquals(JsonSerializer.SerializeToNode(current.Project.Input, Json), JsonSerializer.SerializeToNode(imported.Input, Json)))
            throw new PlanProblem("site.floor_mismatch", "Use a saved edit of this floor with the same input and alternative.", key);
        // The normal solve below checks each edit's basis, restores it on
        // regenerated geometry, and validates it against the building stack.
        Plans[key] = JsonSerializer.SerializeToElement(imported, Json);
        return current.Model;
    }

    public string Save(string folder, string level, List<string> moves, string applyFloor, bool requireAll)
    {
        CheckSite();
        string focus = Select(level, moves.Count > 0 || applyFloor != null);
        BuildingModel previous = applyFloor == null ? null : ApplyFloor(focus, applyFloor, requireAll);
        Dictionary<string, FloorDrawing> drawings = Buildings.SelectMany(b => b.Levels).Distinct(StringComparer.Ordinal)
            .ToDictionary(key => key, key => Solve(key, key == focus ? moves : null, requireAll, key == focus ? previous : null));
        List<BuildingStack> stacks = new List<BuildingStack>();
        List<Polygon2> occupied = new List<Polygon2>();
        foreach (SiteBuilding b in Buildings)
        {
            List<BuildingModel> floors = b.Levels.Select(key => drawings[key].Model).ToList();
            CheckStack(b, floors);
            foreach (BuildingModel floor in floors.Distinct())
            {
                Polygon2 region = new Polygon2(b.Id, floor.Slab.Outer.Select(b.World).ToList());
                Polygon2 clash = occupied.Find(p => p.SourceId != b.Id && GeometryPredicates.TouchesOrOverlaps(p, region, 0.00001));
                if (clash != null) throw new PlanProblem("site.clash", "Separate building footprints.", clash.SourceId + " and " + b.Id);
                occupied.Add(region);
            }
            stacks.Add(new BuildingStack(b.Id, b.X, b.Y, b.BaseElevation, b.Rotation, b.FloorHeight, floors));
        }
        List<FloorDrawing> all = Buildings.SelectMany(b => b.Levels).Select(key => drawings[key]).ToList();
        if (all.Sum(d => d.Model.Spaces.Count) > 100000)
            throw new PlanProblem("site.size", "Export groups of buildings with up to 100,000 rooms at a time.");
        return Publish(folder, (pending, destination) =>
        {
            File.WriteAllBytes(Path.Combine(pending, "design.plan.json"), JsonSerializer.SerializeToUtf8Bytes(this, Json));
            foreach ((string key, FloorDrawing drawing) in drawings)
                drawing.Project.WriteFiles(Path.Combine(pending, "plans", key), drawing.Model, false);
            using (StreamWriter stream = File.CreateText(Path.Combine(pending, "site.ifc")))
                PlanExchange.WriteSite(stream, Id, Name, stacks);
            Review.Site(pending, this, drawings, level);
            return JsonSerializer.Serialize(new
            {
                status = "succeeded", directory = destination, review = "index.html", sketch = "site.svg", checksPassed = true,
                buildings = Buildings.Count, storeys = all.Count, floorTypes = drawings.Count,
                units = all.Sum(d => d.Units), rooms = all.Sum(d => d.Model.Spaces.Count), areaM2 = Math.Round(all.Sum(d => d.Area), 2),
                level, floorType = focus, edited = drawings.Values.Any(d => d.Project.Changes.Any(c => c.VariantId == d.Model.VariantId)),
                delta = focus == null ? null : drawings[focus].Project.Delta,
                schedule = Buildings.Select(b => new { b.Id, b.Levels, b.FloorHeight, units = b.Levels.Sum(k => drawings[k].Units) })
            }, Json);
        });
    }
}
