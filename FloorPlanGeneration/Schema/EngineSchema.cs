using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Topology;

namespace FloorPlanGeneration.Schema
{
    public sealed class EngineInput
    {
        public EngineInput()
        {
            Project = new ProjectInfo();
            Floorplate = new FloorplateInput();
            FixedElements = new List<FixedElementInput>();
            Access = new AccessInput();
            Facade = new FacadeInput();
            Program = new ProgramBrief();
            Rules = new RuleSet();
            GenerationSettings = new GenerationSettings();
            Staedtebau = new StaedtebauSettings();
        }

        public ProjectInfo Project { get; set; }
        public FloorplateInput Floorplate { get; set; }
        public List<FixedElementInput> FixedElements { get; set; }
        public AccessInput Access { get; set; }
        public FacadeInput Facade { get; set; }
        public ProgramBrief Program { get; set; }
        public RuleSet Rules { get; set; }
        public GenerationSettings GenerationSettings { get; set; }
        public StaedtebauSettings Staedtebau { get; set; }
    }

    public sealed class StaedtebauSettings
    {
        public StaedtebauSettings()
        {
            FacadeGrid = 1.25;
            FacadeThickness = 0.40;
            NorthMix = string.Empty;
            SouthMix = string.Empty;
            CorridorWidth = 1.80;
            CorridorAfterBathroom = 1.80;
            CorridorWallThickness = 0.20;
            PartyWallThickness = 0.10;
            BathroomWidth = 1.60;
            BathroomDepth = 3.10;
            BathroomCorridorOffset = 0.15;
            AccessibleBathroomWidth = 1.60;
            AccessibleBathroomDepth = 3.10;
            AccessibleMovement = 1.20;
            KitchenWidth = 2.40;
            KitchenDepth = 3.10;
            MinBandDepth = 4.00;
        }

        public double FacadeGrid { get; set; }
        public double FacadeThickness { get; set; }
        public double? AxisX { get; set; }
        public string NorthMix { get; set; }
        public string SouthMix { get; set; }
        public double CorridorWidth { get; set; }
        public double CorridorAfterBathroom { get; set; }
        public double? CorridorEndOverride { get; set; }
        public double CorridorWallThickness { get; set; }
        public double PartyWallThickness { get; set; }
        public double BathroomWidth { get; set; }
        public double BathroomDepth { get; set; }
        public double BathroomCorridorOffset { get; set; }
        public double AccessibleBathroomWidth { get; set; }
        public double AccessibleBathroomDepth { get; set; }
        public double AccessibleMovement { get; set; }
        public double KitchenWidth { get; set; }
        public double KitchenDepth { get; set; }
        public double MinBandDepth { get; set; }
    }

    public sealed class ProjectInfo
    {
        public ProjectInfo()
        {
            Id = "project";
            Name = "Untitled plan";
            Units = "m";
            Tolerance = 0.01;
            Seed = 1;
        }

        public string Id { get; set; }
        public string Name { get; set; }
        public string Units { get; set; }
        public double Tolerance { get; set; }
        public int Seed { get; set; }
    }

    public sealed class FloorplateInput
    {
        public FloorplateInput()
        {
            Outer = new PolygonInput();
            Holes = new List<PolygonInput>();
        }

        public PolygonInput Outer { get; set; }
        public List<PolygonInput> Holes { get; set; }
    }

    public sealed class PolygonInput
    {
        public PolygonInput()
        {
            Id = string.Empty;
            Points = new List<Point2>();
        }

        public string Id { get; set; }
        public List<Point2> Points { get; set; }
    }

    public sealed class LineInput
    {
        public LineInput()
        {
            Id = string.Empty;
            Start = new Point2();
            End = new Point2();
        }

        public string Id { get; set; }
        public Point2 Start { get; set; }
        public Point2 End { get; set; }
    }

    public sealed class FixedElementInput
    {
        public FixedElementInput()
        {
            Id = string.Empty;
            Type = "core";
            Polygon = new PolygonInput();
            BlocksGeneration = true;
        }

