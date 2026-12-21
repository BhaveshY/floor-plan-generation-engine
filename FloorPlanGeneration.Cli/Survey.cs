using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;
using NetTopologySuite.Geometries;
using static FloorPlanGeneration.Cli.StudioProject;

namespace FloorPlanGeneration.Cli;

internal sealed record SourceLevel(string Id, string Name, double? ElevationM);
internal sealed record TraceItem(string Id, string Kind, string Source, List<Point2> Points, bool Closed, string Note = null);
internal sealed record TraceIssue(string Code, string Object, string Message);
internal sealed record SurveyOptions(string File, string Units, string Storey, List<string> Layers);

internal sealed partial class Survey
{
    public string SchemaVersion => "plan-studio-survey-1.0";
    public string Units => "m";
    public string Source { get; set; }
    public double MetresPerSourceUnit { get; set; }
    public List<SourceLevel> Levels { get; } = new();
    public string Storey { get; set; }
    public Point2 Origin { get; set; } = new(0, 0);
    public double Rotation { get; set; }
    public List<TraceItem> Items { get; } = new();
    public List<TraceIssue> Issues { get; } = new();
    public List<List<Point2>> Outlines { get; } = new();
    public List<List<Point2>> Voids { get; } = new();
    private readonly List<Polygon> _slabs = new();
    private static double R(double n) => Math.Round(n, 7);
    private void Flag(string code, string id, string note) => Issues.Add(new(code, id, note));

