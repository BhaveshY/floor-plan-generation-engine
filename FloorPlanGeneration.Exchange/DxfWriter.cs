using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FloorPlanGeneration.Geometry;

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

    public string Write()
    {
        Bounds2 bounds = new Polygon2("", model.Slab.Outer).Bounds();
        Codes(0, "SECTION", 2, "HEADER", 9, "$ACADVER", 1, "AC1015", 9, "$INSUNITS", 70, 6, 9, "$MEASUREMENT", 70, 1);
        Codes(9, "$EXTMIN", 10, bounds.MinX - 1.5, 20, bounds.MinY - 1.5, 30, 0);
        Codes(9, "$EXTMAX", 10, bounds.MaxX + 1.5, 20, bounds.MaxY + 1.5, 30, 0, 0, "ENDSEC");
        Codes(0, "SECTION", 2, "TABLES", 0, "TABLE", 2, "LTYPE", 5, "1", 100, "AcDbSymbolTable", 70, 1);
        Codes(0, "LTYPE", 5, "2", 330, "1", 100, "AcDbSymbolTableRecord", 100, "AcDbLinetypeTableRecord");
        Codes(2, "CONTINUOUS", 70, 0, 3, "Solid line", 72, 65, 73, 0, 40, 0, 0, "ENDTAB");
        Codes(0, "TABLE", 2, "LAYER", 5, "3", 100, "AcDbSymbolTable", 70, Layers.Length);
        foreach ((string name, int color) in Layers)
        {
            Codes(0, "LAYER", 5, Handle(), 330, "3", 100, "AcDbSymbolTableRecord", 100, "AcDbLayerTableRecord");
            // Keep reference polygons editable without drawing lines through
            // openings. DXF uses a negative colour index for a layer that is off.
            bool reference = name is "A-SPACE" or "A-ZONE" or "A-SLAB";
            Codes(2, name, 70, 0, 62, reference ? -color : color, 6, "CONTINUOUS", 290, reference ? 0 : 1);
        }
        Codes(0, "ENDTAB", 0, "ENDSEC", 0, "SECTION", 2, "ENTITIES");
        Poly("A-SLAB", model.Slab.Outer);
        foreach (List<Point2> ring in model.Slab.Holes) Poly("A-SLAB", ring);
        foreach (PlanSpace zone in model.Zones) Poly("A-ZONE", zone.Boundary);
        Dictionary<string, bool> vertical = model.Walls.ToDictionary(w => w.Id, w => w.Run.Vertical);
        Bounds2[] swings = model.Openings.Where(o => o.Kind == "door").Select(o => Swing(o, vertical[o.HostWall])).ToArray();
        foreach (PlanSpace room in model.Spaces)
        {
            Poly("A-SPACE", room.Boundary);
            Bounds2 box = new Polygon2("", room.Boundary).Bounds();
            string title = room.Label ?? room.Kind.Replace('_', ' ').ToUpperInvariant();
            // Some CAD readers display Unicode escape sequences literally.
            string area = room.Area.ToString("0.00", CultureInfo.InvariantCulture) + " sq m";
            (Point2 anchor, double size) = LabelPosition(box, swings, Math.Max(title.Length, area.Length * 0.83));
            Label("A-LABEL", title, anchor.X, anchor.Y + size * 0.8, size);
            Label("A-LABEL", area, anchor.X, anchor.Y - size * 0.8, size * 0.83);
        }
        foreach (ModelWall wall in model.Walls) Wall(wall);
        Dimensions(bounds);
        Codes(0, "ENDSEC", 0, "EOF");
        return _text.ToString();
    }

    internal static Bounds2 Swing(ModelOpening door, bool vertical)
    {
        double half = door.Width / 2;
        double x = door.Location.X - (vertical ? half * door.Swing : 0);
        double y = door.Location.Y + (vertical ? 0 : half * door.Swing);
        return new Bounds2(x - half, y - half, x + half, y + half);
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
        PlanEdge run = wall.Body;
        double half = wall.Thickness * 0.5;
        Point2 At(double along, double normal) => run.Vertical ? new Point2(run.Axis - normal, along) : new Point2(along, run.Axis + normal);
        void Solid(double lo, double hi)
        {
            if (hi - lo > 0.000001)
                Poly("A-WALL", new[] { At(lo, -half), At(hi, -half), At(hi, half), At(lo, half), At(lo, -half) });
        }

        double cursor = run.Lo;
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
                double angle = run.Vertical ? 90 : 0;
                double start = opening.Swing > 0 ? angle : angle - 90;
                Entity("ARC", "A-DOOR", "AcDbCircle");
                Codes(10, hinge.X, 20, hinge.Y, 30, 0, 40, opening.Width, 100, "AcDbArc", 50, (start + 360) % 360, 51, start + 90);
            }
        }
        Solid(cursor, run.Hi);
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
            Label("A-DIMS", (tick - ticks[i - 1]).ToString("0.00", CultureInfo.InvariantCulture), mid.X, mid.Y, 0.16, vertical ? 90 : 0);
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
    private static string Metres(double value) => value.ToString("0.0#", CultureInfo.InvariantCulture) + " m";

    private void Codes(params object[] entries)
    {
        foreach (object value in entries)
        {
            string? text = value is double d ? d.ToString("0.0########", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture);
            _text.Append(text).Append("\r\n");
        }
    }
}
