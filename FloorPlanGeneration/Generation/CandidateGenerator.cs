using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using FloorPlanGeneration.Topology;
using FloorPlanGeneration.Generation.Staedtebau;

namespace FloorPlanGeneration.Generation
{
    internal sealed partial class CandidateGenerator
    {
        private readonly CleanedInput _input;
        private readonly UnitMixPlanner _mixPlanner;
        private readonly RoomTemplateGenerator _roomGenerator;
        private readonly bool _includeHypergraph;
        // Four square matrices plus the node/edge incidence matrix are kept
        // for every variant until serialization. Bound the whole request.
        private long _remainingCells = 16_000_000;
        private readonly double _tolerance;
        private readonly HashSet<string> _reportedCenterlines = new HashSet<string>(StringComparer.Ordinal);

        public CandidateGenerator(CleanedInput input, bool includeHypergraph = true)
        {
            _input = input;
            _includeHypergraph = includeHypergraph;
            _mixPlanner = new UnitMixPlanner(input.Source.Program);
            _roomGenerator = new RoomTemplateGenerator(input);
            _tolerance = input.Tolerance;
            Diagnostics = new List<Diagnostic>();
        }

        public UnitMixPlanner MixPlanner
        {
            get { return _mixPlanner; }
        }

        public List<Diagnostic> Diagnostics { get; private set; }

        public List<LayoutVariant> Generate()
        {
            int requested = _input.Source.GenerationSettings != null ? _input.Source.GenerationSettings.VariantCount : 8;
            requested = Math.Max(1, Math.Min(20, requested));
            int timeLimitMilliseconds = _input.Source.GenerationSettings != null ? _input.Source.GenerationSettings.TimeLimitMilliseconds : 1000;
            timeLimitMilliseconds = Math.Max(1, timeLimitMilliseconds);
            int workBudget = Math.Max(1, Math.Min(requested, timeLimitMilliseconds / 50));
            bool singleDwelling = FloorPlanEngine.IsSingleDwelling(_input.Source);
            bool staedtebau = FloorPlanEngine.IsStaedtebau(_input.Source);
            List<LayoutVariant> variants = new List<LayoutVariant>();

            if (singleDwelling && ConnectedDwellingPlanner.Enabled(_input.Source.Program.Dwelling))
            {
                ConnectedDwellingPlanner planner = new ConnectedDwellingPlanner(_input, _mixPlanner);
                variants = planner.Generate(workBudget, Diagnostics);
                for (int index = 0; index < variants.Count; index++)
                {
                    LayoutVariant candidate = variants[index];
                    candidate.VariantId = "variant-" + (index + 1).ToString("00", CultureInfo.InvariantCulture);
                    candidate.Seed = CombineSeed(_input.Source.Project.Seed, index);
                    candidate.Topology = BuildTopology(candidate, null);
                    if (_remainingCells < 0) break;
                }
            }
            else
            {
                for (int i = 0; i < workBudget; i++)
                {
                    int seed = CombineSeed(_input.Source.Project.Seed, i);
                    SeededRandom random = new SeededRandom(seed);
                    List<Diagnostic> diagnostics = new List<Diagnostic>();
                    LayoutVariant variant;
                    if (staedtebau)
                    {
                        StaedtebauGenerator generator = new StaedtebauGenerator(_input, BuildTopology);
                        variant = generator.BuildVariant(i);
                    }
                    else if (singleDwelling)
                    {
                        variant = BuildDwellingVariant(i, seed, random, diagnostics);
                    }
                    else
                    {
                        CorridorStrategy corridor = TryResolveCorridor(i, random, diagnostics);
                        variant = BuildVariant(i, seed, corridor, random, diagnostics);
                    }

                    variants.Add(variant);
                    if (_remainingCells < 0) break;
                }
            }

            if (workBudget < requested)
            {
                Diagnostics.Add(Diagnostic.Warning(
                    "generation.work_budget_reached",
                    "Generation stopped at the deterministic work budget derived from timeLimitMilliseconds.",
                    "generationSettings.timeLimitMilliseconds"));
            }

            return variants;
        }

        private LayoutVariant BuildDwellingVariant(int index, int seed, SeededRandom random, List<Diagnostic> diagnostics)
        {
            LayoutVariant variant = new LayoutVariant
            {
                VariantId = "variant-" + (index + 1).ToString("00", CultureInfo.InvariantCulture),
                Seed = seed,
                Status = "candidate"
            };
            variant.Diagnostics.AddRange(diagnostics);

            RoomStyle style = RoomStyle.FromRandom(random);
            DwellingTemplateGenerator dwellingGenerator = new DwellingTemplateGenerator(_input);
            dwellingGenerator.Populate(variant, _mixPlanner, style, random, index, variant.Diagnostics);
            if (variant.Units.Count == 0)
            {
                variant.Status = "failed";
                variant.Diagnostics.Add(Diagnostic.Error("generation.no_units", "Dwelling generation produced no unit."));
            }

            variant.Topology = BuildTopology(variant, null);
            return variant;
        }

        private LayoutVariant BuildVariant(int index, int seed, CorridorStrategy corridor, SeededRandom random, List<Diagnostic> diagnostics)
        {
            LayoutVariant variant = new LayoutVariant
            {
                VariantId = "variant-" + (index + 1).ToString("00", CultureInfo.InvariantCulture),
                Seed = seed,
                Status = "candidate"
            };
            variant.Diagnostics.AddRange(diagnostics);

            if (corridor == null)
            {
                variant.Status = "failed";
                variant.Diagnostics.Add(Diagnostic.Error("generation.corridor_missing", "Could not derive a corridor strategy inside the cleaned floorplate."));
                return variant;
            }

            Polygon2 corridorPolygon = CorridorPolygon(corridor);
            variant.Corridors.Add(new CorridorLayout
            {
                Id = corridor.Id,
                Polygon = GeometryCleaner.ToPolygonInput(corridorPolygon),
                Centerline = CorridorCenterline(corridor),
                Width = corridor.Width,
                Connections = CorridorConnections(corridorPolygon)
            });

            Dictionary<string, int> currentCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<Polygon2> placedUnits = new List<Polygon2>();

            bool exactMix = FloorPlanEngine.IsExactFloor(_input.Source);
            if (exactMix)
            {
                PlaceRequestedUnits(variant, corridor, placedUnits, random);
            }
            else if (corridor.Orientation == CorridorOrientation.Horizontal)
            {
                AddHorizontalBand(variant, corridor, _input.Floorplate.Bounds().MinY, corridor.MinY, "south", placedUnits, currentCounts, random);
                AddHorizontalBand(variant, corridor, corridor.MaxY, _input.Floorplate.Bounds().MaxY, "north", placedUnits, currentCounts, random);
            }
            else
            {
                AddVerticalBand(variant, corridor, _input.Floorplate.Bounds().MinX, corridor.MinX, "west", placedUnits, currentCounts, random);
                AddVerticalBand(variant, corridor, corridor.MaxX, _input.Floorplate.Bounds().MaxX, "east", placedUnits, currentCounts, random);
            }

            if (variant.Units.Count == 0)
            {
                variant.Status = "failed";
                variant.Diagnostics.Add(Diagnostic.Error("generation.no_units", "No valid unit bays could be placed adjacent to the corridor."));
                variant.Topology = BuildTopology(variant, corridorPolygon);
                return variant;
            }

            RoomStyle style = RoomStyle.FromRandom(random);
            int doorIndex = 0;
            foreach (UnitLayout unit in variant.Units)
            {
                UnitTypeTarget target = _mixPlanner.FindTarget(unit.Type);
                _roomGenerator.PopulateUnit(unit, corridor, target, style, doorIndex, variant.Diagnostics);
                variant.Rooms.AddRange(unit.Rooms);
                List<WallLayout> unitWalls = _roomGenerator.CreateUnitWalls(unit, corridor).ToList();
                variant.Walls.AddRange(unitWalls);
                variant.DoorsOpenings.AddRange(_roomGenerator.CreateDoors(unit, corridor, unitWalls));
                variant.Labels.AddRange(_roomGenerator.CreateLabels(unit));
                variant.Corridors[0].Connections.Add(unit.Id);
                doorIndex++;
            }

            if (exactMix) AddCommonWalls(variant);
            variant.Topology = BuildTopology(variant, corridorPolygon);
            return variant;
        }

        private void AddHorizontalBand(
            LayoutVariant variant,
            CorridorStrategy corridor,
            double bandMinY,
            double bandMaxY,
            string side,
            List<Polygon2> placedUnits,
            Dictionary<string, int> currentCounts,
            SeededRandom random)
        {
            double depth = bandMaxY - bandMinY;
            if (depth < Math.Max(5.0, _input.Source.Rules.MinRoomDepth * 1.8))
            {
                variant.Diagnostics.Add(Diagnostic.Warning(
                    "generation.band_too_shallow",
                    "Skipped " + side + " unit band because usable depth is below room minimums."));
                return;
            }

            List<Interval1D> intervals = HorizontalUsableIntervals(bandMinY, bandMaxY);
            foreach (Interval1D interval in intervals)
            {
                double start = Math.Max(interval.Start, corridor.MinX);
                double end = Math.Min(interval.End, corridor.MaxX);
                if (end - start <= MinAnyUnitWidth() + _tolerance)
                {
                    continue;
                }

                SplitHorizontalInterval(variant, corridor, start, end, bandMinY, bandMaxY, side, placedUnits, currentCounts, random);
            }
        }

