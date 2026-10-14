using FloorPlan.Engine.Geometry;
using FloorPlan.Engine.Model;

namespace FloorPlan.Engine.Generation;

/// <summary>The rooms one unit must contain.</summary>
public sealed record UnitProgram(
    string UnitType,
    int Bedrooms,
    int Studies,
    int Bathrooms,
    int Wcs,
    int Kitchens,
    int Dining,
    int Stores,
    int Utilities,
    int Poojas,
    int Balconies,
    int ExtraLivings,
    bool OptionalStorage)
{
    public int PrivateRooms => Bedrooms + Studies + ExtraLivings;

    /// <summary>Standard program for a unit type of a multi-unit floor.</summary>
    public static UnitProgram For(string unitType, int bedrooms) => bedrooms switch
    {
        <= 0 => new(unitType, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, false),
        1 => new(unitType, 1, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, true),
        2 => new(unitType, 2, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, true),
        3 => new(unitType, 3, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, true),
        _ => new(unitType, bedrooms, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0, true),
    };

    public static UnitProgram For(DwellingProgram d) => new(
        Defaults.UnitTypeFor(d.Bedrooms),
        Math.Clamp(d.Bedrooms, 0, 6),
        Math.Clamp(d.Studies, 0, 3),
        Math.Clamp(d.Bathrooms, 1, 4),
        0,
        Math.Clamp(d.Kitchens, 1, 2),
        Math.Clamp(d.Dining, 0, 1),
        Math.Clamp(d.Stores, 0, 3),
        Math.Clamp(d.Utilities, 0, 2),
        Math.Clamp(d.Poojas, 0, 2),
        Math.Clamp(d.Balconies, 0, 1),
        Math.Clamp(d.Livings - 1, 0, 2),
        d.Stores == 0);
}

/// <summary>
/// A unit's local frame: u runs along the access edge (frontage), v from the access edge (v = 0) to the
/// opposite side (v = D). Daylight lists the daylight-capable intervals of each side in local coordinates.
/// </summary>
public sealed record UnitContext(
    long W,
    long D,
    IReadOnlyList<Interval> BackDaylight,
    IReadOnlyList<Interval> FrontDaylight,
    IReadOnlyList<Interval> LeftDaylight,
    IReadOnlyList<Interval> RightDaylight,
    bool Dwelling)
{
    /// <summary>A unit whose front is fully glazed and other sides are party walls or circulation.</summary>
    public static UnitContext SingleAspect(long w, long d) => new(w, d, Array.Empty<Interval>(), new[] { new Interval(0, w) }, Array.Empty<Interval>(), Array.Empty<Interval>(), false);

    public UnitContext Mirrored() => this with
    {
        LeftDaylight = RightDaylight,
        RightDaylight = LeftDaylight,
        BackDaylight = BackDaylight.Select(i => new Interval(W - i.Hi, W - i.Lo)).Reverse().ToList(),
        FrontDaylight = FrontDaylight.Select(i => new Interval(W - i.Hi, W - i.Lo)).Reverse().ToList(),
    };

    public string Key => $"{W}x{D}|{Fmt(BackDaylight)}|{Fmt(FrontDaylight)}|{Fmt(LeftDaylight)}|{Fmt(RightDaylight)}|{Dwelling}";

    private static string Fmt(IReadOnlyList<Interval> list) => string.Join(",", list.Select(i => $"{i.Lo}-{i.Hi}"));
}

/// <summary>A room in unit-local coordinates.</summary>
public sealed record LocalRoom(string Key, RoomType Type, long U0, long V0, long U1, long V1)
{
    public long Width => U1 - U0;

    public long Depth => V1 - V0;

    public long Area => Width * Depth;

    public Rect Rect => new(U0, V0, U1, V1);
}

/// <summary>A required connection between two local rooms ("@access" is the unit's circulation side).</summary>
public sealed record LocalLink(string A, string B, DoorKind Kind);

public sealed record UnitLayout(string Template, IReadOnlyList<LocalRoom> Rooms, IReadOnlyList<LocalLink> Links, string EntryKey, double Penalty)
{
    public const string Access = "@access";
}
