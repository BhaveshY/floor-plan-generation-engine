using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Exchange;

// Browser-free drawing in metres. Convert +Y north to SVG's downward axis
// only at the projection boundary. Keep labels upright even on rotated plans.
internal sealed partial class SvgWriter(BuildingModel model)
{
    private readonly Bounds2 _box = Bounds2.FromPoints(model.Slab.Outer);
    private readonly StringBuilder _svg = new StringBuilder();
    private const string Ink = "#182325";
    private const string Blue = "#365967";
    private static string N(double n) => n.ToString("0.#####", CultureInfo.InvariantCulture);
    private static string M(double n) => n.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Safe(string value) => SecurityElement.Escape(new string(value.Where(XmlConvert.IsXmlChar).ToArray())) ?? "";
    private void Add(string line) => _svg.AppendLine(line);
    private double X(double x) => x - _box.MinX;
    private double Y(double y) => _box.MaxY - y;
    private string P(Point2 p) => N(X(p.X)) + "," + N(Y(p.Y));
    private void Stroke(Point2 a, Point2 b, double width, string color) =>
        Add($"<path d=\"M{P(a)} L{P(b)}\" stroke=\"{color}\" stroke-width=\"{N(width)}\"/>");
    private void Text(double x, double y, double size, string value, string weight = "500", string anchor = "middle") =>
        Add($"<text x=\"{N(x)}\" y=\"{N(y)}\" font-size=\"{N(size)}\" font-weight=\"{weight}\" text-anchor=\"{anchor}\">{Safe(value)}</text>");

    private static string PathOf(IEnumerable<Point2> ring, Func<Point2, string> project) => "M" + string.Join(" L", ring.Select(project)) + "Z";
    private double _scale;
    private const string Fine = "#45555a";

