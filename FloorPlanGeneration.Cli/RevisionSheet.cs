using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal static class RevisionSheet
{
    // Compare actual wall material. A longer shared wall or a new ID alone
    // must not turn a whole row of unchanged apartments black.
    private static Shape Solids(BuildingModel model)
    {
        List<Shape> solids = new();
        ILookup<string, ModelOpening> cuts = model.Openings.ToLookup(o => o.HostWall);
        foreach (ModelWall wall in model.Walls)
        {
            Axis2 edge = wall.Frame();
            double cursor = -wall.StartExtension;
            void Add(double end)
            {
                if (end > cursor + Geo.Eps) solids.Add(Geo.Poly(wall.Profile(cursor, end)));
            }
            foreach (ModelOpening cut in cuts[wall.Id].OrderBy(o => edge.Along(o.Location)))
            {
                double midpoint = edge.Along(cut.Location);
                Add(midpoint - cut.Width / 2);
                cursor = midpoint + cut.Width / 2;
            }
            Add(edge.Length + wall.EndExtension);
        }
        return Geo.Merge(solids);
    }

    private static string N(double n) => n.ToString("0.#####", CultureInfo.InvariantCulture);
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static XAttribute Attr(string name, string value) => new(name, value);
    private static XElement Group(string id) => new(Svg + "g", Attr("data-change", id));
    internal static string Draw(BuildingModel before, string original, BuildingModel after, string drawing)
    {
        XElement sheet = XElement.Parse(drawing), old = XElement.Parse(original);
        Bounds2 origin = Bounds2.FromPoints(after.Slab.Outer), prior = Bounds2.FromPoints(before.Slab.Outer);
        double x = prior.MinX - origin.MinX, y = origin.MaxY - prior.MaxY;
        string Path(LineString loop) => "M" + string.Join("L", loop.Coordinates.Select(p => N(p.X - origin.MinX) + "," + N(origin.MaxY - p.Y))) + "Z";
        XElement ghost = Group("retained"), added = Group("added"), removed = Group("removed");
        foreach (XElement g in sheet.Elements(Svg + "g").ToList())
        {
            g.Remove();
            ghost.Add(g);
        }
        ghost.SetAttributeValue("opacity", ".33");
        Shape a = Solids(before), b = Solids(after);
        foreach (Polygon p in Geo.Regions(Geo.Cut(a, b)))
            removed.Add(new XElement(Svg + "path", Attr("d", Path(p.ExteriorRing) + string.Concat(p.InteriorRings.Select(Path))),
                Attr("stroke", "#626869"), Attr("stroke-width", ".027"), Attr("stroke-dasharray", ".08 .06"), Attr("fill", "none")));
        foreach (Polygon p in Geo.Regions(Geo.Cut(b, a)))
            added.Add(new XElement(Svg + "path", Attr("d", Path(p.ExteriorRing) + string.Concat(p.InteriorRings.Select(Path))),
                Attr("fill-rule", "evenodd"), Attr("fill", "#101517")));
        void Symbols(BuildingModel model, BuildingModel other, XElement source, XElement target, bool past)
        {
            HashSet<string> existing = other.Openings.Select(Locked.Opening).ToHashSet();
            HashSet<string> changed = model.Openings.Where(o => !existing.Contains(Locked.Opening(o))).Select(o => o.Id).ToHashSet();
            foreach (XElement item in source.Descendants(Svg + "g"))
            {
                string id = (string)item.Attribute("data-door") ?? (string)item.Attribute("data-window");
                if (id == null || !changed.Contains(id)) continue;
                XElement symbol = new(item);
                if (past) symbol.SetAttributeValue("transform", $"translate({N(x)} {N(y)})");
                foreach (XElement line in symbol.Descendants(Svg + "path").ToList())
                {
                    if ((string)line.Attribute("stroke") == "#ffffff") line.Remove();
                    else
                    {
                        line.SetAttributeValue("stroke", past ? "#73797b" : "#101517");
                        line.SetAttributeValue("stroke-width", ".04");
                        if (past) line.SetAttributeValue("stroke-dasharray", ".09 .06");
                    }
                }
                target.Add(symbol);
            }
        }
        Symbols(before, after, old, removed, true);
        Symbols(after, before, ghost, added, false);
        HashSet<string> same = before.Spaces.Select(Locked.Space).ToHashSet();
        HashSet<string> changedRooms = after.Spaces.Where(s => !same.Contains(Locked.Space(s))).Select(s => s.Id).ToHashSet();
        foreach (XElement stamp in ghost.Descendants(Svg + "g").Where(e => changedRooms.Contains((string)e.Attribute("data-stamp"))))
            added.Add(new XElement(stamp));
        added.SetAttributeValue("font-family", "Helvetica,Arial,sans-serif");
        sheet.Add(ghost, removed, added);
        double[] view = sheet.Attribute("viewBox").Value.Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
        double size = Math.Min(.5, view[2] / 65);
        sheet.Add(new XElement(Svg + "text", Attr("x", N(view[0] + view[2] / 2)), Attr("y", N(view[1] + view[3] - .32 * size)),
            Attr("font-family", "Helvetica,Arial,sans-serif"), Attr("font-size", N(size)), Attr("text-anchor", "middle"),
            "Grey · retained     /     Black · new     /     Dashed · removed"));
        return sheet.ToString(SaveOptions.DisableFormatting).Replace("\r\n", "\n");
    }
}