        public string Id { get; set; }
        public string Type { get; set; }
        public PolygonInput Polygon { get; set; }
        public bool BlocksGeneration { get; set; }
    }

    public sealed class AccessInput
    {
        public AccessInput()
        {
            EntryPoints = new List<Point2>();
            VerticalCoreAccess = new List<Point2>();
            CorridorStartPoints = new List<Point2>();
            CorridorEndPoints = new List<Point2>();
            CorridorCenterlines = new List<LineInput>();
        }

        public List<Point2> EntryPoints { get; set; }
        public List<Point2> VerticalCoreAccess { get; set; }
        public List<Point2> CorridorStartPoints { get; set; }
        public List<Point2> CorridorEndPoints { get; set; }
        public List<LineInput> CorridorCenterlines { get; set; }
    }

    public sealed class FacadeInput
    {
        public FacadeInput()
        {
            Segments = new List<FacadeSegmentInput>();
            DaylightCapableEdges = new List<string>();
            NonDaylightEdges = new List<string>();
        }

        public List<FacadeSegmentInput> Segments { get; set; }
        public List<string> DaylightCapableEdges { get; set; }
        public List<string> NonDaylightEdges { get; set; }
    }

    public sealed class FacadeSegmentInput
    {
        public FacadeSegmentInput()
        {
            Id = string.Empty;
            Start = new Point2();
            End = new Point2();
            DaylightCapable = true;
        }

        public string Id { get; set; }
        public Point2 Start { get; set; }
        public Point2 End { get; set; }
        public bool DaylightCapable { get; set; }
    }

    public sealed class ProgramBrief
    {
        public ProgramBrief()
        {
            TargetUnitTypes = new List<UnitTypeTarget>();
            RoomTypes = new List<RoomTypeRule>();
            Dwelling = new DwellingProgram();
        }

        public List<UnitTypeTarget> TargetUnitTypes { get; set; }
        public List<RoomTypeRule> RoomTypes { get; set; }

        /// <summary>
        /// Explicit room counts for "single_dwelling" layouts. Lets a brief ask
        /// for an exact program ("2 bedrooms, 2 bathrooms, a study and a balcony")
        /// instead of the coarse unit-type string. Ignored by "multi_unit".
        /// </summary>
        public DwellingProgram Dwelling { get; set; }
    }

    /// <summary>
    /// The room program for a single apartment. Sentinel defaults preserve the
    /// historic behavior when a field is omitted: Bedrooms = -1 derives the count
    /// from the unit type, Bathrooms = 0 means "one", and every optional room
    /// defaults to none. Connected layouts preserve all requested rooms or
    /// return diagnostics. Legacy band layouts can reduce optional counts.
    /// </summary>
    public sealed class DwellingProgram
    {
        public DwellingProgram()
        {
            Bedrooms = -1;
            Bathrooms = 0;
            Kitchens = 0;
            Livings = 0;
            Study = 0;
            Dining = 0;
            Store = 0;
            Utility = 0;
            Pooja = 0;
            Balcony = 0;
        }

        // A connected plan uses an explicit access hall, private rooms and
        // physical openings. Omission retains compatibility with saved band layouts.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ConnectedPlan { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OpenKitchen { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool CompactHall { get; set; }
        // An en suite is one of Bathrooms. A guest WC is an additional room.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Ensuite { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool GuestWc { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string LivingSide { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EntrySide { get; set; }

        public int Bedrooms { get; set; }
        public int Bathrooms { get; set; }

        // Kitchens = 0 and Livings = 0 mean "one" (the historic default); both can
        // be raised so a brief like "2 BHK with 2 kitchens" produces two kitchens.
        public int Kitchens { get; set; }
        public int Livings { get; set; }
        public int Study { get; set; }
        public int Dining { get; set; }
        public int Store { get; set; }
        public int Utility { get; set; }
        public int Pooja { get; set; }
        public int Balcony { get; set; }
    }