    public string Write()
    {
        double w = _box.Width, h = _box.Height;
        double scale = _scale = Math.Clamp(Math.Max(w / 18, h / 14), 0.9, 2.2);
        double margin = 1.84 * scale;
        double ww = w + margin * 2, hh = h + margin * 2 + 1.98 * scale;
        int px = (int)Math.Clamp(Math.Round(1800 * hh / ww), 1, 3600);
        int width = (int)Math.Max(1, Math.Round(px * ww / hh));
        string view = $"{N(-margin)} {N(-margin - 1.08 * scale)} {N(ww)} {N(hh)}";
        Add($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{px}\" viewBox=\"{view}\" role=\"img\">");
        Add($"<title>{Safe(model.ProjectName)} · {Safe(model.VariantId)} · {Safe(EngineMetadata.ProductName)}</title>");
        Add($"<rect x=\"{N(-margin)}\" y=\"{N(-margin - 1.08 * scale)}\" width=\"{N(ww)}\" height=\"{N(hh)}\" fill=\"white\"/>");
        Add("<defs><pattern id=\"tile\" patternUnits=\"userSpaceOnUse\" width=\"0.36\" height=\"0.36\">" +
            "<path d=\"M0 .36V0H.36\" fill=\"none\" stroke=\"#cfd9da\" stroke-width=\".011\"/></pattern>");
        Add("<pattern id=\"core\" patternUnits=\"userSpaceOnUse\" width=\"0.18\" height=\"0.18\">" +
            "<path d=\"M0 .18L.18 0\" stroke=\"#acb6b5\" stroke-width=\".014\"/></pattern></defs>");
        Add($"<g font-family=\"Helvetica,Arial,sans-serif\" fill=\"{Ink}\">");
        Header(w, h, scale);
        string slab = PathOf(model.Slab.Outer, P) + string.Concat(model.Slab.Holes.Select(r => PathOf(r, P)));
        Add($"<path d=\"{slab}\" fill-rule=\"evenodd\" fill=\"#f2f4f3\" stroke=\"{Ink}\" stroke-width=\"0.025\"/>");
        foreach (PlanSpace zone in model.Zones.Where(z => WalkNetwork.Common(z) || WalkNetwork.Vertical(z) ||
            z.Kind is "shaft" or "column" or "unoccupied" or "service"))
        {
            string pattern = WalkNetwork.Common(zone) || zone.Kind == "unoccupied" ? "#e9eeed" :
                zone.Kind is "stair" or "lift" ? "#ffffff" : zone.Kind == "column" ? Ink : "url(#core)";
            Add($"<path data-zone=\"{Safe(zone.Id)}\" d=\"{PathOf(zone.Boundary, P)}\" fill=\"{pattern}\" stroke=\"{Fine}\" stroke-width=\".02\"/>");
            if (zone.Kind is "unoccupied" or "column") continue;
            if (SpecialZone(zone)) continue;
            Bounds2 b = Bounds2.FromPoints(zone.Boundary);
            string label = WalkNetwork.Common(zone) ? zone.Kind.ToUpperInvariant() : zone.Id.ToUpperInvariant().Replace('-', ' ');
            double size = Math.Min(0.33, Math.Min(b.Height * 0.18, b.Width / (label.Length * 0.88)));
            Point2 c = Geo.Label(zone.Boundary);
            double clip = Geo.Poly(zone.Boundary).Boundary.Distance(Geo.Pt(c));
            if (WalkNetwork.Common(zone))
            {
                Axis2[] edges = Geo.Sides(zone.Boundary).OrderByDescending(e => e.Length).ToArray();
                Axis2 along = edges[0];
                if (Math.Abs(along.Y) > .9 && clip < 1.65 && edges.Length > 4)
                {
                    Add($"<g transform=\"translate({P(c)}) rotate(-90)\">");
                    Text(0, .08, .23, label, "700");
                    Add("</g>");
                    continue;
                }
                size = Math.Min(size, .24);
            }
            Add("<g paint-order=\"stroke\" stroke=\"#f2f4f3\" stroke-width=\".075\" stroke-linejoin=\"round\">");
            Text(X(c.X), Y(c.Y) + size * 0.35, size, label, "700");
            Add("</g>");
        }
        foreach (PlanSpace space in model.Spaces)
        {
            string path = PathOf(space.Boundary, P);
            string label = model.Style?.RoomNames.GetValueOrDefault(space.Kind) ?? space.Label ?? space.Kind;
            string detail = Safe(label + " · " + M(space.Area) + " m²");
            bool tiled = space.Kind is "bathroom" or "guest_wc" or "utility" or "balcony";
            string color = tiled ? "#f5f8f8" : "#ffffff";
            Add($"<path d=\"{path}\" fill=\"{color}\" data-room=\"{Safe(space.Id)}\" data-unit=\"{Safe(space.UnitId ?? "")}\" " +
                $"data-label=\"{Safe(label)}\" data-area=\"{M(space.Area)}\"><title>{detail}</title></path>");
            if (tiled) Add($"<path d=\"{path}\" fill=\"url(#tile)\" pointer-events=\"none\"/>");
        }
        Add("<g pointer-events=\"none\">");
        Dictionary<string, Axis2> direction = model.Walls.ToDictionary(wall => wall.Id, wall => wall.Frame());
        ILookup<string, ModelOpening> openings = model.Openings.SelectMany(o => o.ConnectsSpaces.Select(id => (id, o))).ToLookup(p => p.id, p => p.o);
        var measurements = model.Measurements ?? FloorMeasures.Evaluate(model).Rooms.ToDictionary(r => r.Id);
        foreach (PlanSpace room in model.Spaces)
        {
            Room(room, openings[room.Id], direction, measurements[room.Id]);
        }
        foreach (ModelWall wall in model.Walls) Wall(wall);
        Dimensions(true, false);
        Dimensions(true, true);
        Dimensions(false, false);
        Dimensions(false, true);
        Add("</g></g></svg>");
        return _svg.ToString().Replace("\r\n", "\n");
    }