        private void AddVerticalBand(
            LayoutVariant variant,
            CorridorStrategy corridor,
            double bandMinX,
            double bandMaxX,
            string side,
            List<Polygon2> placedUnits,
            Dictionary<string, int> currentCounts,
            SeededRandom random)
        {
            double depth = bandMaxX - bandMinX;
            if (depth < Math.Max(5.0, _input.Source.Rules.MinRoomWidth * 1.8))
            {
                variant.Diagnostics.Add(Diagnostic.Warning(
                    "generation.band_too_shallow",
                    "Skipped " + side + " unit band because usable depth is below room minimums."));
                return;
            }

            List<Interval1D> intervals = VerticalUsableIntervals(bandMinX, bandMaxX);
            foreach (Interval1D interval in intervals)
            {
                double start = Math.Max(interval.Start, corridor.MinY);
                double end = Math.Min(interval.End, corridor.MaxY);
                if (end - start <= MinAnyUnitWidth() + _tolerance)
                {
                    continue;
                }

                SplitVerticalInterval(variant, corridor, start, end, bandMinX, bandMaxX, side, placedUnits, currentCounts, random);
            }
        }

        private void SplitHorizontalInterval(
            LayoutVariant variant,
            CorridorStrategy corridor,
            double minX,
            double maxX,
            double minY,
            double maxY,
            string side,
            List<Polygon2> placedUnits,
            Dictionary<string, int> currentCounts,
            SeededRandom random)
        {
            double depth = maxY - minY;
            // One bay rhythm per interval: scales every bay in the band so different
            // seeds read as different unit cadences, not just centimeter noise.
            double rhythm = random.Range(0.84, 1.22);
            bool reverse = random.NextDouble() < 0.5;
            reverse = ReverseForMarginDrift(minX, maxX, _input.Floorplate.Bounds().MinX, _input.Floorplate.Bounds().MaxX, reverse);
            double cursor = reverse ? maxX : minX;
            while ((reverse ? cursor - minX : maxX - cursor) > MinAnyUnitWidth() + _tolerance)
            {
                if (AtCapacity(variant)) return;
                double remaining = reverse ? cursor - minX : maxX - cursor;
                double bayAreaHint = Math.Min(remaining, 8.0 + random.Range(-1.0, 1.0)) * depth;
                string type = _mixPlanner.ChooseUnitType(
                    bayAreaHint, remaining * depth, currentCounts, _input.Source.GenerationSettings.WeightedVariation, random);
                UnitTypeTarget target = _mixPlanner.FindTarget(type);
                double desiredWidth = ((target.MinArea + target.MaxArea) * 0.5) / Math.Max(depth, 1.0);
                desiredWidth = Clamp((desiredWidth * rhythm) + random.Range(-0.6, 0.6), MinUnitWidth(type), Math.Min(12.0, remaining));
                desiredWidth = SnapBayWidth(cursor, desiredWidth, reverse, remaining, MinUnitWidth(type));
                if (remaining - desiredWidth < MinAnyUnitWidth() + _tolerance)
                {
                    desiredWidth = remaining;
                }

                double bayMinX = reverse ? cursor - desiredWidth : cursor;
                Polygon2 unitPolygon = Polygon2.Rectangle(
                    "unit-" + side + "-" + (variant.Units.Count + 1).ToString("00", CultureInfo.InvariantCulture),
                    bayMinX,
                    minY,
                    bayMinX + desiredWidth,
                    maxY);
                if (TryAddUnit(variant, unitPolygon, type, placedUnits, corridor))
                {
                    if (!currentCounts.ContainsKey(type))
                    {
                        currentCounts[type] = 0;
                    }

                    currentCounts[type]++;
                }
                else
                {
                    variant.Diagnostics.Add(Diagnostic.Warning(
                        "generation.unit_bay_rejected",
                        "Rejected " + unitPolygon.SourceId +
                        " because it was outside the usable floorplate or conflicted with fixed elements.",
                        unitPolygon.SourceId));
                }

                cursor = reverse ? cursor - desiredWidth : cursor + desiredWidth;
            }
        }

        private void SplitVerticalInterval(
            LayoutVariant variant,
            CorridorStrategy corridor,
            double minY,
            double maxY,
            double minX,
            double maxX,
            string side,
            List<Polygon2> placedUnits,
            Dictionary<string, int> currentCounts,
            SeededRandom random)
        {
            double depth = maxX - minX;
            double rhythm = random.Range(0.84, 1.22);
            bool reverse = random.NextDouble() < 0.5;
            reverse = ReverseForMarginDrift(minY, maxY, _input.Floorplate.Bounds().MinY, _input.Floorplate.Bounds().MaxY, reverse);
            double cursor = reverse ? maxY : minY;
            while ((reverse ? cursor - minY : maxY - cursor) > MinAnyUnitWidth() + _tolerance)
            {
                if (AtCapacity(variant)) return;
                double remaining = reverse ? cursor - minY : maxY - cursor;
                double bayAreaHint = Math.Min(remaining, 8.0 + random.Range(-1.0, 1.0)) * depth;
                string type = _mixPlanner.ChooseUnitType(
                    bayAreaHint, remaining * depth, currentCounts, _input.Source.GenerationSettings.WeightedVariation, random);
                UnitTypeTarget target = _mixPlanner.FindTarget(type);
                double desiredHeight = ((target.MinArea + target.MaxArea) * 0.5) / Math.Max(depth, 1.0);
                desiredHeight = Clamp((desiredHeight * rhythm) + random.Range(-0.6, 0.6), MinUnitWidth(type), Math.Min(12.0, remaining));
                desiredHeight = SnapBayWidth(cursor, desiredHeight, reverse, remaining, MinUnitWidth(type));
                if (remaining - desiredHeight < MinAnyUnitWidth() + _tolerance)
                {
                    desiredHeight = remaining;
                }

                double bayMinY = reverse ? cursor - desiredHeight : cursor;
                Polygon2 unitPolygon = Polygon2.Rectangle(
                    "unit-" + side + "-" + (variant.Units.Count + 1).ToString("00", CultureInfo.InvariantCulture),
                    minX,
                    bayMinY,
                    maxX,
                    bayMinY + desiredHeight);
                if (TryAddUnit(variant, unitPolygon, type, placedUnits, corridor))
                {
                    if (!currentCounts.ContainsKey(type))
                    {
                        currentCounts[type] = 0;
                    }

                    currentCounts[type]++;
                }
                else
                {
                    variant.Diagnostics.Add(Diagnostic.Warning(
                        "generation.unit_bay_rejected",
                        "Rejected " + unitPolygon.SourceId +
                        " because it was outside the usable floorplate or conflicted with fixed elements.",
                        unitPolygon.SourceId));
                }

                cursor = reverse ? cursor - desiredHeight : cursor + desiredHeight;
            }
        }

        private bool TryAddUnit(LayoutVariant variant, Polygon2 unitPolygon, string type, List<Polygon2> placedUnits, CorridorStrategy corridor)
        {
            if (!IsUsable(unitPolygon, placedUnits))
            {
                return false;
            }

            Polygon2 corridorPolygon = CorridorPolygon(corridor);
            if (GeometryPredicates.PolygonsOverlapArea(unitPolygon, corridorPolygon, _tolerance))
            {
                return false;
            }

            UnitLayout unit = new UnitLayout
            {
                Id = unitPolygon.SourceId,
                Type = type,
                Polygon = GeometryCleaner.ToPolygonInput(unitPolygon),
                Area = Math.Round(unitPolygon.Area(), 4),
                FacadeLength = Math.Round(FacadeAnalyzer.DaylightFacadeLength(unitPolygon, _input.Floorplate, _input.Source.Facade, _tolerance), 4)
            };
            variant.Units.Add(unit);
            placedUnits.Add(unitPolygon);
            return true;
        }

        private bool IsUsable(Polygon2 polygon, List<Polygon2> existing)
        {
            if (!GeometryPredicates.ContainsPolygon(_input.Floorplate, polygon, _tolerance))
            {
                return false;
            }

            foreach (Polygon2 hole in _input.Holes)
            {
                if (GeometryPredicates.PolygonsOverlapArea(polygon, hole, _tolerance) ||
                    GeometryPredicates.ContainsPoint(hole, polygon.Centroid(), _tolerance, false))
                {
                    return false;
                }
            }

            foreach (CleanedFixedElement fixedElement in _input.FixedElements.Where(f => f.BlocksGeneration))
            {
                if (GeometryPredicates.PolygonsOverlapArea(polygon, fixedElement.Polygon, _tolerance))
                {
                    return false;
                }
            }

            foreach (Polygon2 other in existing)
            {
                if (GeometryPredicates.PolygonsOverlapArea(polygon, other, _tolerance))
                {
                    return false;
                }
            }

            return polygon.Area() >= _input.Source.Rules.MinUnitArea;
        }

