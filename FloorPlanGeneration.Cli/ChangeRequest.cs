using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FloorPlanGeneration.Cli;

// A review is an instruction about one exact saved design. The agent handles
// prose. Only typed geometry operations reach the engine, never shell arguments.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ChangeRequest
{
    internal const string Version = "plan-studio-request-1.0";
    public string SchemaVersion { get; set; }
    public string Basis { get; set; }
    public string Level { get; set; }
    public string VariantId { get; set; }
    public string Priority { get; set; }
    public string Focus { get; set; }
    public string Comment { get; set; }
    public List<string> Keep { get; set; } = new();
    public List<string> Release { get; set; } = new();
    public List<string> Moves { get; set; } = new();

    internal void Apply(string source, StudyRequest study, List<string> moves, ref string level)
    {
        if (SchemaVersion != Version || Keep is not { Count: <= 2048 } || Release is not { Count: <= 2048 } ||
            Moves == null || Moves.Count + moves.Count > 32 || Comment?.Length > 1500 || Focus?.Length > 256 ||
            Keep.Concat(Release).Concat(Moves).Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 256) ||
            Keep.Intersect(Release).Any() || Level?.Length > 130 || VariantId?.Length > 100)
            throw new PlanProblem("request.invalid", "Choose a change request saved by Plan Studio.");
        if (Basis != Locked.Hash(source))
            throw new PlanProblem("request.stale", "Open the exact design.plan.json that produced this review and check the selection again.");
        if (level != null && level != Level || study.VariantId != null && VariantId != null && VariantId != study.VariantId ||
            study.Priority != null && Priority != null && study.Priority != Priority)
            throw new PlanProblem("request.conflict", "Keep the scope and option from the review or create another request.");
        level = Level;
        study.VariantId ??= VariantId;
        study.Priority ??= Priority;
        if (study.VariantId != null && study.Priority != null)
            throw new PlanProblem("request.conflict", "Choose a specific option or a ranking priority.");
        study.Keep.AddRange(Keep);
        study.Release.AddRange(Release);
        if (study.Keep.Intersect(study.Release).Any())
            throw new PlanProblem("request.conflict", "A selection cannot be released and kept in the same revision.");
        moves.InsertRange(0, Moves);
        if (!study.ChangesScope && moves.Count == 0)
            throw new PlanProblem("request.intent", "The agent must translate the note into design changes. Supply the operations with --request.", Focus);
    }
}