    public sealed class UnitTypeTarget
    {
        public UnitTypeTarget()
        {
            Type = "studio";
            MinArea = 30.0;
            MaxArea = 110.0;
            TargetCount = 0;
            TargetRatio = 0.0;
            Weight = 1.0;
            TargetArea = 0.0;
            MinFacadeWidth = 0.0;
        }

        public string Type { get; set; }
        public double MinArea { get; set; }
        public double MaxArea { get; set; }
        public int TargetCount { get; set; }
        public double TargetRatio { get; set; }
        public double Weight { get; set; }
        public double TargetArea { get; set; }
        public double MinFacadeWidth { get; set; }
    }

    public sealed class RoomTypeRule
    {
        public RoomTypeRule()
        {
            Type = string.Empty;
            MinArea = 0.0;
            MaxArea = 0.0;
            MinWidth = 0.0;
            MinDepth = 0.0;
            MaxAspect = 0.0;
            RequiresDaylight = false;
            IsWet = false;
        }

        public string Type { get; set; }
        public double MinArea { get; set; }
        public double MaxArea { get; set; }
        public double MinWidth { get; set; }
        public double MinDepth { get; set; }

        // Largest acceptable long:short proportion before the room reads as a
        // leftover slot. 0 means unconstrained (the no-op default), matching how
        // the Min* fields default to 0 = "no rule".
        public double MaxAspect { get; set; }
        public bool RequiresDaylight { get; set; }
        public bool IsWet { get; set; }
    }

    public sealed class RuleSet
    {
        public RuleSet()
        {
            MinCorridorWidth = 1.8;
            MinRoomWidth = 2.4;
            MinRoomDepth = 2.4;
            DoorWidth = 0.9;
            WetRoomAdjacencyPreferred = true;
            RequireDaylightForBedrooms = true;
            RequireDaylightForLiving = true;
            MinUnitArea = 25.0;
            GridModule = 0.0;
            ApplyFurnitureMinimums = false;
            CorridorSpine = false;
            DriftToMargin = false;
            UsePortfolioPriors = false;
        }

        public double MinCorridorWidth { get; set; }
        public double MinRoomWidth { get; set; }
        public double MinRoomDepth { get; set; }
        public double DoorWidth { get; set; }
        public bool WetRoomAdjacencyPreferred { get; set; }
        public bool RequireDaylightForBedrooms { get; set; }
        public bool RequireDaylightForLiving { get; set; }
        public double MinUnitArea { get; set; }

        // Planning/structural grid module in metres. 0 means "no grid" — the
        // historic free-proportion behaviour, kept byte-identical. A positive
        // value snaps interior partitions to that module so plans read on-grid.
        public double GridModule { get; set; }

        // Opt-in (architectural-finetuning Phase 1): when true, interior room
        // partitions are grown best-effort toward furniture-derived per-type
        // minimum dimensions (German Neufert / DIN 18040-2). false is a hard
        // no-op, so opted-out plans stay byte-identical to the historic engine.
        public bool ApplyFurnitureMinimums { get; set; }

        // Opt-in (architectural-finetuning Phase 2): when true, the corridor is a
        // deliberate spine — candidate placements are scored by pure geometry and
        // ranked, and variant i takes the i-th best (no seeded pick). false keeps
        // the historic seeded pick, byte-identical to the legacy engine.
        public bool CorridorSpine { get; set; }

        // Opt-in (architectural-finetuning Phase 2): when true, unit bays are filled
        // from the interior end of each band interval so leftover slack accrues to
        // the building-perimeter bay instead of a sliver jammed against the core
        // mid-plan. false keeps the historic seeded fill direction, byte-identical.
        public bool DriftToMargin { get; set; }

        // Opt-in (architectural-finetuning Phase 3): when true, room/unit proportions
        // are pulled toward owned-data priors (typical EBA-portfolio proportions) and
        // variant scoring rewards prior-preferred room adjacencies. false applies no
        // prior, byte-identical to the historic engine. See PortfolioPriors.
        public bool UsePortfolioPriors { get; set; }
    }

