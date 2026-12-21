using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Geometry;

namespace FloorPlanGeneration.Exchange;

// Indicative furniture and fixtures for the 2D study only. All footprints
// are in metres. Omit symbols when the door approach or the label needs
// the space. Fixtures are not exported as modelled IFC equipment.
internal sealed partial class SvgWriter
{
    private void Room(PlanSpace room, IEnumerable<ModelOpening> openings, Dictionary<string, Axis2> direction, RoomMeasure measure)
    {
        Bounds2 box = Bounds2.FromPoints(room.Boundary);
        List<Bounds2> blocked = new List<Bounds2>();
        List<Bounds2> swings = new List<Bounds2>();
        List<Bounds2> glass = new List<Bounds2>();
        foreach (ModelOpening cut in openings)
        {
            bool window = cut.Kind == "window";
            double length = cut.Width / 2 + .08;
            double depth = window ? .17 : cut.Kind == "passage" ? .75 : cut.Width + .08;
            Axis2 axis = direction[cut.HostWall];
            double u = axis.Along(cut.Location);
            Bounds2 obstacle = Bounds2.FromPoints(Geo.Outline(axis.Strip(u - length, u + length, -depth, depth)));
            (window ? glass : blocked).Add(obstacle);
            if (cut.Kind == "door")
            {
                if (Math.Sign(axis.Offset(box.Center())) == cut.Swing) swings.Add(obstacle);
            }
        }
        HashSet<Bounds2> used = new HashSet<Bounds2>();
        string label = model.Style?.RoomNames.GetValueOrDefault(room.Kind) ?? room.Label ?? room.Kind.Replace('_', ' ').ToUpperInvariant();
        string area = model.Style?.Stamp(room, measure, false) ?? M(room.Area) + " m²";
        NetTopologySuite.Geometries.Polygon? shape = Math.Abs(box.Area - room.Area) > .00001 ? Geo.Poly(room.Boundary) : null;
        double chars = Math.Max(label.Length * .72, area.Length * .57);
        double size = Math.Min(model.Style?.Pen(model.Style.LabelMm) ?? .218, Math.Min(box.Width / (chars + .7), box.Height * .2));
        List<Point2> anchors = new List<Point2> { box.Center() };
        for (int j = 1; j < 10; j++)
            for (int i = 1; i < 10; i++) anchors.Add(new Point2(box.MinX + box.Width * i / 10, box.MinY + box.Height * j / 10));
        Point2 center = shape == null ? box.Center() : Geo.Label(room.Boundary);
        anchors.Add(center);
        anchors = anchors.OrderBy(p => p.DistanceTo(center)).ToList();
        bool Clear(Bounds2 r, bool text = false) => r.MinX > box.MinX + .10 && r.MinY > box.MinY + .10 &&
            r.MaxX < box.MaxX - .10 && r.MaxY < box.MaxY - .10 &&
            (shape == null || shape.Covers(Geo.Box(r.MinX, r.MinY, r.MaxX, r.MaxY))) &&
            !(text ? swings : blocked).Any(b => b.Intersects(r, -.025)) && !used.Any(b => b.Intersects(r, -.05));
        Bounds2 Label(Point2 p) => new Bounds2(p.X - size * chars * .5, p.Y - size * 1.2, p.X + size * chars * .5, p.Y + size * 1.2);
        while (size > .095 && !anchors.Any(p => Clear(Label(p), true))) size *= .9;
        List<Point2> free = anchors.Where(p => Clear(Label(p), true)).ToList();

        void Place(string kind, double w, double d, double front = 0, bool tall = false, bool corner = false)
        {
            double best = double.PositiveInfinity;
            (int Side, Point2 Start, Bounds2 Shape) choice = default;
            for (int side = 0; side < 4; side++)
            {
                double extra = (side % 2 == 0 ? box.Width : box.Height) - w - .28;
                if (extra < -1e-6) continue;
                foreach (double f in FitTest.Positions())
                {
                    double u = .14 + extra * f;
                    Point2 start = side switch
                    {
                        0 => new Point2(box.MinX + u, box.MaxY - .14),
                        1 => new Point2(box.MaxX - .14, box.MaxY - u),
                        2 => new Point2(box.MaxX - u, box.MinY + .14),
                        _ => new Point2(box.MinX + .14, box.MinY + u)
                    };
                    Bounds2 Rect(double extent) => side switch
                    {
                        0 => new Bounds2(start.X, start.Y - extent, start.X + w, start.Y),
                        1 => new Bounds2(start.X - extent, start.Y - w, start.X, start.Y),
                        2 => new Bounds2(start.X - w, start.Y, start.X, start.Y + extent),
                        _ => new Bounds2(start.X, start.Y, start.X + extent, start.Y + w)
                    };
                    Bounds2 shape = Rect(d);
                    if (!Clear(shape) || !Clear(Rect(d + front))) continue;
                    bool atGlass = glass.Any(g => g.Intersects(shape, 0));
                    if (tall && atGlass) continue;
                    Point2? anchor = free.FirstOrDefault(p => !Label(p).Intersects(shape, -.055));
                    if (anchor == null) continue;
                    double penalty = anchor.DistanceTo(center) * .45 + Math.Abs(.5 - f) * (corner ? -.5 : .5) + (atGlass ? .45 : 0);
                    if (penalty >= best) continue;
                    choice = (side, start, shape);
                    best = penalty;
                }
            }
            if (choice.Shape == null || choice.Start == null) return;
            free.RemoveAll(p => Label(p).Intersects(choice.Shape, -.055));
            used.Add(choice.Shape);
            Add($"<g data-symbol=\"{kind}\" transform=\"translate({P(choice.Start)}) rotate({choice.Side * 90})\">");
            Symbol(kind, w, d);
            Add("</g>");
        }

        if (model.Style?.Furniture != false)
        {
            Add("<g class=\"fittings\" stroke=\"#829192\" stroke-width=\".015\" stroke-linejoin=\"round\" fill=\"#fcfdfc\">");
            if (measure.Fit is { Reserved: { } rectangle } fit)
            {
                Axis2 back = new(rectangle[0], rectangle[1]), inward = new(rectangle[0], rectangle[3]);
                Point2 far = inward.At(fit.DepthM);
                Point2 opposite = new(far.X + back.X * fit.WidthM, far.Y + back.Y * fit.WidthM);
                var footprint = Geo.Poly(new[] { back.A, back.B, opposite, far });
                bool ClearOfItem(Point2 p)
                {
                    Bounds2 r = Label(p);
                    return !footprint.Intersects(Geo.Box(r.MinX, r.MinY, r.MaxX, r.MaxY));
                }
                // Try the centre of each free strip before shrinking the stamp.
                // A regular grid can miss the only usable strip in a narrow room.
                if (!free.Any(ClearOfItem))
                {
                    var item = footprint.EnvelopeInternal;
                    Point2 approach = inward.At(fit.DepthM + fit.ApproachM / 2);
                    anchors.AddRange(new[] {
                        new Point2((box.MinX + .10 + item.MinX) / 2, center.Y),
                        new Point2((box.MaxX - .10 + item.MaxX) / 2, center.Y),
                        new Point2(center.X, (box.MinY + .10 + item.MinY) / 2),
                        new Point2(center.X, (box.MaxY - .10 + item.MaxY) / 2),
                        new Point2(approach.X + back.X * fit.WidthM / 2, approach.Y + back.Y * fit.WidthM / 2)
                    });
                    free = anchors.Where(p => Clear(Label(p), true)).ToList();
                }
                // The text can occupy approach space. Additional furniture cannot.
                while (size > .095 && !free.Any(ClearOfItem))
                {
                    size *= .9;
                    free = anchors.Where(p => Clear(Label(p), true)).ToList();
                }
                if (free.Any(ClearOfItem))
                {
                    free.RemoveAll(p => !ClearOfItem(p));
                    used.Add(Bounds2.FromPoints(rectangle));
                    string kind = fit.Item == "worktop" ? "counter" : fit.Item;
                    string m = $"{N(back.X)} {N(-back.Y)} {N(inward.X)} {N(-inward.Y)} {N(X(back.A.X))} {N(Y(back.A.Y))}";
                    Add($"<g data-fit=\"{Safe(room.Id)}\" data-symbol=\"{kind}\" transform=\"matrix({m})\">");
                    Symbol(kind, fit.WidthM, fit.DepthM);
                    Add("</g>");
                }
            }

            // Only supplementary items use the spare space. A failed fit must
            // never be replaced by a smaller, apparently successful symbol.
            switch (room.Kind)
            {
                case "bedroom":
                    Place("wardrobe", 1.8, .6, .35, true, true);
                    break;
                case "living_sleeping":
                    Place("sofa", 1.85, .86, .35);
                    break;
                case "living":
                    if (box.Area >= 22 && !model.Spaces.Any(s => s.UnitId == room.UnitId && s.Kind == "dining"))
                        Place("dining-set", 2.12, 1.96, .18);
                    break;
                case "bathroom":
                case "guest_wc":
                    Place("wc", .44, .68, .25, corner: true);
                    int count = used.Count;
                    Place("basin", .64, .48, .25);
                    if (used.Count == count) Place("basin", .52, .42, .25);
                    break;
                case "kitchen":
                    if (box.Area >= 12.5 && openings.Any(o => o.Kind == "passage") &&
                        !model.Spaces.Any(s => s.UnitId == room.UnitId && s.Kind == "dining") &&
                        model.Zones.Any(z => z.Id == room.UnitId && z.Kind is "three_bed" or "four_bed"))
                        Place("dining-set", 2.12, 1.96, .18, false, true);
                    break;
                case "store": Place("wardrobe", 1.6, .52, .35, true); break;
            }
            Add("</g>");
        }
        Point2 anchor = free.FirstOrDefault() ?? center;
        Add($"<g data-stamp=\"{Safe(room.Id)}\" paint-order=\"stroke\" stroke=\"white\" stroke-width=\".058\" stroke-linejoin=\"round\">");
        Text(X(anchor.X), Y(anchor.Y) - size * .2, size, label, "700");
        Text(X(anchor.X), Y(anchor.Y) + size * 1.04, size * .91, area, "400");
        Add("</g>");
    }