    // Schematic symbols inside a reserved zone. They carry no riser-count
    // or stair-design claim in the model or the exchange files.
    private bool SpecialZone(PlanSpace zone)
    {
        if (zone.Kind is not ("stair" or "lift" or "shaft")) return false;
        Bounds2 box = Bounds2.FromPoints(zone.Boundary);
        if (Math.Abs(box.Area - zone.Area) > .001) return false;
        Point2 ll = new(box.MinX + .14, box.MinY + .14);
        double w = box.Width - .28, d = box.Height - .28;
        if (w < .6 || d < .6) return false;
        Add($"<g data-reserved=\"{Safe(zone.Id)}\">");
        if (zone.Kind == "stair" && Math.Min(w, d) > 1.6 && Math.Max(w, d) > 3.5)
        {
            bool vertical = d > w;
            double width = vertical ? w : d, depth = vertical ? d : w;
            ModelOpening? door = model.Openings.Find(o => o.ConnectsSpaces.Contains(zone.Id));
            bool flip = door != null && (vertical ? door.Location.Y > box.Center().Y : door.Location.X > box.Center().X);
            Point2 At(double u, double v)
            {
                if (flip) (u, v) = (width - u, depth - v);
                return vertical ? new(ll.X + u, ll.Y + v) : new(ll.X + v, ll.Y + u);
            }
            void Bar(double a, double b, double x, double y, double weight = .017) => Stroke(At(a, b), At(x, y), weight, Fine);
            double mid = width / 2, start = 1.09, end = depth - .93;
            int steps = Math.Max(5, (int)Math.Round((end - start) / .285));
            for (int i = 0; i <= steps; i++)
            {
                double v = start + i * (end - start) / steps;
                Bar(0, v, mid - .045, v);
                Bar(mid + .045, v, width, v);
            }
            foreach (double x in new[] { mid - .045, mid + .045 }) Bar(x, start, x, end, .026);
            double a = mid * .5, b = mid * 1.5;
            Bar(a, start, a, end + .37, .032);
            Bar(a, end + .37, b, end + .37, .032);
            Bar(b, end + .37, b, start, .032);
            Bar(b, start, b - .10, start + .20, .032);
            Bar(b, start, b + .10, start + .20, .032);
            Point2 tag = At(a, end + .66);
            Text(X(tag.X), Y(tag.Y) + .055, .15, "UP", "600");
        }
        else
        {
            Stroke(ll, new(ll.X + w, ll.Y + d), .018, Fine);
            Stroke(new(ll.X, ll.Y + d), new(ll.X + w, ll.Y), .018, Fine);
            string label = zone.Kind.ToUpperInvariant();
            double font = Math.Min(.19, w / (label.Length * .85));
            Add("<g paint-order=\"stroke\" stroke=\"white\" stroke-width=\".10\" stroke-linejoin=\"round\">");
            Text(X(box.Center().X), Y(box.Center().Y) + .35 * font, font, label, "700");
            Add("</g>");
        }
        Add("</g>");
        return true;
    }

    private void Header(double w, double h, double s)
    {
        string title = string.IsNullOrWhiteSpace(model.ProjectName) ? "Floor plan" : model.ProjectName;
        if (title.Length > 60) title = title[..59] + "…";
        double left = -1.27 * s, right = w + 1.27 * s;
        double font = Math.Min(0.355 * s, (right - left - 0.9 * s) / Math.Max(1, title.Length * 0.63));
        Text(left, -2.055 * s, font, title, "700", "start");
        const string arrow = "M0 0L.16 .46L0 .37L-.16 .46Z";
        Add($"<g data-north=\"\" transform=\"translate({N(right - .1 * s)} {N(-2.31 * s)}) scale({N(s)})\">");
        Text(0, -0.07, 0.175, "N", "700");
        Add($"<path d=\"{arrow}\"/></g>");
        double area = new Polygon2("", model.Slab.Outer).Area() - model.Slab.Holes.Sum(r => new Polygon2("", r).Area());
        double footer = h + 1.92 * s;
        double length = w >= 36 ? 5 : w >= 15 ? 3 : w >= 6 ? 2 : 1;
        string stamp = model.Style?.RoomStamp switch { "usable" => "USABLE AREA", "clear" => "CLEAR SIZES", _ => "WALL AXES" };
        string dims = model.Style == null ? "" : "   /   " + model.Style.Dimensions + "   /   1∶" + model.Style.Scale;
        string key = M(area) + " m²   /   " + stamp + dims + "   /   " + model.VariantId.ToUpperInvariant();
        double size = Math.Min(0.17 * s, (w + 1.7 * s - length) / (key.Length * 0.66));
        Text(left, footer, size, key, "600", "start");
        Add($"<g transform=\"translate({N(right - length)} {N(footer - 0.07 * s)})\">");
        Add($"<rect width=\"{N(length)}\" height=\"{N(0.065 * s)}\" fill=\"white\" stroke=\"{Ink}\" stroke-width=\"{N(.014 * s)}\"/>");
        for (int i = 0; i < 4; i += 2)
            Add($"<rect x=\"{N(i * length / 4)}\" width=\"{N(length / 4)}\" height=\"{N(.065 * s)}\"/>");
        Text(0, -0.08 * s, 0.17 * s, "0");
        Text(length, -0.08 * s, 0.17 * s, N(length) + " m", "500", "end");
        Add("</g>");
    }

