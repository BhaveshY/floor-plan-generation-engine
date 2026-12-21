using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Exchange;

// ASCII AutoCAD 2000, model space at 1:1 in metres. Drawing primitives
// remain editable, including real arcs for the door swings.
internal sealed class DxfWriter(BuildingModel model)
{
    private readonly StringBuilder _text = new StringBuilder();
    private int _handle = 256;
    private static readonly (string Name, int Color)[] Layers =
    {
        ("0", 7), ("A-SLAB", 8), ("A-WALL", 7), ("A-DOOR", 30), ("A-GLAZ", 4),
        ("A-SPACE", 9), ("A-ZONE", 8), ("A-LABEL", 7), ("A-DIMS", 8)
    };

    private static string? FixedLayer(PlanSpace zone) => zone.Kind switch
    {
        "core" => "S-CORE", "stair" => "S-STAIR", "lift" => "S-LIFT", "shaft" => "S-SHAFT", "column" => "S-COLS",
        "service" => "S-SERVICE", _ => null
    };

    public string Write()
    {
        Bounds2 bounds = new Polygon2("", model.Slab.Outer).Bounds();
        Codes(999, EngineMetadata.ProductName + " " + EngineMetadata.ProductVersion);
        Codes(0, "SECTION", 2, "HEADER", 9, "$ACADVER", 1, "AC1015", 9, "$INSUNITS", 70, 6, 9, "$MEASUREMENT", 70, 1);
        Codes(9, "$EXTMIN", 10, bounds.MinX - 1.5, 20, bounds.MinY - 1.5, 30, 0);
        Codes(9, "$EXTMAX", 10, bounds.MaxX + 1.5, 20, bounds.MaxY + 1.5, 30, 0, 0, "ENDSEC");
        bool dashed = model.Style?.DoorSymbol == "dashed";
        Codes(0, "SECTION", 2, "TABLES", 0, "TABLE", 2, "LTYPE", 5, "1", 100, "AcDbSymbolTable", 70, dashed ? 2 : 1);
        Codes(0, "LTYPE", 5, "2", 330, "1", 100, "AcDbSymbolTableRecord", 100, "AcDbLinetypeTableRecord");
        Codes(2, "CONTINUOUS", 70, 0, 3, "Solid line", 72, 65, 73, 0, 40, 0);
        if (dashed)
        {
            Codes(0, "LTYPE", 5, Handle(), 330, "1", 100, "AcDbSymbolTableRecord", 100, "AcDbLinetypeTableRecord");
            Codes(2, "SWING", 70, 0, 3, "Door swing", 72, 65, 73, 2, 40, .13, 49, .08, 74, 0, 49, -.05, 74, 0);
        }
        Codes(0, "ENDTAB");
        List<(string, int)> layers = new(Layers);
        if (model.Grid.Count > 0) layers.Add(("A-GRID", 8));
        foreach (string layer in model.Zones.Select(FixedLayer).OfType<string>().Distinct()) layers.Add((layer, 8));
        for (int i = 0; i < model.Routes.Count; i++)
        {
            string path = model.Routes[i].Layer(i);
            layers.Add((path, 8));
            if (model.Routes[i].Outline != null) layers.Add((path + "-EDGE", 8));
        }
        Codes(0, "TABLE", 2, "LAYER", 5, "3", 100, "AcDbSymbolTable", 70, layers.Count);
        foreach ((string name, int color) in layers)
        {
            Codes(0, "LAYER", 5, Handle(), 330, "3", 100, "AcDbSymbolTableRecord", 100, "AcDbLayerTableRecord");
            // Keep reference polygons editable without drawing lines through
            // openings. DXF uses a negative colour index for a layer that is off.
            bool reference = name is "A-SPACE" or "A-ZONE" or "A-SLAB" or "A-GRID" ||
                name.StartsWith("S-", StringComparison.Ordinal) || name.StartsWith("PS-", StringComparison.Ordinal);
            Codes(2, name, 70, 0, 62, reference ? -color : color, 6, "CONTINUOUS", 290, reference ? 0 : 1);
            if (model.Style is DrawingStandard style)
            {
                int[] weights = { 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100, 106, 120, 140, 158, 200 };
                double weight = name == "A-WALL" ? style.CutMm : style.DetailMm;
                Codes(370, weights.MinBy(n => Math.Abs(n - weight * 100)));
            }
        }
        Codes(0, "ENDTAB", 0, "ENDSEC", 0, "SECTION", 2, "ENTITIES");
        Poly("A-SLAB", model.Slab.Outer);
        foreach (List<Point2> ring in model.Slab.Holes) Poly("A-SLAB", ring);
        foreach (PlanSpace zone in model.Zones)
        {
            Poly("A-ZONE", zone.Boundary);
            if (FixedLayer(zone) is string layer) Poly(layer, zone.Boundary);
        }
        foreach (Axis2 grid in model.Grid) Line("A-GRID", grid.A, grid.B);
        for (int i = 0; i < model.Routes.Count; i++)
        {
            DrawingRoute route = model.Routes[i];
            string path = route.Layer(i);
            Entity("LWPOLYLINE", path, "AcDbPolyline");
            Codes(90, route.Axis.Count, 70, 0);
            foreach (Point2 point in route.Axis) Codes(10, point.X, 20, point.Y);
            if (route.Outline != null) Poly(path + "-EDGE", Geo.Outline(Geo.Poly(route.Outline)));
        }
        Dictionary<string, Axis2> hosts = model.Walls.ToDictionary(w => w.Id, w => w.Frame());
        Bounds2[] swings = model.Openings.Where(o => o.Kind == "door").Select(o => Swing(o, hosts[o.HostWall])).ToArray();
        foreach (PlanSpace room in model.Spaces)
        {
            Poly("A-SPACE", room.Boundary);
            Bounds2 box = new Polygon2("", room.Boundary).Bounds();
            string title = model.Style?.RoomNames.GetValueOrDefault(room.Kind) ?? room.Label ?? room.Kind.Replace('_', ' ').ToUpperInvariant();
            // Some CAD readers display Unicode escape sequences literally.
            string area = model.Style?.Stamp(room, model.Measurements?.GetValueOrDefault(room.Id), true)
                ?? room.Area.ToString("0.00", CultureInfo.InvariantCulture) + " sq m";
            (Point2 anchor, double size) = LabelPosition(box, swings, Math.Max(title.Length, area.Length * 0.83));
            if (model.Style != null) size = Math.Min(size, model.Style.Pen(model.Style.LabelMm));
            if (Math.Abs(box.Area - room.Area) > .00001)
            {
                NetTopologySuite.Geometries.Polygon region = Geo.Poly(room.Boundary);
                if (!region.Covers(Geo.Pt(anchor))) anchor = Geo.Label(room.Boundary);
                double span = Math.Max(title.Length, area.Length * .83) * .45;
                while (size > .08 &&
                    !region.Covers(Geo.Box(anchor.X - span * size, anchor.Y - 1.6 * size, anchor.X + span * size, anchor.Y + 1.6 * size)))
                    size *= .9;
            }
            Label("A-LABEL", title, anchor.X, anchor.Y + size * 0.8, size);
            Label("A-LABEL", area, anchor.X, anchor.Y - size * 0.8, size * 0.83);
        }
        foreach (ModelWall wall in model.Walls) Wall(wall);
        Dimensions(bounds);
        Codes(0, "ENDSEC", 0, "EOF");
        return _text.ToString();
    }

