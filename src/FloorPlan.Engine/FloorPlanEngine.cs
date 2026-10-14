using FloorPlan.Engine.Generation;
using FloorPlan.Engine.Input;
using FloorPlan.Engine.Model;
using FloorPlan.Engine.Output;
using FloorPlan.Engine.Validation;

namespace FloorPlan.Engine;

/// <summary>
/// Entry point: JSON brief in, ranked and independently validated floor plan variants out. Generation is
/// deterministic (same input, same output) and uses no clock or randomness beyond the brief's seed.
/// </summary>
public static class FloorPlanEngine
{
    public const string Version = "3.0.0";

    public static string EngineName => "eba-floor-plan-engine/" + Version;

    /// <summary>Generates variants from an input document.</summary>
    public static EngineOutput Generate(EngineInput input, int? seed = null, int? variants = null)
    {
        List<Diagnostic> diagnostics = new();
        Brief? brief = BriefReader.Read(input, diagnostics);
        if (brief is null)
        {
            return Failed(input, "invalid_input", diagnostics);
        }

        if (seed is int s)
        {
            brief = brief with { Seed = s };
        }

        if (variants is int v)
        {
            brief = brief with { VariantCount = Math.Clamp(v, 1, 20) };
        }

        return Generate(brief, diagnostics);
    }

    /// <summary>Generates variants from a JSON document; malformed JSON yields an invalid_input result.</summary>
    public static EngineOutput Generate(string json)
    {
        EngineInput? input = EngineJson.ParseInput(json, out string? error);
        return input is null
            ? Failed(null, "invalid_input", new List<Diagnostic> { Diagnostic.Error("input.json", error ?? "Invalid JSON.") })
            : Generate(input);
    }

    internal static EngineOutput Generate(Brief brief, List<Diagnostic> diagnostics)
    {
        UnitLayoutEngine layouts = new(brief);
        List<Candidate> candidates = brief.Mode == LayoutMode.SingleDwelling
            ? DwellingGenerator.Generate(brief, layouts, diagnostics)
            : FloorGenerator.Generate(brief, layouts, diagnostics);

        List<(Plan Plan, string Strategy, List<Diagnostic> Findings, PlanMetrics Metrics)> results = new();
        foreach (Candidate candidate in candidates)
        {
            Plan draft = candidate.Builder.Build("draft", Array.Empty<Window>());
            Plan plan = draft with { Windows = Openings.DeriveWindows(brief.Site, draft.Spaces, draft.Doors) };
            List<Diagnostic> findings = PlanValidator.Validate(plan, brief);
            results.Add((plan, candidate.Strategy, findings, PlanScorer.Score(plan, brief, findings)));
        }

        // Valid plans first, then by score; identifiers follow the final rank.
        List<VariantOut> variants = results
            .OrderBy(r => r.Findings.Any(f => f.Severity == Severity.Error) ? 1 : 0)
            .ThenByDescending(r => r.Metrics.Score)
            .Take(brief.VariantCount)
            .Select((r, i) =>
            {
                Plan plan = r.Plan with { Id = $"variant-{i + 1:00}" };
                return PlanWriter.Variant(plan, brief, i + 1, r.Strategy, r.Findings, r.Metrics);
            })
            .ToList();

        int valid = variants.Count(v => v.Status == "valid");
        string status = variants.Count == 0 ? "failed" : valid == variants.Count ? "succeeded" : valid > 0 ? "partial" : "failed";
        return new EngineOutput(
            PlanWriter.SchemaVersion,
            brief.ProjectId,
            brief.ProjectName,
            status,
            Metadata(brief),
            variants.Count,
            valid,
            variants.FirstOrDefault(v => v.Status == "valid")?.VariantId ?? variants.FirstOrDefault()?.VariantId,
            PlanWriter.Site(brief.Site),
            variants,
            diagnostics.Select(PlanWriter.Diagnostic).ToList());
    }

    private static MetadataOut Metadata(Brief brief) => new(
        PlanWriter.SchemaVersion,
        EngineName,
        brief.Mode == LayoutMode.SingleDwelling ? "single_dwelling" : "multi_unit",
        brief.Seed,
        brief.VariantCount,
        "m");

    private static EngineOutput Failed(EngineInput? input, string status, List<Diagnostic> diagnostics) => new(
        PlanWriter.SchemaVersion,
        input?.Project?.Id ?? "project",
        input?.Project?.Name ?? "Floor plan",
        status,
        new MetadataOut(PlanWriter.SchemaVersion, EngineName, input?.GenerationSettings?.LayoutMode ?? "multi_unit", input?.Project?.Seed ?? 1, input?.GenerationSettings?.VariantCount ?? 0, "m"),
        0,
        0,
        null,
        null,
        Array.Empty<VariantOut>(),
        diagnostics.Select(PlanWriter.Diagnostic).ToList());
}
