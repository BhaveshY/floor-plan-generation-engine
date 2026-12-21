using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;

namespace FloorPlanGeneration.Cli;

// One offline review. Only checked drawings and geometry identifiers go in
// the page. A private brief, file path and agent credentials never do.
internal static class Review
{
    internal static string Asset(string name)
    {
        using Stream template = typeof(Review).Assembly.GetManifestResourceStream(name)!;
        using StreamReader reader = new(template);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    internal static string Template(string json = null)
    {
        const string policy = "<meta http-equiv=\"Content-Security-Policy\" " +
            "content=\"default-src 'none'; img-src data:; script-src 'unsafe-inline'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">";
        string mark = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(Asset("mark.svg")));
        string html = Asset("review.html").Replace("<!--MARK-->", mark);
        if (json == null) return html.Replace("<!--POLICY-->", "")
            .Replace("<!--STYLE-->", "<link rel=\"stylesheet\" href=\"/api/studio/review.css?v=20261221-13\">")
            .Replace("<!--APPLICATION-->", "<script src=\"/api/studio/review.js?v=20261221-13\"></script>");
        return html.Replace("<!--POLICY-->", policy)
            .Replace("<!--STYLE-->", "<style>" + Asset("review.css") + "</style>")
            .Replace("<!--APPLICATION-->", "<script>" + Asset("review.js").Replace("/*PLAN_DATA*/null", json) + "</script>");
    }

    private static void Render(string folder, object data, Action<object> browser)
    {
        if (browser != null) browser(data);
        else File.WriteAllText(Path.Combine(folder, "index.html"), Template(JsonSerializer.Serialize(data, StudioProject.Json)));
    }

    private static string Basis(string folder) => Locked.Hash(File.ReadAllText(Path.Combine(folder, "design.plan.json")));

