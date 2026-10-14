using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace FloorPlan.AutoCad;

/// <summary>
/// Draws one plan variant (engine output, metres) into model space on FP-* layers: solid walls cut at
/// doors and windows, door leaves with swings, window glazing, room/unit/corridor outlines and labels.
/// </summary>
internal sealed class PlanDrawing
{
    private static readonly (string Name, short Color, LineWeight Weight)[] Layers =
    {
        ("FP-WALL", 7, LineWeight.LineWeight035),
        ("FP-DOOR", 1, LineWeight.LineWeight018),
        ("FP-WINDOW", 4, LineWeight.LineWeight018),
        ("FP-ROOM", 8, LineWeight.LineWeight009),
        ("FP-UNIT", 30, LineWeight.LineWeight050),
        ("FP-CIRCULATION", 5, LineWeight.LineWeight009),
        ("FP-CORE", 252, LineWeight.LineWeight025),
        ("FP-TEXT", 7, LineWeight.ByLineWeightDefault),
    };

    private readonly Database _db;
    private readonly Transaction _tr;
    private readonly BlockTableRecord _space;
    private readonly Point2d _origin;
    private readonly double _scale;
    private int _count;

    private PlanDrawing(Database db, Transaction tr, Point2d origin, double scale)
    {
        _db = db;
        _tr = tr;
        _origin = origin;
        _scale = scale;
        _space = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
    }

    /// <summary>Drawing units per metre, from INSUNITS (unitless drawings are taken as millimetres).</summary>
    public static double UnitsPerMetre(Database db) => db.Insunits switch
    {
        UnitsValue.Meters => 1,
        UnitsValue.Centimeters => 100,
        UnitsValue.Decimeters => 10,
        UnitsValue.Inches => 1000 / 25.4,
        UnitsValue.Feet => 1000 / 304.8,
        _ => 1000,
    };

    /// <summary>Draws the variant with metre (0, 0) at <paramref name="origin"/>; returns the entity count.</summary>
    public static int Draw(Database db, Dictionary<string, object> variant, Dictionary<string, object>? site, Point2d origin)
    {
        using Transaction tr = db.TransactionManager.StartTransaction();
        PlanDrawing drawing = new(db, tr, origin, UnitsPerMetre(db));
        drawing.EnsureLayers();
        drawing.DrawAll(variant, site);
        tr.Commit();
        return drawing._count;
    }

    private void DrawAll(Dictionary<string, object> variant, Dictionary<string, object>? site)
    {
        Dictionary<string, Point2d> centres = new();
        foreach (Dictionary<string, object> space in variant.Arr("rooms").Concat(variant.Arr("corridors")))
        {
            if (space.Obj("bounds") is { } b && space.Str("id") is { } id)
            {
                centres[id] = new Point2d(b.Num("minX") + (b.Num("width") / 2), b.Num("minY") + (b.Num("height") / 2));
            }
        }

        foreach (Dictionary<string, object> core in site.Arr("cores"))
        {
            foreach (Dictionary<string, object> polygon in core.Arr("polygons"))
            {
                Outline(polygon, "FP-CORE");
                if (Bounds(polygon) is { } b)
                {
                    Text("CORE", Mid(b), 0.3, "FP-CORE");
                }
            }
        }

        foreach (Dictionary<string, object> unit in variant.Arr("units"))
        {
            Outline(unit.Obj("polygon"), "FP-UNIT");
        }

        foreach (Dictionary<string, object> corridor in variant.Arr("corridors"))
        {
            Outline(corridor.Obj("polygon"), "FP-CIRCULATION");
            Label(corridor);
        }

        foreach (Dictionary<string, object> room in variant.Arr("rooms"))
        {
            Outline(room.Obj("polygon"), "FP-ROOM");
            Label(room);
        }

        Dictionary<string, List<(double Lo, double Hi)>> cuts = new();
        foreach (Dictionary<string, object> opening in variant.Arr("doorsOpenings").Concat(variant.Arr("windows")))
        {
            if (opening.Str("hostWall") is { } wall && Span(opening) is { } span)
            {
                bool alongX = opening.Str("axis") == "x";
                double lo = alongX ? Math.Min(span.A.X, span.B.X) : Math.Min(span.A.Y, span.B.Y);
                double hi = alongX ? Math.Max(span.A.X, span.B.X) : Math.Max(span.A.Y, span.B.Y);
                (cuts.TryGetValue(wall, out List<(double Lo, double Hi)>? list) ? list : cuts[wall] = new()).Add((lo, hi));
            }
        }

        Dictionary<string, double> thickness = new();
        foreach (Dictionary<string, object> wall in variant.Arr("walls"))
        {
            thickness[wall.Str("id") ?? ""] = wall.Num("thickness", 0.2);
            Wall(wall, cuts.TryGetValue(wall.Str("id") ?? "", out List<(double Lo, double Hi)>? c) ? c : new());
        }

        foreach (Dictionary<string, object> door in variant.Arr("doorsOpenings"))
        {
            Door(door, centres);
        }

        foreach (Dictionary<string, object> window in variant.Arr("windows"))
        {
            Window(window, thickness.TryGetValue(window.Str("hostWall") ?? "", out double t) ? t : 0.3);
        }
    }

