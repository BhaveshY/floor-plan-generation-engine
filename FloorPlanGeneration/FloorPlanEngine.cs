using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Generation;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using FloorPlanGeneration.Topology;
using FloorPlanGeneration.Validation;

namespace FloorPlanGeneration
{
    /// <summary>
    /// Public orchestration entry point for the floor plan generation MVP.
    /// </summary>
    public sealed class FloorPlanEngine
    {
        /// <summary>
        /// Optional host hook: receives the raw exception the public API just
        /// swallowed, so a host that can log gets the full stack trace while the
        /// JSON contract itself only ever carries bounded, generic text.
        /// </summary>
        public Action<Exception> OnUnexpectedException { get; set; }

        /// <summary>
        /// Reduces an exception to its type name plus the first message line,
        /// capped at 160 characters — enough to identify the failure class in
        /// diagnostics without dumping stack traces or multi-line internals
        /// into the JSON contract.
        /// </summary>
        internal static string DescribeUnexpectedException(Exception ex)
        {
            if (ex == null)
            {
                return "unknown";
            }

            string message = ex.Message ?? string.Empty;
            int lineBreak = message.IndexOfAny(new[] { '\r', '\n' });
            string firstLine = (lineBreak >= 0 ? message.Substring(0, lineBreak) : message).Trim();
            if (firstLine.Length > 160)
            {
                firstLine = firstLine.Substring(0, 160);
            }

            return firstLine.Length > 0 ? ex.GetType().FullName + ": " + firstLine : ex.GetType().FullName;
        }

        public EngineOutput Generate(EngineInput input) => Generate(input, true);

        // Drawings need the physical plan, not the dense adjacency matrices
        // exported for graph consumers. Each alternative used to allocate five
        // such matrices before the agent could select a single option.
        public EngineOutput GenerateForDrawing(EngineInput input) => Generate(input, false);

        private EngineOutput Generate(EngineInput input, bool includeHypergraph)
        {
            try
            {
                return GenerateCore(input, includeHypergraph);
            }
            catch (Exception ex)
            {
                return UnexpectedFailureOutput(
                    input,
                    ex,
                    "Floor plan generation failed unexpectedly. Review the input contract and try again.");
            }
        }

        public EngineOutput Run(EngineInput input)
        {
            return Generate(input);
        }

        public EngineOutput Validate(EngineInput input)
        {
            try
            {
                return ValidateCore(input);
            }
            catch (Exception ex)
            {
                return UnexpectedFailureOutput(
                    input,
                    ex,
                    "Floor plan validation failed unexpectedly. Review the input contract and try again.");
            }
        }

        /// <summary>
        /// Validates an existing generated or studio-edited variant against the same
        /// cleaned input and invariant set used by generation. The supplied variant is
        /// treated as a candidate and returned with refreshed validation and metrics.
        /// </summary>
        public EngineOutput ValidateVariant(EngineInput input, LayoutVariant variant)
        {
            return ValidateVariant(input, variant, true);
        }

        public EngineOutput ValidateVariant(
            EngineInput input,
            LayoutVariant variant,
            bool validateDerivedArtifacts)
        {
            try
            {
                return ValidateVariantCore(input, variant, validateDerivedArtifacts);
            }
            catch (Exception ex)
            {
                return UnexpectedFailureOutput(
                    input,
                    ex,
                    "Floor plan variant validation failed unexpectedly. Review the edited geometry and try again.");
            }
        }

        private EngineOutput UnexpectedFailureOutput(EngineInput input, Exception ex, string message)
        {
            NotifyUnexpectedException(ex);
            return new EngineOutput
            {
                ProjectId = ResolveProjectId(input),
                Status = "failed",
                Diagnostics = new List<Diagnostic>
                {
                    Diagnostic.Error("engine.exception", message),
                    Diagnostic.Error("engine.exception_detail", DescribeUnexpectedException(ex))
                }
            };
        }

        private void NotifyUnexpectedException(Exception ex)
        {
            Action<Exception> callback = OnUnexpectedException;
            if (callback == null)
            {
                return;
            }

            try
            {
                callback(ex);
            }
            catch (Exception)
            {
                // A host logging hook must never mask the engine's own failure report.
            }
        }