        private CorridorStrategy TryResolveCorridor(int variantIndex, SeededRandom random, List<Diagnostic> diagnostics)
        {
            if (_input.Source.Access != null &&
                _input.Source.Access.CorridorCenterlines != null &&
                _input.Source.Access.CorridorCenterlines.Count > 0)
            {
                int lineIndex = variantIndex % _input.Source.Access.CorridorCenterlines.Count;
                LineInput line = _input.Source.Access.CorridorCenterlines[lineIndex];
                string lineKey = string.IsNullOrWhiteSpace(line.Id)
                    ? "corridorCenterlines[" + lineIndex.ToString(CultureInfo.InvariantCulture) + "]"
                    : line.Id;
                CorridorStrategy provided = CorridorFromLine(line, lineKey);
                if (provided != null)
                {
                    diagnostics.Add(Diagnostic.Info("generation.corridor_from_input", "Used provided corridor centerline.", line.Id));
                    return provided;
                }

                // A discarded user instruction is reported once per centerline at output
                // level; the per-variant fall-through below stays silent by design.
                if (_reportedCenterlines.Add("rejected:" + lineKey))
                {
                    Diagnostics.Add(Diagnostic.Warning(
                        "generation.corridor_centerline_rejected",
                        "Provided corridor centerline was outside the floorplate or blocked by a hole/fixed element; the engine derived a corridor instead.",
                        lineKey));
                }
            }

            Bounds2 bounds = _input.Floorplate.Bounds();
            double width = Math.Max(_input.Source.Rules.MinCorridorWidth, 1.2);
            CorridorOrientation primary = bounds.Width >= bounds.Height ? CorridorOrientation.Horizontal : CorridorOrientation.Vertical;
            CorridorOrientation secondary = primary == CorridorOrientation.Horizontal ? CorridorOrientation.Vertical : CorridorOrientation.Horizontal;

            List<CorridorStrategy> candidates = new List<CorridorStrategy>();
            List<CorridorStrategy> fallbacks = new List<CorridorStrategy>();
            CollectCoreAdjacentCandidates(primary, width, candidates, fallbacks);
            if (candidates.Count == 0)
            {
                CollectCoreAdjacentCandidates(secondary, width, candidates, fallbacks);
            }

            if (candidates.Count == 0 && fallbacks.Count > 0)
            {
                candidates.AddRange(fallbacks);
            }

            if (candidates.Count > 0)
            {
                diagnostics.Add(Diagnostic.Info(
                    "generation.corridor_core_adjacent",
                    "Derived corridor adjacent to fixed core; seed selected among " +
                        candidates.Count.ToString(CultureInfo.InvariantCulture) + " viable placements."));
                return PickCorridorCandidate(candidates, variantIndex, random);
            }

            double[] offsets = new[] { 0.0, -0.08, 0.08, -0.16, 0.16, -0.24, 0.24, -0.32, 0.32 };
            fallbacks.Clear();
            foreach (double offset in offsets)
            {
                double jitter = (_input.Source.GenerationSettings.WeightedVariation && !_input.Source.Rules.CorridorSpine)
                    ? random.Range(-0.025, 0.025)
                    : 0.0;
                double fraction = Clamp(0.5 + offset + jitter, 0.20, 0.80);
                AddCorridorCandidate(candidates, fallbacks, TryCorridorAtFraction(primary, fraction, width, diagnostics));
                if (candidates.Count >= 4)
                {
                    break;
                }
            }

            if (candidates.Count == 0 && fallbacks.Count > 0)
            {
                candidates.AddRange(fallbacks);
            }

            if (candidates.Count > 0)
            {
                diagnostics.Add(Diagnostic.Info(
                    "generation.corridor_derived",
                    "Derived central corridor from cleaned floorplate scan; seed selected among " +
                        candidates.Count.ToString(CultureInfo.InvariantCulture) + " viable placements."));
                return PickCorridorCandidate(candidates, variantIndex, random);
            }

            fallbacks.Clear();
            foreach (double offset in offsets)
            {
                double fraction = Clamp(0.5 + offset, 0.20, 0.80);
                AddCorridorCandidate(candidates, fallbacks, TryCorridorAtFraction(secondary, fraction, width, diagnostics));
                if (candidates.Count >= 4)
                {
                    break;
                }
            }

            if (candidates.Count == 0 && fallbacks.Count > 0)
            {
                candidates.AddRange(fallbacks);
            }

            if (candidates.Count > 0)
            {
                diagnostics.Add(Diagnostic.Warning(
                    "generation.corridor_secondary_axis",
                    "Primary corridor axis failed; derived corridor on secondary axis."));
                return PickCorridorCandidate(candidates, variantIndex, random);
            }

            return null;
        }

        private CorridorStrategy PickCorridorCandidate(List<CorridorStrategy> candidates, int variantIndex, SeededRandom random)
        {
            if (candidates.Count == 1)
            {
                return candidates[0];
            }

            if (_input.Source.Rules.CorridorSpine)
            {
                // Deliberate spine (Phase 2): rank candidates by a pure-geometry score and
                // have variant i take the i-th best. No SeededRandom here, so the spine for
                // a given variant index is identical for every seed.
                List<CorridorStrategy> ranked = candidates
                    .OrderByDescending(c => SpineScore(c))
                    .ThenBy(c => SpineTieBreak(c))
                    .ToList();
                return ranked[variantIndex % ranked.Count];
            }

            // Offsetting the seeded pick by the variant index spreads sibling variants
            // across distinct corridor placements instead of letting them collapse onto one.
            return candidates[(variantIndex + random.Next(0, candidates.Count)) % candidates.Count];
        }

        // Pure-geometry desirability of a corridor placement (higher is better). Used only
        // when Rules.CorridorSpine is on, so it never perturbs the historic seeded pick.
        private double SpineScore(CorridorStrategy corridor)
        {
            double bandThreshold;
            double near;
            double far;
            CorridorBandDepths(corridor, out bandThreshold, out near, out far);
            double maxDepth = MaxUsefulBandDepth();
            bool nearHosts = near >= bandThreshold;
            bool farHosts = far >= bandThreshold;

            double score = 0.0;

            // A double-loaded spine (units on both sides) dominates a single-loaded one.
            if (nearHosts && farHosts)
            {
                score += 2.0;
            }
            else if (nearHosts || farHosts)
            {
                score += 0.6;
            }

            // Reward a spine sitting between two comparable bands.
            double total = near + far;
            if (total > _tolerance)
            {
                score += 1.0 - (Math.Abs(near - far) / total);
            }

            // Penalise bands deeper than the largest unit can absorb (they yield oversized units).
            score -= OverflowPenalty(near, maxDepth) + OverflowPenalty(far, maxDepth);

            // Tie circulation to the fixed core when the spine touches it.
            if (CorridorTouchesCore(corridor))
            {
                score += 0.25;
            }

            return score;
        }

        private static double OverflowPenalty(double depth, double maxDepth)
        {
            if (depth <= maxDepth)
            {
                return 0.0;
            }

            return (depth - maxDepth) / Math.Max(maxDepth, 1.0);
        }

        // Deterministic ordering for equally-scored spines: the band-facing coordinate of
        // the placement, so ties resolve the same way on every run.
        private static double SpineTieBreak(CorridorStrategy corridor)
        {
            return corridor.Orientation == CorridorOrientation.Horizontal ? corridor.MinY : corridor.MinX;
        }

        private bool CorridorTouchesCore(CorridorStrategy corridor)
        {
            CleanedFixedElement core = _input.FixedElements.FirstOrDefault(f => f.Type.IndexOf("core", StringComparison.OrdinalIgnoreCase) >= 0);
            if (core == null)
            {
                return false;
            }

            Bounds2 coreBounds = core.Polygon.Bounds();
            if (corridor.Orientation == CorridorOrientation.Horizontal)
            {
                return Math.Abs(corridor.MinY - coreBounds.MaxY) <= _tolerance || Math.Abs(corridor.MaxY - coreBounds.MinY) <= _tolerance;
            }

            return Math.Abs(corridor.MinX - coreBounds.MaxX) <= _tolerance || Math.Abs(corridor.MaxX - coreBounds.MinX) <= _tolerance;
        }

        private void CollectCoreAdjacentCandidates(
            CorridorOrientation orientation,
            double width,
            List<CorridorStrategy> candidates,
            List<CorridorStrategy> fallbacks)
        {
            CleanedFixedElement core = _input.FixedElements.FirstOrDefault(f => f.Type.IndexOf("core", StringComparison.OrdinalIgnoreCase) >= 0);
            if (core == null)
            {
                return;
            }

            Bounds2 coreBounds = core.Polygon.Bounds();
            if (orientation == CorridorOrientation.Horizontal)
            {
                AddCorridorCandidate(candidates, fallbacks, TryBuildHorizontalCorridor(coreBounds.MaxY + (width * 0.5), width));
                AddCorridorCandidate(candidates, fallbacks, TryBuildHorizontalCorridor(coreBounds.MinY - (width * 0.5), width));
            }
            else
            {
                AddCorridorCandidate(candidates, fallbacks, TryBuildVerticalCorridor(coreBounds.MaxX + (width * 0.5), width));
                AddCorridorCandidate(candidates, fallbacks, TryBuildVerticalCorridor(coreBounds.MinX - (width * 0.5), width));
            }
        }

        private void AddCorridorCandidate(List<CorridorStrategy> candidates, List<CorridorStrategy> fallbacks, CorridorStrategy strategy)
        {
            if (strategy == null || !CorridorHostsUnits(strategy))
            {
                return;
            }

            if (ContainsCorridor(candidates, strategy) || ContainsCorridor(fallbacks, strategy))
            {
                return;
            }

            if (CorridorBandsWellProportioned(strategy))
            {
                candidates.Add(strategy);
            }
            else
            {
                fallbacks.Add(strategy);
            }
        }

        private bool ContainsCorridor(List<CorridorStrategy> list, CorridorStrategy strategy)
        {
            foreach (CorridorStrategy existing in list)
            {
                if (Math.Abs(existing.MinX - strategy.MinX) <= _tolerance &&
                    Math.Abs(existing.MaxX - strategy.MaxX) <= _tolerance &&
                    Math.Abs(existing.MinY - strategy.MinY) <= _tolerance &&
                    Math.Abs(existing.MaxY - strategy.MaxY) <= _tolerance)
                {
                    return true;
                }
            }

            return false;
        }

