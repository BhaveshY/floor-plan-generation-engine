using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using FloorPlanGeneration.Topology;

namespace FloorPlanGeneration.Generation.Staedtebau
{
    internal sealed class StaedtebauGenerator
    {
        private readonly CleanedInput _input;
        private readonly Func<LayoutVariant, Polygon2, TopologyGraph> _topologyBuilder;

        public StaedtebauGenerator(CleanedInput input, Func<LayoutVariant, Polygon2, TopologyGraph> topologyBuilder)
        {
            _input = input;
            _topologyBuilder = topologyBuilder;
        }

        public LayoutVariant BuildVariant(int index)
        {
            LayoutVariant variant = new LayoutVariant
            {
                VariantId = "variant-" + (index + 1).ToString("00", CultureInfo.InvariantCulture),
                Seed = _input.Source.Project.Seed,
                Status = "candidate",
                Unoccupied = new List<UnoccupiedLayout>()
            };
            StaedtebauParameters parameters = Normalize(variant.Diagnostics);
            BaseGeometry geometry = DeriveGeometry(parameters, variant.Diagnostics);
            if (geometry == null)
            {
                variant.Status = "failed";
                return variant;
            }

            CorridorPlan corridor = PlanBaseCorridor(geometry, parameters, variant.Diagnostics);
            if (corridor == null)
            {
                variant.Status = "failed";
                return variant;
            }

            List<BandPlan> bands = PlanBands(geometry, corridor, parameters, variant.Diagnostics);
            List<ApartmentPlan> apartments = PlanApartments(index, bands, parameters, variant);
            if (apartments.Count == 0)
            {
                variant.Status = "failed";
                variant.Diagnostics.Add(Diagnostic.Error(
                    "generation.no_units",
                    "Städtebau generation could not fit any apartments.",
                    variant.VariantId));
                return variant;
            }

            corridor = CorrectCorridor(geometry, corridor, apartments, parameters, variant.Diagnostics);
            AssignExtras(geometry, corridor, bands, apartments, variant);
            BuildInterior(corridor, apartments, parameters, variant);
            AddCorridor(corridor, variant);
            BuildSummary(geometry, corridor, apartments, parameters, variant);
            Polygon2 corridorPolygon = Rectangle("corridor-1", corridor.MinX, corridor.MinY, corridor.MaxX, corridor.MaxY);
            variant.Topology = _topologyBuilder(variant, corridorPolygon);
            variant.Status = "candidate";
            return variant;
        }

        private StaedtebauParameters Normalize(List<Diagnostic> diagnostics)
        {
            StaedtebauSettings settings = _input.Source.Staedtebau ?? new StaedtebauSettings();
            StaedtebauParameters parameters = new StaedtebauParameters
            {
                FacadeGrid = Positive(settings.FacadeGrid, 1.25, "facadeGrid", diagnostics),
                FacadeThickness = Positive(settings.FacadeThickness, 0.40, "facadeThickness", diagnostics),
                NorthMix = settings.NorthMix ?? string.Empty,
                SouthMix = settings.SouthMix ?? string.Empty,
                CorridorWidth = Positive(settings.CorridorWidth, 1.80, "corridorWidth", diagnostics),
                DoorWidth = Positive(_input.Source.Rules.DoorWidth, 0.90, "doorWidth", diagnostics),
                CorridorAfterBathroom = Positive(settings.CorridorAfterBathroom, 1.80, "corridorAfterBathroom", diagnostics),
                CorridorEndOverride = ValidNullable(settings.CorridorEndOverride),
                CorridorWall = Positive(settings.CorridorWallThickness, 0.20, "corridorWallThickness", diagnostics),
                PartyWall = Positive(settings.PartyWallThickness, 0.10, "partyWallThickness", diagnostics),
                BathWidth = Positive(settings.BathroomWidth, 1.60, "bathroomWidth", diagnostics),
                BathDepth = Positive(settings.BathroomDepth, 3.10, "bathroomDepth", diagnostics),
                BathOffset = Positive(settings.BathroomCorridorOffset, 0.15, "bathroomCorridorOffset", diagnostics),
                AccessibleBathWidth = Positive(settings.AccessibleBathroomWidth, 1.60, "accessibleBathroomWidth", diagnostics),
                AccessibleBathDepth = Positive(settings.AccessibleBathroomDepth, 3.10, "accessibleBathroomDepth", diagnostics),
                AccessibleMovement = Positive(settings.AccessibleMovement, 1.20, "accessibleMovement", diagnostics),
                KitchenWidth = Positive(settings.KitchenWidth, 2.40, "kitchenWidth", diagnostics),
                KitchenDepth = Positive(settings.KitchenDepth, 3.10, "kitchenDepth", diagnostics),
                MinBandDepth = Positive(settings.MinBandDepth, 4.00, "minBandDepth", diagnostics),
                Tolerance = _input.Tolerance
            };
            foreach (UnitTypeTarget target in _input.Source.Program.TargetUnitTypes.OrderBy(t => TypeOrder(t.Type)))
            {
                double targetArea = target.TargetArea > 0.0 ? target.TargetArea : (target.MinArea + target.MaxArea) * 0.5;
                double minimumWidth = target.MinFacadeWidth > 0.0 ? target.MinFacadeWidth : DefaultWidth(target.Type);
                parameters.Types.Add(new TypeConstraint
                {
                    Type = NormalizeType(target.Type),
                    MinFacadeWidth = minimumWidth,
                    MinArea = target.MinArea,
                    TargetArea = targetArea,
                    MaxArea = target.MaxArea
                });
            }

            return parameters;
        }

        private BaseGeometry DeriveGeometry(StaedtebauParameters parameters, List<Diagnostic> diagnostics)
        {
            Bounds2 external = _input.Floorplate.Bounds();
            if (!IsRectangle(_input.Floorplate, external, parameters.Tolerance))
            {
                diagnostics.Add(Diagnostic.Issue(
                    "error",
                    "staedtebau.external_boundary_missing",
                    "The Städtebau v2 mode requires one rectangular external boundary.",
                    _input.Floorplate.SourceId,
                    "geometry",
                    _input.Floorplate.Area(),
                    "axis-aligned rectangle"));
                return null;
            }

            List<CleanedFixedElement> cores = _input.FixedElements
                .Where(f => f.Type.IndexOf("core", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (cores.Count != 1)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "error",
                    cores.Count == 0 ? "staedtebau.core_missing" : "staedtebau.multiple_cores",
                    "The Städtebau v2 mode requires exactly one rectangular circulation core.",
                    "fixedElements",
                    "geometry",
                    cores.Count,
                    "exactly 1 core"));
                return null;
            }