    internal static Bounds2 Swing(ModelOpening door, Axis2 host)
    {
        double u = host.Along(door.Location), half = door.Width / 2;
        return Bounds2.FromPoints(Geo.Outline(host.Strip(u - half, u + half, Math.Min(0, door.Swing * door.Width), Math.Max(0, door.Swing * door.Width))));
    }

    // Reserve the entire swing quadrant. Prefer moving the two-line label
    // together along a room axis before reducing text height in small rooms.
    internal static (Point2, double) LabelPosition(Bounds2 room, Bounds2[] swings, double letters)
    {
        double width = Math.Max(1, letters);
        double size = Math.Min(0.19, Math.Min(room.Height * 0.19, room.Width * 0.85 / width));
        Point2 center = room.Center();
        Bounds2[] doors = swings.Where(s => room.Intersects(s, 0.00001)).ToArray();
        if (doors.Length == 0) return (center, size);
        foreach (double font in new[] { size, size * 0.85, size * 0.7 })
        {
            double w = font * width * 0.5, h = font * 1.6;
            List<Point2> choices = new List<Point2> { center };
            foreach (Bounds2 door in doors)
            {
                choices.Add(new Point2(center.X, door.MinY - h - 0.10));
                choices.Add(new Point2(center.X, door.MaxY + h + 0.10));
                choices.Add(new Point2(door.MinX - w - 0.10, center.Y));
                choices.Add(new Point2(door.MaxX + w + 0.10, center.Y));
            }
            foreach (Point2 point in choices.OrderBy(p => p.DistanceTo(center)))
            {
                Bounds2 text = new Bounds2(point.X - w, point.Y - h, point.X + w, point.Y + h);
                if (text.MinX < room.MinX + 0.08 || text.MaxX > room.MaxX - 0.08 ||
                    text.MinY < room.MinY + 0.08 || text.MaxY > room.MaxY - 0.08) continue;
                if (!doors.Any(d => text.Intersects(d, -0.035))) return (point, font);
            }
        }
        return (center, size);
    }

