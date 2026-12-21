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

namespace FloorPlanGeneration.Cli;

internal sealed partial class StudyRequest
{
    internal List<string> Convert { get; } = new();
}

internal sealed partial class StudioProject
{
    public PolygonBrief Blueprint { get; set; }
    [JsonIgnore] public List<Diagnostic> SearchNotes { get; } = new();

    internal static StudioProject Open(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
            throw new PlanProblem("project.invalid", "Choose a Studio project or a floor brief.");
        if (!data.TryGetProperty("schemaVersion", out JsonElement version)) return Create(data.Deserialize<EngineInput>(Json));
        if (version.ValueKind == JsonValueKind.String && version.GetString() == PolygonBrief.Version)
        {
            PolygonBrief brief = data.Deserialize<PolygonBrief>(Json);
            return new StudioProject { Blueprint = brief, SchemaVersion = Version, Changes = new(), EditsVersion = EditVersion, Brief = "" };
        }
        StudioProject project = data.Deserialize<StudioProject>(Json);
        project.CheckFormat();
        return project;
    }

    private BuildingModel RestorePolygon()
    {
        if (SelectedVariantId == null) return null;
        if (!SelectedVariantId.StartsWith("variant-", StringComparison.Ordinal) ||
            !int.TryParse(SelectedVariantId[8..], NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1 || n > Blueprint.Variants)
            throw new PlanProblem("project.selection", "Check the saved polygon floor alternative.");
        Office?.Validate();
        BuildingModel model = new PolygonSolver(Blueprint, Office).Solve(n - 1);
        if (model.VariantId != SelectedVariantId) throw new PlanProblem("project.selection", "The alternative cannot be restored.");
        if (Conflict(model) is string mismatch) throw Locked.Conflict(mismatch);
        return model;
    }

    private void ChangeBays(BuildingModel source, StudyRequest request, List<string> moves)
    {
        Dictionary<string, string> replace = new(), recipes = new();
        foreach (string value in request.Convert)
        {
            (string id, string kind) = StudyRequest.Pair(value, "--convert unit-01=two_bed");
            _ = StudyRequest.AreaRange(kind);
            if (!replace.TryAdd(id, kind)) throw new PlanProblem("floor.convert", "Specify each home once.", id);
        }
        foreach (string value in request.Use)
        {
            (string id, string name) = StudyRequest.Pair(value, "--use unit-01=type-a");
            if (!recipes.TryAdd(id, name)) throw new PlanProblem("floor.use", "Specify each home once.", id);
        }
        if (request.Mix.Count > 0 && (replace.Count > 0 || recipes.Count > 0 || moves.Count > 0))
            throw new PlanProblem("floor.mix", "Apply the floor mix first, then revise individual units on the chosen layout.");
        List<PlanSpace> homes = source.Zones.Where(z => source.Spaces.Any(s => s.UnitId == z.Id)).ToList();
        string unknown = replace.Keys.Concat(recipes.Keys).Except(homes.Select(h => h.Id)).FirstOrDefault();
        if (unknown != null) throw new PlanProblem("floor.home", "Choose a home in the selected floor.", unknown);
        HashSet<string> kept = Protected?.Select(k => k.Id).ToHashSet() ?? new();
        Dictionary<string, string> owners = source.Spaces.ToDictionary(s => s.Id, s => s.UnitId);
        ILookup<string, ModelOpening> openings = source.Openings
            .ToLookup(o => o.ConnectsSpaces.Select(owners.GetValueOrDefault).FirstOrDefault(v => v != null));
        // Freeze physical openings before editing. A different access route
        // or a wider window may rank higher after a partition moves.
        BaySpec Freeze(PlanSpace bay)
        {
            List<PlanSpace> rooms = source.Spaces.Where(r => r.UnitId == bay.Id).ToList();
            HashSet<string> ids = rooms.Select(s => s.Id).ToHashSet();
            List<RoomLink> links = openings[bay.Id]
                .Select(o => new RoomLink(o.Id, o.Kind, o.ConnectsSpaces[0], o.ConnectsSpaces[1], o.Width, o.Location)).ToList();
            RoomLink entry = links.First(o => o.Kind == "door" && !ids.Contains(o.From));
            BaySpec assigned = Blueprint.Bays.Find(b => b.Id == bay.Id);
            List<FixedZone> frozen = rooms.Select(r => new FixedZone(r.Id, r.Kind, r.Boundary)).ToList();
            return new BaySpec(bay.Id, bay.Kind, bay.Boundary, entry.At, null, frozen, assigned?.Generated ?? true, links);
        }
        void ReplaceOpenings(string home)
        {
            // A saved nudge belongs to the old room arrangement. Retire only those in homes explicitly
            // replanned. All protected positions must still match in the final geometry.
            if (Blueprint.OpeningLocations == null) return;
            foreach (ModelOpening cut in openings[home])
            {
                if (kept.Contains(cut.Id) || kept.Contains(cut.HostWall) || cut.ConnectsSpaces.Any(kept.Contains)) continue;
                if (Blueprint.OpeningLocations.Remove(cut.Id))
                    SearchNotes.Add(Diagnostic.Warning("floor.replanned_opening", "Check the opening after replacing this apartment layout.", cut.Id));
            }
            if (Blueprint.OpeningLocations.Count == 0) Blueprint.OpeningLocations = null;
        }
        if (Blueprint.Mix.Count == 0) Blueprint.Mix = homes.GroupBy(h => h.Kind).ToDictionary(g => g.Key, g => g.Count());
        if (request.Mix.Count > 0)
        {
            foreach ((string kind, int count) in StudyRequest.Counts(request.Mix)) Blueprint.Mix[kind] = count;
            Blueprint.Bays.RemoveAll(b => b.Generated);
            foreach (PlanSpace bay in homes)
            {
                if (!kept.Contains(bay.Id) && !source.Spaces.Any(r => r.UnitId == bay.Id && kept.Contains(r.Id)) &&
                    !openings[bay.Id].Any(o => kept.Contains(o.Id) || kept.Contains(o.HostWall)))
                {
                    if (!Blueprint.Bays.Any(b => b.Id == bay.Id)) ReplaceOpenings(bay.Id);
                    continue;
                }
                Blueprint.Bays.RemoveAll(b => b.Id == bay.Id);
                Blueprint.Bays.Add(Freeze(bay));
            }
            return;
        }
        List<BaySpec> bays = homes.Select(Freeze).ToList();
        for (int i = 0; i < bays.Count; i++)
        {
            BaySpec bay = bays[i];
            bool convert = replace.TryGetValue(bay.Id, out string type) && bay.Type != type;
            if (convert || recipes.ContainsKey(bay.Id))
            {
                if (kept.Contains(bay.Id) && convert) throw Locked.Conflict(bay.Id);
                ReplaceOpenings(bay.Id);
            }
            if (convert)
            {
                Blueprint.Mix[bay.Type]--;
                Blueprint.Mix[type] = Blueprint.Mix.GetValueOrDefault(type) + 1;
                bay = bay with { Type = type, Rooms = null, Entry = null, Links = null };
            }
            if (recipes.TryGetValue(bay.Id, out string name)) bay = bay with { Template = name, Rooms = null, Entry = null, Links = null };
            else if (!convert && moves.Count == 0 && Blueprint.Bays.Find(b => b.Id == bay.Id) is { Template: not null } approved)
                bay = approved;
            bays[i] = bay;
        }
        Blueprint.Bays = bays;
        MovePolygon(source, moves);
    }

    internal FloorDrawing SolvePolygon(StudyRequest request, List<string> moves, bool requireAll, BuildingModel previous = null)
    {
        // A measured outline intentionally has no invented apartment counts.
        bool initialMix = SelectedVariantId == null && Blueprint.Mix?.Count == 0 && Blueprint.Bays?.Count == 0 && request.Mix.Count > 0;
        if (initialMix)
            foreach ((string kind, int count) in StudyRequest.Counts(request.Mix)) Blueprint.Mix[kind] = count;
        Blueprint.Validate();
        BuildingModel current = RestorePolygon();
        if (request.Count.HasValue)
        {
            if (current != null && request.Count < Blueprint.Variants) throw new PlanProblem("project.overrides", "Keep the original variant count.");
            Blueprint.Variants = request.Count.Value;
        }
        bool revise = !initialMix && request.Mix.Count != 0 || request.Convert.Count != 0 || request.Use.Count != 0 || moves.Count > 0;
        if (revise && current == null) current = new PolygonSolver(Blueprint, Office).Solve(0);
        Office = request.Office ?? Office;
        Office?.Validate();
        if (current != null) UpdateProtection(request, previous ?? current);
        if (revise) ChangeBays(current, request, moves);
        PolygonSolver solver = new(Blueprint, Office);
        List<BuildingModel> alternatives = new();
        PlanProblem error = null;
        for (int i = 0; i < Blueprint.Variants; i++)
        {
            try { alternatives.Add(solver.Solve(i)); }
            catch (PlanProblem problem)
            {
                PlanProblem reason = problem;
                if ((problem.Code is "floor.opening" or "move.access" or "move.window") && Protected?.Any(p => p.Id == problem.SourceId) == true)
                    reason = Locked.Conflict(problem.SourceId);
                else if (problem.Code == "move.window" && Protected?.Any(p => p.Id == "facade") == true)
                    reason = Locked.Conflict("facade");
                error ??= reason;
                SearchNotes.Add(Diagnostic.Warning(reason.Code, reason.Message, reason.SourceId));
            }
        }
        if (alternatives.Count == 0) throw error ?? new PlanProblem("floor.infeasible", "No compatible floor was found.");
        if (requireAll && alternatives.Count != Blueprint.Variants)
            throw new PlanProblem("site.partial", "Fewer valid alternatives than requested.", Blueprint.Id);
        string goal = request.Priority ?? (request.Office != null || current == null ? Office?.Priority : null);
        string selected = request.VariantId ?? (goal == null && !revise ? SelectedVariantId : null);
        DesignStudy Select() => new(alternatives, selected, goal, Office, Conflict, solver.Axes, -Blueprint.NorthDegrees);
        Study = Select();
        if (current == null && (request.Keep.Count > 0 || request.Release.Count > 0))
        {
            UpdateProtection(request, Study.Choice);
            selected = Study.Choice.VariantId;
            Study = Select();
        }
        Approve(request, Study.Choice);
        BuildingModel choice = Study.Choice;
        if (previous != null || current != null && (revise || current.VariantId != choice.VariantId)) CompareWith(previous ?? current, choice);
        SaveSelection(choice.VariantId);
        return new FloorDrawing(this, choice, Study.Selected.Summary.Homes, Study.Selected.Summary.GrossM2);
    }

    internal string SavePolygon(string folder, FloorDrawing result, Action<object> browser = null)
    {
        return Publish(folder, (pending, destination) =>
        {
            WriteFiles(pending, result.Model, true, browser != null);
            Review.Single(pending, this, result.Model, browser);
            return JsonSerializer.Serialize(new
            {
                status = "succeeded", directory = destination, review = "index.html", sketch = "plan.svg", assessment = "assessment.json",
                selectedVariantId = SelectedVariantId, edited = Delta != null, checksPassed = true, areaM2 = result.Area, units = result.Units, delta = Delta,
                rooms = result.Model.Spaces.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Count()), requested = Blueprint.Variants,
                Study.Priority, Study.Feasible, Study.Options, kept = Protected?.Select(p => p.Id),
                alternatives = Study.All.Where(p => p.Feasible).Select(p => p.Metrics), diagnostics = SearchNotes.DistinctBy(d => (d.Code, d.SourceId))
            }, Json);
        });
    }
}