            Bounds2 rawCore = cores[0].Polygon.Bounds();
            if (!IsRectangle(cores[0].Polygon, rawCore, parameters.Tolerance))
            {
                diagnostics.Add(Diagnostic.Issue(
                    "error",
                    "staedtebau.core_not_rectangular",
                    "The circulation core must be rectangular in Städtebau v2 mode.",
                    cores[0].Id,
                    "geometry",
                    cores[0].Polygon.Area(),
                    "axis-aligned rectangle"));
                return null;
            }

            Bounds2 inner = new Bounds2(
                external.MinX + parameters.FacadeThickness,
                external.MinY + parameters.FacadeThickness,
                external.MaxX - parameters.FacadeThickness,
                external.MaxY - parameters.FacadeThickness);
            if (inner.Width <= parameters.FacadeGrid * 2.0 || inner.Height <= parameters.CorridorWidth + parameters.MinBandDepth)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "error",
                    "staedtebau.facade_consumes_boundary",
                    "The façade inset leaves insufficient internal area for the configured grid and corridor.",
                    "staedtebau.facadeThickness",
                    "geometry",
                    inner.Area,
                    "positive internal boundary with at least one usable band"));
                return null;
            }

            Bounds2 core = Intersect(rawCore, inner);
            if (core.Width <= parameters.Tolerance || core.Height <= parameters.Tolerance)
            {
                diagnostics.Add(Diagnostic.Error(
                    "staedtebau.core_outside_internal_boundary",
                    "The circulation core does not intersect the internal boundary.",
                    cores[0].Id));
                return null;
            }
            if (Math.Abs(core.Area - rawCore.Area) > parameters.Tolerance)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "info",
                    "staedtebau.core_clamped",
                    "Clamped the circulation core to the internal façade boundary.",
                    cores[0].Id,
                    "geometry",
                    rawCore.Area - core.Area,
                    "core inside the internal boundary"));
            }

            double axis = _input.Source.Staedtebau.AxisX ?? core.Center().X;
            axis = Math.Max(inner.MinX, Math.Min(inner.MaxX, axis));
            if (!_input.Source.Staedtebau.AxisX.HasValue)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "info",
                    "staedtebau.axis_derived",
                    "Derived the X-axis from the circulation core centre.",
                    cores[0].Id,
                    "normalize",
                    axis,
                    "inside the internal boundary"));
            }

            parameters.AxisX = axis;
            return new BaseGeometry { External = external, Internal = inner, Core = core, AxisX = axis };
        }

        private CorridorPlan PlanBaseCorridor(BaseGeometry geometry, StaedtebauParameters parameters, List<Diagnostic> diagnostics)
        {
            double centerY = geometry.Core.Center().Y;
            if (_input.Source.Access.CorridorCenterlines.Count > 0)
            {
                LineInput line = _input.Source.Access.CorridorCenterlines[0];
                if (Math.Abs(line.Start.Y - line.End.Y) <= parameters.Tolerance)
                {
                    centerY = (line.Start.Y + line.End.Y) * 0.5;
                }
                else
                {
                    diagnostics.Add(Diagnostic.Issue(
                        "warning",
                        "staedtebau.corridor_line_ignored",
                        "Ignored a non-horizontal corridor centreline and centred the corridor on the core.",
                        line.Id,
                        "corridor",
                        null,
                        "horizontal centreline"));
                }
            }

            double minimumY = centerY - parameters.CorridorWidth * 0.5;
            double maximumY = centerY + parameters.CorridorWidth * 0.5;
            if (minimumY < geometry.Internal.MinY)
            {
                maximumY += geometry.Internal.MinY - minimumY;
                minimumY = geometry.Internal.MinY;
            }
            if (maximumY > geometry.Internal.MaxY)
            {
                minimumY -= maximumY - geometry.Internal.MaxY;
                maximumY = geometry.Internal.MaxY;
            }
            if (minimumY < geometry.Internal.MinY || maximumY > geometry.Internal.MaxY)
            {
                diagnostics.Add(Diagnostic.Error(
                    "staedtebau.corridor_does_not_fit",
                    "The configured clear corridor does not fit inside the internal boundary.",
                    "staedtebau.corridorWidth"));
                return null;
            }

            return new CorridorPlan
            {
                MinX = geometry.Internal.MinX,
                MaxX = geometry.Internal.MaxX,
                MinY = minimumY,
                MaxY = maximumY,
                Source = "base"
            };
        }

        private List<BandPlan> PlanBands(
            BaseGeometry geometry,
            CorridorPlan corridor,
            StaedtebauParameters parameters,
            List<Diagnostic> diagnostics)
        {
            List<BandPlan> bands = new List<BandPlan>
            {
                new BandPlan { Side = "north", MinY = corridor.MaxY, MaxY = geometry.Internal.MaxY },
                new BandPlan { Side = "south", MinY = geometry.Internal.MinY, MaxY = corridor.MinY }
            };
            foreach (BandPlan band in bands)
            {
                if (band.Depth + parameters.Tolerance < parameters.MinBandDepth)
                {
                    diagnostics.Add(Diagnostic.Issue(
                        "warning",
                        "staedtebau.band_skipped",
                        "Skipped the " + band.Side + " band because it is too shallow.",
                        band.Side,
                        "bands",
                        band.Depth,
                        ">= " + parameters.MinBandDepth.ToString("0.00", CultureInfo.InvariantCulture) + " m"));
                    continue;
                }

                band.CoreIntersects = geometry.Core.MinY < band.MaxY - parameters.Tolerance &&
                    geometry.Core.MaxY > band.MinY + parameters.Tolerance;
                if (band.CoreIntersects)
                {
                    AddWing(band, 'a', 1, geometry.Internal.MinX, geometry.Core.MinX, parameters, diagnostics);
                    AddWing(band, 'b', -1, geometry.Core.MaxX, geometry.Internal.MaxX, parameters, diagnostics);
                }
                else
                {
                    double minimumWidth = parameters.Types.Min(t => t.MinFacadeWidth);
                    double leftWidth = geometry.AxisX - geometry.Internal.MinX;
                    double rightWidth = geometry.Internal.MaxX - geometry.AxisX;
                    if (leftWidth + parameters.Tolerance < minimumWidth || rightWidth + parameters.Tolerance < minimumWidth)
                    {
                        AddWing(band, 'a', 1, geometry.Internal.MinX, geometry.Internal.MaxX, parameters, diagnostics, true);
                        diagnostics.Add(Diagnostic.Info(
                            "staedtebau.linear_wing",
                            "Used one linear wing because one side of the mirror axis was too narrow.",
                            band.Side));
                    }
                    else
                    {
                        AddWing(band, 'a', 1, geometry.Internal.MinX, geometry.AxisX, parameters, diagnostics);
                        AddWing(band, 'b', -1, geometry.AxisX, geometry.Internal.MaxX, parameters, diagnostics);
                    }
                }
            }

            return bands;
        }

        private static void AddWing(
            BandPlan band,
            char wing,
            int direction,
            double minimumX,
            double maximumX,
            StaedtebauParameters parameters,
            List<Diagnostic> diagnostics,
            bool linear = false)
        {
            double width = maximumX - minimumX;
            int totalModules = ModuleMath.EpsFloor(width / parameters.FacadeGrid);
            int minimumModules = ModuleMath.EpsCeil(parameters.Types.Min(t => t.MinFacadeWidth) / parameters.FacadeGrid);
            string id = band.Side + "-" + (linear ? "linear" : wing.ToString());
            if (totalModules < minimumModules)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.wing_skipped",
                    "Skipped " + id + " because it cannot fit the smallest apartment type.",
                    id,
                    "bands",
                    width,
                    ">= " + parameters.Types.Min(t => t.MinFacadeWidth).ToString("0.00", CultureInfo.InvariantCulture) + " m"));
                return;
            }

            band.Wings.Add(new WingPlan
            {
                Id = id,
                Side = band.Side,
                Wing = wing,
                Direction = direction,
                MinX = minimumX,
                MaxX = maximumX,
                MinY = band.MinY,
                MaxY = band.MaxY,
                TotalModules = totalModules,
                Residual = width - totalModules * parameters.FacadeGrid
            });
        }

        private List<ApartmentPlan> PlanApartments(
            int variantIndex,
            List<BandPlan> bands,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            List<ApartmentPlan> apartments = new List<ApartmentPlan>();
            foreach (BandPlan band in bands)
            {
                foreach (WingPlan wing in band.Wings)
                {
                    Dictionary<string, ModuleBounds> bounds = parameters.Types.ToDictionary(
                        t => t.Type,
                        t => ModuleMath.BoundsFor(t, wing.Depth, parameters.FacadeGrid),
                        StringComparer.Ordinal);
                    string raw = wing.Side == "north" ? parameters.NorthMix : parameters.SouthMix;
                    List<string> mix;
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        List<MixCandidate> ranked = MixPlanning.SelectRanked(wing, bounds, parameters.FacadeGrid);
                        if (ranked.Count == 0)
                        {
                            AddWingSkipped(wing, variant.Diagnostics, "No automatic apartment mix fits the wing.");
                            continue;
                        }
                        mix = ranked[Math.Min(variantIndex, ranked.Count - 1)].Sequence;
                    }
                    else
                    {
                        mix = MixPlanning.Fit(MixPlanning.Parse(raw, wing.Id, variant.Diagnostics), wing, bounds, variant.Diagnostics);
                    }
                    if (mix.Count == 0)
                    {
                        AddWingSkipped(wing, variant.Diagnostics, "The configured apartment mix became empty after fitting.");
                        continue;
                    }
                    foreach (string type in mix.Distinct(StringComparer.Ordinal).Where(type => bounds[type].MaximumClamped))
                    {
                        variant.Diagnostics.Add(Diagnostic.Issue(
                            "warning",
                            "staedtebau.max_below_minimum",
                            "The configured type cannot satisfy both its minimum façade and maximum area at this band depth.",
                            type,
                            "module-math",
                            wing.Depth,
                            "maximum modules >= minimum modules"));
                    }

                    AllocationResult allocation = MixPlanning.Allocate(mix, wing.TotalModules, bounds, parameters.FacadeGrid);
                    allocation.Apartments[0].Width += wing.Residual;
                    PlaceWing(wing, allocation, apartments, variant);
                    ValidatePreliminary(allocation, parameters.Types, apartments, variant.Diagnostics);
                }
            }

            return apartments;
        }

        private static void PlaceWing(
            WingPlan wing,
            AllocationResult allocation,
            List<ApartmentPlan> apartments,
            LayoutVariant variant)
        {
            double cursor = wing.Direction > 0 ? wing.MinX : wing.MaxX;
            int startIndex = apartments.Count;
            for (int i = 0; i < allocation.Apartments.Count; i++)
            {
                ApartmentAllocation item = allocation.Apartments[i];
                double minimumX = wing.Direction > 0 ? cursor : cursor - item.Width;
                double maximumX = wing.Direction > 0 ? cursor + item.Width : cursor;
                ApartmentPlan apartment = new ApartmentPlan
                {
                    Id = "unit-" + wing.Id + "-" + (i + 1).ToString("00", CultureInfo.InvariantCulture),
                    Type = item.Type,
                    WingId = wing.Id,
                    Side = wing.Side,
                    Wing = wing.Wing,
                    Direction = wing.Direction,
                    Index = i + 1,
                    Rect = new Bounds2(minimumX, wing.MinY, maximumX, wing.MaxY)
                };
                apartments.Add(apartment);
                cursor += wing.Direction * item.Width;
            }
            if (allocation.UnusedModules > 0)
            {
                double minimumX = wing.Direction > 0 ? cursor : wing.MinX;
                double maximumX = wing.Direction > 0 ? wing.MaxX : cursor;
                AddUnoccupied(variant, "rest-" + wing.Id, new Bounds2(minimumX, wing.MinY, maximumX, wing.MaxY), wing.Id, "all_units_at_maximum");
                variant.Diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.inner_remainder",
                    "Left an unoccupied inner strip because every apartment reached its maximum module count.",
                    wing.Id,
                    "placement",
                    (maximumX - minimumX) * (wing.MaxY - wing.MinY),
                    "0 m²"));
            }
            if (apartments.Count == startIndex)
            {
                AddWingSkipped(wing, variant.Diagnostics, "No apartments were placed.");
            }
        }

        private static void ValidatePreliminary(
            AllocationResult allocation,
            IReadOnlyList<TypeConstraint> constraints,
            List<ApartmentPlan> apartments,
            List<Diagnostic> diagnostics)
        {
            int offset = apartments.Count - allocation.Apartments.Count;
            for (int i = 0; i < allocation.Apartments.Count; i++)
            {
                ApartmentPlan plan = apartments[offset + i];
                double area = plan.Rect.Area;
                TypeConstraint constraint = constraints.Single(item => item.Type == plan.Type);
                AddAreaIssue(plan.Id, area, constraint, "preliminary", diagnostics);
            }
        }

        private CorridorPlan CorrectCorridor(
            BaseGeometry geometry,
            CorridorPlan corridor,
            List<ApartmentPlan> apartments,
            StaedtebauParameters parameters,
            List<Diagnostic> diagnostics)
        {
            double minimumX;
            double maximumX;
            string source;
            if (parameters.CorridorEndOverride.HasValue)
            {
                minimumX = geometry.Internal.MinX + parameters.CorridorEndOverride.Value;
                maximumX = geometry.Internal.MaxX - parameters.CorridorEndOverride.Value;
                source = "override";
            }
            else
            {
                List<ApartmentPlan> left = apartments.Where(a => Math.Abs(a.Rect.MinX - geometry.Internal.MinX) <= parameters.Tolerance).ToList();
                List<ApartmentPlan> right = apartments.Where(a => Math.Abs(a.Rect.MaxX - geometry.Internal.MaxX) <= parameters.Tolerance).ToList();
                minimumX = left.Count == 0
                    ? corridor.MinX
                    : left.Min(a => a.Rect.MaxX - BathWidth(a.Type, parameters) - parameters.CorridorAfterBathroom);
                maximumX = right.Count == 0
                    ? corridor.MaxX
                    : right.Max(a => a.Rect.MinX + BathWidth(a.Type, parameters) + parameters.CorridorAfterBathroom);
                source = "bathroom";
            }
            minimumX = Math.Max(geometry.Internal.MinX, minimumX);
            maximumX = Math.Min(geometry.Internal.MaxX, maximumX);
            bool valid = maximumX > minimumX + parameters.Tolerance;
            if (!valid)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.corridor_correction_rejected",
                    "Rejected the corrected corridor ends and retained the base corridor.",
                    "corridor-1",
                    "corridor",
                    maximumX - minimumX,
                    "serves the core and is at least the minimum corridor length"));
                return corridor;
            }

            return new CorridorPlan
            {
                MinX = minimumX,
                MaxX = maximumX,
                MinY = corridor.MinY,
                MaxY = corridor.MaxY,
                Source = source
            };
        }

        private void AssignExtras(
            BaseGeometry geometry,
            CorridorPlan corridor,
            List<BandPlan> bands,
            List<ApartmentPlan> apartments,
            LayoutVariant variant)
        {
            double middleY = (corridor.MinY + corridor.MaxY) * 0.5;
            AssignCorridorEndExtra(true, geometry.Internal.MinX, corridor.MinX, corridor, middleY, apartments, variant);
            AssignCorridorEndExtra(false, corridor.MaxX, geometry.Internal.MaxX, corridor, middleY, apartments, variant);
            foreach (BandPlan band in bands.Where(b => b.CoreIntersects))
            {
                double nearY = band.Side == "north" ? geometry.Core.MaxY : band.MinY;
                double farY = band.Side == "north" ? band.MaxY : geometry.Core.MinY;
                double minimumY = Math.Min(nearY, farY);
                double maximumY = Math.Max(nearY, farY);
                if (maximumY - minimumY <= _input.Tolerance)
                {
                    continue;
                }
                double splitX = Math.Max(geometry.Core.MinX, Math.Min(geometry.Core.MaxX, geometry.AxisX));
                AssignCoreExtra(band, 'a', new Bounds2(geometry.Core.MinX, minimumY, splitX, maximumY), apartments, variant);
                AssignCoreExtra(band, 'b', new Bounds2(splitX, minimumY, geometry.Core.MaxX, maximumY), apartments, variant);
            }
        }

        private static void AssignCorridorEndExtra(
            bool left,
            double minimumX,
            double maximumX,
            CorridorPlan corridor,
            double middleY,
            List<ApartmentPlan> apartments,
            LayoutVariant variant)
        {
            if (maximumX - minimumX <= 1e-9)
            {
                return;
            }
            AssignExtraToCorner(left, "north", new Bounds2(minimumX, middleY, maximumX, corridor.MaxY), apartments, variant);
            AssignExtraToCorner(left, "south", new Bounds2(minimumX, corridor.MinY, maximumX, middleY), apartments, variant);
        }

        private static void AssignExtraToCorner(
            bool left,
            string side,
            Bounds2 rect,
            List<ApartmentPlan> apartments,
            LayoutVariant variant)
        {
            ApartmentPlan target = apartments.Where(a => a.Side == side)
                .OrderBy(a => left ? a.Rect.MinX : -a.Rect.MaxX)
                .FirstOrDefault();
            if (target == null)
            {
                AddUnoccupied(variant, "rest-extra-corridor-" + side + (left ? "-left" : "-right"), rect, side, "extra_unassigned");
                return;
            }
            target.Extras.Add(new ExtraPlan
            {
                Id = "extra-corridor-end-" + target.Id + (left ? "-left" : "-right"),
                Kind = "corridor_end",
                Label = "Zuschlag Flurende",
                Rect = rect
            });
        }

        private static void AssignCoreExtra(
            BandPlan band,
            char wing,
            Bounds2 rect,
            List<ApartmentPlan> apartments,
            LayoutVariant variant)
        {
            if (rect.Area <= 1e-9)
            {
                return;
            }
            ApartmentPlan target = apartments.Where(a => a.Side == band.Side && a.Wing == wing)
                .OrderByDescending(a => a.Index)
                .FirstOrDefault();
            if (target == null)
            {
                AddUnoccupied(variant, "rest-extra-core-" + band.Side + "-" + wing, rect, band.Side, "extra_unassigned");
                variant.Diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.extra_unassigned",
                    "Could not assign an area behind the core to a neighbouring apartment.",
                    band.Side + "-" + wing,
                    "extras",
                    rect.Area,
                    "assigned to a core-facing apartment"));
                return;
            }
            target.Extras.Add(new ExtraPlan
            {
                Id = "extra-core-back-" + target.Id,
                Kind = "core_back",
                Label = "Zuschlag hinter Kern",
                Rect = rect
            });
        }

        private void BuildInterior(
            CorridorPlan corridor,
            List<ApartmentPlan> apartments,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            Dictionary<string, TypeConstraint> constraints = parameters.Types.ToDictionary(
                item => item.Type,
                item => item,
                StringComparer.Ordinal);
            foreach (IGrouping<string, ApartmentPlan> wing in apartments.GroupBy(a => a.WingId, StringComparer.Ordinal))
            {
                List<ApartmentPlan> ordered = wing.OrderBy(a => a.Index).ToList();
                for (int i = 0; i < ordered.Count; i++)
                {
                    ApartmentPlan apartment = ordered[i];
                    ApartmentPlan previous = i > 0 ? ordered[i - 1] : null;
                    ApartmentPlan next = i + 1 < ordered.Count ? ordered[i + 1] : null;
                    BuildClearGeometry(apartment, previous, next, corridor, parameters, variant);
                    BathroomPlan bathroom = PlanBathroom(apartment, corridor, parameters, variant.Diagnostics);
                    BuildRooms(apartment, bathroom, corridor, parameters, variant);
                    AddUnit(apartment, constraints[apartment.Type], variant);
                }
            }
        }

        private static void BuildClearGeometry(
            ApartmentPlan apartment,
            ApartmentPlan previous,
            ApartmentPlan next,
            CorridorPlan corridor,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            bool leftNeighbour = previous != null && Math.Abs(previous.Rect.MaxX - apartment.Rect.MinX) <= parameters.Tolerance ||
                next != null && Math.Abs(next.Rect.MaxX - apartment.Rect.MinX) <= parameters.Tolerance;
            bool rightNeighbour = previous != null && Math.Abs(previous.Rect.MinX - apartment.Rect.MaxX) <= parameters.Tolerance ||
                next != null && Math.Abs(next.Rect.MinX - apartment.Rect.MaxX) <= parameters.Tolerance;
            double minimumX = apartment.Rect.MinX + (leftNeighbour ? parameters.PartyWall * 0.5 : 0.0);
            double maximumX = apartment.Rect.MaxX - (rightNeighbour ? parameters.PartyWall * 0.5 : 0.0);
            double overlapMinimum = Math.Max(minimumX, corridor.MinX);
            double overlapMaximum = Math.Min(maximumX, corridor.MaxX);
            if (overlapMaximum <= overlapMinimum)
            {
                apartment.ClearRects.Add(new Bounds2(minimumX, apartment.Rect.MinY, maximumX, apartment.Rect.MaxY));
            }
            else if (apartment.Side == "north")
            {
                AddRect(apartment.ClearRects, minimumX, apartment.Rect.MinY, overlapMinimum, apartment.Rect.MaxY);
                AddRect(apartment.ClearRects, overlapMinimum, apartment.Rect.MinY + parameters.CorridorWall, overlapMaximum, apartment.Rect.MaxY);
                AddRect(apartment.ClearRects, overlapMaximum, apartment.Rect.MinY, maximumX, apartment.Rect.MaxY);
            }
            else
            {
                AddRect(apartment.ClearRects, minimumX, apartment.Rect.MinY, overlapMinimum, apartment.Rect.MaxY);
                AddRect(apartment.ClearRects, overlapMinimum, apartment.Rect.MinY, overlapMaximum, apartment.Rect.MaxY - parameters.CorridorWall);
                AddRect(apartment.ClearRects, overlapMaximum, apartment.Rect.MinY, maximumX, apartment.Rect.MaxY);
            }
            apartment.ClearArea = apartment.ClearRects.Sum(r => r.Area) + apartment.Extras.Sum(e => e.Rect.Area);
            AddCorridorWall(apartment, overlapMinimum, overlapMaximum, parameters, variant);
            if (next != null)
            {
                AddPartyWall(apartment, next, parameters, variant);
            }
        }

        private static BathroomPlan PlanBathroom(
            ApartmentPlan apartment,
            CorridorPlan corridor,
            StaedtebauParameters parameters,
            List<Diagnostic> diagnostics)
        {
            bool accessible = apartment.Type == "3z";
            double width = accessible ? parameters.AccessibleBathWidth : parameters.BathWidth;
            double depth = accessible ? parameters.AccessibleBathDepth : parameters.BathDepth;
            bool ahead = apartment.Index % 2 == 1;
            bool worldRight = ahead ? apartment.Direction > 0 : apartment.Direction < 0;
            double minimumX = worldRight ? apartment.Rect.MaxX - width - parameters.PartyWall * 0.5 : apartment.Rect.MinX + parameters.PartyWall * 0.5;
            double maximumX = worldRight ? apartment.Rect.MaxX - parameters.PartyWall * 0.5 : minimumX + width;
            double minimumY;
            double maximumY;
            if (apartment.Side == "north")
            {
                minimumY = apartment.Rect.MinY + parameters.CorridorWall + parameters.BathOffset;
                maximumY = minimumY + depth;
            }
            else
            {
                maximumY = apartment.Rect.MaxY - parameters.CorridorWall - parameters.BathOffset;
                minimumY = maximumY - depth;
            }
            Bounds2 nominal = new Bounds2(minimumX, minimumY, maximumX, maximumY);
            Bounds2 clearBounds = new Bounds2(
                apartment.ClearRects.Min(r => r.MinX),
                apartment.ClearRects.Min(r => r.MinY),
                apartment.ClearRects.Max(r => r.MaxX),
                apartment.ClearRects.Max(r => r.MaxY));
            Bounds2 clamped = Intersect(nominal, clearBounds);
            if (clamped.Width < 0.9 || clamped.Height < 1.6)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.bathroom_rejected",
                    "Rejected a bathroom that became unusably small after clamping.",
                    apartment.Id,
                    "bathrooms",
                    clamped.Area,
                    "at least 0.9 m x 1.6 m"));
                return null;
            }
            return new BathroomPlan
            {
                Rect = clamped,
                Accessible = accessible,
                Clamped = Math.Abs(clamped.Area - nominal.Area) > parameters.Tolerance
            };
        }

        private static void BuildRooms(
            ApartmentPlan apartment,
            BathroomPlan bathroom,
            CorridorPlan corridor,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            double minimumX = apartment.ClearRects.Min(r => r.MinX);
            double maximumX = apartment.ClearRects.Max(r => r.MaxX);
            double width = maximumX - minimumX;
            List<Tuple<string, double>> columns = new List<Tuple<string, double>>();
            if (apartment.Type == "1z")
            {
                columns.Add(Tuple.Create("living_sleeping", width));
            }
            else if (apartment.Type == "2z")
            {
                double bedroom = Math.Max(2.90, Math.Min(3.80, width * 0.40));
                if (width - bedroom < 3.40) bedroom = Math.Max(2.70, width - 3.40);
                columns.Add(Tuple.Create("living", Math.Max(0.1, width - bedroom)));
                columns.Add(Tuple.Create("bedroom", Math.Max(0.1, bedroom)));
            }
            else
            {
                double room = Math.Max(2.80, Math.Min(3.40, width * 0.27));
                if (width - 2.0 * room < 3.60) room = (width - 3.60) * 0.5;
                columns.Add(Tuple.Create("living", Math.Max(0.1, width - 2.0 * room)));
                columns.Add(Tuple.Create("bedroom", Math.Max(0.1, room)));
                columns.Add(Tuple.Create("additional_room", Math.Max(0.1, room)));
            }
            Bounds2 kitchen = null;
            List<Bounds2> wetZones = new List<Bounds2>();
            if (bathroom != null)
            {
                wetZones.Add(bathroom.Rect);
                Bounds2 candidate = KitchenRect(apartment, bathroom.Rect, parameters);
                Bounds2 clearBounds = new Bounds2(
                    apartment.ClearRects.Min(r => r.MinX),
                    apartment.ClearRects.Min(r => r.MinY),
                    apartment.ClearRects.Max(r => r.MaxX),
                    apartment.ClearRects.Max(r => r.MaxY));
                candidate = Intersect(candidate, clearBounds);
                if (candidate.Width >= 1.20 && candidate.Height >= 1.60)
                {
                    kitchen = candidate;
                    wetZones.Add(candidate);
                }
                else
                {
                    variant.Diagnostics.Add(Diagnostic.Info(
                        "staedtebau.kitchen_skipped",
                        "Skipped a kitchen zone that did not fit beside the bathroom.",
                        apartment.Id));
                }
            }
            double mainMinimumY = apartment.Side == "north"
                ? (wetZones.Count > 0 ? wetZones.Max(zone => zone.MaxY) : apartment.Rect.MinY + parameters.CorridorWall)
                : apartment.Rect.MinY;
            double mainMaximumY = apartment.Side == "south"
                ? (wetZones.Count > 0 ? wetZones.Min(zone => zone.MinY) : apartment.Rect.MaxY - parameters.CorridorWall)
                : apartment.Rect.MaxY;
            double cursor = apartment.Direction > 0 ? minimumX : maximumX;
            int roomIndex = 0;
            foreach (Tuple<string, double> column in columns)
            {
                double columnMin = apartment.Direction > 0 ? cursor : cursor - column.Item2;
                double columnMax = apartment.Direction > 0 ? cursor + column.Item2 : cursor;
                Bounds2 room = new Bounds2(columnMin, mainMinimumY, columnMax, mainMaximumY);
                AddRoom(apartment, column.Item1, room, true, ++roomIndex, variant);
                cursor += apartment.Direction * column.Item2;
            }
            if (bathroom != null)
            {
                AddRoom(apartment, "bathroom", bathroom.Rect, false, 1, variant);
                if (kitchen != null)
                {
                    AddRoom(apartment, "kitchen", kitchen, false, 1, variant);
                }
            }
            AddDoor(apartment, bathroom, corridor, parameters, variant);
        }

        private static Bounds2 KitchenRect(ApartmentPlan apartment, Bounds2 bathroom, StaedtebauParameters parameters)
        {
            bool bathroomRight = bathroom.Center().X > apartment.Rect.Center().X;
            double minimumX = bathroomRight ? bathroom.MinX - parameters.KitchenWidth : bathroom.MaxX;
            double maximumX = bathroomRight ? bathroom.MinX : bathroom.MaxX + parameters.KitchenWidth;
            minimumX = Math.Max(apartment.Rect.MinX, minimumX);
            maximumX = Math.Min(apartment.Rect.MaxX, maximumX);
            if (apartment.Side == "north")
            {
                return new Bounds2(minimumX, bathroom.MinY, maximumX, Math.Min(apartment.Rect.MaxY, bathroom.MinY + parameters.KitchenDepth));
            }
            return new Bounds2(minimumX, Math.Max(apartment.Rect.MinY, bathroom.MaxY - parameters.KitchenDepth), maximumX, bathroom.MaxY);
        }

        private static void AddUnit(ApartmentPlan apartment, TypeConstraint constraint, LayoutVariant variant)
        {
            UnitLayout unit = new UnitLayout
            {
                Id = apartment.Id,
                Type = apartment.Type,
                Polygon = PolygonInput(apartment.Id, apartment.Rect),
                Bounds = apartment.Rect,
                Area = Round(apartment.Rect.Area + apartment.Extras.Sum(e => e.Rect.Area)),
                FacadeLength = Round(apartment.Rect.Width),
                Score = 1.0,
                Extras = apartment.Extras.Select(ToExtraLayout).ToList(),
                Clear = new ClearGeometryLayout
                {
                    ClearArea = Round(apartment.ClearArea),
                    Regions = apartment.ClearRects
                        .Select(r => PolygonInput("clear-" + apartment.Id, r))
                        .Concat(apartment.Extras.Select(extra => PolygonInput("clear-" + extra.Id, extra.Rect)))
                        .ToList()
                }
            };
            unit.Rooms = variant.Rooms.Where(r => r.UnitId == unit.Id).ToList();
            variant.Units.Add(unit);
            variant.Labels.Add(new LabelLayout
            {
                Id = "label-" + unit.Id,
                TargetId = unit.Id,
                Text = unit.Type.ToUpperInvariant() + "  " + unit.Area.ToString("0.0", CultureInfo.InvariantCulture) + " m²",
                Location = unit.Bounds.Center()
            });
            // Type ranges govern the façade subdivision rectangle. Mandatory
            // core/corridor extras remain part of the reported gross unit area,
            // but must not make an otherwise valid module allocation fail twice.
            AddAreaIssue(apartment.Id, apartment.Rect.Area, constraint, "final", variant.Diagnostics);
            foreach (ExtraPlan extra in apartment.Extras)
            {
                variant.Labels.Add(new LabelLayout
                {
                    Id = "label-" + extra.Id,
                    TargetId = extra.Id,
                    Text = extra.Label,
                    Location = extra.Rect.Center()
                });
            }
        }

        private static void AddCorridor(CorridorPlan corridor, LayoutVariant variant)
        {
            Bounds2 bounds = new Bounds2(corridor.MinX, corridor.MinY, corridor.MaxX, corridor.MaxY);
            variant.Corridors.Add(new CorridorLayout
            {
                Id = "corridor-1",
                Polygon = PolygonInput("corridor-1", bounds),
                Bounds = bounds,
                Width = bounds.Height,
                Centerline = new LineInput
                {
                    Id = "corridor-1-centerline",
                    Start = new Point2(bounds.MinX, bounds.Center().Y),
                    End = new Point2(bounds.MaxX, bounds.Center().Y)
                }
            });
        }

        private void BuildSummary(
            BaseGeometry geometry,
            CorridorPlan corridor,
            List<ApartmentPlan> apartments,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            Dictionary<string, TypeConstraint> constraints = parameters.Types.ToDictionary(
                item => item.Type,
                item => item,
                StringComparer.Ordinal);
            Bounds2 corridorBounds = new Bounds2(corridor.MinX, corridor.MinY, corridor.MaxX, corridor.MaxY);
            double overlap = Intersect(corridorBounds, geometry.Core).Area;
            double corridorNet = corridorBounds.Area - overlap;
            double apartmentGross = variant.Units.Sum(u => u.Area);
            double innerRemainder = variant.Unoccupied.Where(u => u.Reason == "all_units_at_maximum").Sum(u => u.Area);
            double explicitOther = variant.Unoccupied.Where(u => u.Reason != "all_units_at_maximum").Sum(u => u.Area);
            double facade = geometry.External.Area - geometry.Internal.Area;
            double accountedWithoutOther = facade + geometry.Core.Area + corridorNet + apartmentGross + innerRemainder;
            double other = Math.Max(explicitOther, geometry.External.Area - accountedWithoutOther);
            FloorAreaSummary summary = new FloorAreaSummary
            {
                ExternalGrossArea = Round(geometry.External.Area),
                FacadeGrid = Round(parameters.FacadeGrid),
                InternalArea = Round(geometry.Internal.Area),
                FacadeArea = Round(facade),
                CoreArea = Round(geometry.Core.Area),
                CorridorGrossArea = Round(corridorBounds.Area),
                CorridorCoreOverlapArea = Round(overlap),
                CorridorNetArea = Round(corridorNet),
                CoreAndCorridorArea = Round(geometry.Core.Area + corridorNet),
                ExtraArea = Round(apartments.Sum(a => a.Extras.Sum(e => e.Rect.Area))),
                InnerUnoccupiedArea = Round(innerRemainder),
                OtherUnassignedArea = Round(other),
                Efficiency = Round(apartmentGross / Math.Max(1e-9, apartmentGross + corridorNet))
            };
            summary.UnitTypes = variant.Units.GroupBy(u => u.Type, StringComparer.Ordinal)
                .OrderBy(g => TypeOrder(g.Key))
                .Select(g => new UnitTypeSummary
                {
                    Type = g.Key,
                    Count = g.Count(),
                    MinFacadeWidth = Round(constraints[g.Key].MinFacadeWidth),
                    MinArea = Round(constraints[g.Key].MinArea),
                    TargetArea = Round(constraints[g.Key].TargetArea),
                    MaxArea = Round(constraints[g.Key].MaxArea),
                    GrossArea = Round(g.Sum(u => u.Area)),
                    ClearArea = Round(g.Sum(u => u.Clear != null ? u.Clear.ClearArea : 0.0))
                })
                .ToList();
            double right = facade + geometry.Core.Area + corridorNet + apartmentGross + innerRemainder + other;
            double tolerance = Math.Max(0.05, geometry.External.Area * 0.005);
            summary.Reconciliation = new FloorAreaReconciliation
            {
                LeftSide = Round(geometry.External.Area),
                RightSide = Round(right),
                Difference = Round(Math.Abs(geometry.External.Area - right)),
                Tolerance = Round(tolerance),
                Passed = Math.Abs(geometry.External.Area - right) <= tolerance
            };
            if (!summary.Reconciliation.Passed)
            {
                variant.Diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.reconciliation_mismatch",
                    "The generated area categories do not reconcile to the external gross area.",
                    variant.VariantId,
                    "summary",
                    summary.Reconciliation.Difference,
                    "<= " + summary.Reconciliation.Tolerance.ToString("0.0000", CultureInfo.InvariantCulture) + " m²"));
            }
            variant.Summary = summary;
        }

        private static void AddRoom(
            ApartmentPlan apartment,
            string type,
            Bounds2 rect,
            bool daylight,
            int index,
            LayoutVariant variant)
        {
            if (rect.Area <= 1e-9)
            {
                return;
            }
            string id = apartment.Id + "-" + type + "-" + index.ToString(CultureInfo.InvariantCulture);
            variant.Rooms.Add(new RoomLayout
            {
                Id = id,
                UnitId = apartment.Id,
                RoomType = type,
                Polygon = PolygonInput(id, rect),
                Bounds = rect,
                Area = Round(rect.Area),
                Dimensions = new SpaceDimensions { Width = Round(rect.Width), Depth = Round(rect.Height) },
                Daylight = daylight
            });
        }

        private static void AddDoor(
            ApartmentPlan apartment,
            BathroomPlan bathroom,
            CorridorPlan corridor,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            double minimumX = Math.Max(apartment.Rect.MinX + parameters.PartyWall, corridor.MinX);
            double maximumX = Math.Min(apartment.Rect.MaxX - parameters.PartyWall, corridor.MaxX);
            double locationX = bathroom != null
                ? (bathroom.Rect.Center().X < apartment.Rect.Center().X ? bathroom.Rect.MaxX + 0.45 : bathroom.Rect.MinX - 0.45)
                : (minimumX + maximumX) * 0.5;
            locationX = Math.Max(minimumX, Math.Min(maximumX, locationX));
            variant.DoorsOpenings.Add(new DoorOpening
            {
                Id = "door-" + apartment.Id,
                Location = new Point2(locationX, apartment.Side == "north" ? apartment.Rect.MinY : apartment.Rect.MaxY),
                Width = parameters.DoorWidth,
                HostWall = "wall-corridor-" + apartment.Id,
                ConnectsSpaces = new List<string> { apartment.Id, "corridor-1" }
            });
        }

        private static void AddCorridorWall(
            ApartmentPlan apartment,
            double minimumX,
            double maximumX,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            if (maximumX <= minimumX)
            {
                return;
            }
            double y = apartment.Side == "north" ? apartment.Rect.MinY : apartment.Rect.MaxY;
            variant.Walls.Add(new WallLayout
            {
                Id = "wall-corridor-" + apartment.Id,
                Centerline = new LineInput
                {
                    Id = "wall-corridor-" + apartment.Id + "-line",
                    Start = new Point2(minimumX, y),
                    End = new Point2(maximumX, y)
                },
                Thickness = parameters.CorridorWall,
                LayerType = "corridor_wall"
            });
        }

        private static void AddPartyWall(
            ApartmentPlan apartment,
            ApartmentPlan next,
            StaedtebauParameters parameters,
            LayoutVariant variant)
        {
            double x = Math.Abs(apartment.Rect.MaxX - next.Rect.MinX) <= parameters.Tolerance
                ? apartment.Rect.MaxX
                : apartment.Rect.MinX;
            string first = string.Compare(apartment.Id, next.Id, StringComparison.Ordinal) <= 0 ? apartment.Id : next.Id;
            string second = first == apartment.Id ? next.Id : apartment.Id;
            variant.Walls.Add(new WallLayout
            {
                Id = "wall-party-" + first + "-" + second,
                Centerline = new LineInput
                {
                    Id = "wall-party-" + first + "-" + second + "-line",
                    Start = new Point2(x, apartment.Rect.MinY),
                    End = new Point2(x, apartment.Rect.MaxY)
                },
                Thickness = parameters.PartyWall,
                LayerType = "party_wall"
            });
        }

        private static ExtraAreaLayout ToExtraLayout(ExtraPlan plan)
        {
            return new ExtraAreaLayout
            {
                Id = plan.Id,
                Kind = plan.Kind,
                Label = plan.Label,
                Polygon = PolygonInput(plan.Id, plan.Rect),
                Bounds = plan.Rect,
                Area = Round(plan.Rect.Area)
            };
        }

        private static void AddUnoccupied(LayoutVariant variant, string id, Bounds2 rect, string wingId, string reason)
        {
            if (rect == null || rect.Area <= 1e-9)
            {
                return;
            }
            variant.Unoccupied.Add(new UnoccupiedLayout
            {
                Id = id,
                Polygon = PolygonInput(id, rect),
                Bounds = rect,
                Area = Round(rect.Area),
                WingId = wingId,
                Reason = reason
            });
        }

        private static void AddWingSkipped(WingPlan wing, List<Diagnostic> diagnostics, string message)
        {
            diagnostics.Add(Diagnostic.Issue(
                "warning",
                "staedtebau.wing_skipped",
                message,
                wing.Id,
                "mix",
                wing.TotalModules,
                "at least one fitting apartment"));
        }

        private static void AddAreaIssue(
            string apartmentId,
            double area,
            TypeConstraint constraint,
            string stage,
            List<Diagnostic> diagnostics)
        {
            string expected = constraint.MinArea.ToString("0.0", CultureInfo.InvariantCulture) + "-" +
                constraint.MaxArea.ToString("0.0", CultureInfo.InvariantCulture) + " m²";
            if (area < constraint.MinArea - 0.01)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.area_below_minimum",
                    "Apartment gross area is below its type minimum.",
                    apartmentId,
                    stage,
                    Round(area),
                    expected));
            }
            if (area > constraint.MaxArea + 0.01)
            {
                diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.area_above_maximum",
                    "Apartment gross area is above its type maximum.",
                    apartmentId,
                    stage,
                    Round(area),
                    expected));
            }
        }

        private static void AddRect(List<Bounds2> rectangles, double minX, double minY, double maxX, double maxY)
        {
            if (maxX - minX > 1e-9 && maxY - minY > 1e-9)
            {
                rectangles.Add(new Bounds2(minX, minY, maxX, maxY));
            }
        }

        private static Bounds2 Intersect(Bounds2 a, Bounds2 b)
        {
            return new Bounds2(
                Math.Max(a.MinX, b.MinX),
                Math.Max(a.MinY, b.MinY),
                Math.Min(a.MaxX, b.MaxX),
                Math.Min(a.MaxY, b.MaxY));
        }

        private static Polygon2 Rectangle(string id, double minX, double minY, double maxX, double maxY)
        {
            return Polygon2.Rectangle(id, minX, minY, maxX, maxY);
        }

        private static PolygonInput PolygonInput(string id, Bounds2 bounds)
        {
            return GeometryCleaner.ToPolygonInput(Rectangle(id, bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY));
        }

        private static bool IsRectangle(Polygon2 polygon, Bounds2 bounds, double tolerance)
        {
            return polygon != null && polygon.Count == 4 && Math.Abs(polygon.Area() - bounds.Area) <= Math.Max(tolerance * tolerance, 1e-6);
        }

        private static double Positive(double value, double fallback, string name, List<Diagnostic> diagnostics)
        {
            if (!double.IsNaN(value) && !double.IsInfinity(value) && value > 0.0)
            {
                return value;
            }
            diagnostics.Add(Diagnostic.Warning(
                "staedtebau.parameter_reset",
                "Reset invalid Städtebau parameter '" + name + "' to its default.",
                "staedtebau." + name));
            return fallback;
        }

        private static double? ValidNullable(double? value)
        {
            return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) && value.Value >= 0.0
                ? value
                : null;
        }

        private static double BathWidth(string type, StaedtebauParameters parameters)
        {
            return type == "3z" ? parameters.AccessibleBathWidth : parameters.BathWidth;
        }

        private static double DefaultWidth(string type)
        {
            if (NormalizeType(type) == "1z") return 3.50;
            if (NormalizeType(type) == "2z") return 5.00;
            return 6.25;
        }

        private static string NormalizeType(string type)
        {
            string value = (type ?? string.Empty).Trim().ToLowerInvariant();
            if (value == "1" || value == "1z" || value == "studio") return "1z";
            if (value == "2" || value == "2z" || value == "one_bed") return "2z";
            return "3z";
        }

        private static int TypeOrder(string type)
        {
            string normalized = NormalizeType(type);
            if (normalized == "1z") return 1;
            if (normalized == "2z") return 2;
            return 3;
        }

        private static double Round(double value)
        {
            return Math.Round(value, 4, MidpointRounding.AwayFromZero);
        }

    }
}
