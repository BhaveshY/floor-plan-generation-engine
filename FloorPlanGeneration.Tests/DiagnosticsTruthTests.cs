using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FloorPlanGeneration;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using Xunit;

namespace FloorPlanGeneration.Tests
{
    // WS-1 (truth & trust): the engine reports what it actually did to the input.
    // Severity matches impact — auto-closing a ring is routine bookkeeping (info),
    // discarding a user's corridor instruction is not (warning) — and every silent
    // EnsureDefaults rewrite of user-provided values surfaces as a diagnostic.
    public sealed class DiagnosticsTruthTests
    {
        [Fact]
        public void ImplicitlyClosedRing_ReportsInfoNotWarning()
        {
            EngineInput input = LoadRectangularSample();
            List<Point2> points = input.Floorplate.Outer.Points;
            if (points.Count > 3 && points[0].X == points[points.Count - 1].X && points[0].Y == points[points.Count - 1].Y)
            {
                points.RemoveAt(points.Count - 1);
            }

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Diagnostic closed = output.Diagnostics.FirstOrDefault(d => d.Code == "geometry.implicit_close");
            Assert.NotNull(closed);
            Assert.Equal("info", closed.Severity);
        }

        [Fact]
        public void UnusableCorridorCenterline_WarnsOnceAtOutputLevel()
        {
            EngineInput input = LoadRectangularSample();
            input.GenerationSettings.VariantCount = 3;
            input.Access.CorridorCenterlines = new List<LineInput>
            {
                new LineInput
                {
                    Id = "user-corridor",
                    Start = new Point2(2.0, 100.0),
                    End = new Point2(40.0, 100.0)
                }
            };

            EngineOutput output = new FloorPlanEngine().Generate(input);

            List<Diagnostic> rejected = output.Diagnostics.Where(d => d.Code == "generation.corridor_centerline_rejected").ToList();
            Diagnostic warning = Assert.Single(rejected);
            Assert.Equal("warning", warning.Severity);
            Assert.Equal("user-corridor", warning.SourceId);
            // The engine still derives its own corridor, so the run itself succeeds.
            Assert.Equal("succeeded", output.Status);
            Assert.All(output.Variants, v => Assert.DoesNotContain(v.Diagnostics, d => d.Code == "generation.corridor_missing"));
        }

        [Fact]
        public void DiagonalCorridorCenterline_ReportsFlatteningOnce()
        {
            EngineInput input = LoadRectangularSample();
            input.GenerationSettings.VariantCount = 3;
            input.Access.CorridorCenterlines = new List<LineInput>
            {
                new LineInput
                {
                    Id = "sloped-corridor",
                    Start = new Point2(2.0, 3.0),
                    End = new Point2(40.0, 4.0)
                }
            };

            EngineOutput output = new FloorPlanEngine().Generate(input);

            List<Diagnostic> flattened = output.Diagnostics.Where(d => d.Code == "generation.corridor_centerline_flattened").ToList();
            Diagnostic info = Assert.Single(flattened);
            Assert.Equal("info", info.Severity);
            Assert.Equal("sloped-corridor", info.SourceId);
            Assert.All(output.Variants, v => Assert.NotEmpty(v.Corridors));
        }

        [Fact]
        public void AxisAlignedCorridorCenterline_ReportsNoCenterlineDiagnostics()
        {
            EngineInput input = LoadRectangularSample();
            input.GenerationSettings.VariantCount = 2;
            input.Access.CorridorCenterlines = new List<LineInput>
            {
                new LineInput
                {
                    Id = "straight-corridor",
                    Start = new Point2(2.0, 3.5),
                    End = new Point2(40.0, 3.5)
                }
            };

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.DoesNotContain(output.Diagnostics, d => d.Code == "generation.corridor_centerline_rejected");
            Assert.DoesNotContain(output.Diagnostics, d => d.Code == "generation.corridor_centerline_flattened");
        }

        [Fact]
        public void InvalidGridModule_WarnsWhenReset()
        {
            EngineInput input = LoadRectangularSample();
            input.Rules.GridModule = -1.5;

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Diagnostic warning = output.Diagnostics.FirstOrDefault(d => d.Code == "input.default_grid_module");
            Assert.NotNull(warning);
            Assert.Equal("warning", warning.Severity);
        }