    // ---------------------------------------------------------------------------------------------

    private void Wall(Dictionary<string, object> wall, List<(double Lo, double Hi)> cuts)
    {
        Dictionary<string, object>? line = wall.Obj("centerline");
        Point2d a = P(line.Obj("start")), b = P(line.Obj("end"));
        bool alongX = Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y);
        double lo = alongX ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
        double hi = alongX ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);
        double at = alongX ? a.Y : a.X;
        double t = wall.Num("thickness", 0.2);

        // Pieces between openings; an end that is a real wall end runs on by half a thickness so corners close.
        List<(double Lo, double Hi, bool OpenLo, bool OpenHi)> pieces = new() { (lo, hi, false, false) };
        foreach ((double cLo, double cHi) in cuts.OrderBy(c => c.Lo))
        {
            List<(double, double, bool, bool)> next = new();
            foreach ((double pLo, double pHi, bool oLo, bool oHi) in pieces)
            {
                if (cHi <= pLo || cLo >= pHi)
                {
                    next.Add((pLo, pHi, oLo, oHi));
                    continue;
                }

                if (cLo > pLo)
                {
                    next.Add((pLo, cLo, oLo, true));
                }

                if (cHi < pHi)
                {
                    next.Add((cHi, pHi, true, oHi));
                }
            }

            pieces = next;
        }

        foreach ((double pLo, double pHi, bool openLo, bool openHi) in pieces)
        {
            double s = openLo ? pLo : pLo - (t / 2), e = openHi ? pHi : pHi + (t / 2);
            if (e - s < 1e-6)
            {
                continue;
            }

            Polyline pl = new();
            pl.AddVertexAt(0, alongX ? V(s, at) : V(at, s), 0, t * _scale, t * _scale);
            pl.AddVertexAt(1, alongX ? V(e, at) : V(at, e), 0, t * _scale, t * _scale);
            Add(pl, "FP-WALL");
        }
    }

    private void Door(Dictionary<string, object> door, Dictionary<string, Point2d> centres)
    {
        if (Span(door) is not { } span)
        {
            return;
        }

        string kind = door.Str("kind") ?? "door";
        if (kind == "opening")
        {
            return;
        }

        bool alongX = door.Str("axis") == "x";
        Point2d hinge = door.Str("hinge") == "end" ? span.B : span.A;
        Point2d free = door.Str("hinge") == "end" ? span.A : span.B;
        double width = hinge.GetDistanceTo(free);

        // The leaf opens towards the space it swings into (or away from the other space).
        string[] sides = door.Strings("connectsSpaces").ToArray();
        string? into = door.Str("swingInto");
        double sign = 1;
        if (into is not null && centres.TryGetValue(into, out Point2d c))
        {
            sign = Math.Sign(alongX ? c.Y - hinge.Y : c.X - hinge.X);
        }
        else if (sides.FirstOrDefault(s => s != into) is { } other && centres.TryGetValue(other, out Point2d o))
        {
            sign = -Math.Sign(alongX ? o.Y - hinge.Y : o.X - hinge.X);
        }

        sign = sign == 0 ? 1 : sign;
        Vector2d normal = alongX ? new Vector2d(0, sign) : new Vector2d(sign, 0);
        Point2d open = hinge + (normal * width);
        Add(new Line(W(hinge), W(open)), "FP-DOOR");

        double a1 = Math.Atan2(free.Y - hinge.Y, free.X - hinge.X);
        double a2 = Math.Atan2(normal.Y, normal.X);
        double sweep = Normalize(a2 - a1);
        (double start, double end) = sweep <= Math.PI ? (a1, a2) : (a2, a1);
        Add(new Arc(W(hinge), Vector3d.ZAxis, width * _scale, start, end), "FP-DOOR");
    }

    private void Window(Dictionary<string, object> window, double wallThickness)
    {
        if (Span(window) is not { } span)
        {
            return;
        }

        bool alongX = window.Str("axis") == "x";
        double h = wallThickness / 2;
        foreach (double offset in new[] { -h, 0, h })
        {
            Vector2d d = alongX ? new Vector2d(0, offset) : new Vector2d(offset, 0);
            Add(new Line(W(span.A + d), W(span.B + d)), "FP-WINDOW");
        }

        foreach (Point2d end in new[] { span.A, span.B })
        {
            Vector2d d = alongX ? new Vector2d(0, h) : new Vector2d(h, 0);
            Add(new Line(W(end - d), W(end + d)), "FP-WINDOW");
        }
    }

    private void Label(Dictionary<string, object> space)
    {
        if (space.Obj("bounds") is not { } b)
        {
            return;
        }

        double small = Math.Min(b.Num("width"), b.Num("height"));
        if (small < 1.0)
        {
            return;
        }

        double height = Math.Max(0.14, Math.Min(0.25, small * 0.08));
        string name = space.Str("name") ?? space.Str("roomType") ?? "";
        double area = space.Num("area");
        Text(area > 0 ? $"{name}\\P{area:0.0} m²" : name, Mid(b), height, "FP-TEXT");
    }

    // ---------------------------------------------------------------------------------------------

    private void Outline(Dictionary<string, object>? polygon, string layer)
    {
        List<Point2d> points = polygon.Arr("points").Select(P).ToList();
        if (points.Count > 1 && points[0].GetDistanceTo(points[points.Count - 1]) < 1e-9)
        {
            points.RemoveAt(points.Count - 1);
        }

        if (points.Count < 3)
        {
            return;
        }

        Polyline pl = new();
        for (int i = 0; i < points.Count; i++)
        {
            pl.AddVertexAt(i, V(points[i].X, points[i].Y), 0, 0, 0);
        }

        pl.Closed = true;
        Add(pl, layer);
    }

    private void Text(string contents, Point2d at, double height, string layer)
    {
        MText text = new()
        {
            Contents = contents,
            Location = W(at),
            TextHeight = height * _scale,
            Attachment = AttachmentPoint.MiddleCenter,
        };
        Add(text, layer);
    }

    private void Add(Entity entity, string layer)
    {
        entity.SetDatabaseDefaults(_db);
        entity.Layer = layer;
        _space.AppendEntity(entity);
        _tr.AddNewlyCreatedDBObject(entity, true);
        _count++;
    }

    private void EnsureLayers()
    {
        LayerTable table = (LayerTable)_tr.GetObject(_db.LayerTableId, OpenMode.ForRead);
        foreach ((string name, short color, LineWeight weight) in Layers)
        {
            if (table.Has(name))
            {
                continue;
            }

            if (!table.IsWriteEnabled)
            {
                table.UpgradeOpen();
            }

            LayerTableRecord layer = new() { Name = name, Color = Color.FromColorIndex(ColorMethod.ByAci, color), LineWeight = weight };
            table.Add(layer);
            _tr.AddNewlyCreatedDBObject(layer, true);
        }
    }

    /// <summary>Metres to a polyline vertex in drawing units.</summary>
    private Point2d V(double x, double y) => new(_origin.X + (x * _scale), _origin.Y + (y * _scale));

    /// <summary>Metres to a point in drawing units.</summary>
    private Point3d W(Point2d p) => new(_origin.X + (p.X * _scale), _origin.Y + (p.Y * _scale), 0);

    private static Point2d P(Dictionary<string, object>? p) => new(p.Num("x"), p.Num("y"));

    private static (Point2d A, Point2d B)? Span(Dictionary<string, object> opening) =>
        opening.Obj("span") is { } s ? (P(s.Obj("start")), P(s.Obj("end"))) : null;

    private static Dictionary<string, object>? Bounds(Dictionary<string, object> polygon)
    {
        List<Point2d> points = polygon.Arr("points").Select(P).ToList();
        if (points.Count == 0)
        {
            return null;
        }

        double minX = points.Min(p => p.X), minY = points.Min(p => p.Y);
        return new Dictionary<string, object> { ["minX"] = minX, ["minY"] = minY, ["width"] = points.Max(p => p.X) - minX, ["height"] = points.Max(p => p.Y) - minY };
    }

    private static Point2d Mid(Dictionary<string, object> b) => new(b.Num("minX") + (b.Num("width") / 2), b.Num("minY") + (b.Num("height") / 2));

    private static double Normalize(double angle)
    {
        double twoPi = 2 * Math.PI;
        return ((angle % twoPi) + twoPi) % twoPi;
    }
}