    private void Add(string id, string kind, string source, List<Point2> points, bool closed, string note = null)
    {
        if (points.Count == 0) return;
        if (points.Count > 8192 || Items.Count >= 80000) throw new PlanProblem("survey.limit", "Export one storey with simpler polylines.");
        if (closed && !points[0].EqualsWithin(points[^1], .00001)) points.Add(points[0]);
        if (points.Any(p => Math.Abs(p.X) > 2e6 || Math.Abs(p.Y) > 2e6 || !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            throw new PlanProblem("survey.origin", "Set a local project origin and check source units.", id);
        Items.Add(new TraceItem(id, kind, source, points, closed, note));
        if (note != null) Flag("survey.review", id, note);
    }

    private PolygonBrief Extract()
    {
        if (Levels.Count > 0 && Storey == null) return null;
        if (_slabs.Count == 0)
        {
            Flag("survey.outline", "", "Choose a closed floor outline. No boundaries were invented.");
            return null;
        }
        foreach (Polygon p in Geo.Regions(Geo.Merge(_slabs)).OrderByDescending(p => p.Area))
        {
            Outlines.Add(Geo.Outline(p));
            foreach (LineString inner in p.InteriorRings) Voids.Add(inner.Coordinates.Select(Geo.P).ToList());
        }
        if (Outlines.Count != 1)
        {
            Flag("survey.multiple", "", "Several separate slab regions were found. Choose the intended plate before generating.");
            return null;
        }
        PolygonBrief brief = new()
        {
            SchemaVersion = PolygonBrief.Version, Id = "survey", Name = "Measured floor", Outline = Outlines[0], Voids = Voids,
            NorthDegrees = -Rotation
        };
        List<double> x = new(), y = new();
        foreach (TraceItem item in Items)
        {
            if (item.Closed && item.Kind is "core" or "stair" or "lift" or "shaft" or "column" or "service")
                brief.Fixed.Add(new FixedZone("fixed-" + (brief.Fixed.Count + 1), item.Kind, item.Points));
            if (item.Kind == "grid" && item.Points.Count >= 2)
            {
                Axis2 axis = new(item.Points[0], item.Points[^1]);
                if (Math.Abs(axis.X) < .000001) x.Add(axis.A.X);
                else if (Math.Abs(axis.Y) < .000001) y.Add(axis.A.Y);
                else Flag("survey.grid", item.Id, "An oblique grid axis remains on the reference drawing.");
            }
            if (item.Kind == "route")
            {
                string[] fields = item.Source.ToLowerInvariant().Split('-');
                string kind = "corridor";
                double width = 2;
                if (fields is ["ps", "route", "corridor" or "gallery" or "landing", _, _] &&
                    double.TryParse(fields[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double mm) && mm is >= 900 and <= 12000)
                {
                    kind = fields[2];
                    width = mm / 1000;
                }
                else Flag("survey.width", item.Id, "Confirm the provisional 2 m corridor width before generation.");
                TraceItem edge = Items.Find(p => p.Kind == "route-edge" && p.Closed &&
                    p.Source.Equals(item.Source + "-EDGE", StringComparison.OrdinalIgnoreCase));
                brief.Circulation.Add(new WalkSpec("hall-" + (brief.Circulation.Count + 1), kind, item.Points, width, edge?.Points));
            }
        }
        if (brief.Circulation.Count == 0)
            Flag("survey.route", "", "Check or add the circulation axes and widths before generation.");
        if (x.Count + y.Count > 0) brief.Grid = new(x.Distinct().Order().ToList(), y.Distinct().Order().ToList());
        return brief;
    }

    internal static string Read(SurveyOptions options, string folder)
    {
        string extension = Path.GetExtension(options.File).ToLowerInvariant();
        if (extension is not (".ifc" or ".dxf")) throw new PlanProblem("survey.type", "Use IFC STEP or DXF.");
        using FileStream stream = File.OpenRead(options.File);
        if (stream.Length is < 16 or > 134217728) throw new PlanProblem("survey.size", "Choose one model or drawing up to 128 MB.");
        Survey result = new();
        try
        {
            if (extension == ".ifc") result.ReadIfc(stream, options);
            else result.ReadDxf(stream, options);
        }
        catch (PlanProblem) { throw; }
        catch (Exception ex) when (ex is not IOException)
        {
            throw new PlanProblem("survey.read", "Check the file format and export a local-coordinate IFC STEP or DXF drawing.");
        }
        PolygonBrief brief = result.Extract();
        return Publish(folder, (pending, destination) =>
        {
            File.WriteAllBytes(Path.Combine(pending, "survey.json"), JsonSerializer.SerializeToUtf8Bytes(result, Json));
            if (brief != null) File.WriteAllBytes(Path.Combine(pending, "brief.json"), JsonSerializer.SerializeToUtf8Bytes(brief, Json));
            string svg = result.Sketch();
            File.WriteAllText(Path.Combine(pending, "survey.svg"), svg);
            File.WriteAllText(Path.Combine(pending, "index.html"), result.Page(svg));
            return JsonSerializer.Serialize(new
            {
                status = "review", directory = destination, review = "index.html", source = result.Source, survey = "survey.json",
                brief = brief == null ? null : "brief.json", result.MetresPerSourceUnit, result.Storey, result.Levels,
                outlines = result.Outlines.Count, voids = result.Voids.Count,
                objects = result.Items.GroupBy(i => i.Kind).ToDictionary(g => g.Key, g => g.Count()),
                reviewCount = result.Issues.Count, diagnostics = result.Issues.Take(12)
            }, Json);
        });
    }

    private static string Safe(string s) => SecurityElement.Escape(string.Concat((s ?? "").Where(c => !char.IsControl(c)))) ?? "";
    private static string N(double n) => n.ToString("0.#####", CultureInfo.InvariantCulture);
    private string Sketch()
    {
        List<Point2> points = Items.SelectMany(i => i.Points).ToList();
        if (points.Count == 0) return "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1\" height=\"1\"/>";
        Bounds2 box = Bounds2.FromPoints(points);
        double pen = Math.Max(.001, Math.Max(box.Width, box.Height) / 1100), margin = pen * 18;
        string PathOf(List<Point2> pts) => "M" + string.Join("L", pts.Select(p => N(p.X - box.MinX) + " " + N(box.MaxY - p.Y)));
        string view = $"{N(-margin)} {N(-margin)} {N(box.Width + 2 * margin)} {N(box.Height + 2 * margin)}";
        StringBuilder text = new();
        text.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{view}\" fill=\"none\" stroke-width=\"{N(pen)}\">");
        foreach (TraceItem item in Items.OrderBy(i => i.Note == null ? 0 : 1))
        {
            string colour = item.Note != null ? "#bc5b1d" : item.Kind is "grid" or "route" ? "#228476" :
                item.Kind == "wall" ? "#293633" : "#89928e";
            string path = item.Points.Count > 1 ? PathOf(item.Points) : PathOf(item.Points) + "h" + N(6 * pen);
            string title = Safe(item.Kind + " · " + item.Id + " " + item.Note);
            text.Append($"<path d=\"{path}\" stroke=\"{colour}\"><title>{title}</title></path>");
        }
        foreach (List<Point2> ring in Outlines.Concat(Voids))
            text.Append($"<path d=\"{PathOf(ring)}Z\" stroke=\"#175548\" stroke-width=\"{N(pen * 2.4)}\"/>");
        return text.Append("</svg>").ToString().Replace("\r\n", "\n");
    }

    private string Page(string svg)
    {
        string issues = string.Join("", Issues.Take(60).Select(i => $"<li>{Safe(i.Object)} · {Safe(i.Message)}</li>"));
        string levels = string.Join("", Levels.Select(l => $"<li>{Safe(l.Name)} · {Safe(l.Id)} · {l.ElevationM:0.##} m</li>"));
        return "<!doctype html><meta charset=utf-8><title>Plan Studio by EBA · Survey</title>" +
            "<meta name=viewport content=\"width=device-width,initial-scale=1\"><meta http-equiv=Content-Security-Policy " +
            "content=\"default-src 'none';style-src 'unsafe-inline'\"><style>body{margin:2rem auto;max-width:1100px;padding:0 1rem;" +
            "font:15px/1.5 system-ui;color:#172d29}svg{width:100%;max-height:68vh}summary{cursor:pointer}li{overflow-wrap:anywhere}</style>" +
            $"<h2>Plan Studio by EBA · {Safe(Source)} survey</h2>{svg}<p>Metres · {Outlines.Count} outlines · {Items.Count} objects · " +
            $"{Issues.Count} items for review</p><p>Green shows measured boundaries. Orange marks uncertain geometry.</p>" +
            (levels.Length > 0 ? $"<details open><summary>Storeys</summary><ul>{levels}</ul></details>" : "") +
            $"<details open><summary>Review</summary><ul>{issues}</ul></details>";
    }
}
