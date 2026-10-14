namespace FloorPlan.Engine.Output;

// The engine output contract (schemas/floor-plan-engine-output.schema.json), schema version 3.0.
// Coordinates are metres; every rectangle is exact to the millimetre.

public sealed record PointOut(double X, double Y);

public sealed record PolygonOut(IReadOnlyList<PointOut> Points);

public sealed record BoundsOut(double MinX, double MinY, double MaxX, double MaxY, double Width, double Height, double Area);

public sealed record LineOut(PointOut Start, PointOut End);

public sealed record DiagnosticOut(string Severity, string Code, string Message, string? SourceId);

public sealed record CoreOut(string Id, string Type, bool Accessible, IReadOnlyList<PolygonOut> Polygons, BoundsOut Bounds);

public sealed record SiteOut(IReadOnlyList<PolygonOut> Floorplate, BoundsOut Bounds, double GrossArea, IReadOnlyList<CoreOut> Cores, IReadOnlyList<PointOut> Entries);

public sealed record UnitOut(string Id, string Type, string Name, PolygonOut Polygon, BoundsOut Bounds, double Area, IReadOnlyList<string> RoomIds, string? EntranceDoorId);

public sealed record RoomOut(string Id, string? UnitId, string RoomType, string Name, PolygonOut Polygon, BoundsOut Bounds, double Area, double Width, double Depth, bool Daylight);

public sealed record CorridorOut(string Id, string Kind, string Name, PolygonOut Polygon, BoundsOut Bounds, double Area, double Width, LineOut Centerline);

public sealed record WallOut(string Id, string LayerType, LineOut Centerline, double Thickness, IReadOnlyList<string> Sides);

public sealed record DoorOut(
    string Id,
    string Kind,
    PointOut Location,
    double Width,
    string Axis,
    string? HostWall,
    IReadOnlyList<string> ConnectsSpaces,
    string Hinge,
    string SwingInto,
    LineOut Span);

public sealed record WindowOut(string Id, string RoomId, PointOut Location, double Width, string Axis, string? HostWall, LineOut Span);

public sealed record LabelOut(string Id, string Text, PointOut Location, string TargetId);

public sealed record CheckOut(string Name, bool Passed, string Severity, string Reason, string? SourceId);

public sealed record ValidationOut(bool Passed, int ErrorCount, int WarningCount, IReadOnlyList<CheckOut> Checks);

public sealed record MetricsOut(
    double GrossArea,
    double NetArea,
    double CirculationArea,
    double CoreArea,
    double CommonStorageArea,
    double NetGrossRatio,
    double SellableArea,
    double CorridorArea,
    int UnitCount,
    int RoomCount,
    IReadOnlyDictionary<string, int> UnitMix,
    double UnitMixMatch,
    double UnitQuality,
    double Daylight,
    double Efficiency,
    double Score);

public sealed record NodeOut(string Id, string Kind, string? ReferenceId, string? ParentId);

public sealed record EdgeOut(string From, string To, string Kind, string? DoorId);

public sealed record TopologyOut(IReadOnlyList<NodeOut> Nodes, IReadOnlyList<EdgeOut> Edges);

public sealed record VariantOut(
    string VariantId,
    int Rank,
    string Status,
    string Strategy,
    double Score,
    IReadOnlyList<UnitOut> Units,
    IReadOnlyList<RoomOut> Rooms,
    IReadOnlyList<CorridorOut> Corridors,
    IReadOnlyList<WallOut> Walls,
    IReadOnlyList<DoorOut> DoorsOpenings,
    IReadOnlyList<WindowOut> Windows,
    IReadOnlyList<LabelOut> Labels,
    MetricsOut Metrics,
    ValidationOut Validation,
    IReadOnlyList<DiagnosticOut> Diagnostics,
    TopologyOut Topology);

public sealed record MetadataOut(string SchemaVersion, string Engine, string Mode, int Seed, int RequestedVariants, string Units);

public sealed record EngineOutput(
    string SchemaVersion,
    string ProjectId,
    string ProjectName,
    string Status,
    MetadataOut Metadata,
    int VariantCount,
    int ValidVariantCount,
    string? BestVariantId,
    SiteOut? Site,
    IReadOnlyList<VariantOut> Variants,
    IReadOnlyList<DiagnosticOut> Diagnostics);

public sealed record RangeOut(double Min, double Max);

/// <summary>The result of an edit: the (possibly unchanged) variant, why, and any validation errors it would introduce.</summary>
public sealed record EditResponse(bool Accepted, string Message, VariantOut Variant, IReadOnlyList<DiagnosticOut> NewErrors, RangeOut? Range);