        private void CorridorBandDepths(CorridorStrategy corridor, out double bandThreshold, out double nearDepth, out double farDepth)
        {
            Bounds2 bounds = _input.Floorplate.Bounds();
            if (corridor.Orientation == CorridorOrientation.Horizontal)
            {
                bandThreshold = Math.Max(5.0, _input.Source.Rules.MinRoomDepth * 1.8);
                nearDepth = corridor.MinY - bounds.MinY;
                farDepth = bounds.MaxY - corridor.MaxY;
            }
            else
            {
                bandThreshold = Math.Max(5.0, _input.Source.Rules.MinRoomWidth * 1.8);
                nearDepth = corridor.MinX - bounds.MinX;
                farDepth = bounds.MaxX - corridor.MaxX;
            }
        }

        private bool CorridorHostsUnits(CorridorStrategy corridor)
        {
            double bandThreshold;
            double nearDepth;
            double farDepth;
            CorridorBandDepths(corridor, out bandThreshold, out nearDepth, out farDepth);
            return Math.Max(nearDepth, farDepth) >= bandThreshold;
        }

        private bool CorridorBandsWellProportioned(CorridorStrategy corridor)
        {
            double bandThreshold;
            double nearDepth;
            double farDepth;
            CorridorBandDepths(corridor, out bandThreshold, out nearDepth, out farDepth);
            double maxDepth = MaxUsefulBandDepth();
            bool nearHosts = nearDepth >= bandThreshold;
            bool farHosts = farDepth >= bandThreshold;
            if (!nearHosts && !farHosts)
            {
                return false;
            }

            // A band much deeper than the largest target unit can absorb yields
            // oversized units, so such placements only serve as a last resort.
            return (!nearHosts || nearDepth <= maxDepth) && (!farHosts || farDepth <= maxDepth);
        }

        private double MaxUsefulBandDepth()
        {
            double best = 0.0;
            foreach (UnitTypeTarget target in _mixPlanner.Targets)
            {
                best = Math.Max(best, target.MaxArea / Math.Max(MinUnitWidth(target.Type), 1.0));
            }

            return Math.Max(10.0, best * 1.25);
        }

        private CorridorStrategy CorridorFromLine(LineInput line, string lineKey)
        {
            double width = Math.Max(_input.Source.Rules.MinCorridorWidth, 1.2);
            double dx = Math.Abs(line.End.X - line.Start.X);
            double dy = Math.Abs(line.End.Y - line.Start.Y);
            CorridorStrategy strategy;
            if (dx >= dy)
            {
                double centerY = (line.Start.Y + line.End.Y) * 0.5;
                strategy = new CorridorStrategy
                {
                    Id = string.IsNullOrWhiteSpace(line.Id) ? "corridor-1" : line.Id,
                    Orientation = CorridorOrientation.Horizontal,
                    MinX = Math.Min(line.Start.X, line.End.X),
                    MaxX = Math.Max(line.Start.X, line.End.X),
                    MinY = centerY - (width * 0.5),
                    MaxY = centerY + (width * 0.5),
                    Width = width
                };
            }
            else
            {
                double centerX = (line.Start.X + line.End.X) * 0.5;
                strategy = new CorridorStrategy
                {
                    Id = string.IsNullOrWhiteSpace(line.Id) ? "corridor-1" : line.Id,
                    Orientation = CorridorOrientation.Vertical,
                    MinX = centerX - (width * 0.5),
                    MaxX = centerX + (width * 0.5),
                    MinY = Math.Min(line.Start.Y, line.End.Y),
                    MaxY = Math.Max(line.Start.Y, line.End.Y),
                    Width = width
                };
            }

            if (!CorridorIsUsable(strategy))
            {
                return null;
            }

            if (Math.Min(dx, dy) > _tolerance && _reportedCenterlines.Add("flattened:" + lineKey))
            {
                Diagnostics.Add(Diagnostic.Info(
                    "generation.corridor_centerline_flattened",
                    "Provided corridor centerline was diagonal; the engine projected it onto its dominant axis.",
                    lineKey));
            }

            return strategy;
        }

        private CorridorStrategy TryCorridorAtFraction(CorridorOrientation orientation, double fraction, double width, List<Diagnostic> diagnostics)
        {
            Bounds2 bounds = _input.Floorplate.Bounds();
            if (orientation == CorridorOrientation.Horizontal)
            {
                return TryBuildHorizontalCorridor(bounds.MinY + (bounds.Height * fraction), width);
            }

            return TryBuildVerticalCorridor(bounds.MinX + (bounds.Width * fraction), width);
        }

        private CorridorStrategy TryBuildHorizontalCorridor(double centerY, double width)
        {
            double minY = centerY - (width * 0.5);
            double maxY = centerY + (width * 0.5);
            if (maxY <= _input.Floorplate.Bounds().MinY + _tolerance || minY >= _input.Floorplate.Bounds().MaxY - _tolerance)
            {
                return null;
            }

            double lowY;
            double midY;
            double highY;
            SampleSpan(minY, maxY, out lowY, out midY, out highY);
            List<Interval1D> lower = GeometryPredicates.HorizontalInsideIntervals(_input.Floorplate, lowY, _tolerance);
            List<Interval1D> center = GeometryPredicates.HorizontalInsideIntervals(_input.Floorplate, midY, _tolerance);
            List<Interval1D> upper = GeometryPredicates.HorizontalInsideIntervals(_input.Floorplate, highY, _tolerance);
            List<Interval1D> shared = GeometryPredicates.IntersectIntervals(
                GeometryPredicates.IntersectIntervals(lower, center, _tolerance),
                upper,
                _tolerance);
            List<Interval1D> candidateIntervals = shared
                .SelectMany(i => SubtractBlockingIntervals(i, minY, maxY, CorridorOrientation.Horizontal))
                .ToList();
            Interval1D best = candidateIntervals.OrderByDescending(i => i.Length).FirstOrDefault();
            if (best == null || best.Length < Math.Max(width * 4.0, 7.0))
            {
                return null;
            }

            CorridorStrategy strategy = new CorridorStrategy
            {
                Id = "corridor-1",
                Orientation = CorridorOrientation.Horizontal,
                MinX = best.Start,
                MaxX = best.End,
                MinY = minY,
                MaxY = maxY,
                Width = width
            };
            return CorridorIsUsable(strategy) ? strategy : null;
        }

        private CorridorStrategy TryBuildVerticalCorridor(double centerX, double width)
        {
            double minX = centerX - (width * 0.5);
            double maxX = centerX + (width * 0.5);
            if (maxX <= _input.Floorplate.Bounds().MinX + _tolerance || minX >= _input.Floorplate.Bounds().MaxX - _tolerance)
            {
                return null;
            }

            double lowX;
            double midX;
            double highX;
            SampleSpan(minX, maxX, out lowX, out midX, out highX);
            List<Interval1D> left = GeometryPredicates.VerticalInsideIntervals(_input.Floorplate, lowX, _tolerance);
            List<Interval1D> center = GeometryPredicates.VerticalInsideIntervals(_input.Floorplate, midX, _tolerance);
            List<Interval1D> right = GeometryPredicates.VerticalInsideIntervals(_input.Floorplate, highX, _tolerance);
            List<Interval1D> shared = GeometryPredicates.IntersectIntervals(GeometryPredicates.IntersectIntervals(left, center, _tolerance), right, _tolerance);
            List<Interval1D> candidateIntervals = shared
                .SelectMany(i => SubtractBlockingIntervals(i, minX, maxX, CorridorOrientation.Vertical))
                .ToList();
            Interval1D best = candidateIntervals.OrderByDescending(i => i.Length).FirstOrDefault();
            if (best == null || best.Length < Math.Max(width * 4.0, 7.0))
            {
                return null;
            }

            CorridorStrategy strategy = new CorridorStrategy
            {
                Id = "corridor-1",
                Orientation = CorridorOrientation.Vertical,
                MinX = minX,
                MaxX = maxX,
                MinY = best.Start,
                MaxY = best.End,
                Width = width
            };
            return CorridorIsUsable(strategy) ? strategy : null;
        }

        private List<Interval1D> HorizontalUsableIntervals(double minY, double maxY)
        {
            double lowY;
            double midY;
            double highY;
            SampleSpan(minY, maxY, out lowY, out midY, out highY);

            List<Interval1D> lower = GeometryPredicates.HorizontalInsideIntervals(_input.Floorplate, lowY, _tolerance);
            List<Interval1D> center = GeometryPredicates.HorizontalInsideIntervals(_input.Floorplate, midY, _tolerance);
            List<Interval1D> upper = GeometryPredicates.HorizontalInsideIntervals(_input.Floorplate, highY, _tolerance);
            return GeometryPredicates.IntersectIntervals(GeometryPredicates.IntersectIntervals(lower, center, _tolerance), upper, _tolerance)
                .SelectMany(i => SubtractBlockingIntervals(i, minY, maxY, CorridorOrientation.Horizontal))
                .OrderBy(i => i.Start)
                .ToList();
        }

        private List<Interval1D> VerticalUsableIntervals(double minX, double maxX)
        {
            double lowX;
            double midX;
            double highX;
            SampleSpan(minX, maxX, out lowX, out midX, out highX);

            List<Interval1D> left = GeometryPredicates.VerticalInsideIntervals(_input.Floorplate, lowX, _tolerance);
            List<Interval1D> center = GeometryPredicates.VerticalInsideIntervals(_input.Floorplate, midX, _tolerance);
            List<Interval1D> right = GeometryPredicates.VerticalInsideIntervals(_input.Floorplate, highX, _tolerance);
            return GeometryPredicates.IntersectIntervals(GeometryPredicates.IntersectIntervals(left, center, _tolerance), right, _tolerance)
                .SelectMany(i => SubtractBlockingIntervals(i, minX, maxX, CorridorOrientation.Vertical))
                .OrderBy(i => i.Start)
                .ToList();
        }

