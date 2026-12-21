using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;

namespace FloorPlanGeneration.Cli;

// Describe physical targets in the selected drawing. Offsets still go through
// the same solve and protection checks as any other request.
internal sealed record MoveGuide(string Feature, string Target, string Label, Point2 Start, Point2 End, Point2 Direction, int Sign)
{
    internal static Dictionary<string, List<MoveGuide>> For(BuildingModel model, bool polygon)
    {
        Dictionary<string, List<MoveGuide>> result = new();
        Dictionary<string, ModelWall> walls = model.Walls.ToDictionary(w => w.Id);
        Dictionary<string, string> rooms = model.Spaces.ToDictionary(r => r.Id, r => r.Label ?? r.Kind);
        ILookup<string, ModelOpening> openings = model.Openings.SelectMany(o => o.ConnectsSpaces.Select(id => (id, o)))
            .ToLookup(pair => pair.id, pair => pair.o);
        STRtree<ModelWall> partitions = new();
        foreach (ModelWall wall in model.Walls.Where(w => w.Kind == "room_partition"))
            partitions.Insert(new Envelope(Geo.C(wall.Start), Geo.C(wall.End)), wall);
        foreach (PlanSpace room in model.Spaces)
        {
            List<MoveGuide> guides = new();
            Polygon shape = Geo.Poly(room.Boundary);
            foreach (Axis2 edge in Geo.Sides(room.Boundary))
            {
                Envelope bounds = new(Geo.C(edge.A), Geo.C(edge.B));
                bounds.ExpandBy(Geo.Eps);
                int outward = shape.Covers(Geo.Pt(edge.At(edge.Length / 2, .001))) ? -1 : 1;
                Point2 normal = new(-outward * edge.Y, outward * edge.X);
                string side = Math.Abs(normal.X) > Math.Abs(normal.Y) ? normal.X > 0 ? "east" : "west" : normal.Y > 0 ? "north" : "south";
                foreach (ModelWall wall in partitions.Query(bounds).OrderBy(w => w.Id, StringComparer.Ordinal))
                {
                    Axis2 axis = wall.Frame();
                    if (edge.Shared(axis) is not Axis2 span) continue;
                    if (!polygon && !new PlanEdge(edge.A, edge.B).OnSide(Bounds2.FromPoints(room.Boundary), side)) continue;
                    string target = polygon ? wall.Id : room.Id + "." + side;
                    if (guides.Any(g => g.Target == target)) continue;
                    int sign = polygon && normal.X * -axis.Y + normal.Y * axis.X < 0 ? -1 : 1;
                    string name = char.ToUpperInvariant(side[0]) + side[1..] + " wall";
                    guides.Add(new(wall.Id, target, name, span.A, span.B, normal, sign));
                }
            }
            foreach (ModelOpening opening in openings[room.Id].Where(o => o.Kind == "door" || polygon && o.Kind == "window"))
            {
                Axis2 axis = walls[opening.HostWall].Frame();
                double position = axis.Along(opening.Location), half = opening.Width / 2;
                string other = opening.ConnectsSpaces.FirstOrDefault(id => id != room.Id);
                string name = opening.Kind == "window" ? "Window" : rooms.TryGetValue(other ?? "", out string label) ? "Door · " + label : "Entry door";
                Point2 along = polygon ? new(axis.X, axis.Y) : new(Math.Abs(axis.X), Math.Abs(axis.Y));
                guides.Add(new(opening.Id, opening.Id, name, axis.At(position - half), axis.At(position + half), along, 1));
            }
            if (guides.Count > 0) result.Add(room.Id, guides);
        }
        return result;
    }
}