    private static object Page(string folder, StudioProject project)
    {
        Revision delta = project.Delta;
        string[] units = delta == null ? Array.Empty<string>() :
            delta.Rooms.Select(s => s.UnitId).Concat(delta.Doors.Select(d => d.UnitId)).Distinct().ToArray();
        DesignStudy study = project.Study;
        string Read(string name) => File.ReadAllText(Path.Combine(folder, name + ".svg"));
        Bounds2 box = Bounds2.FromPoints(study.Choice.Slab.Outer);
        return new
        {
            minX = box.MinX, maxY = box.MaxY, study.Feasible, study.Tested, study.Priority,
            current = study.Choice.VariantId,
            kept = project.Protected?.Select(p => p.Id) ?? Array.Empty<string>(),
            grid = project.GridSignature != null, polygon = project.Blueprint != null, dimensions = project.Office?.Drawing?.Dimensions ?? "m",
            moves = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(folder, "moves.json"))),
            print = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(folder, "print.json"))),
            choices = study.Shortlist.Select((p, i) => new
            {
                p.Model.VariantId, study.Options[i].Reason, p.Metrics, p.Evidence.Routes, p.Evidence.Rotation,
                rooms = p.Evidence.Rooms.Select(r => new
                {
                    r.Id, r.Unit, r.Use, r.UsableM2, r.ShortM, r.LongM, r.ClearRectangle, r.GlassM2, r.ShaftGapM, r.Habitable,
                    orientation = r.Glazing.Select(g => g.BearingDegrees),
                    privacy = p.Evidence.Privacy.FirstOrDefault(a => a.Room == r.Id)?.Reason,
                    item = r.Fit?.Item, fits = r.Fit?.Fits, reserved = r.Fit?.Reserved,
                    widthM = r.Fit?.WidthM, depthM = r.Fit?.DepthM, approachM = r.Fit?.ApproachM
                }),
                zones = p.Model.Zones.Where(z => WalkNetwork.Vertical(z) || WalkNetwork.Common(z) || z.Kind is "shaft" or "column" or "service")
                    .Select(z => new { z.Id, z.Kind, area = Math.Round(z.Area, 2) }),
                svg = Read(i == 0 ? "plan" : p.Model.VariantId)
            }).ToArray(),
            previous = project.Before == null ? null : Read("previous"),
            overlay = project.Before == null ? null : Read("changes"),
            changed = delta?.Rooms.Select(s => s.Id) ?? Array.Empty<string>(),
            moved = delta?.Doors.Select(d => d.Id) ?? Array.Empty<string>(),
            added = delta?.Added.Count, removed = delta?.Removed.Count, modified = delta?.Modified.Count,
            focus = units.Length == 1 ? units[0] : null
        };
    }

    public static void Single(string folder, StudioProject project, BuildingModel model, Action<object> browser) =>
        Render(folder, new { name = model.ProjectName, basis = Basis(folder), drawings = new { plan = Page(folder, project) } }, browser);

    public static void Site(string folder, SitePlan site, Dictionary<string, FloorDrawing> drawings, string[] scope, Action<object> browser)
    {
        string svg = SiteSketch(site, drawings);
        File.WriteAllText(Path.Combine(folder, "site.svg"), svg);
        Render(folder, new
        {
            site.Name, level = scope.FirstOrDefault(), scope, site.Buildings, site = svg, basis = Basis(folder),
            drawings = drawings.ToDictionary(pair => pair.Key,
                pair => Page(Path.Combine(folder, "plans", pair.Key), pair.Value.Project))
        }, browser);
    }

    private static string N(double n) => n.ToString("0.####", CultureInfo.InvariantCulture);

    private static string SiteSketch(SitePlan site, Dictionary<string, FloorDrawing> drawings)
    {
        StringBuilder text = new StringBuilder();
        void Add(string s) => text.AppendLine(s);
        Bounds2 area = Bounds2.FromPoints(site.Buildings.SelectMany(b =>
            b.Levels.Distinct().SelectMany(k => drawings[k].Model.Slab.Outer.Select(b.World))));
        double s = Math.Max(area.Width / 100, area.Height / 80);
        double width = area.Width + s * 10, height = area.Height + s * 20;
        int px = (int)Math.Round(1600 * height / width);
        string Caption(double x, double y, double size, string value, string anchor = "start") =>
            $"<text x=\"{N(x)}\" y=\"{N(y)}\" font-size=\"{N(size * s)}\" text-anchor=\"{anchor}\">{SecurityElement.Escape(value)}</text>";
        Add($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1600\" height=\"{px}\" viewBox=\"0 0 {N(width)} {N(height)}\" role=\"img\">");
        Add("<rect width=\"100%\" height=\"100%\" fill=\"white\"/><g fill=\"#182325\" font-family=\"Helvetica,Arial,sans-serif\">");
        Add("<g font-weight=\"700\">");
        Add(Caption(5 * s, 5.8 * s, Math.Min(2.4, width / (s * .68 * (site.Name.Length + 12))), site.Name));
        Add(Caption(width - s * 5, 3.8 * s, 1.2, "N", "middle"));
        Add($"<path d=\"M{N(width - s * 5)} {N(s * 4.3)}l{N(s)} {N(s * 2.8)}l{N(-s)} {N(-s * .6)}l{N(-s)} {N(s * .6)}Z\"/></g>");
        foreach (SiteBuilding b in site.Buildings)
        {
            Point2 Paper(Point2 p)
            {
                Point2 world = b.World(p);
                return new Point2(world.X - area.MinX + s * 5, area.MaxY - world.Y + s * 10);
            }
            string P(Point2 p) => N(Paper(p).X) + "," + N(Paper(p).Y);
            string PathOf(List<Point2> ring) => "M" + string.Join("L", ring.Select(P)) + "Z";
            BuildingModel model = drawings[b.Levels[0]].Model;
            int units = b.Levels.Sum(k => drawings[k].Units);
            string description = $"{b.Id} · {b.Levels.Count} {(b.Levels.Count == 1 ? "floor" : "floors")} · {units} {(units == 1 ? "unit" : "units")}";
            Add($"<g data-block=\"{b.Id}\" role=\"button\" tabindex=\"0\" aria-label=\"Building {b.Id}\">");
            Add($"<title>{description}</title>");
            string footprint = PathOf(model.Slab.Outer) + string.Concat(model.Slab.Holes.Select(PathOf));
            Add($"<path d=\"{footprint}\" stroke=\"#152727\" stroke-width=\".26\" fill=\"#fafbf9\" fill-rule=\"evenodd\"/>");
            foreach (PlanSpace z in model.Zones.Where(z => WalkNetwork.Common(z) || WalkNetwork.Vertical(z) || z.Kind == "shaft"))
            {
                string color = WalkNetwork.Common(z) ? "#d9e3de" : "#b2c5bd";
                Add($"<path d=\"{PathOf(z.Boundary)}\" fill=\"{color}\"/>");
            }
            foreach (ModelWall wall in model.Walls)
            {
                string ink = wall.Kind == "room_partition" ? "#778886" : "#1d302d";
                Add($"<path d=\"M{P(wall.Start)}L{P(wall.End)}\" stroke=\"{ink}\" stroke-width=\"{N(wall.Thickness)}\"/>");
            }
            foreach (ModelOpening cut in model.Openings)
            {
                ModelWall host = model.Walls.First(w => w.Id == cut.HostWall);
                Axis2 axis = host.Frame();
                double dx = axis.X * cut.Width / 2, dy = axis.Y * cut.Width / 2;
                Point2 a = new Point2(cut.Location.X - dx, cut.Location.Y - dy);
                Point2 end = new Point2(cut.Location.X + dx, cut.Location.Y + dy);
                string color = cut.Kind == "window" ? "#9fbfc1" : "#fff";
                Add($"<path d=\"M{P(a)}L{P(end)}\" stroke=\"{color}\" stroke-width=\"{N(host.Thickness + .02)}\"/>");
            }
            Bounds2 box = Bounds2.FromPoints(model.Slab.Outer.Select(Paper));
            Point2 center = box.Center();
            double longSide = Math.Max(box.Width, box.Height) / s, shortSide = Math.Min(box.Width, box.Height) / s;
            bool compact = longSide < 22 || shortSide < 3.5;
            string caption = compact ? b.Id : description;
            double labelWidth = Math.Max(5, 1.8 + caption.Length * .76);
            bool vertical = box.Height > box.Width && (!compact || shortSide < labelWidth);
            double factor = Math.Min(1, Math.Min((vertical ? box.Height : box.Width) / (s * labelWidth * 1.1),
                (vertical ? box.Width : box.Height) / (s * 3.6)));
            string rotate = vertical ? " rotate(-90)" : "";
            string shift = $"translate({N(center.X)} {N(center.Y)}){rotate} scale({N(s * factor)})";
            Add($"<g transform=\"{shift}\"><rect x=\"{N(-labelWidth / 2)}\" y=\"-1.6\" width=\"{N(labelWidth)}\" height=\"3.2\" rx=\".4\" fill=\"#172d29\"/>");
            Add($"<text text-anchor=\"middle\" y=\".49\" font-weight=\"600\" fill=\"white\" font-size=\"1.32\">{caption}</text></g></g>");
        }
        List<FloorDrawing> all = site.Buildings.SelectMany(b => b.Levels.Select(key => drawings[key])).ToList();
        int count = site.Buildings.Count(b => b.WingOf == null);
        string key = $"{count} BUILDINGS    /    {all.Count} STOREYS    /    {all.Sum(d => d.Units)} UNITS    /    {N(all.Sum(d => d.Area))} m²";
        Add(Caption(s * 5, height - 4.2 * s, Math.Min(1.2, area.Width / (s * .75 * key.Length)), key));
        Add("</g></svg>");
        return text.ToString().Replace("\r\n", "\n");
    }
}