        private List<Interval1D> SubtractBlockingIntervals(Interval1D source, double spanMin, double spanMax, CorridorOrientation orientation)
        {
            List<Interval1D> remaining = new List<Interval1D> { source };
            foreach (Bounds2 blocker in BlockingBounds())
            {
                bool overlapsSpan;
                double blockedStart;
                double blockedEnd;
                if (orientation == CorridorOrientation.Horizontal)
                {
                    overlapsSpan = RangesOverlapArea(blocker.MinY, blocker.MaxY, spanMin, spanMax);
                    blockedStart = blocker.MinX;
                    blockedEnd = blocker.MaxX;
                }
                else
                {
                    overlapsSpan = RangesOverlapArea(blocker.MinX, blocker.MaxX, spanMin, spanMax);
                    blockedStart = blocker.MinY;
                    blockedEnd = blocker.MaxY;
                }

                if (!overlapsSpan)
                {
                    continue;
                }

                double gap = _input.Source.GenerationSettings.Strictness == "strict" ? 0 : _tolerance;
                remaining = SubtractInterval(remaining, blockedStart - gap, blockedEnd + gap);
                if (remaining.Count == 0)
                {
                    break;
                }
            }

            return remaining.Where(i => i.Length > _tolerance).ToList();
        }

        private IEnumerable<Bounds2> BlockingBounds()
        {
            foreach (Polygon2 hole in _input.Holes)
            {
                yield return hole.Bounds();
            }

            foreach (CleanedFixedElement fixedElement in _input.FixedElements.Where(f => f.BlocksGeneration))
            {
                yield return fixedElement.Polygon.Bounds();
            }
        }

        private List<Interval1D> SubtractInterval(IEnumerable<Interval1D> intervals, double removeStart, double removeEnd)
        {
            List<Interval1D> result = new List<Interval1D>();
            foreach (Interval1D interval in intervals)
            {
                if (removeEnd <= interval.Start + _tolerance || removeStart >= interval.End - _tolerance)
                {
                    result.Add(interval);
                    continue;
                }

                if (removeStart - interval.Start > _tolerance)
                {
                    result.Add(new Interval1D(interval.Start, Math.Max(interval.Start, removeStart)));
                }

                if (interval.End - removeEnd > _tolerance)
                {
                    result.Add(new Interval1D(Math.Min(interval.End, removeEnd), interval.End));
                }
            }

            return result;
        }

        private bool RangesOverlapArea(double firstMin, double firstMax, double secondMin, double secondMax)
        {
            return firstMax > secondMin + _tolerance && secondMax > firstMin + _tolerance;
        }

        private void SampleSpan(double min, double max, out double low, out double mid, out double high)
        {
            double span = Math.Max(0.0, max - min);
            double inset = Math.Min(Math.Max(_tolerance * 2.0, span * 0.01), span * 0.25);
            low = min + inset;
            mid = (min + max) * 0.5;
            high = max - inset;
            if (high < low)
            {
                low = mid;
                high = mid;
            }
        }

        private bool CorridorIsUsable(CorridorStrategy strategy)
        {
            Polygon2 polygon = CorridorPolygon(strategy);
            if (!GeometryPredicates.ContainsPolygon(_input.Floorplate, polygon, _tolerance))
            {
                return false;
            }

            foreach (Polygon2 hole in _input.Holes)
            {
                if (GeometryPredicates.PolygonsOverlapArea(polygon, hole, _tolerance))
                {
                    return false;
                }
            }

            foreach (CleanedFixedElement fixedElement in _input.FixedElements.Where(f => f.BlocksGeneration))
            {
                if (GeometryPredicates.PolygonsOverlapArea(polygon, fixedElement.Polygon, _tolerance))
                {
                    return false;
                }
            }

            return true;
        }

