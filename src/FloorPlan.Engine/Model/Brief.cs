using FloorPlan.Engine.Geometry;

namespace FloorPlan.Engine.Model;

/// <summary>
/// Dimensional rules for a room type, in millimetres. Minimums are hard (validation errors); the
/// preferred ranges steer generation and scoring.
/// </summary>
public sealed record RoomSpec(
    RoomType Type,
    long MinWidth,
    long MinArea,
    long PrefMinArea,
    long PrefMaxArea,
    double MaxAspect,
    bool NeedsDaylight,
    bool Wet)
{
    public bool Habitable => Type is RoomType.Living or RoomType.Bedroom or RoomType.Study or RoomType.Dining;
}

/// <summary>A unit type of the mix with its area window (mm²) and target share.</summary>
public sealed record UnitSpec(string Type, int Bedrooms, long MinArea, long MaxArea, double Ratio, int? Count)
{
    public long TargetArea => (MinArea + MaxArea) / 2;
}

/// <summary>Explicit room program for a single dwelling.</summary>
public sealed record DwellingProgram(
    int Bedrooms,
    int Bathrooms,
    int Kitchens,
    int Livings,
    int Studies,
    int Dining,
    int Stores,
    int Utilities,
    int Poojas,
    int Balconies);

public enum LayoutMode
{
    MultiUnit,
    SingleDwelling,
}

public enum Strictness
{
    Relaxed,
    Balanced,
    Strict,
}

/// <summary>Weights of the plan score terms (normalised to sum 1).</summary>
public sealed record ScoreWeights(double Efficiency, double NetGross, double UnitMix, double UnitQuality, double Daylight);

/// <summary>Everything the generator needs, normalised to integer millimetres.</summary>
public sealed record Brief
{
    public required string ProjectId { get; init; }

    public required string ProjectName { get; init; }

    public required Site Site { get; init; }

    public required LayoutMode Mode { get; init; }

    public required IReadOnlyList<UnitSpec> UnitMix { get; init; }

    public required IReadOnlyDictionary<RoomType, RoomSpec> Rooms { get; init; }

    public DwellingProgram? Dwelling { get; init; }

    public required long CorridorWidth { get; init; }

    public required long DoorWidth { get; init; }

    public required long MinUnitArea { get; init; }

    public required long Grid { get; init; }

    public required int Seed { get; init; }

    public required int VariantCount { get; init; }

    public required Strictness Strictness { get; init; }

    public required ScoreWeights Weights { get; init; }

    public required bool WetAdjacencyPreferred { get; init; }

    /// <summary>Optional user-drawn corridors (already thickened, inside the plate).</summary>
    public IReadOnlyList<Rect> ForcedCorridors { get; init; } = Array.Empty<Rect>();

    public RoomSpec Spec(RoomType type) => Rooms[type];
}

/// <summary>Default dimensional rules (German/European residential practice, early design stage).</summary>
public static class Defaults
{
    public const long IdealUnitDepth = 8500;

    public static Dictionary<RoomType, RoomSpec> RoomSpecs() => new()
    {
        [RoomType.Living] = new(RoomType.Living, 3300, 14_000_000, 18_000_000, 32_000_000, 2.0, true, false),
        [RoomType.Bedroom] = new(RoomType.Bedroom, 2700, 9_000_000, 11_000_000, 17_000_000, 1.8, true, false),
        [RoomType.Study] = new(RoomType.Study, 2400, 7_000_000, 8_000_000, 12_000_000, 1.8, true, false),
        [RoomType.Dining] = new(RoomType.Dining, 2600, 7_000_000, 8_000_000, 14_000_000, 2.0, false, false),
        [RoomType.Kitchen] = new(RoomType.Kitchen, 1800, 4_500_000, 6_500_000, 13_000_000, 2.8, false, true),
        [RoomType.Bathroom] = new(RoomType.Bathroom, 1600, 3_500_000, 4_200_000, 7_500_000, 2.4, false, true),
        [RoomType.Wc] = new(RoomType.Wc, 900, 1_200_000, 1_400_000, 3_000_000, 2.6, false, true),
        [RoomType.Hall] = new(RoomType.Hall, 1200, 0, 0, 12_000_000, 99, false, false),
        [RoomType.Storage] = new(RoomType.Storage, 900, 1_000_000, 1_500_000, 6_000_000, 4.0, false, false),
        [RoomType.Utility] = new(RoomType.Utility, 1200, 2_500_000, 3_000_000, 6_000_000, 3.0, false, true),
        [RoomType.Pooja] = new(RoomType.Pooja, 1200, 2_000_000, 2_400_000, 5_000_000, 2.5, false, false),
        [RoomType.Balcony] = new(RoomType.Balcony, 1400, 4_000_000, 5_000_000, 12_000_000, 5.0, false, false),
        [RoomType.Corridor] = new(RoomType.Corridor, 1200, 0, 0, long.MaxValue, 999, false, false),
        [RoomType.Lobby] = new(RoomType.Lobby, 1500, 0, 0, long.MaxValue, 999, false, false),
        [RoomType.Shaft] = new(RoomType.Shaft, 0, 0, 0, long.MaxValue, 999, false, false),
    };

    public static IReadOnlyList<UnitSpec> UnitMix() => new[]
    {
        new UnitSpec("studio", 0, 25_000_000, 45_000_000, 0.3, null),
        new UnitSpec("one_bed", 1, 40_000_000, 65_000_000, 0.4, null),
        new UnitSpec("two_bed", 2, 60_000_000, 90_000_000, 0.3, null),
    };

    /// <summary>Bedroom count and default area window for a unit type name.</summary>
    public static (int Bedrooms, long MinArea, long MaxArea)? UnitType(string type) => type switch
    {
        "studio" => (0, 25_000_000, 45_000_000),
        "one_bed" => (1, 40_000_000, 65_000_000),
        "two_bed" => (2, 60_000_000, 90_000_000),
        "three_bed" => (3, 80_000_000, 115_000_000),
        "four_bed" => (4, 100_000_000, 140_000_000),
        _ => null,
    };

    public static string UnitTypeFor(int bedrooms) => bedrooms switch
    {
        <= 0 => "studio",
        1 => "one_bed",
        2 => "two_bed",
        3 => "three_bed",
        _ => "four_bed",
    };
}
