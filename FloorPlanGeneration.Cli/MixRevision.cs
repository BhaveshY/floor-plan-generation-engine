using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Cli;

internal sealed partial class StudyRequest
{
    internal static Dictionary<string, int> Counts(List<string> edits)
    {
        Dictionary<string, int> changed = new();
        foreach (string text in edits)
        {
            (string type, string number) = Pair(text, "--mix two_bed=3");
            if (type is not ("studio" or "one_bed" or "two_bed" or "three_bed" or "four_bed") ||
                !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count > 512 || !changed.TryAdd(type, count))
                throw new PlanProblem("mix.count", "Set an absolute count once per apartment type, for example --mix two_bed=3.", type);
        }
        return changed;
    }

    internal static (double Min, double Max) AreaRange(string type) => type switch
    {
        "studio" => (28, 54),
        "one_bed" => (45, 80),
        "two_bed" => (64, 105),
        "three_bed" => (90, 132),
        "four_bed" => (110, 165),
        _ => throw new PlanProblem("mix.type", "Use studio, one_bed, two_bed, three_bed or four_bed.", type)
    };
}

internal sealed partial class StudioProject
{
    // Begin a new design from explicit programme counts. Retain the previous
    // drawing for comparison and protection checks before any files are written.
    internal (EngineOutput Output, BuildingModel Before) Replan(EngineOutput original, StudyRequest request)
    {
        if (request.Mix.Count == 0) return (original, null);
        LayoutVariant source = original.Variants.Find(v => v.Validation.Passed && (SelectedVariantId == null || v.VariantId == SelectedVariantId));
        if (source == null || Input.GenerationSettings.LayoutMode == "single_dwelling" || Input.GenerationSettings.Strictness != "strict" ||
            !Input.Program.TargetUnitTypes.Any(t => t.TargetCount > 0))
            throw new PlanProblem("mix.floor", "Choose a checked residential floor with exact apartment counts.");
        BuildingModel before = PlanExchange.Build(Input, source);
        if (Conflict(before) is string mismatch) throw Locked.Conflict(mismatch);
        Dictionary<string, int> changes = StudyRequest.Counts(request.Mix);
        foreach ((string type, int count) in changes)
        {
            UnitTypeTarget target = Input.Program.TargetUnitTypes.Find(t => t.Type == type);
            if (target == null)
            {
                (double min, double max) = StudyRequest.AreaRange(type);
                Input.Program.TargetUnitTypes.Add(target = new() { Type = type, MinArea = min, MaxArea = max });
            }
            target.TargetCount = count;
        }
        if (!Input.Program.TargetUnitTypes.Any(t => t.TargetCount > 0))
            throw new PlanProblem("mix.empty", "Specify at least one apartment.");
        SelectedVariantId = null;
        Fitted = null;
        Changes.Clear();
        EngineOutput result = new FloorPlanEngine().GenerateForDrawing(Input);
        if (!result.Variants.Any(v => v.Validation.Passed))
        {
            Diagnostic error = result.Diagnostics.Concat(result.Variants.SelectMany(v => v.Diagnostics))
                .FirstOrDefault(d => d.Code == "generation.unit_distribution");
            if (error != null)
            {
                string hint = Nearby(request, changes, before);
                throw new PlanProblem(error.Code, error.Message + hint, error.SourceId);
            }
        }
        return (result, before);
    }

    private string Nearby(StudyRequest request, Dictionary<string, int> changes, BuildingModel before)
    {
        if (Input.Program.TargetUnitTypes.Sum(t => (long)t.TargetCount) > 80 || request.Use.Count != 0) return "";
        UnitTypeTarget[] other = Input.Program.TargetUnitTypes.Where(t => !changes.ContainsKey(t.Type)).Take(5).ToArray();
        foreach (UnitTypeTarget from in other.Where(t => t.TargetCount > 0).OrderByDescending(t => t.MinArea))
        foreach (UnitTypeTarget to in other.Where(t => t.Type != from.Type).OrderByDescending(t => t.MinArea))
        {
            EngineInput copy = JsonSerializer.Deserialize<EngineInput>(JsonSerializer.SerializeToUtf8Bytes(Input, Json), Json);
            copy.Program.TargetUnitTypes.Find(t => t.Type == from.Type).TargetCount--;
            copy.Program.TargetUnitTypes.Find(t => t.Type == to.Type).TargetCount++;
            copy.GenerationSettings.VariantCount = 1;
            EngineOutput output = new FloorPlanEngine().GenerateForDrawing(copy);
            LayoutVariant v = output.Variants.FirstOrDefault(v => v.Validation.Passed);
            if (v == null) continue;
            try
            {
                StudioProject trial = Create(copy);
                trial.Office = Office;
                trial.Protected = Protected?.ToList();
                trial.Decide(output, v, request, new(), before);
                Measures m = trial.Study.Selected.Summary;
                string suggestion = $"--mix {from.Type}={from.TargetCount - 1} --mix {to.Type}={to.TargetCount + 1}";
                return $" A checked option keeps {m.Homes} homes and {m.UsableM2:0.##} m² usable. Add {suggestion} to request it.";
            }
            catch (PlanProblem) { }
            catch (ExchangeException) { }
        }
        return "";
    }
}