    private void Wall(ModelWall wall)
    {
        Axis2 run = wall.Frame();
        double half = wall.Thickness * 0.5;
        Point2 At(double along, double normal) => run.At(along, normal);
        void Solid(double lo, double hi)
        {
            if (hi - lo > 0.000001)
                Poly("A-WALL", wall.Profile(lo, hi));
        }

        double cursor = -wall.StartExtension;
        foreach (ModelOpening opening in model.Openings.Where(o => o.HostWall == wall.Id).OrderBy(o => run.Along(o.Location)))
        {
            double from = run.Along(opening.Location) - 0.5 * opening.Width;
            double to = from + opening.Width;
            Solid(cursor, from);
            cursor = to;
            if (opening.Kind == "window")
            {
                foreach (double offset in new[] { -half, 0, half }) Line("A-GLAZ", At(from, offset), At(to, offset));
                for (int i = 1; i < opening.PaneCount; i++)
                {
                    double x = from + opening.Width * i / opening.PaneCount;
                    Line("A-GLAZ", At(x, -half), At(x, half));
                }
            }
            else if (opening.Kind == "door")
            {
                Point2 hinge = At(from, 0);
                Line("A-DOOR", hinge, At(from, opening.Swing * opening.Width));
                if (model.Style?.DoorSymbol == "leaf") continue;
                double angle = run.Angle;
                double start = opening.Swing > 0 ? angle : angle - 90;
                Codes(0, "ARC", 5, Handle(), 100, "AcDbEntity", 8, "A-DOOR");
                if (model.Style?.DoorSymbol == "dashed") Codes(6, "SWING");
                Codes(100, "AcDbCircle");
                Codes(10, hinge.X, 20, hinge.Y, 30, 0, 40, opening.Width, 100, "AcDbArc", 50, (start + 360) % 360, 51, (start + 450) % 360);
            }
        }
        Solid(cursor, run.Length + wall.EndExtension);
    }

    private void Dimensions(Bounds2 bounds)
    {
        bool apartment = model.LayoutMode == "single_dwelling";
        if (apartment)
        {
            foreach (bool vertical in new[] { false, true })
            {
                Chain(bounds, vertical, true);
                Chain(bounds, vertical, false);
            }
        }
        double top = bounds.MaxY + (apartment ? 1.16 : 0.65);
        double left = bounds.MinX - (apartment ? 1.16 : 0.65);
        Line("A-DIMS", new Point2(bounds.MinX, top), new Point2(bounds.MaxX, top));
        Line("A-DIMS", new Point2(left, bounds.MinY), new Point2(left, bounds.MaxY));
        foreach (double x in new[] { bounds.MinX, bounds.MaxX })
            Line("A-DIMS", new Point2(x, top - 0.15), new Point2(x, top + 0.15));
        foreach (double y in new[] { bounds.MinY, bounds.MaxY })
            Line("A-DIMS", new Point2(left - 0.15, y), new Point2(left + 0.15, y));
        Label("A-DIMS", Metres(bounds.Width), (bounds.MinX + bounds.MaxX) * 0.5, top + 0.24, 0.19);
        Label("A-DIMS", Metres(bounds.Height), left - 0.24, (bounds.MinY + bounds.MaxY) * 0.5, 0.19, 90);
    }

