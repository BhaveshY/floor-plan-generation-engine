using System.Text.Json;

namespace FloorPlan.Engine.Input;

// The engine input contract (schemas/floor-plan-engine-input.schema.json). It is the v1.2 input shape;
// fields that v3 no longer uses are still accepted and reported as ignored, so existing briefs keep working.

public sealed class EngineInput
{
    public ProjectDto? Project { get; set; }

    public FloorplateDto? Floorplate { get; set; }

    public List<FixedElementDto>? FixedElements { get; set; }

    public AccessDto? Access { get; set; }

    public FacadeDto? Facade { get; set; }

    public ProgramDto? Program { get; set; }

    public RulesDto? Rules { get; set; }

    public GenerationSettingsDto? GenerationSettings { get; set; }

    /// <summary>Removed in v3 (the Städtebau typology mode). Accepted and ignored.</summary>
    public JsonElement? Staedtebau { get; set; }
}

public sealed class ProjectDto
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    public string? Units { get; set; }

    public double? Tolerance { get; set; }

    public int? Seed { get; set; }
}

public sealed class PointDto
{
    public double X { get; set; }

    public double Y { get; set; }
}

public sealed class PolygonDto
{
    public string? Id { get; set; }

    public List<PointDto>? Points { get; set; }
}

public sealed class LineDto
{
    public string? Id { get; set; }

    public PointDto? Start { get; set; }

    public PointDto? End { get; set; }
}

public sealed class FloorplateDto
{
    public PolygonDto? Outer { get; set; }

    public List<PolygonDto>? Holes { get; set; }
}

public sealed class FixedElementDto
{
    public string? Id { get; set; }

    public string? Type { get; set; }

    public PolygonDto? Polygon { get; set; }

    public bool? BlocksGeneration { get; set; }
}

public sealed class AccessDto
{
    public List<PointDto>? EntryPoints { get; set; }

    public List<PointDto>? VerticalCoreAccess { get; set; }

    public List<PointDto>? CorridorStartPoints { get; set; }

    public List<PointDto>? CorridorEndPoints { get; set; }

    public List<LineDto>? CorridorCenterlines { get; set; }
}

public sealed class FacadeSegmentDto
{
    public string? Id { get; set; }

    public PointDto? Start { get; set; }

    public PointDto? End { get; set; }

    public bool? DaylightCapable { get; set; }
}

public sealed class FacadeDto
{
    public List<FacadeSegmentDto>? Segments { get; set; }

    public List<string>? DaylightCapableEdges { get; set; }

    public List<string>? NonDaylightEdges { get; set; }
}

public sealed class UnitTypeTargetDto
{
    public string? Type { get; set; }

    public double? MinArea { get; set; }

    public double? MaxArea { get; set; }

    public int? TargetCount { get; set; }

    public double? TargetRatio { get; set; }

    public double? Weight { get; set; }

    public double? TargetArea { get; set; }

    public double? MinFacadeWidth { get; set; }
}

public sealed class RoomTypeRuleDto
{
    public string? Type { get; set; }

    public double? MinArea { get; set; }

    public double? MaxArea { get; set; }

    public double? MinWidth { get; set; }

    public double? MinDepth { get; set; }

    public double? MaxAspect { get; set; }

    public bool? RequiresDaylight { get; set; }

    public bool? IsWet { get; set; }
}

public sealed class DwellingProgramDto
{
    public int? Bedrooms { get; set; }

    public int? Bathrooms { get; set; }

    public int? Kitchens { get; set; }

    public int? Livings { get; set; }

    public int? Study { get; set; }

    public int? Dining { get; set; }

    public int? Store { get; set; }

    public int? Utility { get; set; }

    public int? Pooja { get; set; }

    public int? Balcony { get; set; }
}

public sealed class ProgramDto
{
    public List<UnitTypeTargetDto>? TargetUnitTypes { get; set; }

    public List<RoomTypeRuleDto>? RoomTypes { get; set; }

    public DwellingProgramDto? Dwelling { get; set; }
}

public sealed class RulesDto
{
    public double? MinCorridorWidth { get; set; }

    public double? MinRoomWidth { get; set; }

    public double? MinRoomDepth { get; set; }

    public double? DoorWidth { get; set; }

    public bool? WetRoomAdjacencyPreferred { get; set; }

    public bool? RequireDaylightForBedrooms { get; set; }

    public bool? RequireDaylightForLiving { get; set; }

    public double? MinUnitArea { get; set; }

    public double? GridModule { get; set; }

    public bool? ApplyFurnitureMinimums { get; set; }

    public bool? CorridorSpine { get; set; }

    public bool? DriftToMargin { get; set; }

    public bool? UsePortfolioPriors { get; set; }
}

public sealed class ScoringWeightsDto
{
    public double? Efficiency { get; set; }

    public double? NetGrossRatio { get; set; }

    public double? UnitMixMatch { get; set; }

    public double? UnitQuality { get; set; }

    public double? Daylight { get; set; }
}

public sealed class GenerationSettingsDto
{
    public int? VariantCount { get; set; }

    public int? TimeLimitMilliseconds { get; set; }

    public string? Strictness { get; set; }

    public bool? WeightedVariation { get; set; }

    public string? LayoutMode { get; set; }

    public ScoringWeightsDto? ScoringWeights { get; set; }

    public bool? RecommendVariant { get; set; }

    public bool? CritiqueVariants { get; set; }
}