    private void Symbol(string kind, double w, double d)
    {
        void Rect(double x, double y, double a, double b, double r = .02) =>
            Add($"<rect x=\"{N(x)}\" y=\"{N(y)}\" width=\"{N(a)}\" height=\"{N(b)}\" rx=\"{N(r)}\"/>");
        void Line(double x, double y, double a, double b) => Add($"<path d=\"M{N(x)} {N(y)}L{N(a)} {N(b)}\" fill=\"none\"/>");
        void Dot(double x, double y, double r) => Add($"<circle cx=\"{N(x)}\" cy=\"{N(y)}\" r=\"{N(r)}\"/>");
        if (kind == "dining-set")
        {
            foreach (double x in new[] { .53, 1.15 })
            {
                Rect(x, .18, .44, .44, .09);
                Rect(x, 1.34, .44, .44, .09);
            }
            Rect(.35, .555, 1.42, .85, .045);
            return;
        }
        if (kind == "wc")
        {
            Rect(0, .04, w, d - .04, .215);
            Rect(0, 0, w, .15);
            Rect(.064, .22, w - .128, d - .29, .155);
            return;
        }
        Rect(0, 0, w, d, kind is "sofa" or "bed" ? .06 : .012);
        switch (kind)
        {
            case "bed":
                int pillows = w > 1.1 ? 2 : 1;
                for (int i = 0; i < pillows; i++) Rect(i * w / pillows + .07, .11, w / pillows - .14, .38, .08);
                Line(0, .6, w, .6);
                Line(0, .69, w, .69);
                Line(w - .27, .69, w, .95);
                break;
            case "wardrobe":
                for (int i = 0; i < 3; i++)
                {
                    Line(w * i / 3, 0, w * (i + 1) / 3, d);
                    if (i > 0) Line(w * i / 3, 0, w * i / 3, d);
                }
                break;
            case "sofa":
                Rect(.14, .025, w - .28, .18, .04);
                for (int i = 0; i < 3; i++) Rect(.15 + (w - .3) * i / 3, .22, (w - .3) / 3, d - .25, .04);
                break;
            case "shower":
                Line(0, 0, w, d);
                Line(w, 0, 0, d);
                Dot(w / 2, d / 2, .06);
                break;
            case "basin": Rect(.05, .11, w - .10, d - .16, .08); Dot(w / 2, .13, .025); break;
            case "counter":
                for (double i = .6; i < w - .1; i += .6) Line(i, 0, i, d);
                Rect(.06, .12, .48, .44, .045);
                Dot(.30, .14, .025);
                Rect(w - .58, .04, .55, d - .08);
                foreach (double x in new[] { w - .435, w - .18 })
                    foreach (double y in new[] { .18, .43 }) Dot(x, y, .096);
                break;
            case "table":
                foreach (double x in new[] { w / 4, w * .75 })
                    foreach (double y in new[] { .2, d - .2 }) Dot(x, y, .125);
                break;
            case "desk": Rect(.45, .08, .5, .28); Rect(.47, .44, .46, .16, .025); break;
        }
    }
}