        [Fact]
        public void AbsentGridModule_ProducesNoGridModuleWarning()
        {
            EngineInput input = LoadRectangularSample();
            input.Rules.GridModule = 0.0;

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.DoesNotContain(output.Diagnostics, d => d.Code == "input.default_grid_module");
        }

        [Fact]
        public void NegativeRoomTypeRuleBound_WarnsWithRuleType()
        {
            EngineInput input = LoadRectangularSample();
            input.Program.RoomTypes[0].MinWidth = -2.0;

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Diagnostic warning = output.Diagnostics.FirstOrDefault(d => d.Code == "input.room_type_rule_clamped");
            Assert.NotNull(warning);
            Assert.Equal("warning", warning.Severity);
            Assert.Equal(input.Program.RoomTypes[0].Type, warning.SourceId);
        }

        [Fact]
        public void UnknownScoringWeightKey_Warns()
        {
            EngineInput input = LoadRectangularSample();
            input.GenerationSettings.ScoringWeights["efficency"] = 0.30;

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Diagnostic warning = output.Diagnostics.FirstOrDefault(d => d.Code == "input.unknown_scoring_weight");
            Assert.NotNull(warning);
            Assert.Equal("warning", warning.Severity);
            Assert.Equal("efficency", warning.SourceId);
        }

        [Fact]
        public void NegativeScoringWeightValue_IsContractError()
        {
            // The input contract already rejects negative/non-finite weights outright, so the
            // scorer's >= 0 fallback is unreachable — pin that no weight is ever silently ignored.
            EngineInput input = LoadRectangularSample();
            input.GenerationSettings.ScoringWeights["daylight"] = -0.5;

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.Equal("failed", output.Status);
            Diagnostic error = output.Diagnostics.FirstOrDefault(d => d.Code == "input.invalid_scoring_weight");
            Assert.NotNull(error);
            Assert.Equal("error", error.Severity);
            Assert.Equal("daylight", error.SourceId);
        }

        [Fact]
        public void ScoringWeightKeys_MatchCaseInsensitively()
        {
            // JSON deserialization replaces the schema's case-insensitive dictionary with a
            // case-sensitive one, so "Efficiency" must still steer the score like "efficiency".
            EngineInput upper = LoadRectangularSample();
            upper.GenerationSettings.ScoringWeights = new Dictionary<string, double> { { "Efficiency", 0.9 } };
            EngineInput lower = LoadRectangularSample();
            lower.GenerationSettings.ScoringWeights = new Dictionary<string, double> { { "efficiency", 0.9 } };

            EngineOutput upperOutput = new FloorPlanEngine().Generate(upper);
            EngineOutput lowerOutput = new FloorPlanEngine().Generate(lower);

            Assert.Equal(
                lowerOutput.Variants.Select(v => v.Metrics.Score),
                upperOutput.Variants.Select(v => v.Metrics.Score));
            Assert.DoesNotContain(upperOutput.Diagnostics, d => d.Code == "input.unknown_scoring_weight");
        }

        [Fact]
        public void KnownScoringWeights_ProduceNoWeightWarnings()
        {
            EngineInput input = LoadRectangularSample();

            EngineOutput output = new FloorPlanEngine().Generate(input);

            Assert.DoesNotContain(output.Diagnostics, d => d.Code == "input.unknown_scoring_weight");
            Assert.DoesNotContain(output.Diagnostics, d => d.Code == "input.ignored_scoring_weight");
        }

        private static EngineInput LoadRectangularSample()
        {
            string path = Path.Combine(RepositoryRoot(), "samples", "floor-plan-generation", "rectangular-core-input.json");
            EngineInput input = JsonSerializer.Deserialize<EngineInput>(File.ReadAllText(path), JsonOptions());
            input.Project.Seed = 20260703;
            input.GenerationSettings.VariantCount = 2;
            input.GenerationSettings.TimeLimitMilliseconds = 100000;
            return input;
        }

        private static JsonSerializerOptions JsonOptions()
        {
            return new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DictionaryKeyPolicy = JsonNamingPolicy.CamelCase
            };
        }

        private static string RepositoryRoot()
        {
            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        }
    }
}