        private EngineOutput GenerateCore(EngineInput input, bool includeHypergraph)
        {
            EngineOutput output = new EngineOutput
            {
                ProjectId = ResolveProjectId(input),
                Status = "failed"
            };

            if (input == null)
            {
                output.Diagnostics.Add(Diagnostic.Error("input.null", "Engine input cannot be null."));
                return output;
            }

            output.Diagnostics.AddRange(InputContractValidator.Validate(input));
            if (HasErrors(output.Diagnostics))
            {
                output.Status = "failed";
                output.Metadata = BuildMetadata(input, null);
                return output;
            }

            List<Diagnostic> defaultsDiagnostics = new List<Diagnostic>();
            EnsureDefaults(input, defaultsDiagnostics);
            output.ProjectId = ResolveProjectId(input);
            output.Diagnostics.AddRange(defaultsDiagnostics);

            CleanedInput cleaned = CleanInput(input);
            output.Diagnostics.AddRange(cleaned.Diagnostics);
            output.Metadata = BuildMetadata(input, cleaned);
            if (HasErrors(output.Diagnostics))
            {
                output.Status = "failed";
                return output;
            }

            output.Diagnostics.AddRange(AnalyzeFeasibility(cleaned));
            if (HasErrors(output.Diagnostics))
            {
                output.Status = "failed";
                return output;
            }

            CandidateGenerator generator = new CandidateGenerator(cleaned, includeHypergraph);
            List<LayoutVariant> candidates = generator.Generate();
            output.Diagnostics.AddRange(generator.Diagnostics);
            if (HasErrors(generator.Diagnostics))
            {
                output.Status = "failed";
                return output;
            }
            if (candidates.Count == 0)
            {
                output.Diagnostics.Add(Diagnostic.Error("generation.no_candidates", "Candidate generation produced no variants."));
                output.Status = "failed";
                return output;
            }

            foreach (LayoutVariant variant in candidates)
            {
                NormalizeVariant(variant, output.ProjectId);
                ValidateVariantGeometry(variant, cleaned, generator.MixPlanner, validateHypergraph: includeHypergraph);
                ScoreVariant(variant, cleaned, generator.MixPlanner);
                AddDiagnosticsFromValidation(variant);
            }

            IOrderedEnumerable<LayoutVariant> ranked = candidates.OrderBy(v => v.Validation.Passed ? 0 : 1);
            if (IsStaedtebau(cleaned.Source))
            {
                ranked = ranked.ThenBy(ReviewIssueCount);
            }
            output.Variants = ranked
                .ThenByDescending(v => v.Metrics.Score)
                .ThenBy(v => v.VariantId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            AddOutputValidationSummary(output);
            int validCount = output.Variants.Count(v => v.Validation.Passed);
            if (validCount == output.Variants.Count)
            {
                output.Status = "succeeded";
            }
            else if (validCount > 0)
            {
                output.Status = "partial";
                output.Diagnostics.Add(Diagnostic.Warning(
                    "validation.partial",
                    "Some generated variants failed validation and were ranked after valid variants."));
            }
            else
            {
                output.Status = "failed";
                output.Diagnostics.Add(Diagnostic.Error("validation.no_valid_variants", "No generated variants passed validation."));
            }

            if (!string.Equals(output.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
            {
                AddVariantGenerationDiagnosticSummary(output, includeWarnings: string.Equals(output.Status, "failed", StringComparison.OrdinalIgnoreCase));
            }

            // Phase 4: annotate the sorted variants with an explicit recommendation when opted in.
            // Output-only and gated, so the off-path output stays byte-identical.
            if (input.GenerationSettings != null && input.GenerationSettings.RecommendVariant && output.Variants.Count > 0)
            {
                output.Recommendation = VariantRecommender.Recommend(output.Variants);
            }

            // Phase 5: attach a soft quality critique when opted in. Advisory and gated, so the
            // off-path output stays byte-identical; never changes pass/fail, ordering, or geometry.
            if (input.GenerationSettings != null && input.GenerationSettings.CritiqueVariants && output.Variants.Count > 0)
            {
                output.Critique = VariantCritic.Critique(
                    output.Variants,
                    PortfolioPriors.Default(),
                    input.Project.Tolerance,
                    CritiqueThresholds.Default());
            }

            return output;
        }

        private EngineOutput ValidateVariantCore(
            EngineInput input,
            LayoutVariant variant,
            bool validateDerivedArtifacts)
        {
            EngineOutput output = new EngineOutput
            {
                ProjectId = ResolveProjectId(input),
                Status = "failed"
            };
            if (input == null || variant == null)
            {
                output.Diagnostics.Add(Diagnostic.Error(
                    "validation.variant_required",
                    "Both EngineInput and a layout variant are required."));
                return output;
            }

            output.Diagnostics.AddRange(InputContractValidator.Validate(input));
            if (HasErrors(output.Diagnostics))
            {
                output.Metadata = BuildMetadata(input, null);
                return output;
            }

            List<Diagnostic> defaultsDiagnostics = new List<Diagnostic>();
            EnsureDefaults(input, defaultsDiagnostics);
            output.Diagnostics.AddRange(defaultsDiagnostics);
            CleanedInput cleaned = CleanInput(input);
            output.Diagnostics.AddRange(cleaned.Diagnostics);
            output.Metadata = BuildMetadata(input, cleaned);
            if (HasErrors(output.Diagnostics))
            {
                return output;
            }

            NormalizeVariantCollections(variant);
            UnitMixPlanner mixPlanner = new UnitMixPlanner(input.Program);
            ValidateVariantGeometry(variant, cleaned, mixPlanner, validateDerivedArtifacts);
            ScoreVariant(variant, cleaned, mixPlanner);
            AddDiagnosticsFromValidation(variant);
            output.Variants.Add(variant);
            AddOutputValidationSummary(output);
            output.Status = variant.Validation.Passed ? "succeeded" : "failed";
            return output;
        }

        private static void NormalizeVariantCollections(LayoutVariant variant)
        {
            variant.Units = (variant.Units ?? new List<UnitLayout>()).Where(item => item != null).ToList();
            variant.Rooms = (variant.Rooms ?? new List<RoomLayout>()).Where(item => item != null).ToList();
            variant.Corridors = (variant.Corridors ?? new List<CorridorLayout>()).Where(item => item != null).ToList();
            variant.Walls = (variant.Walls ?? new List<WallLayout>()).Where(item => item != null).ToList();
            variant.DoorsOpenings = (variant.DoorsOpenings ?? new List<DoorOpening>())
                .Where(item => item != null)
                .ToList();
            variant.Labels = (variant.Labels ?? new List<LabelLayout>()).Where(item => item != null).ToList();
            variant.Unoccupied = (variant.Unoccupied ?? new List<UnoccupiedLayout>())
                .Where(item => item != null)
                .ToList();
            variant.Diagnostics = variant.Diagnostics ?? new List<Diagnostic>();
            variant.Units.ForEach(item =>
            {
                item.Id = item.Id ?? string.Empty;
                item.Rooms = (item.Rooms ?? new List<RoomLayout>()).Where(room => room != null).ToList();
                item.Extras = (item.Extras ?? new List<ExtraAreaLayout>()).Where(extra => extra != null).ToList();
                item.Rooms.ForEach(room =>
                {
                    room.Id = room.Id ?? string.Empty;
                    room.UnitId = room.UnitId ?? string.Empty;
                });
                item.Extras.ForEach(extra => extra.Id = extra.Id ?? string.Empty);
            });
            variant.Rooms.ForEach(item =>
            {
                item.Id = item.Id ?? string.Empty;
                item.UnitId = item.UnitId ?? string.Empty;
            });
            variant.Corridors.ForEach(item => item.Id = item.Id ?? string.Empty);
            variant.Walls.ForEach(item => item.Id = item.Id ?? string.Empty);
            variant.DoorsOpenings.ForEach(item =>
            {
                item.Id = item.Id ?? string.Empty;
                item.HostWall = item.HostWall ?? string.Empty;
                item.ConnectsSpaces = item.ConnectsSpaces ?? new List<string>();
            });
            variant.Unoccupied.ForEach(item => item.Id = item.Id ?? string.Empty);
        }

        private EngineOutput ValidateCore(EngineInput input)
        {
            EngineOutput output = new EngineOutput
            {
                ProjectId = ResolveProjectId(input),
                Status = "failed"
            };

            if (input == null)
            {
                output.Diagnostics.Add(Diagnostic.Error("input.null", "Engine input cannot be null."));
                return output;
            }

            output.Diagnostics.AddRange(InputContractValidator.Validate(input));
            if (HasErrors(output.Diagnostics))
            {
                output.Metadata = BuildMetadata(input, null);
                return output;
            }

            List<Diagnostic> defaultsDiagnostics = new List<Diagnostic>();
            EnsureDefaults(input, defaultsDiagnostics);
            output.ProjectId = ResolveProjectId(input);
            output.Diagnostics.AddRange(defaultsDiagnostics);

            CleanedInput cleaned = CleanInput(input);
            output.Diagnostics.AddRange(cleaned.Diagnostics);
            output.Metadata = BuildMetadata(input, cleaned);
            if (HasErrors(output.Diagnostics))
            {
                return output;
            }

            output.Diagnostics.AddRange(AnalyzeFeasibility(cleaned));
            if (HasErrors(output.Diagnostics))
            {
                return output;
            }

            output.Status = "validated";
            output.Diagnostics.Add(Diagnostic.Info(
                "input.validated",
                "Input contract, geometry cleanup, and MVP feasibility checks passed.",
                output.ProjectId));
            return output;
        }

        private static CleanedInput CleanInput(EngineInput input)
        {
            double tolerance = Math.Max(1e-6, input.Project.Tolerance);
            CleanedInput cleaned = new CleanedInput
            {
                Source = input,
                Tolerance = tolerance
            };

            CleanPolygonResult outer = GeometryCleaner.CleanPolygon(input.Floorplate.Outer, tolerance, clockwise: false);
            cleaned.Diagnostics.AddRange(outer.Diagnostics);
            if (!outer.IsValid)
            {
                return cleaned;
            }

            cleaned.Floorplate = outer.Polygon;

            foreach (PolygonInput holeInput in input.Floorplate.Holes)
            {
                CleanPolygonResult hole = GeometryCleaner.CleanPolygon(holeInput, tolerance, clockwise: true);
                cleaned.Diagnostics.AddRange(hole.Diagnostics);
                if (!hole.IsValid)
                {
                    continue;
                }

                if (!GeometryPredicates.ContainsPolygon(cleaned.Floorplate, hole.Polygon, tolerance))
                {
                    cleaned.Diagnostics.Add(Diagnostic.Error(
                        "geometry.hole_outside_floorplate",
                        "Floorplate hole is not contained by the outer boundary.",
                        hole.Polygon.SourceId));
                    continue;
                }

                if (cleaned.Holes.Any(existing => GeometryPredicates.PolygonsOverlapArea(existing, hole.Polygon, tolerance)))
                {
                    cleaned.Diagnostics.Add(Diagnostic.Error("geometry.hole_overlap", "Floorplate holes overlap each other.", hole.Polygon.SourceId));
                    continue;
                }

                cleaned.Holes.Add(hole.Polygon);
            }

            foreach (FixedElementInput fixedInput in input.FixedElements)
            {
                CleanPolygonResult fixedPolygon = GeometryCleaner.CleanPolygon(fixedInput.Polygon, tolerance, clockwise: false);
                cleaned.Diagnostics.AddRange(fixedPolygon.Diagnostics);
                if (!fixedPolygon.IsValid)
                {
                    continue;
                }

                if (!GeometryPredicates.ContainsPolygon(cleaned.Floorplate, fixedPolygon.Polygon, tolerance))
                {
                    cleaned.Diagnostics.Add(Diagnostic.Error(
                        "geometry.fixed_element_outside_floorplate",
                        "Fixed element is not contained by the outer boundary.",
                        fixedInput.Id));
                    continue;
                }

                if (cleaned.Holes.Any(h => GeometryPredicates.PolygonsOverlapArea(h, fixedPolygon.Polygon, tolerance)))
                {
                    cleaned.Diagnostics.Add(Diagnostic.Error(
                        "geometry.fixed_element_overlaps_hole",
                        "Fixed element overlaps a floorplate hole.",
                        fixedInput.Id));
                    continue;
                }

                if (fixedInput.BlocksGeneration && cleaned.FixedElements
                    .Where(element => element.BlocksGeneration)
                    .Any(element => GeometryPredicates.PolygonsOverlapArea(
                        element.Polygon,
                        fixedPolygon.Polygon,
                        tolerance)))
                {
                    cleaned.Diagnostics.Add(Diagnostic.Error(
                        "geometry.blocking_fixed_elements_overlap",
                        "Blocking fixed elements overlap; their occupied area cannot be counted independently.",
                        fixedInput.Id));
                    continue;
                }

                cleaned.FixedElements.Add(new CleanedFixedElement
                {
                    Id = string.IsNullOrWhiteSpace(fixedInput.Id)
                        ? "fixed-" + (cleaned.FixedElements.Count + 1).ToString("00", CultureInfo.InvariantCulture)
                        : fixedInput.Id,
                    Type = string.IsNullOrWhiteSpace(fixedInput.Type) ? "fixed" : fixedInput.Type,
                    Polygon = fixedPolygon.Polygon,
                    BlocksGeneration = fixedInput.BlocksGeneration
                });
            }

            if (!cleaned.Floorplate.IsOrthogonal(tolerance))
            {
                cleaned.Diagnostics.Add(Diagnostic.Warning(
                    "geometry.non_orthogonal_floorplate",
                    "MVP generation approximates best on orthogonal floorplates.",
                    cleaned.Floorplate.SourceId));
            }

            return cleaned;
        }

        private static IEnumerable<Diagnostic> AnalyzeFeasibility(CleanedInput input)
        {
            List<Diagnostic> diagnostics = new List<Diagnostic>();
            double tolerance = input.Tolerance;
            double grossArea = GrossArea(input);
            double blockingArea = input.FixedElements.Where(f => f.BlocksGeneration).Sum(f => f.Polygon.Area());
            double usableArea = Math.Max(0.0, grossArea - blockingArea);
            if (usableArea + tolerance < input.Source.Rules.MinUnitArea)
            {
                diagnostics.Add(Diagnostic.Error(
                    "input.insufficient_usable_area",
                    "Usable floorplate area after holes and blocking fixed elements is below the configured minimum unit area.",
                    input.Floorplate.SourceId));
            }

            if (IsSingleDwelling(input.Source))
            {
                if (ConnectedDwellingPlanner.Enabled(input.Source.Program.Dwelling))
                {
                    ConnectedDwellingPlanner planner = new ConnectedDwellingPlanner(input, new UnitMixPlanner(input.Source.Program));
                    diagnostics.AddRange(planner.Feasibility());
                }
                // A single dwelling has no corridor or unit bands; the plate only
                // needs to host its room program, which the generator validates.
                Bounds2 dwellingBounds = input.Floorplate.Bounds();
                double minRoomSide = Math.Min(input.Source.Rules.MinRoomDepth, input.Source.Rules.MinRoomWidth);
                if (dwellingBounds.Width + tolerance < minRoomSide * 1.6 || dwellingBounds.Height + tolerance < minRoomSide * 1.6)
                {
                    diagnostics.Add(Diagnostic.Error(
                        "input.floorplate_too_small_for_dwelling",
                        "Floorplate bounds cannot host a dwelling room program at the configured room minimums.",
                        input.Floorplate.SourceId));
                }

                return diagnostics;
            }

            if (IsStaedtebau(input.Source))
            {
                StaedtebauSettings settings = input.Source.Staedtebau ?? new StaedtebauSettings();
                Bounds2 plate = input.Floorplate.Bounds();
                double internalWidth = plate.Width - settings.FacadeThickness * 2.0;
                double internalHeight = plate.Height - settings.FacadeThickness * 2.0;
                double minimumFacadeWidth = input.Source.Program.TargetUnitTypes.Count > 0
                    ? input.Source.Program.TargetUnitTypes.Min(t => t.MinFacadeWidth > 0.0 ? t.MinFacadeWidth : 3.5)
                    : 3.5;
                bool fits = internalWidth + tolerance >= minimumFacadeWidth &&
                    internalHeight + tolerance >= settings.CorridorWidth + settings.MinBandDepth;
                if (!fits)
                {
                    diagnostics.Add(Diagnostic.Error(
                        "input.floorplate_too_narrow_for_mvp",
                        "Floorplate bounds cannot fit the Städtebau corridor and at least one usable façade band.",
                        input.Floorplate.SourceId));
                }
                return diagnostics;
            }

            Bounds2 bounds = input.Floorplate.Bounds();
            double corridorWidth = Math.Max(input.Source.Rules.MinCorridorWidth, 1.2);
            double minCorridorLength = Math.Max(corridorWidth * 4.0, 7.0);
            double minUnitBandDepth = Math.Max(5.0, Math.Min(input.Source.Rules.MinRoomDepth, input.Source.Rules.MinRoomWidth) * 1.8);
            bool horizontalCandidatePossible =
                bounds.Width + tolerance >= minCorridorLength &&
                (bounds.Height - corridorWidth) + tolerance >= minUnitBandDepth;
            bool verticalCandidatePossible =
                bounds.Height + tolerance >= minCorridorLength &&
                (bounds.Width - corridorWidth) + tolerance >= minUnitBandDepth;

            if (!horizontalCandidatePossible && !verticalCandidatePossible)
            {
                diagnostics.Add(Diagnostic.Error(
                    "input.floorplate_too_narrow_for_mvp",
                    "Floorplate bounds cannot fit the MVP corridor width plus a usable unit band depth.",
                    input.Floorplate.SourceId));
            }

            return diagnostics;
        }

        internal static bool IsSingleDwelling(EngineInput input)
        {
            return input != null &&
                input.GenerationSettings != null &&
                string.Equals(input.GenerationSettings.LayoutMode, "single_dwelling", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsStaedtebau(EngineInput input)
        {
            return input != null && input.GenerationSettings != null &&
                string.Equals(input.GenerationSettings.LayoutMode, "staedtebau_v2", StringComparison.OrdinalIgnoreCase);
        }

        private static void ValidateVariantGeometry(
            LayoutVariant variant,
            CleanedInput input,
            UnitMixPlanner mixPlanner,
            bool validateDerivedArtifacts = true,
            bool validateHypergraph = true)
        {
            ValidationReport report = new ValidationReport();
            double tolerance = input.Tolerance;
            bool candidateDidNotFail = !string.Equals(variant.Status, "failed", StringComparison.OrdinalIgnoreCase);
            bool staedtebau = IsStaedtebau(input.Source);
            AddCheck(report, "candidate_generated", candidateDidNotFail, "error", "Candidate generation failed before validation.", variant.VariantId);

            double grossArea = GrossArea(input);
            AddCheck(report, "gross_area_positive", grossArea > tolerance, "error", "Cleaned gross floorplate area must be positive.", "floorplate");
            AddCheck(report, "units_present", variant.Units.Count > 0, "error", "Variant must contain at least one unit.", variant.VariantId);
            if (IsSingleDwelling(input.Source))
            {
                AddCheck(
                    report,
                    "dwelling_has_no_corridor",
                    variant.Corridors.Count == 0,
                    "error",
                    "A single dwelling must not contain corridor circulation.",
                    variant.VariantId);
            }
            else
            {
                AddCheck(report, "corridors_present", variant.Corridors.Count > 0, "error", "Variant must contain at least one corridor.", variant.VariantId);
            }

            List<Polygon2> corridorPolygons = new List<Polygon2>();
            foreach (CorridorLayout corridor in variant.Corridors)
            {
                Polygon2 corridorPolygon = ToPolygon(corridor.Polygon);
                Bounds2 corridorBounds = corridorPolygon.Bounds();
                corridorPolygons.Add(corridorPolygon);
                AddCheck(
                    report,
                    "corridor_bounds_match_polygon",
                    BoundsMatch(corridor.Bounds, corridorBounds, tolerance),
                    "error",
                    "Stored corridor bounds must match its polygon-derived bounds.",
                    corridor.Id);
                AddCheck(
                    report,
                    "corridor_width_matches_polygon",
                    Math.Abs(corridor.Width - Math.Min(corridorBounds.Width, corridorBounds.Height)) <= tolerance,
                    "error",
                    "Stored corridor width must match the polygon's short dimension.",
                    corridor.Id);
                AddCheck(
                    report,
                    "corridor_width",
                    corridor.Width + tolerance >= input.Source.Rules.MinCorridorWidth,
                    "error",
                    "Corridor width is below the configured minimum.",
                    corridor.Id);
                AddCheck(
                    report,
                    "corridor_inside_floorplate",
                    GeometryPredicates.ContainsPolygon(input.Floorplate, corridorPolygon, tolerance),
                    "error",
                    "Corridor is not contained by the cleaned floorplate.",
                    corridor.Id);
                AddCheck(
                    report,
                    "corridor_avoids_holes",
                    !input.Holes.Any(h => GeometryPredicates.PolygonsOverlapArea(corridorPolygon, h, tolerance)),
                    "error",
                    "Corridor overlaps a floorplate hole.",
                    corridor.Id);
                AddCheck(
                    report,
                    "corridor_avoids_fixed_elements",
                    staedtebau || !input.FixedElements
                        .Where(f => f.BlocksGeneration)
                        .Any(f => GeometryPredicates.PolygonsOverlapArea(corridorPolygon, f.Polygon, tolerance)),
                    "error",
                    "Corridor overlaps a blocking fixed element.",
                    corridor.Id);
            }

            Dictionary<string, Polygon2> unitPolygons = new Dictionary<string, Polygon2>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < variant.Units.Count; i++)
            {
                UnitLayout unit = variant.Units[i];
                Polygon2 unitPolygon = ToPolygon(unit.Polygon);
                unitPolygons[unit.Id] = unitPolygon;
                UnitTypeTarget target = mixPlanner.FindTarget(unit.Type);
                double measuredUnitArea = unitPolygon.Area();
                double measuredExtraArea = (unit.Extras ?? new List<ExtraAreaLayout>())
                    .Sum(extra => ToPolygon(extra.Polygon).Area());
                AddCheck(
                    report,
                    "unit_area_matches_polygon",
                    Math.Abs(measuredUnitArea + measuredExtraArea - unit.Area) <=
                        Math.Max(tolerance, unit.Area * 0.0001),
                    "error",
                    "Stored unit area must match its base polygon plus explicit extra-area polygons.",
                    unit.Id);
                AddCheck(
                    report,
                    "unit_bounds_match_polygon",
                    BoundsMatch(unit.Bounds, unitPolygon.Bounds(), tolerance),
                    "error",
                    "Stored unit bounds must match its base polygon-derived bounds.",
                    unit.Id);
                foreach (ExtraAreaLayout extra in unit.Extras ?? new List<ExtraAreaLayout>())
                {
                    Polygon2 extraPolygon = ToPolygon(extra.Polygon);
                    AddCheck(
                        report,
                        "unit_extra_area_matches_polygon",
                        Math.Abs(extra.Area - extraPolygon.Area()) <= Math.Max(tolerance, extra.Area * 0.0001),
                        "error",
                        "Stored extra-area value must match its polygon-derived area.",
                        extra.Id);
                    AddCheck(
                        report,
                        "unit_extra_bounds_match_polygon",
                        BoundsMatch(extra.Bounds, extraPolygon.Bounds(), tolerance),
                        "error",
                        "Stored extra-area bounds must match its polygon-derived bounds.",
                        extra.Id);
                }
                AddCheck(
                    report,
                    "unit_inside_floorplate",
                    GeometryPredicates.ContainsPolygon(input.Floorplate, unitPolygon, tolerance),
                    "error",
                    "Unit is not contained by the cleaned floorplate.",
                    unit.Id);
                AddCheck(
                    report,
                    "unit_avoids_holes",
                    !input.Holes.Any(h =>
                        GeometryPredicates.PolygonsOverlapArea(unitPolygon, h, tolerance) ||
                        GeometryPredicates.ContainsPoint(h, unitPolygon.Centroid(), tolerance, false)),
                    "error",
                    "Unit overlaps a floorplate hole.",
                    unit.Id);
                AddCheck(
                    report,
                    "unit_avoids_fixed_elements",
                    !input.FixedElements
                        .Where(f => f.BlocksGeneration)
                        .Any(f => GeometryPredicates.PolygonsOverlapArea(unitPolygon, f.Polygon, tolerance)),
                    "error",
                    "Unit overlaps a blocking fixed element.",
                    unit.Id);
                AddCheck(
                    report,
                    "unit_avoids_corridor",
                    !corridorPolygons.Any(c => GeometryPredicates.PolygonsOverlapArea(unitPolygon, c, tolerance)),
                    "error",
                    "Unit overlaps corridor area.",
                    unit.Id);
                AddCheck(
                    report,
                    "unit_min_area",
                    unit.Area + tolerance >= input.Source.Rules.MinUnitArea,
                    "error",
                    "Unit area is below the configured minimum.",
                    unit.Id);
                double targetArea = staedtebau ? unitPolygon.Area() : unit.Area;
                AddCheck(
                    report,
                    "unit_target_area",
                    targetArea + tolerance >= target.MinArea && targetArea <= target.MaxArea + tolerance,
                    IsStrict(input) && !staedtebau ? "error" : "warning",
                    "Unit area falls outside the target type range.",
                    unit.Id);
                if (staedtebau && unit.Clear != null)
                {
                    double programmedArea = unit.Rooms.Sum(room => room.Area);
                    double clearGeometryArea = (unit.Clear.Regions ?? new List<PolygonInput>())
                        .Sum(region => ToPolygon(region).Area());
                    AddCheck(
                        report,
                        "clear_area_matches_regions",
                        Math.Abs(clearGeometryArea - unit.Clear.ClearArea) <=
                            Math.Max(tolerance, unit.Clear.ClearArea * 0.0001),
                        "error",
                        "Stored clear area must match the sum of its region polygons.",
                        unit.Id);
                    AddCheck(
                        report,
                        "programmed_area_within_clear_area",
                        programmedArea <= unit.Clear.ClearArea + Math.Max(tolerance, 0.02),
                        "error",
                        "Programmed rooms must not exceed the apartment clear area.",
                        unit.Id);
                }

                for (int j = i + 1; j < variant.Units.Count; j++)
                {
                    UnitLayout other = variant.Units[j];
                    Polygon2 otherPolygon = ToPolygon(other.Polygon);
                    AddCheck(
                        report,
                        "unit_non_overlap",
                        !GeometryPredicates.PolygonsOverlapArea(unitPolygon, otherPolygon, tolerance),
                        "error",
                        "Units overlap each other.",
                        unit.Id + "/" + other.Id);
                }
            }

            for (int i = 0; i < variant.Rooms.Count; i++)
            {
                RoomLayout room = variant.Rooms[i];
                Polygon2 roomPolygon = ToPolygon(room.Polygon);
                Bounds2 roomBounds = roomPolygon.Bounds();
                double measuredRoomArea = roomPolygon.Area();
                RoomTypeRule roomRule = FindRoomRule(input.Source.Program, room.RoomType);
                bool hasUnit = unitPolygons.ContainsKey(room.UnitId);
                AddCheck(report, "room_has_unit", hasUnit, "error", "Room references an unknown unit.", room.Id);
                if (hasUnit)
                {
                    AddCheck(
                        report,
                        "room_inside_unit",
                        GeometryPredicates.ContainsPolygon(unitPolygons[room.UnitId], roomPolygon, tolerance),
                        "error",
                        "Room is not contained by its unit.",
                        room.Id);
                }

                AddCheck(report, "room_area_positive", measuredRoomArea > tolerance, "error", "Room area must be positive.", room.Id);
                AddCheck(
                    report,
                    "room_area_matches_polygon",
                    Math.Abs(measuredRoomArea - room.Area) <= Math.Max(tolerance, measuredRoomArea * 0.0001),
                    "error",
                    "Stored room area must match its polygon-derived area.",
                    room.Id);
                AddCheck(
                    report,
                    "room_bounds_match_polygon",
                    BoundsMatch(room.Bounds, roomBounds, tolerance),
                    "error",
                    "Stored room bounds must match its polygon-derived bounds.",
                    room.Id);
                AddCheck(
                    report,
                    "room_dimensions_match_polygon",
                    room.Dimensions != null &&
                        Math.Abs(room.Dimensions.Width - roomBounds.Width) <= tolerance &&
                        Math.Abs(room.Dimensions.Depth - roomBounds.Height) <= tolerance,
                    "error",
                    "Stored room dimensions must match its polygon-derived bounds.",
                    room.Id);
                double minWidth = roomRule != null && roomRule.MinWidth > 0.0 ? roomRule.MinWidth : input.Source.Rules.MinRoomWidth;
                double minDepth = roomRule != null && roomRule.MinDepth > 0.0 ? roomRule.MinDepth : input.Source.Rules.MinRoomDepth;
                if ((room.RoomType == "hall" || room.RoomType == "foyer") && roomRule == null && IsSingleDwelling(input.Source) &&
                    ConnectedDwellingPlanner.Enabled(input.Source.Program.Dwelling))
                {
                    minWidth = minDepth = input.Source.Rules.MinCorridorWidth;
                }
                if (room.RoomType == "guest_wc" && roomRule == null && IsSingleDwelling(input.Source) &&
                    ConnectedDwellingPlanner.Enabled(input.Source.Program.Dwelling))
                {
                    minWidth = 1.35;
                    minDepth = 1.8;
                }
                double shortSide = Math.Min(roomBounds.Width, roomBounds.Height);
                double longSide = Math.Max(roomBounds.Width, roomBounds.Height);
                string roomRuleSeverity = ConfiguredRuleSeverity(input);
                AddCheck(
                    report,
                    "room_min_width",
                    staedtebau || shortSide + tolerance >= minWidth,
                    roomRuleSeverity,
                    FormattableString.Invariant($"Room width is {shortSide:0.###} m. Minimum width is {minWidth:0.###} m."),
                    room.Id);
                AddCheck(
                    report,
                    "room_min_depth",
                    staedtebau || longSide + tolerance >= minDepth,
                    roomRuleSeverity,
                    FormattableString.Invariant($"Room depth is {longSide:0.###} m. Minimum depth is {minDepth:0.###} m."),
                    room.Id);
                if (roomRule != null && roomRule.MinArea > 0.0)
                {
                    AddCheck(
                        report,
                        "room_min_area",
                        staedtebau || measuredRoomArea + tolerance >= roomRule.MinArea,
                        roomRuleSeverity,
                        FormattableString.Invariant($"Room area is {measuredRoomArea:0.###} m². Minimum area is {roomRule.MinArea:0.###} m²."),
                        room.Id);
                }
                if (roomRule != null && roomRule.MaxArea > 0.0)
                {
                    AddCheck(
                        report,
                        "room_max_area",
                        staedtebau || measuredRoomArea <= roomRule.MaxArea + tolerance,
                        roomRuleSeverity,
                        FormattableString.Invariant($"Room area is {measuredRoomArea:0.###} m². Maximum area is {roomRule.MaxArea:0.###} m²."),
                        room.Id);
                }
                if (roomRule != null && roomRule.MaxAspect > 0.0)
                {
                    double aspect = shortSide <= tolerance ? double.PositiveInfinity : longSide / shortSide;
                    AddCheck(
                        report,
                        "room_max_aspect",
                        staedtebau || aspect <= roomRule.MaxAspect + tolerance,
                        roomRuleSeverity,
                        FormattableString.Invariant($"Room aspect ratio is {aspect:0.###}. Maximum is {roomRule.MaxAspect:0.###}."),
                        room.Id);
                }
                for (int j = i + 1; j < variant.Rooms.Count; j++)
                {
                    RoomLayout other = variant.Rooms[j];
                    if (!string.Equals(room.UnitId, other.UnitId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    AddCheck(
                        report,
                        "room_non_overlap",
                        !GeometryPredicates.PolygonsOverlapArea(roomPolygon, ToPolygon(other.Polygon), tolerance),
                        "error",
                        "Rooms within a unit must not overlap.",
                        room.Id + "/" + other.Id);
                }

                if (RequiresDaylight(room, input.Source.Rules, input.Source.Program))
                {
                    AddCheck(
                        report,
                        "required_daylight",
                        room.Daylight,
                        "error",
                        "Habitable room requiring daylight has no daylight facade exposure.",
                        room.Id);
                }
            }

            foreach (UnitLayout unit in variant.Units)
            {
                bool hasDoor = HasRequiredUnitDoor(unit, variant.DoorsOpenings, variant.Corridors, input.Source);
                AddCheck(report, "unit_has_door", hasDoor, "error", "Unit must have a door/opening connection.", unit.Id);
                if (!staedtebau)
                {
                    double roomArea = unit.Rooms.Sum(room => room.Area);
                    AddCheck(
                        report,
                        "unit_room_area_reconciles",
                        Math.Abs(roomArea - unit.Area) <= Math.Max(tolerance, unit.Area * 0.0001),
                        "error",
                        "Room areas must reconcile to the containing unit area.",
                        unit.Id);
                }
            }

            Dictionary<string, WallLayout> wallsById = variant.Walls
                .GroupBy(wall => wall.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            AddCheck(
                report,
                "wall_ids_unique",
                wallsById.Count == variant.Walls.Count,
                "error",
                "Wall identifiers must be unique.",
                variant.VariantId);
            foreach (WallLayout wall in variant.Walls)
            {
                AddCheck(
                    report,
                    "wall_geometry_valid",
                    ValidWallGeometry(wall, input.Floorplate, tolerance),
                    "error",
                    "Walls must be non-zero, axis-aligned, and contained by the floorplate.",
                    wall.Id);
            }
            HashSet<string> knownSpaceIds = new HashSet<string>(variant.Units.Select(u => u.Id), StringComparer.OrdinalIgnoreCase);
            foreach (CorridorLayout corridor in variant.Corridors)
            {
                knownSpaceIds.Add(corridor.Id);
            }

            foreach (RoomLayout room in variant.Rooms)
            {
                knownSpaceIds.Add(room.Id);
            }
            knownSpaceIds.Add("outside");

            Dictionary<string, Polygon2> spacePolygons = BuildSpacePolygonIndex(variant);
            foreach (CleanedFixedElement element in input.FixedElements.Where(e => e.BlocksGeneration && e.Type is "core" or "stair" or "lift"))
            {
                if (knownSpaceIds.Add(element.Id)) spacePolygons.Add(element.Id, element.Polygon);
            }

            foreach (DoorOpening door in variant.DoorsOpenings)
            {
                AddCheck(
                    report,
                    "door_configured_width",
                    door.Width + tolerance >= input.Source.Rules.DoorWidth,
                    "error",
                    "Door width is below the configured minimum.",
                    door.Id);
                AddCheck(
                    report,
                    "door_host_wall_exists",
                    wallsById.ContainsKey(door.HostWall),
                    "error",
                    "Door/opening references a missing host wall.",
                    door.Id);
                bool connectsKnownSpaces = door.ConnectsSpaces != null &&
                    door.ConnectsSpaces.Count == 2 &&
                    door.ConnectsSpaces.All(id => knownSpaceIds.Contains(id));
                AddCheck(report, "door_connects_known_spaces", connectsKnownSpaces, "error", "Door/opening must connect known spaces.", door.Id);
                AddCheck(
                    report,
                    "door_connects_physical_spaces",
                    connectsKnownSpaces && DoorConnectsPhysicalSpaces(door, spacePolygons, input.Floorplate, tolerance),
                    "error",
                    "Door/opening must lie on the shared boundary of exactly two physical spaces.",
                    door.Id);
                wallsById.TryGetValue(door.HostWall, out WallLayout hostWall);
                AddCheck(
                    report,
                    "door_fits_host_wall",
                    hostWall != null && DoorFitsHostWall(door, hostWall, tolerance),
                    "error",
                    "Door opening must lie on its host wall with enough clear wall span for its width.",
                    door.Id);
            }

            if (!staedtebau)
            {
                HashSet<string> reachable = ReachableSpaces(variant, input);
                foreach (RoomLayout room in variant.Rooms)
                {
                    bool hasRoomDoor = variant.DoorsOpenings.Any(door =>
                        door.ConnectsSpaces != null && door.ConnectsSpaces.Contains(room.Id, StringComparer.OrdinalIgnoreCase));
                    AddCheck(report, "room_has_door", hasRoomDoor, "error", "Every room must have a physical door connection.", room.Id);
                    AddCheck(
                        report,
                        "room_reachable",
                        reachable.Contains(room.Id),
                        "error",
                        IsSingleDwelling(input.Source) ? "Every room needs a route from the dwelling entry." :
                            "Every room needs a route from the corridor without passing through a bedroom or bathroom.",
                        room.Id);
                }
            }

            AddCheck(
                report,
                "stable_external_ids",
                HasStableExternalIds(variant),
                "error",
                "Generated variants and elements must expose unique stable external ids.",
                variant.VariantId);
            AddCheck(
                report,
                "generated_layers",
                HasExpectedGeneratedLayers(variant),
                "error",
                "Generated elements must use the published generated layer names.",
                variant.VariantId);
            if (validateDerivedArtifacts && validateHypergraph)
            {
                AddCheck(
                    report,
                    "hypergraph_contract",
                    HasValidHypergraph(variant),
                    "error",
                    "Variant topology must expose a valid hypergraph contract.",
                    variant.VariantId);
            }
            if (validateDerivedArtifacts)
            {
                AddCheck(
                    report,
                    "topology_matches_doors",
                    DoorNetworkBuilder.Matches(variant.Topology, variant.DoorsOpenings),
                    "error",
                    "Every physical door must have exactly one matching topology edge, with no synthetic door edges.",
                    variant.VariantId);
            }

            if (staedtebau)
            {
                ValidateStaedtebauAreaContract(report, variant, grossArea, input.Floorplate, tolerance);
            }

            bool connected = IsSingleDwelling(input.Source) && ConnectedDwellingPlanner.Enabled(input.Source.Program.Dwelling);
            bool exactMix = IsExactFloor(input.Source);
            if (exactMix)
                CheckFloorEnvelope(report, variant, input, spacePolygons);
            if (connected)
            {
                ConnectedDwellingPlanner planner = new ConnectedDwellingPlanner(input, mixPlanner);
                foreach (Diagnostic issue in planner.Check(variant))
                {
                    AddCheck(report, issue.Code, false, "error", issue.Message, issue.SourceId);
                }
            }

            if (IsStrict(input))
            {
                AddCheck(
                    report,
                    "strict_unit_mix",
                    mixPlanner.StrictCountsSatisfied(variant.Units),
                    "error",
                    "Strict target unit counts were not met.",
                    variant.VariantId);
            }

            report.Passed = report.Checks.All(c => c.Passed || !IsError(c.Severity));
            RefreshPlanLabels(variant, IsSingleDwelling(input.Source) && input.Source.Program.Dwelling?.Ensuite == true);
            // Recompute derived glazing for both generated and submitted plans.
            // Never reuse client-supplied windows after a wall edit.
            variant.Windows = report.Passed ? FacadeGlazing.Build(variant, input) : null;
            if (variant.Windows != null && (connected || exactMix))
            {
                HashSet<string> balconies = new HashSet<string>(variant.Rooms.Where(r => r.RoomType == "balcony").Select(r => r.Id));
                HashSet<string> glazed = new HashSet<string>(variant.Windows.Select(w => w.RoomId));
                foreach (RoomLayout room in variant.Rooms.Where(r => connected ? ConnectedDwellingPlanner.IsHabitable(r) :
                    RequiresDaylight(r, input.Source.Rules, input.Source.Program)))
                {
                    bool opening = glazed.Contains(room.Id) || balconies.Count > 0 && variant.DoorsOpenings.Any(d =>
                        d.ConnectsSpaces.Contains(room.Id) && d.ConnectsSpaces.Any(balconies.Contains));
                    AddCheck(report, "room_exterior_opening", opening, "error", "Provide a window or direct balcony door to this room.", room.Id);
                }
                report.Passed = report.Checks.All(c => c.Passed || !IsError(c.Severity));
                if (!report.Passed) variant.Windows = null;
            }
            variant.Validation = report;
            variant.Status = report.Passed ? "valid" : "failed";
        }

        internal static bool IsExactFloor(EngineInput input) =>
            !IsSingleDwelling(input) && !IsStaedtebau(input) &&
            string.Equals(input.GenerationSettings?.Strictness, "strict", StringComparison.OrdinalIgnoreCase) &&
            input.Program?.TargetUnitTypes?.Any(t => t?.TargetCount > 0) == true;

        private static void CheckFloorEnvelope(ValidationReport report, LayoutVariant plan, CleanedInput input, Dictionary<string, Polygon2> spaces)
        {
            const double tolerance = 0.00001;
            // A moved door can still be on its long host wall after it has
            // crossed the corner of the room it is supposed to serve.
            foreach (DoorOpening door in plan.DoorsOpenings)
            {
                if (door.ConnectsSpaces?.Count != 2 || door.Location == null) continue;
                bool Fits(string id)
                {
                    if (!spaces.TryGetValue(id, out Polygon2 p) && id != "outside") return false;
                    return PlanEdge.Union((p ?? input.Floorplate).Edges().Select(e => new PlanEdge(e.Start, e.End)))
                        .Any(e => e.Covers(door.Location, door.Width + 0.18, tolerance));
                }
                AddCheck(report, "door_clearance", door.ConnectsSpaces.All(Fits), "error",
                    "The opening and both jambs must fit the shared edge.", door.Id);
            }
            AccessInput access = input.Source.Access;
            foreach (Point2 point in access.EntryPoints.Concat(access.VerticalCoreAccess))
                AddCheck(report, "fixed_access", plan.DoorsOpenings.Any(d => d.Location?.EqualsWithin(point, tolerance) == true &&
                    plan.Corridors.Any(c => d.ConnectsSpaces?.Contains(c.Id) == true)), "error",
                    "A fixed entrance or vertical access point has moved.", "access");

            IEnumerable<PlanEdge> boundaries = plan.Rooms.SelectMany(r => PlanEdge.Ring(r.Polygon))
                .Concat(plan.Corridors.SelectMany(c => PlanEdge.Ring(c.Polygon)))
                .Concat(input.Source.FixedElements.Where(f => f.BlocksGeneration && f.Type is "core" or "stair" or "lift" or "shaft")
                    .SelectMany(f => PlanEdge.Ring(f.Polygon)));
            List<PlanEdge> expected = PlanEdge.Union(boundaries).ToList();
            List<PlanEdge> walls = PlanEdge.Union(plan.Walls.Where(w => w.Centerline?.Start != null && w.Centerline.End != null)
                .Select(w => new PlanEdge(w.Centerline.Start, w.Centerline.End))).ToList();
            bool matches = expected.Count == walls.Count && expected.Zip(walls, (a, b) => a.Vertical == b.Vertical &&
                Math.Abs(a.Axis - b.Axis) < tolerance && Math.Abs(a.Lo - b.Lo) < tolerance && Math.Abs(a.Hi - b.Hi) < tolerance).All(same => same);
            AddCheck(report, "floor_walls", matches, "error", "Align wall runs with room, core and corridor boundaries.", plan.VariantId);
        }

        // Match schedules and drawings even after a project round-trip. Room
        // IDs remain stable keys, distinct from these human-readable labels.
        private static void RefreshPlanLabels(LayoutVariant variant, bool ensuite)
        {
            HashSet<string> bedrooms = new HashSet<string>(variant.Rooms.Where(r => r.RoomType == "bedroom").Select(r => r.Id));
            HashSet<string> privateAccess = new HashSet<string>(variant.DoorsOpenings
                .Where(d => d.ConnectsSpaces.Any(bedrooms.Contains)).SelectMany(d => d.ConnectsSpaces));
            HashSet<string> halls = new HashSet<string>(variant.Rooms.Where(r => r.RoomType == "hall").Select(r => r.UnitId));
            string Title(RoomLayout room)
            {
                switch (room.RoomType)
                {
                    case "foyer": return halls.Contains(room.UnitId) ? "ENTRY" : "HALL";
                    case "living_sleeping": return "STUDIO";
                    case "bathroom": return ensuite && privateAccess.Contains(room.Id) ? "EN SUITE" : "BATH";
                    default: return (room.RoomType ?? "room").Replace('_', ' ').ToUpperInvariant();
                }
            }

            Dictionary<string, string> labels = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (IGrouping<(string Unit, string Title), RoomLayout> group in variant.Rooms.GroupBy(r => (r.UnitId, Title(r))))
            {
                int count = 0;
                foreach (RoomLayout room in group)
                {
                    string suffix = group.Count() > 1 ? " " + (++count).ToString(CultureInfo.InvariantCulture) : string.Empty;
                    room.PlanLabel = group.Key.Title + suffix;
                    labels[room.Id] = room.PlanLabel;
                }
            }
            // Submitted JSON can contain separate copies of the same room.
            foreach (RoomLayout nested in variant.Units.SelectMany(unit => unit.Rooms))
                if (labels.TryGetValue(nested.Id, out string name)) nested.PlanLabel = name;
        }

        private static void ScoreVariant(LayoutVariant variant, CleanedInput input, UnitMixPlanner mixPlanner)
        {
            double grossArea = GrossArea(input);
            double sellableArea = variant.Units.Sum(u => u.Area);
            double corridorArea = variant.Corridors.Sum(c => ToPolygon(c.Polygon).Area());
            double netGross = grossArea <= 0.0 ? 0.0 : sellableArea / grossArea;
            double efficiency = sellableArea + corridorArea <= 0.0 ? 0.0 : sellableArea / (sellableArea + corridorArea);
            double mixMatch = mixPlanner.MixMatchScore(variant.Units);
            double unitQuality = variant.Units.Count == 0 ? 0.0 : variant.Units.Average(u => u.Score);
            double daylightQuality = DaylightQuality(variant, input.Source.Rules);

            // Phase 3 owned-data priors: reward variants whose realized room adjacencies
            // match the prior. The weight is forced to zero when the flag is off, so the
            // term contributes nothing and the off-path score stays byte-identical (and
            // the prior is not even computed). No new output field is added, so the
            // serialized shape — and the frozen byte-identity hash — is unchanged.
            double adjacencyWeight = input.Source.Rules.UsePortfolioPriors ? GetWeight(input, "adjacencyMatch", 0.10) : 0.0;
            double adjacencyMatch = adjacencyWeight > 0.0
                ? AdjacencyScorer.Score(variant.Units, PortfolioPriors.Default(), input.Tolerance)
                : 0.0;

            double score =
                GetWeight(input, "efficiency", 0.30) * Clamp01(efficiency) +
                GetWeight(input, "netGrossRatio", 0.20) * Clamp01(netGross) +
                GetWeight(input, "unitMixMatch", 0.25) * Clamp01(mixMatch) +
                GetWeight(input, "unitQuality", 0.15) * Clamp01(unitQuality) +
                GetWeight(input, "daylight", 0.10) * Clamp01(daylightQuality) +
                (adjacencyWeight * Clamp01(adjacencyMatch));

            double weightTotal =
                GetWeight(input, "efficiency", 0.30) +
                GetWeight(input, "netGrossRatio", 0.20) +
                GetWeight(input, "unitMixMatch", 0.25) +
                GetWeight(input, "unitQuality", 0.15) +
                GetWeight(input, "daylight", 0.10) +
                adjacencyWeight;

            score = weightTotal <= 0.0 ? 0.0 : score / weightTotal;
            if (IsSingleDwelling(input.Source) && ConnectedDwellingPlanner.Enabled(input.Source.Program.Dwelling))
            {
                // In a single dwelling every partition tiles the same envelope.
                // Building net/gross and mix scores cannot distinguish alternatives.
                score = ConnectedDwellingPlanner.Quality(variant.Rooms, input);
            }
            if (!variant.Validation.Passed)
            {
                score *= 0.25;
            }

            variant.Metrics = new VariantMetrics
            {
                GrossArea = Round(grossArea),
                SellableArea = Round(sellableArea),
                CorridorArea = Round(corridorArea),
                NetGrossRatio = Round(netGross),
                Efficiency = Round(efficiency),
                UnitMixMatch = Round(mixMatch),
                Score = Round(score)
            };
        }

        private static int ReviewIssueCount(LayoutVariant variant)
        {
            int failedChecks = variant.Validation == null || variant.Validation.Checks == null
                ? 0
                : variant.Validation.Checks.Count(check => !check.Passed);
            int warnings = variant.Diagnostics == null
                ? 0
                : variant.Diagnostics.Count(diagnostic =>
                    string.Equals(diagnostic.Severity, "warning", StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(diagnostic.Code) ||
                        !diagnostic.Code.StartsWith("validation.", StringComparison.OrdinalIgnoreCase)));
            return failedChecks + warnings;
        }

        private static void NormalizeVariant(LayoutVariant variant, string projectId)
        {
            if (variant.Diagnostics == null)
            {
                variant.Diagnostics = new List<Diagnostic>();
            }

            variant.Units = (variant.Units ?? new List<UnitLayout>()).OrderBy(u => u.Id, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (UnitLayout unit in variant.Units)
            {
                unit.Rooms = (unit.Rooms ?? new List<RoomLayout>()).OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToList();
                if (unit.Extras != null)
                {
                    unit.Extras = unit.Extras.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToList();
                }
            }

            variant.Rooms = (variant.Rooms ?? new List<RoomLayout>()).OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToList();
            variant.Corridors = (variant.Corridors ?? new List<CorridorLayout>()).OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToList();
            variant.Walls = (variant.Walls ?? new List<WallLayout>()).OrderBy(w => w.Id, StringComparer.OrdinalIgnoreCase).ToList();
            variant.DoorsOpenings = (variant.DoorsOpenings ?? new List<DoorOpening>()).OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase).ToList();
            variant.Labels = (variant.Labels ?? new List<LabelLayout>()).OrderBy(l => l.Id, StringComparer.OrdinalIgnoreCase).ToList();
            if (variant.Unoccupied != null)
            {
                variant.Unoccupied = variant.Unoccupied.OrderBy(u => u.Id, StringComparer.OrdinalIgnoreCase).ToList();
            }

            foreach (CorridorLayout corridor in variant.Corridors)
            {
                corridor.Layer = string.IsNullOrWhiteSpace(corridor.Layer) ? LayerNames.GeneratedCorridors : corridor.Layer;
                corridor.Bounds = ToPolygon(corridor.Polygon).Bounds();
                if (corridor.Connections == null)
                {
                    corridor.Connections = new List<string>();
                    continue;
                }

                int before = corridor.Connections.Count;
                corridor.Connections = corridor.Connections
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (corridor.Connections.Count != before)
                {
                    variant.Diagnostics.Add(Diagnostic.Info(
                        "repair.corridor_connections_deduplicated",
                        "Removed duplicate or empty corridor connections.",
                        corridor.Id));
                }
            }

            foreach (UnitLayout unit in variant.Units)
            {
                unit.Layer = string.IsNullOrWhiteSpace(unit.Layer) ? LayerNames.GeneratedUnits : unit.Layer;
                unit.Bounds = ToPolygon(unit.Polygon).Bounds();
            }

            foreach (RoomLayout room in variant.Rooms)
            {
                room.Layer = string.IsNullOrWhiteSpace(room.Layer) ? LayerNames.GeneratedRooms : room.Layer;
                room.Bounds = ToPolygon(room.Polygon).Bounds();
            }

            foreach (WallLayout wall in variant.Walls)
            {
                wall.Layer = string.IsNullOrWhiteSpace(wall.Layer) ? LayerNames.GeneratedWalls : wall.Layer;
            }

            foreach (DoorOpening door in variant.DoorsOpenings)
            {
                door.Layer = string.IsNullOrWhiteSpace(door.Layer) ? LayerNames.GeneratedDoors : door.Layer;
            }

            foreach (LabelLayout label in variant.Labels)
            {
                label.Layer = string.IsNullOrWhiteSpace(label.Layer) ? LayerNames.GeneratedLabels : label.Layer;
            }

            AssignExternalIds(variant, projectId);
        }

        internal static void AssignExternalIds(LayoutVariant variant, string projectId)
        {
            string variantId = string.IsNullOrWhiteSpace(variant.VariantId) ? "variant" : variant.VariantId;
            variant.ExternalId = BuildExternalId(projectId, "variants", variantId);

            foreach (CorridorLayout corridor in variant.Corridors)
            {
                corridor.ExternalId = BuildVariantExternalId(projectId, variantId, "corridors", corridor.Id);
            }

            foreach (UnitLayout unit in variant.Units)
            {
                unit.ExternalId = BuildVariantExternalId(projectId, variantId, "units", unit.Id);
                foreach (ExtraAreaLayout extra in unit.Extras ?? new List<ExtraAreaLayout>())
                {
                    extra.ExternalId = BuildVariantExternalId(projectId, variantId, "extras", extra.Id);
                }
            }

            foreach (UnoccupiedLayout unoccupied in variant.Unoccupied ?? new List<UnoccupiedLayout>())
            {
                unoccupied.ExternalId = BuildVariantExternalId(projectId, variantId, "unoccupied", unoccupied.Id);
            }

            foreach (RoomLayout room in variant.Rooms)
            {
                room.ExternalId = BuildVariantExternalId(projectId, variantId, "rooms", room.Id);
            }

            foreach (WallLayout wall in variant.Walls)
            {
                wall.ExternalId = BuildVariantExternalId(projectId, variantId, "walls", wall.Id);
            }

            foreach (DoorOpening door in variant.DoorsOpenings)
            {
                door.ExternalId = BuildVariantExternalId(projectId, variantId, "doors", door.Id);
            }

            foreach (LabelLayout label in variant.Labels)
            {
                label.ExternalId = BuildVariantExternalId(projectId, variantId, "labels", label.Id);
            }

            if (variant.Topology == null)
            {
                return;
            }

            foreach (SpaceNode node in variant.Topology.Nodes ?? new List<SpaceNode>())
            {
                node.ExternalId = BuildVariantExternalId(projectId, variantId, "topology/nodes", node.Id);
            }

            int edgeIndex = 0;
            foreach (AdjacencyEdge edge in variant.Topology.Edges ?? new List<AdjacencyEdge>())
            {
                edgeIndex++;
                string localId = edgeIndex.ToString("000", CultureInfo.InvariantCulture) + "-" + edge.From + "-" + edge.Kind + "-" + edge.To;
                edge.ExternalId = BuildVariantExternalId(projectId, variantId, "topology/edges", localId);
            }

            if (variant.Topology.Hypergraph == null)
            {
                return;
            }

            foreach (HypergraphNode node in variant.Topology.Hypergraph.Nodes ?? new List<HypergraphNode>())
            {
                node.ExternalId = BuildVariantExternalId(projectId, variantId, "topology/hypergraph/nodes", node.Id);
            }

            foreach (Hyperedge edge in variant.Topology.Hypergraph.Hyperedges ?? new List<Hyperedge>())
            {
                edge.ExternalId = BuildVariantExternalId(projectId, variantId, "topology/hypergraph/hyperedges", edge.Id);
            }

            foreach (HypergraphIncidence incidence in variant.Topology.Hypergraph.Incidence ?? new List<HypergraphIncidence>())
            {
                incidence.ExternalId = BuildVariantExternalId(projectId, variantId, "topology/hypergraph/incidence", incidence.Id);
            }
        }

        private static string BuildVariantExternalId(string projectId, string variantId, string category, string localId)
        {
            return BuildExternalId(projectId, "variants", variantId) + "/" + category + "/" + EscapeSegment(localId);
        }

        private static string BuildExternalId(string projectId, string category, string localId)
        {
            string resolvedProjectId = string.IsNullOrWhiteSpace(projectId) ? "project" : projectId;
            string resolvedLocalId = string.IsNullOrWhiteSpace(localId) ? "item" : localId;
            return "fp://" + EscapeSegment(resolvedProjectId) + "/" + category + "/" + EscapeSegment(resolvedLocalId);
        }

        private static string EscapeSegment(string value)
        {
            return Uri.EscapeDataString(value ?? string.Empty);
        }

        private static void AddDiagnosticsFromValidation(LayoutVariant variant)
        {
            foreach (ValidationCheck check in variant.Validation.Checks.Where(c => !c.Passed))
            {
                string code = "validation." + check.Name;
                if (IsError(check.Severity))
                {
                    variant.Diagnostics.Add(Diagnostic.Error(code, check.Reason, check.SourceId));
                }
                else
                {
                    variant.Diagnostics.Add(Diagnostic.Warning(code, check.Reason, check.SourceId));
                }
            }
        }

        private static bool HasStableExternalIds(LayoutVariant variant)
        {
            List<string> externalIds = new List<string> { variant.ExternalId };
            externalIds.AddRange(variant.Corridors.Select(c => c.ExternalId));
            externalIds.AddRange(variant.Units.Select(u => u.ExternalId));
            externalIds.AddRange(variant.Rooms.Select(r => r.ExternalId));
            externalIds.AddRange(variant.Walls.Select(w => w.ExternalId));
            externalIds.AddRange(variant.DoorsOpenings.Select(d => d.ExternalId));
            externalIds.AddRange(variant.Labels.Select(l => l.ExternalId));
            if (variant.Topology != null)
            {
                externalIds.AddRange((variant.Topology.Nodes ?? new List<SpaceNode>()).Select(n => n.ExternalId));
                externalIds.AddRange((variant.Topology.Edges ?? new List<AdjacencyEdge>()).Select(e => e.ExternalId));
                if (variant.Topology.Hypergraph != null)
                {
                    externalIds.AddRange((variant.Topology.Hypergraph.Nodes ?? new List<HypergraphNode>()).Select(n => n.ExternalId));
                    externalIds.AddRange((variant.Topology.Hypergraph.Hyperedges ?? new List<Hyperedge>()).Select(e => e.ExternalId));
                    externalIds.AddRange((variant.Topology.Hypergraph.Incidence ?? new List<HypergraphIncidence>()).Select(i => i.ExternalId));
                }
            }

            List<string> required = externalIds.Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
            return required.Count == externalIds.Count &&
                required.All(id => id.StartsWith("fp://", StringComparison.Ordinal)) &&
                required.Count == required.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }

        private static bool HasValidHypergraph(LayoutVariant variant)
        {
            return variant.Topology != null &&
                variant.Topology.Hypergraph != null &&
                HypergraphBuilder.Validate(variant.Topology.Hypergraph).Count == 0;
        }

        private static bool ValidWallGeometry(WallLayout wall, Polygon2 floorplate, double tolerance)
        {
            if (wall == null || wall.Centerline == null || wall.Centerline.Start == null ||
                wall.Centerline.End == null || wall.Thickness <= 0.0)
            {
                return false;
            }

            Point2 start = wall.Centerline.Start;
            Point2 end = wall.Centerline.End;
            bool axisAligned = Math.Abs(start.X - end.X) <= tolerance || Math.Abs(start.Y - end.Y) <= tolerance;
            return axisAligned && start.DistanceTo(end) > tolerance &&
                GeometryPredicates.ContainsPoint(floorplate, start, tolerance, true) &&
                GeometryPredicates.ContainsPoint(floorplate, end, tolerance, true);
        }

        private static void ValidateStaedtebauAreaContract(
            ValidationReport report,
            LayoutVariant variant,
            double grossArea,
            Polygon2 floorplate,
            double tolerance)
        {
            foreach (UnoccupiedLayout unoccupied in variant.Unoccupied ?? new List<UnoccupiedLayout>())
            {
                Polygon2 polygon = ToPolygon(unoccupied.Polygon);
                AddCheck(
                    report,
                    "unoccupied_area_matches_polygon",
                    Math.Abs(unoccupied.Area - polygon.Area()) <= Math.Max(tolerance, unoccupied.Area * 0.0001),
                    "error",
                    "Stored unoccupied area must match its polygon-derived area.",
                    unoccupied.Id);
                AddCheck(
                    report,
                    "unoccupied_bounds_match_polygon",
                    BoundsMatch(unoccupied.Bounds, polygon.Bounds(), tolerance),
                    "error",
                    "Stored unoccupied bounds must match its polygon-derived bounds.",
                    unoccupied.Id);
                AddCheck(
                    report,
                    "unoccupied_inside_floorplate",
                    GeometryPredicates.ContainsPolygon(floorplate, polygon, tolerance),
                    "error",
                    "Unoccupied geometry must remain inside the floorplate.",
                    unoccupied.Id);
            }

            FloorAreaSummary summary = variant.Summary;
            bool hasSummary = summary != null && summary.Reconciliation != null;
            AddCheck(
                report,
                "staedtebau_summary_present",
                hasSummary,
                "error",
                "Städtebau variants must include an area reconciliation summary.",
                variant.VariantId);
            if (!hasSummary)
            {
                return;
            }

            double right = summary.FacadeArea + summary.CoreArea + summary.CorridorNetArea +
                variant.Units.Sum(unit => unit.Area) + summary.InnerUnoccupiedArea + summary.OtherUnassignedArea;
            bool valuesMatch = Math.Abs(summary.ExternalGrossArea - grossArea) <= tolerance &&
                Math.Abs(summary.Reconciliation.LeftSide - summary.ExternalGrossArea) <= tolerance &&
                Math.Abs(summary.Reconciliation.RightSide - right) <= tolerance &&
                Math.Abs(summary.Reconciliation.Difference - Math.Abs(summary.ExternalGrossArea - right)) <= tolerance;
            AddCheck(
                report,
                "staedtebau_summary_reconciles",
                valuesMatch && summary.Reconciliation.Passed &&
                    summary.Reconciliation.Difference <= summary.Reconciliation.Tolerance + tolerance,
                "error",
                "Städtebau area categories and stored reconciliation values must agree with current geometry.",
                variant.VariantId);
        }

        private static bool HasExpectedGeneratedLayers(LayoutVariant variant)
        {
            return variant.Units.All(u => string.Equals(u.Layer, LayerNames.GeneratedUnits, StringComparison.Ordinal)) &&
                variant.Rooms.All(r => string.Equals(r.Layer, LayerNames.GeneratedRooms, StringComparison.Ordinal)) &&
                variant.Corridors.All(c => string.Equals(c.Layer, LayerNames.GeneratedCorridors, StringComparison.Ordinal)) &&
                variant.Walls.All(w => string.Equals(w.Layer, LayerNames.GeneratedWalls, StringComparison.Ordinal)) &&
                variant.DoorsOpenings.All(d => string.Equals(d.Layer, LayerNames.GeneratedDoors, StringComparison.Ordinal)) &&
                variant.Labels.All(l => string.Equals(l.Layer, LayerNames.GeneratedLabels, StringComparison.Ordinal));
        }

        private static void AddOutputValidationSummary(EngineOutput output)
        {
            foreach (string name in output.Variants
                .SelectMany(v => v.Validation.Checks)
                .Where(c => !c.Passed && IsError(c.Severity))
                .Select(c => c.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                output.Diagnostics.Add(Diagnostic.Error("validation." + name, "One or more variants failed the " + name + " validation check.", "variants"));
            }
        }

        private static void AddVariantGenerationDiagnosticSummary(EngineOutput output, bool includeWarnings)
        {
            var groupedDiagnostics = output.Variants
                .SelectMany(v => v.Diagnostics)
                .Where(d => d.Code != null && d.Code.StartsWith("generation.", StringComparison.OrdinalIgnoreCase))
                .Where(d => IsError(d.Severity) || (includeWarnings && string.Equals(d.Severity, "warning", StringComparison.OrdinalIgnoreCase)))
                .GroupBy(d => d.Code, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            foreach (IGrouping<string, Diagnostic> group in groupedDiagnostics)
            {
                if (output.Diagnostics.Any(d => string.Equals(d.Code, group.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                Diagnostic first = group.First();
                string message = group.Count() == output.Variants.Count
                    ? "All generated variants reported: " + first.Message
                    : group.Count().ToString(CultureInfo.InvariantCulture) + " generated variant(s) reported: " + first.Message;

                if (IsError(first.Severity))
                {
                    output.Diagnostics.Add(Diagnostic.Error(first.Code, message, "variants"));
                }
                else
                {
                    output.Diagnostics.Add(Diagnostic.Warning(first.Code, message, "variants"));
                }
            }
        }

        private static void EnsureDefaults(EngineInput input, List<Diagnostic> diagnostics)
        {
            if (input.GenerationSettings == null) input.GenerationSettings = new GenerationSettings();
            if (input.Project == null) input.Project = new ProjectInfo();
            if (string.IsNullOrWhiteSpace(input.Project.Id)) input.Project.Id = "project";
            if (string.IsNullOrWhiteSpace(input.Project.Name)) input.Project.Name = "Floor Plan Generation Project";
            if (string.IsNullOrWhiteSpace(input.Project.Units)) input.Project.Units = "m";
            if (input.Project.Tolerance <= 0.0 || double.IsNaN(input.Project.Tolerance) || double.IsInfinity(input.Project.Tolerance))
            {
                input.Project.Tolerance = 0.01;
                diagnostics.Add(Diagnostic.Warning("input.default_tolerance", "Project tolerance was invalid and was reset to 0.01.", input.Project.Id));
            }

            if (input.Floorplate == null) input.Floorplate = new FloorplateInput();
            if (input.Floorplate.Outer == null) input.Floorplate.Outer = new PolygonInput();
            if (input.Floorplate.Holes == null) input.Floorplate.Holes = new List<PolygonInput>();
            if (input.Floorplate.Outer.Points == null) input.Floorplate.Outer.Points = new List<Point2>();

            if (input.FixedElements == null) input.FixedElements = new List<FixedElementInput>();
            input.FixedElements = input.FixedElements.Where(f => f != null).ToList();
            foreach (FixedElementInput fixedElement in input.FixedElements)
            {
                if (fixedElement.Polygon == null) fixedElement.Polygon = new PolygonInput();
                if (fixedElement.Polygon.Points == null) fixedElement.Polygon.Points = new List<Point2>();
                if (string.IsNullOrWhiteSpace(fixedElement.Type)) fixedElement.Type = "fixed";
            }

            if (input.Access == null) input.Access = new AccessInput();
            if (input.Access.EntryPoints == null) input.Access.EntryPoints = new List<Point2>();
            if (input.Access.VerticalCoreAccess == null) input.Access.VerticalCoreAccess = new List<Point2>();
            if (input.Access.CorridorStartPoints == null) input.Access.CorridorStartPoints = new List<Point2>();
            if (input.Access.CorridorEndPoints == null) input.Access.CorridorEndPoints = new List<Point2>();
            if (input.Access.CorridorCenterlines == null) input.Access.CorridorCenterlines = new List<LineInput>();
            input.Access.CorridorCenterlines = input.Access.CorridorCenterlines.Where(l => l != null).ToList();
            foreach (LineInput line in input.Access.CorridorCenterlines)
            {
                if (line.Start == null) line.Start = new Point2();
                if (line.End == null) line.End = new Point2();
            }

            if (input.Facade == null) input.Facade = new FacadeInput();
            if (input.Facade.Segments == null) input.Facade.Segments = new List<FacadeSegmentInput>();
            input.Facade.Segments = input.Facade.Segments.Where(s => s != null).ToList();
            foreach (FacadeSegmentInput segment in input.Facade.Segments)
            {
                if (segment.Start == null) segment.Start = new Point2();
                if (segment.End == null) segment.End = new Point2();
            }

            if (input.Facade.DaylightCapableEdges == null) input.Facade.DaylightCapableEdges = new List<string>();
            if (input.Facade.NonDaylightEdges == null) input.Facade.NonDaylightEdges = new List<string>();

            if (input.Program == null) input.Program = new ProgramBrief();
            if (input.Program.TargetUnitTypes == null) input.Program.TargetUnitTypes = new List<UnitTypeTarget>();
            input.Program.TargetUnitTypes = input.Program.TargetUnitTypes.Where(t => t != null).ToList();
            if (IsStaedtebau(input) && input.Program.TargetUnitTypes.Count == 0)
            {
                input.Program.TargetUnitTypes.Add(NewStaedtebauTarget("1z", 3.50, 23.0, 26.0, 30.0));
                input.Program.TargetUnitTypes.Add(NewStaedtebauTarget("2z", 5.00, 35.0, 45.0, 55.0));
                input.Program.TargetUnitTypes.Add(NewStaedtebauTarget("3z", 6.25, 55.0, 70.0, 85.0));
                diagnostics.Add(Diagnostic.Info(
                    "staedtebau.default_types",
                    "Applied the default 1Z, 2Z and 3Z façade-width and gross-area constraints.",
                    "program.targetUnitTypes"));
            }
            if (input.Program.RoomTypes == null) input.Program.RoomTypes = new List<RoomTypeRule>();
            input.Program.RoomTypes = input.Program.RoomTypes
                .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Type))
                .ToList();
            foreach (RoomTypeRule rule in input.Program.RoomTypes)
            {
                bool ruleClamped = false;
                if (rule.MinWidth < 0.0 || double.IsNaN(rule.MinWidth)) { rule.MinWidth = 0.0; ruleClamped = true; }
                if (rule.MinDepth < 0.0 || double.IsNaN(rule.MinDepth)) { rule.MinDepth = 0.0; ruleClamped = true; }
                if (rule.MinArea < 0.0 || double.IsNaN(rule.MinArea)) { rule.MinArea = 0.0; ruleClamped = true; }
                if (rule.MaxAspect < 0.0 || double.IsNaN(rule.MaxAspect)) { rule.MaxAspect = 0.0; ruleClamped = true; }
                if (ruleClamped)
                {
                    diagnostics.Add(Diagnostic.Warning(
                        "input.room_type_rule_clamped",
                        "Room-type rule '" + rule.Type + "' had negative or non-numeric bounds; the offending values were reset to 0.",
                        rule.Type));
                }
            }

            if (input.Rules == null) input.Rules = new RuleSet();
            if (input.Rules.MinCorridorWidth <= 0.0) input.Rules.MinCorridorWidth = 1.8;
            if (input.Rules.MinRoomWidth <= 0.0) input.Rules.MinRoomWidth = 2.4;
            if (input.Rules.MinRoomDepth <= 0.0) input.Rules.MinRoomDepth = 2.4;
            if (input.Rules.DoorWidth <= 0.0) input.Rules.DoorWidth = 0.9;
            if (input.Rules.MinUnitArea <= 0.0) input.Rules.MinUnitArea = 25.0;
            if (IsStaedtebau(input) && input.Program.TargetUnitTypes.Count > 0)
            {
                double minimumTypeArea = input.Program.TargetUnitTypes.Min(t => t.MinArea);
                if (input.Rules.MinUnitArea > minimumTypeArea)
                {
                    input.Rules.MinUnitArea = minimumTypeArea;
                    diagnostics.Add(Diagnostic.Info(
                        "staedtebau.min_unit_area_lowered",
                        "Lowered the global minimum unit area to the smallest configured Städtebau type minimum.",
                        "rules.minUnitArea"));
                }
            }
            if (input.Rules.GridModule < 0.0 || double.IsNaN(input.Rules.GridModule) ||
                double.IsInfinity(input.Rules.GridModule))
            {
                input.Rules.GridModule = 0.0;
                diagnostics.Add(Diagnostic.Warning(
                    "input.default_grid_module",
                    "Grid module was invalid and was reset to 0, which disables grid snapping.",
                    "rules.gridModule"));
            }

            if (input.GenerationSettings.VariantCount <= 0) input.GenerationSettings.VariantCount = 1;
            if (input.GenerationSettings.VariantCount > 20) input.GenerationSettings.VariantCount = 20;
            if (string.IsNullOrWhiteSpace(input.GenerationSettings.Strictness)) input.GenerationSettings.Strictness = "balanced";
            if (input.GenerationSettings.ScoringWeights == null)
            {
                input.GenerationSettings.ScoringWeights =
                    new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            }
            if (input.Staedtebau == null) input.Staedtebau = new StaedtebauSettings();
            NormalizeScoringWeights(input.GenerationSettings, diagnostics);
        }

        // The full set of keys ScoreVariant reads through GetWeight; keep in sync with it.
        private static readonly HashSet<string> KnownScoringWeightKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "adjacencyMatch", "daylight", "efficiency", "netGrossRatio", "unitMixMatch", "unitQuality"
        };

        private const string KnownScoringWeightList = "adjacencyMatch, daylight, efficiency, netGrossRatio, unitMixMatch, unitQuality";

        // JSON deserialization replaces the schema's case-insensitive weights dictionary with a
        // case-sensitive one, so this rebuild is what actually makes "Efficiency" == "efficiency".
        // Every key the scorer will silently skip is reported here instead of vanishing.
        private static void NormalizeScoringWeights(GenerationSettings settings, List<Diagnostic> diagnostics)
        {
            // Negative and non-finite values are already rejected by the input contract,
            // so only unrecognized keys can still vanish silently — report those.
            List<string> orderedKeys = settings.ScoringWeights.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            Dictionary<string, double> normalized = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in orderedKeys)
            {
                if (!normalized.ContainsKey(key))
                {
                    normalized[key] = settings.ScoringWeights[key];
                }

                if (!KnownScoringWeightKeys.Contains(key))
                {
                    diagnostics.Add(Diagnostic.Warning(
                        "input.unknown_scoring_weight",
                        "Scoring weight '" + key + "' is not a scored metric and is ignored. Scored metrics: " + KnownScoringWeightList + ".",
                        key));
                }
            }

            settings.ScoringWeights = normalized;
        }

        private static UnitTypeTarget NewStaedtebauTarget(
            string type,
            double minimumFacadeWidth,
            double minimumArea,
            double targetArea,
            double maximumArea)
        {
            return new UnitTypeTarget
            {
                Type = type,
                MinFacadeWidth = minimumFacadeWidth,
                MinArea = minimumArea,
                TargetArea = targetArea,
                MaxArea = maximumArea,
                Weight = 1.0
            };
        }

        private static bool HasRequiredUnitDoor(
            UnitLayout unit,
            IReadOnlyList<DoorOpening> doors,
            IReadOnlyList<CorridorLayout> corridors,
            EngineInput input)
        {
            if (IsStaedtebau(input))
            {
                return doors.Any(door => door.ConnectsSpaces != null &&
                    door.ConnectsSpaces.Contains(unit.Id, StringComparer.OrdinalIgnoreCase));
            }

            HashSet<string> roomIds = new HashSet<string>(unit.Rooms.Select(room => room.Id), StringComparer.OrdinalIgnoreCase);
            if (IsSingleDwelling(input))
            {
                return doors.Any(door => door.ConnectsSpaces != null &&
                    door.ConnectsSpaces.Contains("outside", StringComparer.OrdinalIgnoreCase) &&
                    door.ConnectsSpaces.Any(roomIds.Contains));
            }

            HashSet<string> corridorIds = new HashSet<string>(corridors.Select(corridor => corridor.Id), StringComparer.OrdinalIgnoreCase);
            return doors.Any(door => door.ConnectsSpaces != null &&
                door.ConnectsSpaces.Any(roomIds.Contains) &&
                door.ConnectsSpaces.Any(corridorIds.Contains));
        }

        private static HashSet<string> ReachableSpaces(LayoutVariant variant, CleanedInput input)
        {
            HashSet<string> reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Queue<string> pending = new Queue<string>();
            Dictionary<string, HashSet<string>> adjacency = new Dictionary<string, HashSet<string>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (DoorOpening door in variant.DoorsOpenings.Where(item =>
                item.ConnectsSpaces != null && item.ConnectsSpaces.Count == 2 &&
                item.ConnectsSpaces.All(space => !string.IsNullOrWhiteSpace(space))))
            {
                AddDoorNeighbor(adjacency, door.ConnectsSpaces[0], door.ConnectsSpaces[1]);
                AddDoorNeighbor(adjacency, door.ConnectsSpaces[1], door.ConnectsSpaces[0]);
            }
            HashSet<string> terminal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!IsSingleDwelling(input.Source))
                terminal.UnionWith(variant.Rooms.Where(RoomTemplateGenerator.PrivateRoom).Select(room => room.Id));
            IEnumerable<string> starts = IsSingleDwelling(input.Source)
                ? new[] { "outside" }
                : variant.Corridors
                    .Where(corridor => CorridorHasExit(corridor, input))
                    .Select(corridor => corridor.Id);
            foreach (string start in starts)
            {
                if (reachable.Add(start))
                {
                    pending.Enqueue(start);
                }
            }

            while (pending.Count > 0)
            {
                string current = pending.Dequeue();
                if (!adjacency.TryGetValue(current, out HashSet<string> neighbors))
                {
                    continue;
                }

                foreach (string connected in neighbors)
                {
                    if (reachable.Add(connected) && !terminal.Contains(connected))
                    {
                        pending.Enqueue(connected);
                    }
                }
            }

            return reachable;
        }

        private static void AddDoorNeighbor(
            IDictionary<string, HashSet<string>> adjacency,
            string from,
            string to)
        {
            if (!adjacency.TryGetValue(from, out HashSet<string> neighbors))
            {
                neighbors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                adjacency[from] = neighbors;
            }
            neighbors.Add(to);
        }

        private static bool CorridorHasExit(CorridorLayout corridor, CleanedInput input)
        {
            Polygon2 polygon = ToPolygon(corridor.Polygon);
            bool touchesExterior = GeometryPredicates.SharedBoundaryLength(
                polygon,
                input.Floorplate,
                input.Tolerance) > input.Tolerance;
            bool touchesCore = input.FixedElements
                .Where(element => element.BlocksGeneration)
                .Any(element => GeometryPredicates.SharedBoundaryLength(polygon, element.Polygon, input.Tolerance) > input.Tolerance);
            IEnumerable<Point2> accessPoints = input.Source.Access.EntryPoints
                .Concat(input.Source.Access.VerticalCoreAccess)
                .Concat(input.Source.Access.CorridorStartPoints)
                .Concat(input.Source.Access.CorridorEndPoints);
            return touchesExterior || touchesCore ||
                accessPoints.Any(point => GeometryPredicates.ContainsPoint(polygon, point, input.Tolerance, true));
        }

        private static Dictionary<string, Polygon2> BuildSpacePolygonIndex(LayoutVariant variant)
        {
            Dictionary<string, Polygon2> spaces = new Dictionary<string, Polygon2>(StringComparer.OrdinalIgnoreCase);
            foreach (UnitLayout unit in variant.Units)
            {
                spaces[unit.Id] = ToPolygon(unit.Polygon);
            }
            foreach (RoomLayout room in variant.Rooms)
            {
                spaces[room.Id] = ToPolygon(room.Polygon);
            }
            foreach (CorridorLayout corridor in variant.Corridors)
            {
                spaces[corridor.Id] = ToPolygon(corridor.Polygon);
            }
            return spaces;
        }

        private static bool DoorConnectsPhysicalSpaces(
            DoorOpening door,
            IReadOnlyDictionary<string, Polygon2> spaces,
            Polygon2 floorplate,
            double tolerance)
        {
            string firstId = door.ConnectsSpaces[0];
            string secondId = door.ConnectsSpaces[1];
            bool firstOutside = string.Equals(firstId, "outside", StringComparison.OrdinalIgnoreCase);
            bool secondOutside = string.Equals(secondId, "outside", StringComparison.OrdinalIgnoreCase);
            if (firstOutside || secondOutside)
            {
                string insideId = firstOutside ? secondId : firstId;
                return spaces.TryGetValue(insideId, out Polygon2 inside) &&
                    IsPointOnPolygonBoundary(inside, door.Location, tolerance) &&
                    IsPointOnPolygonBoundary(floorplate, door.Location, tolerance);
            }

            return spaces.TryGetValue(firstId, out Polygon2 first) &&
                spaces.TryGetValue(secondId, out Polygon2 second) &&
                GeometryPredicates.SharedBoundaryLength(first, second, tolerance) + tolerance >= door.Width &&
                IsPointOnPolygonBoundary(first, door.Location, tolerance) &&
                IsPointOnPolygonBoundary(second, door.Location, tolerance);
        }

        private static bool IsPointOnPolygonBoundary(Polygon2 polygon, Point2 point, double tolerance)
        {
            return polygon.Edges().Any(edge => GeometryPredicates.OnSegment(edge.Start, edge.End, point, tolerance));
        }

        private static bool DoorFitsHostWall(DoorOpening door, WallLayout wall, double tolerance)
        {
            if (door == null || door.Location == null || wall == null || wall.Centerline == null ||
                wall.Centerline.Start == null || wall.Centerline.End == null || door.Width <= 0.0)
            {
                return false;
            }

            Point2 start = wall.Centerline.Start;
            Point2 end = wall.Centerline.End;
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double lengthSquared = dx * dx + dy * dy;
            if (lengthSquared <= tolerance * tolerance)
            {
                return false;
            }

            double length = Math.Sqrt(lengthSquared);
            double projection = ((door.Location.X - start.X) * dx + (door.Location.Y - start.Y) * dy) / lengthSquared;
            double closestX = start.X + projection * dx;
            double closestY = start.Y + projection * dy;
            double distance = Math.Sqrt(
                (door.Location.X - closestX) * (door.Location.X - closestX) +
                (door.Location.Y - closestY) * (door.Location.Y - closestY));
            double along = projection * length;
            double halfWidth = door.Width * 0.5;
            return distance <= Math.Max(tolerance, 0.02) &&
                along + tolerance >= halfWidth &&
                length - along + tolerance >= halfWidth;
        }

        private static void AddCheck(ValidationReport report, string name, bool passed, string severity, string reason, string sourceId)
        {
            report.Checks.Add(new ValidationCheck
            {
                Name = name,
                Passed = passed,
                Severity = severity,
                Reason = passed ? string.Empty : reason,
                SourceId = sourceId ?? string.Empty
            });
        }

        private static bool RequiresDaylight(RoomLayout room, RuleSet rules, ProgramBrief program = null)
        {
            string roomType = room.RoomType ?? string.Empty;
            bool bedroom = roomType.IndexOf("bedroom", StringComparison.OrdinalIgnoreCase) >= 0;
            bool living = roomType.IndexOf("living", StringComparison.OrdinalIgnoreCase) >= 0;
            RoomTypeRule roomRule = FindRoomRule(program, roomType);
            return (roomRule != null && roomRule.RequiresDaylight) ||
                (bedroom && rules.RequireDaylightForBedrooms) ||
                (living && rules.RequireDaylightForLiving);
        }

        private static RoomTypeRule FindRoomRule(ProgramBrief program, string roomType)
        {
            if (program == null || program.RoomTypes == null || string.IsNullOrWhiteSpace(roomType))
            {
                return null;
            }

            RoomTypeRule exact = program.RoomTypes.FirstOrDefault(rule => rule != null &&
                string.Equals(rule.Type, roomType, StringComparison.OrdinalIgnoreCase));
            return exact ?? program.RoomTypes.FirstOrDefault(rule => rule != null && !string.IsNullOrWhiteSpace(rule.Type) &&
                roomType.IndexOf(rule.Type, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static double DaylightQuality(LayoutVariant variant, RuleSet rules)
        {
            List<RoomLayout> required = variant.Rooms.Where(r => RequiresDaylight(r, rules)).ToList();
            if (required.Count == 0)
            {
                return 1.0;
            }

            return required.Count(r => r.Daylight) / (double)required.Count;
        }

        private static Polygon2 ToPolygon(PolygonInput input)
        {
            if (input == null || input.Points == null)
            {
                return new Polygon2();
            }

            List<Point2> points = input.Points.Where(p => p != null).Select(p => p.Clone()).ToList();
            if (points.Count > 1 && points[0].EqualsWithin(points[points.Count - 1], 1e-9))
            {
                points.RemoveAt(points.Count - 1);
            }

            return new Polygon2(input.Id, points);
        }

        private static bool BoundsMatch(Bounds2 stored, Bounds2 measured, double tolerance)
        {
            return stored != null && measured != null &&
                Math.Abs(stored.MinX - measured.MinX) <= tolerance &&
                Math.Abs(stored.MinY - measured.MinY) <= tolerance &&
                Math.Abs(stored.MaxX - measured.MaxX) <= tolerance &&
                Math.Abs(stored.MaxY - measured.MaxY) <= tolerance;
        }

        private static double GrossArea(CleanedInput input)
        {
            return Math.Max(0.0, input.Floorplate.Area() - input.Holes.Sum(h => h.Area()));
        }

        private static EngineMetadata BuildMetadata(EngineInput input, CleanedInput cleaned)
        {
            EngineMetadata metadata = new EngineMetadata();
            if (input == null)
            {
                return metadata;
            }

            if (input.Project != null)
            {
                metadata.ProjectUnits = string.IsNullOrWhiteSpace(input.Project.Units) ? "m" : input.Project.Units;
                metadata.Tolerance = input.Project.Tolerance;
                metadata.Seed = input.Project.Seed;
            }

            if (input.GenerationSettings != null)
            {
                metadata.GenerationSettings = new GenerationSettingsSummary
                {
                    VariantCount = input.GenerationSettings.VariantCount,
                    TimeLimitMilliseconds = input.GenerationSettings.TimeLimitMilliseconds,
                    Strictness = string.IsNullOrWhiteSpace(input.GenerationSettings.Strictness) ? "balanced" : input.GenerationSettings.Strictness,
                    WeightedVariation = input.GenerationSettings.WeightedVariation,
                    LayoutMode = string.IsNullOrWhiteSpace(input.GenerationSettings.LayoutMode) ? "multi_unit" : input.GenerationSettings.LayoutMode,
                    ScoringWeights = input.GenerationSettings.ScoringWeights != null
                        ? new Dictionary<string, double>(input.GenerationSettings.ScoringWeights, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                };
                if (IsStaedtebau(input))
                {
                    metadata.Layers["unoccupied"] = LayerNames.GeneratedUnoccupied;
                }
            }

            if (cleaned != null && cleaned.Floorplate != null && cleaned.Floorplate.Count > 0)
            {
                double grossArea = GrossArea(cleaned);
                double holeArea = cleaned.Holes.Sum(h => h.Area());
                double blockingArea = cleaned.FixedElements.Where(f => f.BlocksGeneration).Sum(f => f.Polygon.Area());
                metadata.Floorplate = new FloorplateSummary
                {
                    Bounds = cleaned.Floorplate.Bounds(),
                    GrossArea = Round(grossArea),
                    HoleArea = Round(holeArea),
                    BlockingFixedElementArea = Round(blockingArea),
                    UsableArea = Round(Math.Max(0.0, grossArea - blockingArea))
                };
            }

            return metadata;
        }

        private static double GetWeight(CleanedInput input, string key, double fallback)
        {
            double value;
            if (input.Source.GenerationSettings.ScoringWeights != null &&
                input.Source.GenerationSettings.ScoringWeights.TryGetValue(key, out value) &&
                value >= 0.0)
            {
                return value;
            }

            return fallback;
        }

        private static bool IsStrict(CleanedInput input)
        {
            return string.Equals(input.Source.GenerationSettings.Strictness, "strict", StringComparison.OrdinalIgnoreCase);
        }

        private static string ConfiguredRuleSeverity(CleanedInput input)
        {
            string strictness = input.Source.GenerationSettings.Strictness ?? "balanced";
            if (string.Equals(strictness, "strict", StringComparison.OrdinalIgnoreCase))
            {
                return "error";
            }

            return string.Equals(strictness, "relaxed", StringComparison.OrdinalIgnoreCase) ? "info" : "warning";
        }

        private static bool HasErrors(IEnumerable<Diagnostic> diagnostics)
        {
            return diagnostics.Any(d => IsError(d.Severity));
        }

        private static bool IsError(string severity)
        {
            return string.Equals(severity, "error", StringComparison.OrdinalIgnoreCase);
        }

        private static double Clamp01(double value)
        {
            if (value < 0.0) return 0.0;
            if (value > 1.0) return 1.0;
            return value;
        }

        private static double Round(double value)
        {
            return Math.Round(value, 4, MidpointRounding.AwayFromZero);
        }

        private static string ResolveProjectId(EngineInput input)
        {
            if (input == null || input.Project == null || string.IsNullOrWhiteSpace(input.Project.Id))
            {
                return "project";
            }

            return input.Project.Id;
        }
    }
}