    private void Dimensions(bool horizontal, bool far)
    {
        double w = horizontal ? _box.Width : _box.Height, cross = horizontal ? _box.Height : _box.Width;
        // Only witness the partitions that actually meet this façade. For a
        // housing block the outer chain marks apartment bays and cores.
        IEnumerable<PlanSpace> sources = model.LayoutMode == "single_dwelling" ? model.Spaces : model.Zones;
        double Along(Point2 p) => horizontal ? X(p.X) : Y(p.Y);
        double Across(Point2 p) => horizontal ? Y(p.Y) : X(p.X);
        double edge = far ? cross : 0;
        List<double> ends = sources.SelectMany(s => s.Boundary).Where(p => Math.Abs(Across(p) - edge) < 0.00001)
            .Select(Along).Append(0).Append(w).Select(v => Math.Round(v, 5)).Distinct().Order().ToList();
        double s = _scale, sign = far ? 1 : -1;
        string Pair(double u, double v) => horizontal ? N(u) + "," + N(edge + v * sign) : N(edge + v * sign) + "," + N(u);
        void Line(double x, double y, double u, double v, double thickness = .012) =>
            Add($"<path d=\"M{Pair(x, y * s)}L{Pair(u, v * s)}\" fill=\"none\" stroke=\"{Fine}\" stroke-width=\"{N(thickness * s)}\"/>");
        void Chain(IReadOnlyList<double> marks, double y, bool overall)
        {
            Line(-.1 * s, y, w + .1 * s, y);
            for (int i = 0; i < marks.Count; i++)
            {
                double x = marks[i];
                Line(x, overall && ends.Count > 2 ? .72 : .17, x, y + .09);
                Line(x - .061 * s, y + sign * .061, x + .061 * s, y - sign * .061, .025);
                if (i == 0) continue;
                double length = x - marks[i - 1];
                string number = model.Style?.Dimension(length) ?? M(length);
                double size = Math.Min((overall ? .205 : .177) * s, length / (number.Length * .77));
                if (size < .06) continue;
                string position = Pair(x - length / 2, y * s);
                Add($"<g transform=\"translate({position}) rotate({(horizontal ? 0 : -90)})\">");
                Text(0, -.078 * s, size, number, overall ? "600" : "400");
                Add("</g>");
            }
        }
        if (ends.Count > 2) Chain(ends, .59, false);
        if (!far || ends.Count <= 2) Chain(new[] { 0.0, w }, ends.Count > 2 ? 1.20 : .63, true);
    }

    private void Wall(ModelWall wall)
    {
        Axis2 axis = wall.Frame();
        Point2 At(double along, double normal) => axis.At(along, normal);
        double fine = model.Style?.Pen(model.Style.DetailMm) ?? .015;
        Add($"<g data-wall=\"{Safe(wall.Id)}\">");
        void Solid(double lo, double hi)
        {
            if (hi <= lo) return;
            if (wall.Bevel) Add($"<path d=\"{PathOf(wall.Profile(lo, hi), P)}\" fill=\"{Ink}\"/>");
            else Stroke(axis.At(lo), axis.At(hi), wall.Kind == "balcony_guard" ? 0.055 : wall.Thickness, Ink);
        }
        double pos = -wall.StartExtension;
        foreach (ModelOpening o in model.Openings.Where(o => o.HostWall == wall.Id).OrderBy(o => axis.Along(o.Location)))
        {
            double from = axis.Along(o.Location) - o.Width / 2;
            Solid(pos, from);
            pos = from + o.Width;
            if (o.Kind == "window")
            {
                Add($"<g data-window=\"{Safe(o.Id)}\">");
                Stroke(axis.At(from), axis.At(pos), wall.Thickness, "#ffffff");
                double half = wall.Thickness * 0.38;
                foreach (double d in new[] { -half, 0, half }) Stroke(At(from, d), At(pos, d), fine, Blue);
                for (int i = 0; i <= o.PaneCount; i++)
                {
                    double at = from + i * o.Width / o.PaneCount;
                    Stroke(At(at, -half), At(at, half), 0.022, Blue);
                }
                Add("</g>");
            }
            else if (o.Kind == "door")
            {
                Add($"<g data-door=\"{Safe(o.Id)}\">");
                Point2 leaf = At(from, o.Swing * o.Width);
                Stroke(axis.At(from), leaf, model.Style?.Pen(model.Style.CutMm) ?? .035, Ink);
                string arc = $"M{P(axis.At(pos))} A{N(o.Width)} {N(o.Width)} 0 0 {(o.Swing > 0 ? 0 : 1)} {P(leaf)}";
                string dash = model.Style?.DoorSymbol == "dashed" ? " stroke-dasharray=\".08 .05\"" : "";
                if (model.Style?.DoorSymbol != "leaf")
                    Add($"<path d=\"{arc}\" fill=\"none\" stroke=\"#647570\" stroke-width=\"{N(fine)}\"{dash}/>");
                Add("</g>");
            }
        }
        Solid(pos, axis.Length + wall.EndExtension);
        Add("</g>");
    }
}