    private void Chain(Bounds2 bounds, bool vertical, bool high)
    {
        double edge = vertical ? (high ? bounds.MaxX : bounds.MinX) : (high ? bounds.MaxY : bounds.MinY);
        double lo = vertical ? bounds.MinY : bounds.MinX, hi = vertical ? bounds.MaxY : bounds.MaxX;
        int direction = high ? 1 : -1;
        double[] ticks = model.Walls.Select(w => w.Run)
            .Where(w => w.Vertical != vertical && w.Lo <= edge + 0.000001 && w.Hi >= edge - 0.000001)
            .Select(w => Math.Round(w.Axis, 6)).Distinct().Order().ToArray();
        if (ticks.Length < 3 || Math.Abs(ticks[0] - lo) > 0.00001 || Math.Abs(ticks[^1] - hi) > 0.00001) return;
        for (int i = 1; i < ticks.Length; i++)
            if (ticks[i] - ticks[i - 1] < 0.85) return;
        Point2 At(double along, double offset)
        {
            double axis = edge + direction * offset;
            return vertical ? new Point2(axis, along) : new Point2(along, axis);
        }
        Line("A-DIMS", At(lo, 0.53), At(hi, 0.53));
        for (int i = 0; i < ticks.Length; i++)
        {
            double tick = ticks[i];
            Line("A-DIMS", At(tick, 0.19), At(tick, 0.65));
            Line("A-DIMS", At(tick - 0.06, 0.53 - direction * 0.06), At(tick + 0.06, 0.53 + direction * 0.06));
            if (i == 0) continue;
            Point2 mid = At((ticks[i - 1] + tick) / 2, 0.74);
            string label = model.Style?.Dimension(tick - ticks[i - 1]) ?? (tick - ticks[i - 1]).ToString("0.00", CultureInfo.InvariantCulture);
            Label("A-DIMS", label, mid.X, mid.Y, 0.16, vertical ? 90 : 0);
        }
    }

    private void Label(string layer, string value, double x, double y, double height, int rotation = 0)
    {
        StringBuilder safe = new StringBuilder();
        foreach (char ch in value)
        {
            if (ch is < ' ' or > '~' or '\\' or '%') safe.Append("\\U+").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
            else safe.Append(ch);
        }
        Entity("TEXT", layer, "AcDbText");
        Codes(10, x, 20, y, 30, 0, 40, height, 1, safe.ToString(), 50, rotation, 72, 1, 11, x, 21, y, 31, 0, 100, "AcDbText", 73, 2);
    }

    private void Poly(string layer, IReadOnlyList<Point2> ring)
    {
        Entity("LWPOLYLINE", layer, "AcDbPolyline");
        Codes(90, ring.Count - 1, 70, 1);
        for (int i = 0; i < ring.Count - 1; i++) Codes(10, ring[i].X, 20, ring[i].Y);
    }

    private void Line(string layer, Point2 a, Point2 b)
    {
        Entity("LINE", layer, "AcDbLine");
        Codes(10, a.X, 20, a.Y, 30, 0, 11, b.X, 21, b.Y, 31, 0);
    }

    private void Entity(string kind, string layer, string subclass) =>
        Codes(0, kind, 5, Handle(), 100, "AcDbEntity", 8, layer, 100, subclass);

    private string Handle() => (++_handle).ToString("X", CultureInfo.InvariantCulture);
    private string Metres(double value) => model.Style == null ? value.ToString("0.0#", CultureInfo.InvariantCulture) + " m"
        : model.Style.Dimension(value) + " " + model.Style.Dimensions;

    private void Codes(params object[] entries)
    {
        foreach (object value in entries)
        {
            string? text = value is double d ? d.ToString("0.0########", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture);
            _text.Append(text).Append("\r\n");
        }
    }
}
