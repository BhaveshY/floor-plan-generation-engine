using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Cli;

// Protection is an explicit design intent, not an access control system.
// Fingerprint local geometry and host properties. A merged wall may change
// elsewhere along its length without disturbing the protected apartment.
internal sealed record Locked(string Id, string Signature)
{
    internal static PlanProblem Conflict(string id) =>
        new("protect.conflict", $"The change would alter '{id}'. Keep this design or explicitly release that selection.", id);

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string N(double n) => (Math.Round(n, 6) + 0.0).ToString("0.######", CultureInfo.InvariantCulture);
    private static string P(Point2 p) => N(p.X) + "," + N(p.Y);
    private static string Line(Axis2 e)
    {
        string a = P(e.A), b = P(e.B);
        return string.CompareOrdinal(a, b) < 0 ? a + "/" + b : b + "/" + a;
    }
    internal static string Boundary(List<Point2> ring) =>
        string.Join("|", Geo.Sides(ring).Select(Line).Order(StringComparer.Ordinal));
    internal static string Opening(ModelOpening o) =>
        string.Join("|", o.Kind, P(o.Location), N(o.Width), N(o.Height), N(o.Sill), o.Swing);
    internal static string Space(PlanSpace s) => string.Join("|", s.Id, s.UnitId, s.Kind, Boundary(s.Boundary));
    internal static string Wall(ModelWall w) =>
        string.Join("|", Line(w.Frame()), w.Kind, N(w.Thickness), N(w.Height), N(w.StartExtension), N(w.EndExtension), N(w.StartSkew), N(w.EndSkew));