        private List<string> CorridorConnections(Polygon2 corridorPolygon)
        {
            List<string> connections = new List<string>();
            foreach (CleanedFixedElement fixedElement in _input.FixedElements)
            {
                if ((fixedElement.Type.IndexOf("core", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fixedElement.Type.IndexOf("stair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fixedElement.Type.IndexOf("elevator", StringComparison.OrdinalIgnoreCase) >= 0) &&
                    FixedElementConnectsToCorridor(corridorPolygon, fixedElement))
                {
                    connections.Add(fixedElement.Id);
                }
            }

            int accessIndex = 0;
            foreach (Point2 point in _input.Source.Access.VerticalCoreAccess)
            {
                accessIndex++;
                if (GeometryPredicates.ContainsPoint(corridorPolygon, point, _tolerance, true))
                {
                    connections.Add("vertical_access_" + accessIndex.ToString(CultureInfo.InvariantCulture));
                }
            }

            return connections;
        }

        internal TopologyGraph BuildTopology(LayoutVariant variant, Polygon2 corridorPolygon)
        {
            TopologyGraph graph = new TopologyGraph();
            graph.AddNode("floorplate", "floorplate", _input.Floorplate.SourceId);

            foreach (CleanedFixedElement fixedElement in _input.FixedElements)
            {
                graph.AddNode(fixedElement.Id, fixedElement.Type, fixedElement.Id, "floorplate");
                graph.AddEdge(fixedElement.Id, "floorplate", "belongs_to", "fixed_element");
                if (corridorPolygon != null && variant.Corridors.Count > 0 && FixedElementConnectsToCorridor(corridorPolygon, fixedElement))
                {
                    graph.AddEdge(fixedElement.Id, variant.Corridors[0].Id, "connects_to_corridor", "touches corridor boundary");
                }
            }

            foreach (CorridorLayout corridor in variant.Corridors)
            {
                graph.AddNode(corridor.Id, "corridor", corridor.Id, "floorplate");
                graph.AddEdge(corridor.Id, "floorplate", "belongs_to", "circulation");
            }

            foreach (UnitLayout unit in variant.Units)
            {
                graph.AddNode(unit.Id, "unit", unit.Id, "floorplate");
                graph.AddEdge(unit.Id, "floorplate", "belongs_to", "unit containment");
                if (unit.FacadeLength > _tolerance)
                {
                    graph.AddEdge(unit.Id, "outside", "has_facade", "daylight facade exposure");
                }

                foreach (RoomLayout room in unit.Rooms)
                {
                    graph.AddNode(room.Id, "room:" + room.RoomType, room.Id, unit.Id);
                    graph.AddEdge(room.Id, unit.Id, "belongs_to", "room containment");
                    if (room.Daylight)
                    {
                        graph.AddEdge(room.Id, "outside", "has_facade", "room daylight exposure");
                    }

                    if (room.RoomType.IndexOf("bedroom", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        room.RoomType.IndexOf("living", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        graph.AddEdge(room.Id, "outside", "constraint_requires_facade", "habitable room daylight requirement");
                    }
                }
            }

            DoorNetworkBuilder.AddDoorEdges(graph, variant.DoorsOpenings);

            graph.Hypergraph = null;
            if (!_includeHypergraph) return graph;
            long nodes = (long)graph.Nodes.Count + variant.Walls.Count + variant.DoorsOpenings.Count;
            if (4 * nodes * nodes > _remainingCells)
                GraphTooLarge();
            else
                graph.Hypergraph = BuildHypergraph(variant, graph);
            return graph;
        }

        private void GraphTooLarge()
        {
            _remainingCells = -1;
            Diagnostics.Add(Diagnostic.Error("generation.graph_budget",
                "The full graph matrices are too large. Request fewer alternatives or use --bundle for a checked drawing."));
        }

        private FloorPlanHypergraph BuildHypergraph(LayoutVariant variant, TopologyGraph graph)
        {
            double grossArea = Math.Round(Math.Max(
                _input.Floorplate.Area() - _input.Holes.Sum(h => h.Area()),
                variant.Units.Sum(u => u.Area) + variant.Corridors.Sum(c => c.Bounds != null ? c.Bounds.Area : 0.0)),
                4);

            HypergraphDataNode root = NewDataNode("root", grossArea, 0.0, "root", false, GeometryCleaner.ToPolygonInput(_input.Floorplate));
            HypergraphDataNode circulation = NewDataNode(
                "circulation",
                Math.Round(variant.Corridors.Sum(c => c.Bounds != null ? c.Bounds.Area : 0.0), 4),
                0.0,
                "circulation",
                false,
                null);
            foreach (CorridorLayout corridor in variant.Corridors)
            {
                HypergraphDataNode corridorNode = NewDataNode(
                    corridor.Id,
                    PolygonArea(corridor.Polygon),
                    CorridorAngle(corridor.Centerline),
                    "corridor",
                    true,
                    corridor.Polygon);
                corridorNode.Connected = variant.Units
                    .Where(unit => unit.Rooms.Any(room => variant.DoorsOpenings.Any(door =>
                        door.ConnectsSpaces.Contains(room.Id) && door.ConnectsSpaces.Contains(corridor.Id))))
                    .Select(unit => unit.Id)
                    .Concat(_input.FixedElements
                        .Where(f => graph.Edges.Any(e => e.From == f.Id && e.To == corridor.Id))
                        .Select(f => f.Id))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                circulation.Children.Add(corridorNode);
            }

            HypergraphDataNode unitsGroup = NewDataNode("units", Math.Round(variant.Units.Sum(u => u.Area), 4), Math.PI * 0.5, "units", false, null);
            foreach (UnitLayout unit in variant.Units)
            {
                HypergraphDataNode unitNode = NewDataNode(unit.Id, unit.Area, 0.0, unit.Type, false, unit.Polygon);
                foreach (RoomLayout room in unit.Rooms)
                {
                    HypergraphDataNode roomNode = NewDataNode(
                        room.Id,
                        room.Area,
                        RoomSplitAngle(room),
                        NormalizeRoomMergeId(room.RoomType),
                        true,
                        room.Polygon);
                    roomNode.Connected = RoomConnections(room, variant);
                    unitNode.Children.Add(roomNode);
                }

                if (unitNode.Children.Count == 0)
                {
                    unitNode.Final = true;
                }

                unitsGroup.Children.Add(unitNode);
            }

            if (circulation.Children.Count > 0)
            {
                root.Children.Add(circulation);
            }

            if (unitsGroup.Children.Count > 0)
            {
                root.Children.Add(unitsGroup);
            }

            if (_input.FixedElements.Count > 0)
            {
                HypergraphDataNode fixedGroup = NewDataNode(
                    "fixed-elements",
                    Math.Round(_input.FixedElements.Sum(f => f.Polygon.Area()), 4),
                    0.0,
                    "fixed",
                    false,
                    null);
                foreach (CleanedFixedElement fixedElement in _input.FixedElements)
                {
                    HypergraphDataNode fixedNode = NewDataNode(
                        fixedElement.Id,
                        fixedElement.Polygon.Area(),
                        fixedElement.Polygon.Bounds().Width >= fixedElement.Polygon.Bounds().Height ? 0.0 : Math.PI * 0.5,
                        fixedElement.Type,
                        true,
                        GeometryCleaner.ToPolygonInput(fixedElement.Polygon));
                    fixedNode.Connected = graph.Edges
                        .Where(e =>
                            string.Equals(e.From, fixedElement.Id, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(e.Kind, "connects_to_corridor", StringComparison.OrdinalIgnoreCase))
                        .Select(e => e.To)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    fixedGroup.Children.Add(fixedNode);
                }

                root.Children.Add(fixedGroup);
            }

            FloorPlanHypergraph hypergraph = new FloorPlanHypergraph
            {
                Root = root,
                Nodes = BuildHypergraphNodes(root, variant, graph),
                Hyperedges = new List<Hyperedge>(),
                Incidence = new List<HypergraphIncidence>(),
                Matrices = new HypergraphMatrices()
            };

            AddTopologyOnlyNodes(hypergraph, graph);
            AddOutsideNodeIfNeeded(hypergraph, graph);
            AddWallAndDoorNodes(hypergraph, variant);
            AddSubdivisionHyperedges(hypergraph, root);
            AddDataNodeAdjacencyHyperedges(hypergraph, root);
            AddTopologyHyperedges(hypergraph, graph);
            AddDoorHyperedges(hypergraph, variant);
            BuildIncidence(hypergraph);
            long nodeCount = hypergraph.Nodes.Count;
            long cells = nodeCount * (4 * nodeCount + hypergraph.Hyperedges.Count);
            if (cells > _remainingCells)
            {
                GraphTooLarge();
                return null;
            }
            _remainingCells -= cells;
            hypergraph.Matrices = BuildMatrices(hypergraph);
            return hypergraph;
        }

        private static HypergraphDataNode NewDataNode(string name, double area, double angle, string mergeId, bool final, PolygonInput polygon)
        {
            Point2 centroid = polygon != null ? PolygonCentroid(polygon) : new Point2();
            double roundedArea = Math.Round(Math.Max(0.0, area), 4);
            return new HypergraphDataNode
            {
                Name = name,
                Area = roundedArea,
                Angle = Math.Round(angle, 6),
                MergeId = string.IsNullOrWhiteSpace(mergeId) ? name : mergeId,
                Final = final,
                Children = new List<HypergraphDataNode>(),
                Connected = new List<string>(),
                TreeNodeMesh = new HypergraphTreeNodeMesh
                {
                    Area = roundedArea,
                    Centroid = new HypergraphCentroid
                    {
                        X = Math.Round(centroid.X, 4),
                        Y = Math.Round(centroid.Y, 4),
                        Z = 0.0,
                        Mag = Math.Round(Math.Sqrt(centroid.X * centroid.X + centroid.Y * centroid.Y), 4)
                    }
                }
            };
        }

        private List<HypergraphNode> BuildHypergraphNodes(HypergraphDataNode root, LayoutVariant variant, TopologyGraph graph)
        {
            List<HypergraphNode> nodes = new List<HypergraphNode>();
            AddHypergraphNodeRecursive(root, string.Empty, 0, variant, graph, nodes);
            return nodes;
        }

        private void AddHypergraphNodeRecursive(
            HypergraphDataNode dataNode,
            string parentId,
            int level,
            LayoutVariant variant,
            TopologyGraph graph,
            List<HypergraphNode> nodes)
        {
            nodes.Add(new HypergraphNode
            {
                Id = dataNode.Name,
                Kind = NodeKind(dataNode, variant, graph),
                ReferenceId = dataNode.Name,
                ParentId = parentId,
                MergeId = dataNode.MergeId,
                Final = dataNode.Final,
                Level = level,
                Area = dataNode.Area,
                Angle = dataNode.Angle,
                Centroid = new Point2(dataNode.TreeNodeMesh.Centroid.X, dataNode.TreeNodeMesh.Centroid.Y),
                Children = (dataNode.Children ?? new List<HypergraphDataNode>()).Select(c => c.Name).ToList(),
                Connected = dataNode.Connected != null ? dataNode.Connected.ToList() : new List<string>(),
                Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "source", "hypergraph.DataNode" }
                }
            });

            foreach (HypergraphDataNode child in dataNode.Children ?? new List<HypergraphDataNode>())
            {
                AddHypergraphNodeRecursive(child, dataNode.Name, level + 1, variant, graph, nodes);
            }
        }

        private static string NodeKind(HypergraphDataNode node, LayoutVariant variant, TopologyGraph graph)
        {
            if (variant.Corridors.Any(c => string.Equals(c.Id, node.Name, StringComparison.OrdinalIgnoreCase)))
            {
                return "corridor";
            }

            UnitLayout unit = variant.Units.FirstOrDefault(u => string.Equals(u.Id, node.Name, StringComparison.OrdinalIgnoreCase));
            if (unit != null)
            {
                return "unit:" + unit.Type;
            }

            RoomLayout room = variant.Rooms.FirstOrDefault(r => string.Equals(r.Id, node.Name, StringComparison.OrdinalIgnoreCase));
            if (room != null)
            {
                return "room:" + room.RoomType;
            }

            SpaceNode existing = graph.Nodes.FirstOrDefault(n => string.Equals(n.Id, node.Name, StringComparison.OrdinalIgnoreCase));
            return existing != null ? existing.Kind : "group:" + node.MergeId;
        }

        private static void AddTopologyOnlyNodes(FloorPlanHypergraph hypergraph, TopologyGraph graph)
        {
            foreach (SpaceNode topologyNode in graph.Nodes)
            {
                if (hypergraph.Nodes.Any(n => string.Equals(n.Id, topologyNode.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                HypergraphNode node = new HypergraphNode
                {
                    Id = topologyNode.Id,
                    Kind = topologyNode.Kind,
                    ReferenceId = topologyNode.ReferenceId,
                    ParentId = string.IsNullOrWhiteSpace(topologyNode.ParentId) &&
                        string.Equals(topologyNode.Id, "floorplate", StringComparison.OrdinalIgnoreCase)
                        ? "root"
                        : topologyNode.ParentId,
                    MergeId = string.IsNullOrWhiteSpace(topologyNode.Kind) ? topologyNode.Id : topologyNode.Kind,
                    Final = true,
                    Level = string.Equals(topologyNode.Id, "floorplate", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
                    Children = graph.Nodes
                        .Where(candidate => string.Equals(candidate.ParentId, topologyNode.Id, StringComparison.OrdinalIgnoreCase))
                        .Select(candidate => candidate.Id)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "source", "TopologyGraph.Nodes" }
                    }
                };

                if (string.Equals(topologyNode.Id, "floorplate", StringComparison.OrdinalIgnoreCase) &&
                    hypergraph.Root != null &&
                    hypergraph.Root.TreeNodeMesh != null)
                {
                    node.Area = hypergraph.Root.Area;
                    if (hypergraph.Root.TreeNodeMesh.Centroid != null)
                    {
                        node.Centroid = new Point2(hypergraph.Root.TreeNodeMesh.Centroid.X, hypergraph.Root.TreeNodeMesh.Centroid.Y);
                    }
                }

                hypergraph.Nodes.Add(node);
            }
        }

        private static void AddOutsideNodeIfNeeded(FloorPlanHypergraph hypergraph, TopologyGraph graph)
        {
            if (!graph.Edges.Any(e =>
                string.Equals(e.To, "outside", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.From, "outside", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            if (hypergraph.Nodes.Any(n => string.Equals(n.Id, "outside", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            hypergraph.Nodes.Add(new HypergraphNode
            {
                Id = "outside",
                Kind = "external:facade",
                ReferenceId = "outside",
                MergeId = "outside",
                Final = true,
                Level = 0,
                Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "source", "implicit facade exterior" }
                }
            });
        }

        private static void AddWallAndDoorNodes(FloorPlanHypergraph hypergraph, LayoutVariant variant)
        {
            foreach (WallLayout wall in variant.Walls)
            {
                if (hypergraph.Nodes.Any(n => string.Equals(n.Id, wall.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                hypergraph.Nodes.Add(new HypergraphNode
                {
                    Id = wall.Id,
                    Kind = "wall:" + wall.LayerType,
                    ReferenceId = wall.Id,
                    MergeId = "wall",
                    Final = true,
                    Level = 0,
                    Area = Math.Round(Math.Max(0.0, wall.Thickness * Distance(wall.Centerline.Start, wall.Centerline.End)), 4),
                    Centroid = new Point2((wall.Centerline.Start.X + wall.Centerline.End.X) * 0.5, (wall.Centerline.Start.Y + wall.Centerline.End.Y) * 0.5),
                    Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "source", "generated wall" } }
                });
            }

            foreach (DoorOpening door in variant.DoorsOpenings)
            {
                if (hypergraph.Nodes.Any(n => string.Equals(n.Id, door.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                hypergraph.Nodes.Add(new HypergraphNode
                {
                    Id = door.Id,
                    Kind = "door",
                    ReferenceId = door.Id,
                    MergeId = "door",
                    Final = true,
                    Level = 0,
                    Area = Math.Round(Math.Max(0.0, door.Width), 4),
                    Centroid = door.Location.Clone(),
                    Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "source", "generated door opening" } }
                });
            }
        }

        private static void AddSubdivisionHyperedges(FloorPlanHypergraph hypergraph, HypergraphDataNode node)
        {
            if (node == null)
            {
                return;
            }

            if (node.Children != null && node.Children.Count > 0)
            {
                Hyperedge edge = new Hyperedge
                {
                    Id = "subdivision-" + node.Name,
                    Kind = "subdivision",
                    Weight = Math.Round(node.Children.Sum(c => c.Area), 4),
                    Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "source", "DataNode.children" },
                        { "parent", node.Name }
                    }
                };
                edge.Members.Add(new HyperedgeMember { NodeId = node.Name, Role = "parent" });
                foreach (HypergraphDataNode child in node.Children)
                {
                    edge.Members.Add(new HyperedgeMember { NodeId = child.Name, Role = "child" });
                }

                hypergraph.Hyperedges.Add(edge);
            }

            foreach (HypergraphDataNode child in node.Children ?? new List<HypergraphDataNode>())
            {
                AddSubdivisionHyperedges(hypergraph, child);
            }
        }

        private static void AddDataNodeAdjacencyHyperedges(FloorPlanHypergraph hypergraph, HypergraphDataNode root)
        {
            HashSet<string> emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HypergraphDataNode node in HypergraphBuilder.FlattenDataNodes(root))
            {
                foreach (string connected in node.Connected ?? new List<string>())
                {
                    if (string.IsNullOrWhiteSpace(connected) || !hypergraph.Nodes.Any(n => string.Equals(n.Id, connected, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    string a = string.CompareOrdinal(node.Name, connected) <= 0 ? node.Name : connected;
                    string b = string.CompareOrdinal(node.Name, connected) <= 0 ? connected : node.Name;
                    string id = "adjacency-" + a + "-" + b;
                    if (!emitted.Add(id))
                    {
                        continue;
                    }

                    Hyperedge edge = new Hyperedge
                    {
                        Id = id,
                        Kind = "adjacency",
                        Weight = 1.0,
                        Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "source", "DataNode.connected" }
                        }
                    };
                    edge.Members.Add(new HyperedgeMember { NodeId = a, Role = "space" });
                    edge.Members.Add(new HyperedgeMember { NodeId = b, Role = "space" });
                    hypergraph.Hyperedges.Add(edge);
                }
            }
        }

        private static void AddTopologyHyperedges(FloorPlanHypergraph hypergraph, TopologyGraph graph)
        {
            int index = 0;
            foreach (AdjacencyEdge simpleEdge in graph.Edges)
            {
                if (!hypergraph.Nodes.Any(n => string.Equals(n.Id, simpleEdge.From, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (!hypergraph.Nodes.Any(n => string.Equals(n.Id, simpleEdge.To, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                index++;
                Hyperedge edge = new Hyperedge
                {
                    Id = "topology-" + index.ToString("000", CultureInfo.InvariantCulture) +
                        "-" + simpleEdge.Kind +
                        "-" + simpleEdge.From +
                        "-" + simpleEdge.To,
                    Kind = HyperedgeKind(simpleEdge.Kind),
                    Weight = 1.0,
                    Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "source", "TopologyGraph.Edges" },
                        { "simpleEdgeKind", simpleEdge.Kind },
                        { "reason", simpleEdge.Reason ?? string.Empty }
                    }
                };
                edge.Members.Add(new HyperedgeMember { NodeId = simpleEdge.From, Role = "from" });
                edge.Members.Add(new HyperedgeMember { NodeId = simpleEdge.To, Role = "to" });
                hypergraph.Hyperedges.Add(edge);
            }
        }

        private static void AddDoorHyperedges(FloorPlanHypergraph hypergraph, LayoutVariant variant)
        {
            foreach (DoorOpening door in variant.DoorsOpenings)
            {
                Hyperedge edge = new Hyperedge
                {
                    Id = "door-" + door.Id,
                    Kind = "door",
                    Weight = Math.Round(Math.Max(0.0, door.Width), 4),
                    Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "source", "DoorOpening" },
                        { "doorId", door.Id },
                        { "hostWall", door.HostWall ?? string.Empty }
                    }
                };
                edge.Members.Add(new HyperedgeMember { NodeId = door.Id, Role = "opening" });
                if (hypergraph.Nodes.Any(n => string.Equals(n.Id, door.HostWall, StringComparison.OrdinalIgnoreCase)))
                {
                    edge.Members.Add(new HyperedgeMember { NodeId = door.HostWall, Role = "host_wall" });
                }

                foreach (string spaceId in door.ConnectsSpaces ?? new List<string>())
                {
                    if (hypergraph.Nodes.Any(n => string.Equals(n.Id, spaceId, StringComparison.OrdinalIgnoreCase)))
                    {
                        edge.Members.Add(new HyperedgeMember { NodeId = spaceId, Role = "connected_space" });
                    }
                }

                if (edge.Members.Count >= 2)
                {
                    hypergraph.Hyperedges.Add(edge);
                }
            }
        }

        private static void BuildIncidence(FloorPlanHypergraph hypergraph)
        {
            hypergraph.Incidence = new List<HypergraphIncidence>();
            int index = 0;
            foreach (Hyperedge edge in hypergraph.Hyperedges)
            {
                foreach (HyperedgeMember member in edge.Members)
                {
                    index++;
                    hypergraph.Incidence.Add(new HypergraphIncidence
                    {
                        Id = "incidence-" + index.ToString("0000", CultureInfo.InvariantCulture),
                        HyperedgeId = edge.Id,
                        NodeId = member.NodeId,
                        Role = member.Role,
                        Weight = edge.Weight == 0.0 ? 1.0 : edge.Weight
                    });
                }
            }
        }

        private static HypergraphMatrices BuildMatrices(FloorPlanHypergraph hypergraph)
        {
            HypergraphMatrices matrices = new HypergraphMatrices();
            matrices.NodeOrder = hypergraph.Nodes
                .Select(n => n.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            matrices.HyperedgeOrder = hypergraph.Hyperedges
                .Select(e => e.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            Dictionary<string, int> nodeIndex = matrices.NodeOrder
                .Select((id, index) => new { id, index })
                .ToDictionary(x => x.id, x => x.index, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> edgeIndex = matrices.HyperedgeOrder
                .Select((id, index) => new { id, index })
                .ToDictionary(x => x.id, x => x.index, StringComparer.OrdinalIgnoreCase);

            matrices.SubdivisionConnectivity = ZeroMatrix(matrices.NodeOrder.Count, matrices.NodeOrder.Count);
            matrices.AdjacencyConnectivity = ZeroMatrix(matrices.NodeOrder.Count, matrices.NodeOrder.Count);
            matrices.Area = ZeroMatrix(matrices.NodeOrder.Count, matrices.NodeOrder.Count);
            matrices.Angle = ZeroMatrix(matrices.NodeOrder.Count, matrices.NodeOrder.Count);
            matrices.Incidence = ZeroMatrix(matrices.NodeOrder.Count, matrices.HyperedgeOrder.Count);

            // A user-provided fixed-element id may legally collide with a
            // generated node id (e.g. "corridor-1"); first-wins instead of the
            // ToDictionary throw that used to kill the whole run.
            Dictionary<string, HypergraphNode> nodes = hypergraph.Nodes
                .GroupBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            foreach (Hyperedge edge in hypergraph.Hyperedges)
            {
                if (edge.Kind == "subdivision")
                {
                    string parentId = edge.Members.Where(m => m.Role == "parent").Select(m => m.NodeId).FirstOrDefault();
                    foreach (HyperedgeMember child in edge.Members.Where(m => m.Role == "child"))
                    {
                        if (parentId != null && nodeIndex.ContainsKey(parentId) && nodeIndex.ContainsKey(child.NodeId))
                        {
                            int row = nodeIndex[parentId];
                            int column = nodeIndex[child.NodeId];
                            matrices.SubdivisionConnectivity[row][column] = 1.0;
                            HypergraphNode childNode;
                            if (nodes.TryGetValue(child.NodeId, out childNode))
                            {
                                matrices.Area[row][column] = childNode.Area;
                                matrices.Angle[row][column] = childNode.Angle == 0.0 ? Math.Round(Math.PI * 2.0, 6) : childNode.Angle;
                            }
                        }
                    }
                }

                if (IsAdjacencyMatrixKind(edge.Kind))
                {
                    List<string> memberIds = edge.Members
                        .Select(m => m.NodeId)
                        .Where(id => nodeIndex.ContainsKey(id))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    for (int i = 0; i < memberIds.Count; i++)
                    {
                        for (int j = i + 1; j < memberIds.Count; j++)
                        {
                            int a = nodeIndex[memberIds[i]];
                            int b = nodeIndex[memberIds[j]];
                            matrices.AdjacencyConnectivity[a][b] = 1.0;
                            matrices.AdjacencyConnectivity[b][a] = 1.0;
                        }
                    }
                }
            }

            foreach (HypergraphIncidence incidence in hypergraph.Incidence)
            {
                if (nodeIndex.ContainsKey(incidence.NodeId) && edgeIndex.ContainsKey(incidence.HyperedgeId))
                {
                    matrices.Incidence[nodeIndex[incidence.NodeId]][edgeIndex[incidence.HyperedgeId]] = incidence.Weight == 0.0 ? 1.0 : incidence.Weight;
                }
            }

            return matrices;
        }

        private static bool IsAdjacencyMatrixKind(string kind)
        {
            return string.Equals(kind, "adjacency", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kind, "circulation_access", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kind, "door", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kind, "facade", StringComparison.OrdinalIgnoreCase);
        }

        private static string HyperedgeKind(string simpleKind)
        {
            switch (simpleKind)
            {
                case "belongs_to":
                    return "containment";
                case "has_door":
                case "connects_to_corridor":
                    return "circulation_access";
                case "has_facade":
                    return "facade";
                case "constraint_requires_facade":
                    return "constraint";
                default:
                    return string.IsNullOrWhiteSpace(simpleKind) ? "relationship" : simpleKind;
            }
        }

        private static List<List<double>> ZeroMatrix(int rows, int columns)
        {
            List<List<double>> matrix = new List<List<double>>();
            for (int i = 0; i < rows; i++)
            {
                List<double> row = new List<double>();
                for (int j = 0; j < columns; j++)
                {
                    row.Add(0.0);
                }

                matrix.Add(row);
            }

            return matrix;
        }

        private List<string> RoomConnections(RoomLayout room, LayoutVariant variant)
        {
            List<string> connected = new List<string>();
            Polygon2 roomPolygon = ToPolygon(room.Polygon);
            foreach (RoomLayout other in variant.Rooms.Where(r => !string.Equals(r.Id, room.Id, StringComparison.OrdinalIgnoreCase)))
            {
                if (!string.Equals(other.UnitId, room.UnitId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (GeometryPredicates.SharedBoundaryLength(roomPolygon, ToPolygon(other.Polygon), _tolerance) > _tolerance)
                {
                    connected.Add(other.Id);
                }
            }

            return connected.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string NormalizeRoomMergeId(string roomType)
        {
            string value = roomType ?? string.Empty;
            if (value.IndexOf("bath", StringComparison.OrdinalIgnoreCase) >= 0) return "bath";
            if (value.IndexOf("kitchen", StringComparison.OrdinalIgnoreCase) >= 0) return "kitchen";
            if (value.IndexOf("living", StringComparison.OrdinalIgnoreCase) >= 0) return "living";
            if (value.IndexOf("bed", StringComparison.OrdinalIgnoreCase) >= 0) return "bed";
            if (value.IndexOf("foyer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("entry", StringComparison.OrdinalIgnoreCase) >= 0) return "foyer";
            if (value.IndexOf("extra", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("storage", StringComparison.OrdinalIgnoreCase) >= 0) return "extra";
            return string.IsNullOrWhiteSpace(value) ? "room" : value;
        }

        private static double RoomSplitAngle(RoomLayout room)
        {
            if (room == null || room.Bounds == null)
            {
                return 0.0;
            }

            return room.Bounds.Width >= room.Bounds.Height ? 0.0 : Math.PI * 0.5;
        }

        private static double CorridorAngle(LineInput line)
        {
            if (line == null || line.Start == null || line.End == null)
            {
                return 0.0;
            }

            double dx = line.End.X - line.Start.X;
            double dy = line.End.Y - line.Start.Y;
            double angle = Math.Atan2(dy, dx);
            return angle < 0.0 ? angle + Math.PI * 2.0 : angle;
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

        private static double PolygonArea(PolygonInput input)
        {
            return Math.Round(Math.Max(0.0, ToPolygon(input).Area()), 4);
        }

        private static Point2 PolygonCentroid(PolygonInput input)
        {
            Polygon2 polygon = ToPolygon(input);
            return polygon.Count == 0 ? new Point2() : polygon.Centroid();
        }

        private static double Distance(Point2 a, Point2 b)
        {
            return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        }

        private bool FixedElementConnectsToCorridor(Polygon2 corridorPolygon, CleanedFixedElement fixedElement)
        {
            if (GeometryPredicates.TouchesOrOverlaps(corridorPolygon, fixedElement.Polygon, _tolerance))
            {
                return true;
            }

            Bounds2 corridorBounds = corridorPolygon.Bounds();
            Bounds2 fixedBounds = fixedElement.Polygon.Bounds();
            bool xOverlap = Math.Min(corridorBounds.MaxX, fixedBounds.MaxX) - Math.Max(corridorBounds.MinX, fixedBounds.MinX) > _tolerance;
            bool yOverlap = Math.Min(corridorBounds.MaxY, fixedBounds.MaxY) - Math.Max(corridorBounds.MinY, fixedBounds.MinY) > _tolerance;
            bool horizontalFaceAdjacent = yOverlap &&
                (Math.Abs(corridorBounds.MaxX - fixedBounds.MinX) <= _tolerance ||
                 Math.Abs(fixedBounds.MaxX - corridorBounds.MinX) <= _tolerance);
            bool verticalFaceAdjacent = xOverlap &&
                (Math.Abs(corridorBounds.MaxY - fixedBounds.MinY) <= _tolerance ||
                 Math.Abs(fixedBounds.MaxY - corridorBounds.MinY) <= _tolerance);
            if (horizontalFaceAdjacent || verticalFaceAdjacent)
            {
                return true;
            }

            foreach (Point2 accessPoint in _input.Source.Access.VerticalCoreAccess)
            {
                if (GeometryPredicates.ContainsPoint(corridorPolygon, accessPoint, _tolerance, true) &&
                    GeometryPredicates.ContainsPoint(fixedElement.Polygon, accessPoint, _tolerance, true))
                {
                    return true;
                }
            }

            return false;
        }

        private static Polygon2 CorridorPolygon(CorridorStrategy corridor)
        {
            return Polygon2.Rectangle(corridor.Id, corridor.MinX, corridor.MinY, corridor.MaxX, corridor.MaxY);
        }

        private static LineInput CorridorCenterline(CorridorStrategy corridor)
        {
            if (corridor.Orientation == CorridorOrientation.Horizontal)
            {
                double y = (corridor.MinY + corridor.MaxY) * 0.5;
                return new LineInput
                {
                    Id = corridor.Id + "-centerline",
                    Start = new Point2(corridor.MinX, y),
                    End = new Point2(corridor.MaxX, y)
                };
            }

            double x = (corridor.MinX + corridor.MaxX) * 0.5;
            return new LineInput
            {
                Id = corridor.Id + "-centerline",
                Start = new Point2(x, corridor.MinY),
                End = new Point2(x, corridor.MaxY)
            };
        }

        private double MinAnyUnitWidth()
        {
            return Math.Max(4.0, _input.Source.Rules.MinRoomWidth + 1.2);
        }

        // Phase 2 drift-to-margin: for a band interval with exactly one perimeter (margin)
        // end, anchor the bay walk at the interior (core / fixed-element) end so the terminal
        // bay — the one that absorbs the leftover slack — lands at the building margin instead
        // of a sliver mid-plan. When the flag is off, or when the interval is all-margin or
        // all-interior (no mid-plan concern), the seeded direction stands, so the random draw
        // is still consumed and only the slack direction of core-split intervals changes.
        private bool ReverseForMarginDrift(double low, double high, double axisMin, double axisMax, bool seededReverse)
        {
            if (!_input.Source.Rules.DriftToMargin)
            {
                return seededReverse;
            }

            bool lowMargin = Math.Abs(low - axisMin) <= _tolerance;
            bool highMargin = Math.Abs(high - axisMax) <= _tolerance;
            if (lowMargin == highMargin)
            {
                return seededReverse;
            }

            // reverse == true starts the cursor at the high end. Start at the interior end so
            // the walk terminates at the margin: low margin -> start high (true); high margin ->
            // start low (false). Either way the answer equals lowMargin.
            return lowMargin;
        }

        // Snaps a bay's far boundary onto the planning grid so adjacent apartments
        // share grid-aligned party walls (a regular bay rhythm instead of arbitrary
        // widths). The cursor side is fixed; only the moving boundary snaps, and the
        // snap is discarded when it would shrink this bay below its minimum or leave
        // the remainder too small to host another unit. A module of 0 is a no-op, so
        // existing gridless layouts stay byte-identical.
        private double SnapBayWidth(double cursor, double width, bool reverse, double remaining, double minUnit)
        {
            double module = _input.Source.Rules.GridModule;
            double boundary = reverse ? cursor - width : cursor + width;
            double snapped = Grid.Snap(boundary, module);
            if (snapped == boundary)
            {
                return width;
            }

            double newWidth = reverse ? cursor - snapped : snapped - cursor;
            if (newWidth >= minUnit && remaining - newWidth >= MinAnyUnitWidth() + _tolerance)
            {
                return newWidth;
            }

            return width;
        }

        private double MinUnitWidth(string type)
        {
            if (type.IndexOf("two", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("2", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Math.Max(8.4, _input.Source.Rules.MinRoomWidth * 3.0);
            }

            if (type.IndexOf("one", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("1", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Math.Max(6.4, _input.Source.Rules.MinRoomWidth * 2.4);
            }

            return Math.Max(4.2, _input.Source.Rules.MinRoomWidth * 1.6);
        }

        private static double Clamp(double value, double min, double max)
        {
            if (max < min)
            {
                return min;
            }

            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static int CombineSeed(int seed, int index)
        {
            unchecked
            {
                int hash = seed == 0 ? 17 : seed;
                hash = (hash * 397) ^ (index + 1);
                return hash;
            }
        }
    }
}