    public sealed class GenerationSettings
    {
        public GenerationSettings()
        {
            VariantCount = 8;
            TimeLimitMilliseconds = 1000;
            Strictness = "balanced";
            WeightedVariation = true;
            LayoutMode = "multi_unit";
            ScoringWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            RecommendVariant = false;
            CritiqueVariants = false;
        }

        public int VariantCount { get; set; }
        public int TimeLimitMilliseconds { get; set; }
        public string Strictness { get; set; }
        public bool WeightedVariation { get; set; }

        /// <summary>
        /// Opt-in (architectural-finetuning Phase 4): when true, the engine attaches an
        /// explicit, explainable <see cref="VariantRecommendation"/> over the already-sorted
        /// variants to <see cref="EngineOutput.Recommendation"/>. false leaves the output
        /// byte-identical to the historic engine (the property stays null and is omitted).
        /// Output annotation only — never re-orders or mutates the variants themselves.
        /// </summary>
        public bool RecommendVariant { get; set; }

        /// <summary>
        /// Opt-in (architectural-finetuning Phase 5): when true, the engine attaches a soft
        /// <see cref="QualityCritique"/> flagging weak variants (daylight/egress/proportion/
        /// adjacency) to <see cref="EngineOutput.Critique"/>. false leaves the output
        /// byte-identical to the historic engine (the property stays null and is omitted).
        /// Advisory only — never changes pass/fail, ordering, or geometry.
        /// </summary>
        public bool CritiqueVariants { get; set; }

        /// <summary>
        /// "multi_unit" (default): corridor + unit bands across a building floor.
        /// "single_dwelling": the floorplate IS one apartment; rooms are generated
        /// directly with no corridor, no core and no unit banding.
        /// </summary>
        public string LayoutMode { get; set; }

        public Dictionary<string, double> ScoringWeights { get; set; }
    }

    public sealed class EngineOutput
    {
        public EngineOutput()
        {
            ProjectId = string.Empty;
            Status = "not_started";
            Metadata = new EngineMetadata();
            Variants = new List<LayoutVariant>();
            Diagnostics = new List<Diagnostic>();
        }

        public string ProjectId { get; set; }
        public string Status { get; set; }
        public EngineMetadata Metadata { get; set; }
        public List<LayoutVariant> Variants { get; set; }
        public List<Diagnostic> Diagnostics { get; set; }

        /// <summary>
        /// Phase-4 recommendation over <see cref="Variants"/>. Null (and omitted from the
        /// serialized output) unless <see cref="GenerationSettings.RecommendVariant"/> is set,
        /// which keeps the off-path output byte-identical to the historic engine.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public VariantRecommendation Recommendation { get; set; }

        /// <summary>
        /// Phase-5 soft quality critique over <see cref="Variants"/>. Null (and omitted from
        /// the serialized output) unless <see cref="GenerationSettings.CritiqueVariants"/> is
        /// set, which keeps the off-path output byte-identical to the historic engine.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public QualityCritique Critique { get; set; }
    }

    /// <summary>
    /// Phase-4 (architectural-finetuning) recommendation over a generated variant set:
    /// a machine-readable pointer to the surfaced best variant, a 1-based ranking, and a
    /// short human rationale. Produced by <see cref="Generation.VariantRecommender"/>.
    /// </summary>
    public sealed class VariantRecommendation
    {
        public VariantRecommendation()
        {
            RecommendedVariantId = string.Empty;
            Rationale = string.Empty;
            Ranking = new List<VariantRanking>();
        }

        public string RecommendedVariantId { get; set; }
        public string Rationale { get; set; }
        public List<VariantRanking> Ranking { get; set; }
    }

    /// <summary>
    /// One variant's place in the Phase-4 ranking: its 1-based rank in the engine's sort
    /// order, the score it earned, whether it passed validation, and the criteria it leads on.
    /// </summary>
    public sealed class VariantRanking
    {
        public VariantRanking()
        {
            VariantId = string.Empty;
            Rank = 0;
            Score = 0.0;
            Passed = false;
            Highlights = new List<string>();
        }