    internal static string Resolve(BuildingModel model, string name)
    {
        if (model.Spaces.Any(s => s.Id == name)) return name;
        List<PlanSpace> labels = model.Spaces.Where(s => string.Equals(s.Label, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return labels.Count == 1 ? labels[0].Id : name;
    }

    internal static string Sign(BuildingModel model, string id, string grid)
    {
        List<string> parts = new();
        IEnumerable<PlanSpace> zones = model.Zones;
        if (id == "grid") return grid == null ? null : Hash(grid);
        if (id is "facade" or "outline")
        {
            parts.Add(Boundary(model.Slab.Outer));
            parts.AddRange(model.Slab.Holes.Select(Boundary));
            if (id == "facade")
            {
                List<Axis2> faces = Geo.Sides(model.Slab.Outer).Concat(model.Slab.Holes.SelectMany(Geo.Sides)).ToList();
                parts.AddRange(model.Openings.Where(o => faces.Any(f => f.Contains(o.Location))).Select(Opening));
                parts.AddRange(model.Walls.Where(w => faces.Any(f => f.Shared(w.Frame()).HasValue)).Select(Wall));
            }
        }
        else
        {
            List<PlanSpace> spaces = id switch
            {
                "cores" => zones.Where(z => WalkNetwork.Vertical(z) || z.Kind == "shaft").ToList(),
                "circulation" => zones.Where(WalkNetwork.Common).ToList(),
                _ => zones.Where(z => z.Id == id).Concat(model.Spaces.Where(s => s.Id == id || s.UnitId == id)).ToList()
            };
            HashSet<string> ids = spaces.Select(s => s.Id).ToHashSet();
            parts.AddRange(spaces.Select(Space));
            foreach (ModelWall wall in model.Walls)
            {
                if (wall.Id == id) parts.Add(Wall(wall));
                foreach (Axis2 edge in spaces.SelectMany(s => Geo.Sides(s.Boundary)))
                    if (edge.Shared(wall.Frame()) is Axis2 overlap)
                        parts.Add(Line(overlap) + "|" + N(wall.Thickness) + "|" + N(wall.Height));
            }
            foreach (ModelOpening o in model.Openings.Where(o => o.Id == id || o.HostWall == id || o.ConnectsSpaces.Any(ids.Contains)))
            {
                ModelWall host = model.Walls.First(w => w.Id == o.HostWall);
                parts.Add(Opening(o) + "|" + N(host.Frame().Angle) + "|" + N(host.Thickness));
            }
        }
        return parts.Count == 0 ? null : Hash(JsonSerializer.Serialize(parts.Order(StringComparer.Ordinal)));
    }
}

internal sealed partial class StudioProject
{
    public List<Locked> Protected { get; set; }
    public OfficeProfile Office { get; set; }
    [JsonIgnore] public DesignStudy Study { get; private set; }
    [JsonIgnore] internal string GridSignature => Blueprint?.Grid != null ? JsonSerializer.Serialize(Blueprint.Grid, Json) :
        Input?.Rules is { GridModule: > 0 } rules ?
        rules.GridModule.ToString("R", CultureInfo.InvariantCulture) : null;

    internal string Conflict(BuildingModel candidate)
    {
        if (Protected == null) return null;
        if (Protected.Count > 2048 || Protected.Any(l => string.IsNullOrWhiteSpace(l?.Id) || l.Signature?.Length != 64) ||
            Protected.Select(l => l.Id).Distinct().Count() != Protected.Count)
            throw new PlanProblem("protect.invalid", "Use the original saved selections.");
        return Protected.Find(l => Locked.Sign(candidate, l.Id, GridSignature) != l.Signature)?.Id;
    }

    internal void UpdateProtection(StudyRequest request, BuildingModel source)
    {
        if (Conflict(source) is string mismatch) throw Locked.Conflict(mismatch);
        foreach (string key in request.Release)
        {
            string id = Locked.Resolve(source, key);
            if (Protected?.RemoveAll(l => l.Id == id) is not > 0)
                throw new PlanProblem("protect.missing", "That selection is not protected.", key);
        }
        foreach (string key in request.Keep)
        {
            string id = Locked.Resolve(source, key);
            if (Protected?.Any(l => l.Id == id) == true) continue;
            string signature = Locked.Sign(source, id, GridSignature);
            if (signature == null) throw new PlanProblem("protect.object", "Choose a unique room, apartment, core, wall or opening in the plan.", key);
            (Protected ??= new()).Add(new Locked(id, signature));
        }
        if (Protected?.Count == 0) Protected = null;
    }

    internal LayoutVariant Decide(EngineOutput output, LayoutVariant current, StudyRequest request, List<string> moves,
        BuildingModel previous = null)
    {
        if (request.Convert.Count > 0) throw new PlanProblem("mix.convert", "Use --mix for this floor or --convert on a polygon floor.");
        bool saved = SelectedVariantId != null;
        Office = request.Office ?? Office;
        Office?.Validate();
        string priority = request.Priority ?? (request.Office != null || !saved ? Office?.Priority : null);
        string wanted = request.VariantId ?? (priority != null || !saved ? null : SelectedVariantId);
        List<LayoutVariant> plans = output.Variants.Where(v => v.Validation.Passed).ToList();
        List<BuildingModel> models = plans.Select(v => PlanExchange.Build(Input, v)).ToList();
        BuildingModel original = previous ?? models.Find(m => m.VariantId == SelectedVariantId) ?? models.Find(m => m.VariantId == current.VariantId);
        if (request.Use.Count > 0) wanted ??= original.VariantId;
        bool bindAfter = !saved && previous == null && moves.Count == 0 && request.Release.Count == 0;
        if (!bindAfter) UpdateProtection(request, original);
        if (Conflict(original) is string conflict) throw Locked.Conflict(conflict);
        Dictionary<string, List<FittedBay>> applied = Adapt(plans, models, original, request);
        DesignStudy Select() => new(models, wanted, priority, Office, Conflict);
        Study = Select();
        LayoutVariant choice = plans.First(v => v.VariantId == Study.Choice.VariantId);
        if (bindAfter && request.Keep.Count > 0)
        {
            UpdateProtection(request, Study.Choice);
            wanted = choice.VariantId;
            Study = Select();
        }
        Remember(choice.VariantId, applied);
        Approve(request, Study.Choice);
        if (moves.Count > 0)
        {
            Revise(choice, moves);
            models[plans.IndexOf(choice)] = PlanExchange.Build(Input, choice);
            wanted = choice.VariantId;
            Study = Select();
        }
        if (previous != null || request.Use.Count != 0 || saved && (original.VariantId != choice.VariantId || moves.Count != 0))
            CompareWith(original, Study.Choice);
        SaveSelection(choice.VariantId);
        return choice;
    }
}