        public string VariantId { get; set; }
        public int Rank { get; set; }
        public double Score { get; set; }
        public bool Passed { get; set; }
        public List<string> Highlights { get; set; }
    }

    /// <summary>
    /// Phase-5 (architectural-finetuning) soft quality gate over a generated variant set:
    /// per-variant findings across daylight/egress/proportion/adjacency plus the ids of the
    /// flagged (weak) variants. Advisory only — never changes pass/fail, ordering, or
    /// geometry. Produced by <see cref="Generation.VariantCritic"/>.
    /// </summary>
    public sealed class QualityCritique
    {
        public QualityCritique()
        {
            FlaggedVariantIds = new List<string>();
            Variants = new List<VariantCritique>();
        }

        public List<string> FlaggedVariantIds { get; set; }
        public List<VariantCritique> Variants { get; set; }
    }

    /// <summary>
    /// One variant's quality assessment: its id, whether it passed hard validation, and the
    /// (possibly empty) list of soft findings the critic raised against it.
    /// </summary>
    public sealed class VariantCritique
    {
        public VariantCritique()
        {
            VariantId = string.Empty;
            Passed = false;
            Findings = new List<CritiqueFinding>();
        }

        public string VariantId { get; set; }
        public bool Passed { get; set; }
        public List<CritiqueFinding> Findings { get; set; }
    }

    /// <summary>
    /// A single soft-quality concern: the dimension it relates to
    /// (daylight | egress | proportion | adjacency), its severity (warning | info), a short
    /// human message, and the dimension's [0,1] quality measure (or the offending ratio).
    /// </summary>
    public sealed class CritiqueFinding
    {
        public CritiqueFinding()
        {
            Dimension = string.Empty;
            Severity = string.Empty;
            Message = string.Empty;
            Score = 0.0;
        }

        public string Dimension { get; set; }
        public string Severity { get; set; }
        public string Message { get; set; }
        public double Score { get; set; }
    }

    public sealed class EngineMetadata
    {
        public const string CurrentSchemaVersion = "1.3";
        public static string ProductName { get; } = typeof(EngineMetadata).Assembly.GetCustomAttribute<AssemblyProductAttribute>().Product;
        public static string ProductVersion { get; } = typeof(EngineMetadata).Assembly.GetName().Version.ToString(3);

        public EngineMetadata()
        {
            SchemaVersion = CurrentSchemaVersion;
            EngineVersion = ProductVersion;
            ProjectUnits = "m";
            Tolerance = 0.01;
            Seed = 1;
            GenerationSettings = new GenerationSettingsSummary();
            Layers = LayerNames.DefaultMap();
            Floorplate = new FloorplateSummary();
        }

        public string SchemaVersion { get; set; }
        public string EngineVersion { get; set; }
        public string ProjectUnits { get; set; }
        public double Tolerance { get; set; }
        public int Seed { get; set; }
        public GenerationSettingsSummary GenerationSettings { get; set; }
        public Dictionary<string, string> Layers { get; set; }
        public FloorplateSummary Floorplate { get; set; }
    }

    public sealed class GenerationSettingsSummary
    {
        public GenerationSettingsSummary()
        {
            VariantCount = 1;
            TimeLimitMilliseconds = 1000;
            Strictness = "balanced";
            WeightedVariation = true;
            LayoutMode = "multi_unit";
            ScoringWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        }

        public int VariantCount { get; set; }
        public int TimeLimitMilliseconds { get; set; }
        public string Strictness { get; set; }
        public bool WeightedVariation { get; set; }
        public string LayoutMode { get; set; }
        public Dictionary<string, double> ScoringWeights { get; set; }
    }

    public sealed class FloorplateSummary
    {
        public FloorplateSummary()
        {
            Bounds = new Bounds2();
            GrossArea = 0.0;
            HoleArea = 0.0;
            BlockingFixedElementArea = 0.0;
            UsableArea = 0.0;
        }

        public Bounds2 Bounds { get; set; }
        public double GrossArea { get; set; }
        public double HoleArea { get; set; }
        public double BlockingFixedElementArea { get; set; }
        public double UsableArea { get; set; }
    }

    public static class LayerNames
    {
        public const string InputBoundary = "FP::Input::Boundary";
        public const string InputHoles = "FP::Input::Holes";
        public const string InputFixed = "FP::Input::Fixed";
        public const string InputAccess = "FP::Input::Access";
        public const string InputFacade = "FP::Input::Facade";
        public const string GeneratedUnits = "FP::Generated::Units";
        public const string GeneratedRooms = "FP::Generated::Rooms";
        public const string GeneratedCorridors = "FP::Generated::Corridors";
        public const string GeneratedWalls = "FP::Generated::Walls";
        public const string GeneratedDoors = "FP::Generated::Doors";
        public const string GeneratedLabels = "FP::Generated::Labels";
        public const string GeneratedDiagnostics = "FP::Generated::Diagnostics";
        public const string GeneratedTopology = "FP::Generated::Topology";
        public const string GeneratedUnoccupied = "FP::Generated::Unoccupied";

        public static Dictionary<string, string> DefaultMap()
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "inputBoundary", InputBoundary },
                { "inputHoles", InputHoles },
                { "inputFixed", InputFixed },
                { "inputAccess", InputAccess },
                { "inputFacade", InputFacade },
                { "units", GeneratedUnits },
                { "rooms", GeneratedRooms },
                { "corridors", GeneratedCorridors },
                { "walls", GeneratedWalls },
                { "doors", GeneratedDoors },
                { "labels", GeneratedLabels },
                { "diagnostics", GeneratedDiagnostics },
                { "topology", GeneratedTopology }
            };
        }
    }

    public sealed class LayoutVariant
    {
        public LayoutVariant()
        {
            VariantId = string.Empty;
            ExternalId = string.Empty;
            Seed = 0;
            Status = "candidate";
            Units = new List<UnitLayout>();
            Rooms = new List<RoomLayout>();
            Corridors = new List<CorridorLayout>();
            Walls = new List<WallLayout>();
            DoorsOpenings = new List<DoorOpening>();
            Labels = new List<LabelLayout>();
            Metrics = new VariantMetrics();
            Validation = new ValidationReport();
            Diagnostics = new List<Diagnostic>();
            Topology = new TopologyGraph();
        }

        public string VariantId { get; set; }
        public string ExternalId { get; set; }
        public int Seed { get; set; }
        public string Status { get; set; }
        public List<UnitLayout> Units { get; set; }
        public List<RoomLayout> Rooms { get; set; }
        public List<CorridorLayout> Corridors { get; set; }
        public List<WallLayout> Walls { get; set; }
        public List<DoorOpening> DoorsOpenings { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<WindowOpening> Windows { get; set; }

        public List<LabelLayout> Labels { get; set; }
        public VariantMetrics Metrics { get; set; }
        public ValidationReport Validation { get; set; }
        public List<Diagnostic> Diagnostics { get; set; }
        public TopologyGraph Topology { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<UnoccupiedLayout> Unoccupied { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FloorAreaSummary Summary { get; set; }
    }

    public sealed class UnitLayout
    {
        public UnitLayout()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            Type = "studio";
            Polygon = new PolygonInput();
            Bounds = new Bounds2();
            Area = 0.0;
            Rooms = new List<RoomLayout>();
            FacadeLength = 0.0;
            Score = 0.0;
            Layer = LayerNames.GeneratedUnits;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public string Type { get; set; }
        public PolygonInput Polygon { get; set; }
        public Bounds2 Bounds { get; set; }
        public double Area { get; set; }
        public List<RoomLayout> Rooms { get; set; }
        public double FacadeLength { get; set; }
        public double Score { get; set; }
        public string Layer { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ExtraAreaLayout> Extras { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ClearGeometryLayout Clear { get; set; }
    }

    public sealed class ExtraAreaLayout
    {
        public ExtraAreaLayout()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            Kind = string.Empty;
            Label = string.Empty;
            Polygon = new PolygonInput();
            Bounds = new Bounds2();
            Layer = LayerNames.GeneratedUnits;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public string Kind { get; set; }
        public string Label { get; set; }
        public PolygonInput Polygon { get; set; }
        public Bounds2 Bounds { get; set; }
        public double Area { get; set; }
        public string Layer { get; set; }
    }

    public sealed class ClearGeometryLayout
    {
        public ClearGeometryLayout()
        {
            Regions = new List<PolygonInput>();
        }

        public double ClearArea { get; set; }
        public List<PolygonInput> Regions { get; set; }
    }

    public sealed class UnoccupiedLayout
    {
        public UnoccupiedLayout()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            Polygon = new PolygonInput();
            Bounds = new Bounds2();
            WingId = string.Empty;
            Reason = string.Empty;
            Layer = LayerNames.GeneratedUnoccupied;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public PolygonInput Polygon { get; set; }
        public Bounds2 Bounds { get; set; }
        public double Area { get; set; }
        public string WingId { get; set; }
        public string Reason { get; set; }
        public string Layer { get; set; }
    }

    public sealed class FloorAreaSummary
    {
        public FloorAreaSummary()
        {
            UnitTypes = new List<UnitTypeSummary>();
            Reconciliation = new FloorAreaReconciliation();
        }

        public double ExternalGrossArea { get; set; }
        public double FacadeGrid { get; set; }
        public double InternalArea { get; set; }
        public double FacadeArea { get; set; }
        public double CoreArea { get; set; }
        public double CorridorGrossArea { get; set; }
        public double CorridorCoreOverlapArea { get; set; }
        public double CorridorNetArea { get; set; }
        public double CoreAndCorridorArea { get; set; }
        public List<UnitTypeSummary> UnitTypes { get; set; }
        public double ExtraArea { get; set; }
        public double InnerUnoccupiedArea { get; set; }
        public double OtherUnassignedArea { get; set; }
        public double Efficiency { get; set; }
        public FloorAreaReconciliation Reconciliation { get; set; }
    }

    public sealed class UnitTypeSummary
    {
        public UnitTypeSummary()
        {
            Type = string.Empty;
        }

        public string Type { get; set; }
        public int Count { get; set; }
        public double MinFacadeWidth { get; set; }
        public double MinArea { get; set; }
        public double TargetArea { get; set; }
        public double MaxArea { get; set; }
        public double GrossArea { get; set; }
        public double ClearArea { get; set; }
    }

    public sealed class FloorAreaReconciliation
    {
        public double LeftSide { get; set; }
        public double RightSide { get; set; }
        public double Difference { get; set; }
        public double Tolerance { get; set; }
        public bool Passed { get; set; }
    }

    public sealed class RoomLayout
    {
        public RoomLayout()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            UnitId = string.Empty;
            RoomType = "room";
            Polygon = new PolygonInput();
            Bounds = new Bounds2();
            Area = 0.0;
            Dimensions = new SpaceDimensions();
            Daylight = false;
            Layer = LayerNames.GeneratedRooms;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public string UnitId { get; set; }
        public string RoomType { get; set; }
        public string PlanLabel { get; set; } = string.Empty;
        public PolygonInput Polygon { get; set; }
        public Bounds2 Bounds { get; set; }
        public double Area { get; set; }
        public SpaceDimensions Dimensions { get; set; }
        public bool Daylight { get; set; }
        public string Layer { get; set; }
    }

    public sealed class SpaceDimensions
    {
        public double Width { get; set; }
        public double Depth { get; set; }
    }

    public sealed class CorridorLayout
    {
        public CorridorLayout()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            Polygon = new PolygonInput();
            Bounds = new Bounds2();
            Centerline = new LineInput();
            Width = 0.0;
            Connections = new List<string>();
            Layer = LayerNames.GeneratedCorridors;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public PolygonInput Polygon { get; set; }
        public Bounds2 Bounds { get; set; }
        public LineInput Centerline { get; set; }
        public double Width { get; set; }
        public List<string> Connections { get; set; }
        public string Layer { get; set; }
    }

    public sealed class WallLayout
    {
        public WallLayout()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            Centerline = new LineInput();
            Thickness = 0.15;
            LayerType = "partition";
            Layer = LayerNames.GeneratedWalls;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public LineInput Centerline { get; set; }
        public double Thickness { get; set; }
        public string LayerType { get; set; }
        public string Layer { get; set; }
    }

    public sealed class DoorOpening
    {
        public DoorOpening()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            Location = new Point2();
            Width = 0.9;
            HostWall = string.Empty;
            ConnectsSpaces = new List<string>();
            Layer = LayerNames.GeneratedDoors;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public Point2 Location { get; set; }
        public double Width { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Kind { get; set; }
        public string HostWall { get; set; }
        public List<string> ConnectsSpaces { get; set; }
        public string Layer { get; set; }
    }

    public sealed class WindowOpening
    {
        public string Id { get; set; }
        public string HostWall { get; set; }
        public string RoomId { get; set; }
        public Point2 Location { get; set; }
        public double Width { get; set; }
    }

    public sealed class LabelLayout
    {
        public LabelLayout()
        {
            Id = string.Empty;
            ExternalId = string.Empty;
            Text = string.Empty;
            Location = new Point2();
            TargetId = string.Empty;
            Layer = LayerNames.GeneratedLabels;
        }

        public string Id { get; set; }
        public string ExternalId { get; set; }
        public string Text { get; set; }
        public Point2 Location { get; set; }
        public string TargetId { get; set; }
        public string Layer { get; set; }
    }

    public sealed class VariantMetrics
    {
        public VariantMetrics()
        {
            Efficiency = 0.0;
            NetGrossRatio = 0.0;
            SellableArea = 0.0;
            CorridorArea = 0.0;
            UnitMixMatch = 0.0;
            GrossArea = 0.0;
            Score = 0.0;
        }

        public double Efficiency { get; set; }
        public double NetGrossRatio { get; set; }
        public double SellableArea { get; set; }
        public double CorridorArea { get; set; }
        public double UnitMixMatch { get; set; }
        public double GrossArea { get; set; }
        public double Score { get; set; }
    }

    public sealed class ValidationReport
    {
        public ValidationReport()
        {
            Passed = false;
            Checks = new List<ValidationCheck>();
        }

        public bool Passed { get; set; }
        public List<ValidationCheck> Checks { get; set; }
    }

    public sealed class ValidationCheck
    {
        public ValidationCheck()
        {
            Name = string.Empty;
            Passed = false;
            Severity = "error";
            Reason = string.Empty;
            SourceId = string.Empty;
        }

        public string Name { get; set; }
        public bool Passed { get; set; }
        public string Severity { get; set; }
        public string Reason { get; set; }
        public string SourceId { get; set; }

    }

    public sealed class Diagnostic
    {
        public Diagnostic()
        {
            Severity = "info";
            Code = string.Empty;
            Message = string.Empty;
            SourceId = string.Empty;
        }

        public string Severity { get; set; }
        public string Code { get; set; }
        public string Message { get; set; }
        public string SourceId { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Stage { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? Measured { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Expected { get; set; }

        public static Diagnostic Info(string code, string message, string sourceId = "")
        {
            return new Diagnostic { Severity = "info", Code = code, Message = message, SourceId = sourceId };
        }

        public static Diagnostic Warning(string code, string message, string sourceId = "")
        {
            return new Diagnostic { Severity = "warning", Code = code, Message = message, SourceId = sourceId };
        }

        public static Diagnostic Error(string code, string message, string sourceId = "")
        {
            return new Diagnostic { Severity = "error", Code = code, Message = message, SourceId = sourceId };
        }

        public static Diagnostic Issue(
            string severity,
            string code,
            string message,
            string sourceId,
            string stage,
            double? measured,
            string expected)
        {
            return new Diagnostic
            {
                Severity = severity,
                Code = code,
                Message = message,
                SourceId = sourceId,
                Stage = stage,
                Measured = measured,
                Expected = expected
            };
        }
    }
}
