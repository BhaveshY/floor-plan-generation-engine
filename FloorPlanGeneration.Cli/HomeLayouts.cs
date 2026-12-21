using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Exchange;
using FloorPlanGeneration.Geometry;
using NetTopologySuite.Geometries;
using Shape = NetTopologySuite.Geometries.Geometry;

namespace FloorPlanGeneration.Cli;

internal sealed partial class PolygonSolver
{
    private static bool Private(PlanSpace room) => room.Kind is "bedroom" or "bathroom" or "guest_wc" or "store";
    private static bool Habitable(PlanSpace room) => room.Kind is "bedroom" or "living" or "living_sleeping" or "study" or "dining";
    private static string Label(string kind) => kind switch
    {
        "living_sleeping" => "STUDIO", "guest_wc" => "WC", "bathroom" => "BATH",
        _ => kind.Replace('_', ' ').ToUpperInvariant()
    };

    private static void NumberRooms(List<PlanSpace> rooms)
    {
        foreach (IGrouping<string, PlanSpace> group in rooms.GroupBy(r => r.Kind).Where(g => g.Count() > 1))
        {
            int number = 0;
            foreach (PlanSpace room in group)
                rooms[rooms.IndexOf(room)] = room with { Label = Label(group.Key) + " " + ++number };
        }
    }

    private HomePlan PlanHome(PlanSpace bay, BaySpec spec)
    {
        if (spec?.Rooms?.Count > 0)
        {
            List<PlanSpace> rooms = new();
            foreach (FixedZone room in spec.Rooms)
            {
                if (!LibraryUnit.Key(room?.Id) || !LibraryUnit.Key(room.Kind) || room.Entry != null)
                    throw new PlanProblem("floor.room", "Supply room IDs, kinds and outlines inside the bay.", bay.Id);
                rooms.Add(Space(room.Id, room.Kind, Region(room.Outline, room.Id), bay.Id, Label(room.Kind)));
            }
            NumberRooms(rooms);
            return Connect(bay, rooms, spec.Entry, saved: spec.Links);
        }
        if (spec?.Template != null)
        {
            string key = spec.Template.TrimEnd('~');
            if (_office?.Library == null || !_office.Library.TryGetValue(key, out LibraryUnit unit))
                throw new PlanProblem("library.missing", "Choose an approved type from the office library.", key);
            Axis2 span = Contact(bay.Boundary, _fronts).OrderByDescending(e => e.Length).FirstOrDefault();
            if (span.A == null) throw new PlanProblem("floor.access", "An approved apartment must touch a hall.", bay.Id);
            Axis2 frame = LibraryUnit.Frame(bay, spec.Entry ?? span.At(span.Length / 2));
            bool mirror = spec.Template.EndsWith('~');
            if (!unit.Fits(bay, frame, mirror)) throw new PlanProblem("library.fit", "This bay does not fit the approved template.", bay.Id);
            Point2 Place(Point2 p) => frame.At(mirror ? frame.Length - p.X : p.X, p.Y);
            List<PlanSpace> rooms = unit.Rooms.Select(r => Space(bay.Id + "-" + r.Key, r.Use, Geo.Poly(r.Outline.Select(Place)),
                bay.Id, Label(r.Use))).ToList();
            NumberRooms(rooms);
            Dictionary<string, Point2> positions = unit.Doors.ToDictionary(o => o.Key, o => Place(o.At));
            LibraryDoor entry = unit.Doors.Single(d => d.A == "@" || d.B == "@");
            if (spec.Entry != null && !spec.Entry.EqualsWithin(positions[entry.Key], .001))
                throw new PlanProblem("library.entry", "Template and assigned entrance do not agree.", bay.Id);
            return Connect(bay, rooms, positions[entry.Key], unit.Doors, positions);
        }

        int beds = Beds(bay.Kind);
        Polygon outline = Geo.Poly(bay.Boundary);
        List<Axis2> faces = Light(bay.Boundary).Where(e => e.Length >= 2.4 + beds * 2.25).OrderByDescending(e => e.Length).ToList();
        if (faces.Count == 0) throw new PlanProblem("floor.daylight", "Allow more continuous frontage for bedrooms and living space.", bay.Id);
        List<(HomePlan Layout, double Cost, int Facing)> choices = new();
        PlanProblem error = null;
        int facing = 0;
        foreach (Axis2 heading in faces.Take(5))
        {
            Axis2 face = heading;
            if (!outline.Covers(Geo.Pt(face.At(face.Length / 2, .03)))) face = new(face.B, face.A);
            double low = bay.Boundary.Min(face.Along), high = bay.Boundary.Max(face.Along);
            double far = bay.Boundary.Max(face.Offset), near = bay.Boundary.Min(face.Offset);
            double depth = outline.Area / (high - low);
            foreach (bool mirror in new[] { false, true })
            {
                facing++;
                foreach (string layout in beds switch
                {
                    0 => new[] { "direct", "galley", "band" }, 1 => new[] { "direct", "return", "band" },
                    _ => new[] { "return", "paired", "band" }
                })
                {
                    foreach (double back in new[] { 2.72, 2.55, 2.95, 2.3, 3.12, 2.15 })
                    {
                        double hall = layout == "galley" ? 2.08 : beds > 0 && layout != "direct" ? 1.28 : 0;
                        double day = depth - back - hall;
                        if (day < 2.45 || day > far - 1.95) continue;
                        List<PlanSpace> rooms = Rooms(bay, outline, face, near, far, day, hall, mirror, layout);
                        if (rooms == null) continue;
                        try
                        {
                            HomePlan plan = Connect(bay, rooms, spec?.Entry);
                            double cost = LayoutCost(plan);
                            choices.Add((plan, cost, facing));
                            if (cost < 10 && _index < 2) break;
                        }
                        catch (PlanProblem problem) { error ??= problem; }
                    }
                    if (choices.Any(c => c.Facing == facing && c.Cost < 8)) break;
                }
            }
        }
        if (choices.Count != 0)
        {
            choices = choices.OrderBy(c => c.Cost).ToList();
            double limit = choices[0].Cost + 7;
            List<HomePlan> diverse = choices.Where(c => c.Cost < limit).GroupBy(c => c.Facing).Select(g => g.First().Layout).ToList();
            if (_index >= diverse.Count)
                diverse.AddRange(choices.Where(c => c.Cost < limit && !diverse.Contains(c.Layout)).Select(c => c.Layout));
            return diverse[_index % diverse.Count];
        }
        throw error ?? new PlanProblem("floor.rooms", "Adjust the bay depth or frontage, or supply an approved room plan.", bay.Id);
    }

    // Compare entrances, circulation and usable furniture space before committing
    // a bay. The final study then checks the exact assembled walls and openings.
    private double LayoutCost(HomePlan plan)
    {
        Dictionary<string, PlanSpace> rooms = plan.Rooms.ToDictionary(r => r.Id);
        OpeningPlan entry = plan.Openings.First(o => o.Kind == "door");
        double cost = rooms[entry.To].Kind switch { "foyer" => 0, "hall" => 1, "kitchen" => 12, _ => 5 };
        double circulation = plan.Rooms.Where(r => r.Kind is "hall" or "foyer").Sum(r => r.Area);
        cost += circulation / plan.Bay.Area * 26;
        if (!plan.Openings.Any(o => rooms.TryGetValue(o.From, out PlanSpace a) && rooms.TryGetValue(o.To, out PlanSpace b) &&
            (a.Kind == "kitchen" && b.Kind.StartsWith("living") || b.Kind == "kitchen" && a.Kind.StartsWith("living"))))
            cost += 2.4;
        foreach (PlanSpace room in plan.Rooms)
        {
            if (room.Kind is "hall" or "foyer") continue;
            if (room.Kind == "living") cost += Math.Max(0, 16 - room.Area) * .55;
            if (room.Kind == "bedroom") cost += Math.Max(0, 10.5 - room.Area) * .4;
            if (room.Kind == "kitchen") cost += Math.Max(0, room.Area - 13) * .12;
            Polygon inside = Geo.Regions(Geo.Poly(room.Boundary).Buffer(-(_brief.PartyM + _brief.PartitionM) / 4))
                .MaxBy(p => p.Area);
            if (inside == null) return double.PositiveInfinity;
            List<Polygon> reserved = new();
            foreach (OpeningPlan cut in plan.Openings.Where(o => (o.From == room.Id || o.To == room.Id) && o.Kind != "window"))
            {
                double u = cut.Pin == null ? cut.Edge.Length / 2 : cut.Edge.Along(cut.Pin);
                double side = cut.Width / 2 + .04, reach = cut.Kind == "door" ? cut.Width : .75;
                reserved.Add(cut.Edge.Strip(u - side, u + side, -reach, reach));
            }
            if (FloorMeasures.Fit(room.Kind, inside, reserved)?.Fits == false) cost += 32;
        }
        return cost;
    }

    private List<PlanSpace> Rooms(PlanSpace bay, Polygon shape, Axis2 face, double near, double far, double day,
        double hall, bool mirror, string layout)
    {
        int beds = Beds(bay.Kind);
        double width = face.Length;
        double left = Math.Min(0, bay.Boundary.Min(face.Along)) - 1, right = Math.Max(width, bay.Boundary.Max(face.Along)) + 1;
        if (mirror) (left, right) = (width - right, width - left);
        List<PlanSpace> rooms = new();
        bool Add(string kind, double x1, double x2, double y1, double y2, double minArea)
        {
            if (x2 <= x1 + .01 || y2 <= y1 + .01) return false;
            if (mirror) (x1, x2) = (width - x2, width - x1);
            Shape clip = Geo.Clip(shape, face.Strip(x1, x2, y1, y2));
            List<Polygon> regions = Geo.Regions(clip).Where(p => p.Area > .0001).ToList();
            if (regions.Count != 1 || regions[0].NumInteriorRings != 0 || regions[0].Area < minArea - .001) return false;
            Polygon p = regions[0];
            int i = rooms.Count(r => r.Kind == kind) + 1;
            string label = Label(kind) + (kind == "bedroom" && beds > 1 || kind == "bathroom" && beds >= 3 ? " " + i : "");
            PlanSpace space = Space(bay.Id + "-" + kind + "-" + i, kind, p, bay.Id, label);
            double shortM = Math.Min(space.Boundary.Max(face.Along) - space.Boundary.Min(face.Along),
                space.Boundary.Max(face.Offset) - space.Boundary.Min(face.Offset));
            double minimum = kind switch { "hall" or "foyer" => 1.1, "bathroom" => 1.7, "kitchen" => 1.8, _ => 2.32 };
            if (shortM < minimum - .0001) return false;
            rooms.Add(space);
            return true;
        }

        double sleeping = beds > 0 ? Math.Min(width - 2.85, Math.Max(2.46 * beds, width * beds / (beds + 1.3))) : 0;
        if (beds == 1 && layout == "direct") sleeping = Math.Min(4.05, Math.Max(3.12, width * .44));
        bool link = layout is "return" or "paired";
        for (int i = 0; i < beds; i++)
            if (!Add("bedroom", i == 0 ? left : sleeping * i / beds, sleeping * (i + 1) / beds, near - 1, day, 7.3)) return null;
        if (!Add(beds == 0 ? "living_sleeping" : "living", beds == 0 ? left : sleeping, right, near - 1, day + (link ? hall : 0), beds == 0 ? 12 : 9))
            return null;
        if (layout == "galley")
        {
            // Return the counter against the bathroom wall. The entrance and the full working aisle
            // stay separate even when a studio has too little frontage for three rooms side by side.
            double serviceLine = far - hall;
            double split = width - Math.Max(1.45, _brief.DoorM + .5);
            if (!Add("kitchen", left, right, day, serviceLine, 5) ||
                !Add("bathroom", left, split, serviceLine, far + 1, 3.8) ||
                !Add("foyer", split, right, serviceLine, far + 1, 2.4)) return null;
            return rooms;
        }
        if (hall > 0 && !Add("hall", left, link ? sleeping : right, day, day + hall, 3.2)) return null;
        double wet = day + hall;
        List<Point2> rear = bay.Boundary.Where(p => face.Offset(p) >= wet - Geo.Eps).ToList();
        if (rear.Count < 2) return null;
        double u = rear.Min(face.Along), v = rear.Max(face.Along);
        if (mirror) (u, v) = (width - v, width - u);
        double span = v - u;
        if (layout == "direct" || link && beds == 1)
        {
            double split = beds == 0 ? u + 1.9 : sleeping - (1.21 + Math.Max(0, _brief.DoorM - .9));
            double end = beds == 0 ? split + 1.37 : sleeping + 1.21 + Math.Max(0, _brief.DoorM - .9);
            if (link)
            {
                split = u + 1.48;
                end = split + 2.04;
            }
            if (!Add(link ? "foyer" : "bathroom", left, split, wet, far + 1, link ? 2.9 : 3.8) ||
                !Add(link ? "bathroom" : "foyer", split, end, wet, far + 1, link ? 3.8 : 2.9) ||
                !Add("kitchen", end, right, wet, far + 1, 4.1)) return null;
            return rooms;
        }
        double bath = Math.Clamp(span * .37, 1.9, 2.48);
        if (!Add("bathroom", left, u + bath, wet, far + 1, 3.8)) return null;
        double cursor = u + bath;
        if (layout == "paired" && beds >= 3)
        {
            if (!Add("bathroom", cursor, cursor + bath, wet, far + 1, 3.8)) return null;
            cursor += bath;
        }
        if (beds > 0 && span > bath + 3.82 + (beds >= 3 ? bath : 0))
        {
            double entry = Math.Clamp(span * .21, 1.35, 2.35);
            if (!Add("foyer", cursor, cursor + entry, wet, far + 1, 2.9)) return null;
            cursor += entry;
        }
        if (beds >= 3 && layout != "paired")
        {
            if (!Add("bathroom", cursor, cursor + bath, wet, far + 1, 3.8)) return null;
            cursor += bath;
        }
        if (!Add("kitchen", cursor, right, wet, far + 1, 4.1)) return null;
        return rooms;
    }

    private static OpeningPlan RetainLink(RoomLink link, List<PlanSpace> rooms)
    {
        PlanSpace a = rooms.Find(r => r.Id == link.From), b = rooms.Find(r => r.Id == link.To);
        if (a == null || b == null) throw new PlanProblem("floor.links", "Use room IDs from this apartment.", link.Id);
        double margin = link.Width / 2 + OpeningPlan.ReturnM;
        List<Axis2> spans = Contact(a.Boundary, Geo.Sides(b.Boundary));
        Axis2 host = spans.Where(s => s.Length >= 2 * margin - Geo.Eps)
            .OrderBy(s => s.Nearest(link.At).DistanceTo(link.At)).FirstOrDefault();
        if (host.A == null)
        {
            double available = spans.Count == 0 ? 0 : spans.Max(s => s.Length);
            static string Label(PlanSpace room) => room.Kind == "living" ? "living room" : room.Label.ToLowerInvariant();
            string pair = Label(a) + " and " + Label(b);
            string reason = FormattableString.Invariant($"The direct opening between {pair} needs {2 * margin:0.###} m of shared wall. ") +
                FormattableString.Invariant($"This edit leaves {available:0.###} m. Reduce the move or adjust the adjoining partition too.");
            throw new PlanProblem("move.access", reason, link.Id)
            {
                Evidence = new
                {
                    link.From, link.To, openingM = Math.Round(link.Width, 6),
                    requiredM = Math.Round(2 * margin, 6), availableM = Math.Round(available, 6)
                }
            };
        }
        // Carry the opening with the partition. If a T junction moves across it,
        // recenter it within the same pair of rooms, without narrowing the opening.
        Point2 at = host.Nearest(link.At);
        if (!host.Contains(at, margin)) at = host.At(host.Length / 2);
        return new OpeningPlan(link.Id, link.Kind, link.From, link.To, host, link.Width, at);
    }

    private OpeningPlan RetainWindow(RoomLink window, List<Axis2> faces)
    {
        Point2 at = _brief.OpeningLocations?.GetValueOrDefault(window.Id) ?? window.At;
        double margin = window.Width / 2 + OpeningPlan.ReturnM;
        Axis2 host = faces.FirstOrDefault(e => e.Contains(at, margin, .00015));
        if (host.A == null)
        {
            string reason = FormattableString.Invariant($"The {window.Width:0.###} m window no longer fits on this room's exterior wall. ") +
                "Reduce the partition move or specify a window move in the same revision.";
            throw new PlanProblem("move.window", reason, window.Id)
            {
                Evidence = new { room = window.From, centre = at, widthM = Math.Round(window.Width, 6), returnM = OpeningPlan.ReturnM }
            };
        }
        return new OpeningPlan(window.Id, window.Kind, window.From, window.To, host, window.Width, at);
    }

    private HomePlan Connect(PlanSpace bay, List<PlanSpace> rooms, Point2 entry, List<LibraryDoor> approved = null,
        Dictionary<string, Point2> locations = null, List<RoomLink> saved = null)
    {
        if (rooms.Count(r => r.Kind == "bedroom") != Beds(bay.Kind) || !rooms.Any(r => r.Kind is "living" or "living_sleeping") ||
            !rooms.Any(r => r.Kind == "bathroom") || !rooms.Any(r => r.Kind == "kitchen"))
            throw new PlanProblem("floor.program", "Match bedroom count and provide living, bathroom and kitchen.", bay.Id);
        if (rooms.Select(r => r.Id).Distinct().Count() != rooms.Count || Math.Abs(rooms.Sum(r => r.Area) - bay.Area) > .001 ||
            Geo.Cut(Geo.Poly(bay.Boundary), Geo.Merge(rooms.Select(r => Geo.Poly(r.Boundary)))).Area > .001)
            throw new PlanProblem("floor.coverage", "Reconcile every room with the bay and remove overlaps.", bay.Id);

        List<OpeningPlan> cuts = new();
        double door = _brief.DoorM;
        // Earlier saved projects have only interior links. Reconstruct their
        // original glazing until the next edit records the actual openings.
        List<RoomLink> windows = saved?.Where(l => l.Kind == "window").ToList();
        if (windows is { Count: > 0 } && windows.Count != rooms.Count(Habitable))
            throw new PlanProblem("floor.links", "Keep one window per habitable room.", bay.Id);
        foreach (PlanSpace room in rooms.Where(Habitable))
        {
            List<Axis2> faces = Light(room.Boundary).Where(e => e.Length > 1.15).OrderByDescending(e => e.Length).ToList();
            if (windows is { Count: > 0 })
            {
                RoomLink window = windows.Find(w => w.From == room.Id && w.To == "outside" && w.Id == "window-" + room.Id);
                if (window == null) throw new PlanProblem("floor.links", "Check the saved exterior window for this room.", room.Id);
                cuts.Add(RetainWindow(window, faces));
                continue;
            }
            if (faces.Count == 0) throw new PlanProblem("floor.window", "Provide a full exterior window edge.", room.Id);
            Axis2 face = faces[0];
            cuts.Add(new("window-" + room.Id, "window", room.Id, "outside", face, Math.Min(3.6, Math.Min(face.Length - .45, face.Length * .69))));
        }

        IEnumerable<(PlanSpace From, PlanSpace To, Axis2 Edge)> Links(IEnumerable<PlanSpace> start, IEnumerable<PlanSpace> end)
        {
            foreach (PlanSpace a in start)
            foreach (PlanSpace b in end)
            foreach (Axis2 edge in Contact(a.Boundary, Geo.Sides(b.Boundary)))
                if (edge.Length >= door + .24) yield return (a, b, edge);
        }
        static int Rank(PlanSpace s) => s.Kind switch { "foyer" => 0, "hall" => 1, "living" or "living_sleeping" => 2, _ => 3 };
        List<PlanSpace> common = rooms.Where(r => !Private(r)).ToList();
        IEnumerable<(PlanSpace From, PlanSpace To, Axis2 Edge)> entries = Links(_walks, common);
        (PlanSpace hall, PlanSpace first, Axis2 edge) = entries.Where(l => entry == null || l.Edge.Contains(entry, door / 2 + .08))
            .OrderBy(l => Rank(l.To)).ThenByDescending(l => l.Edge.Length).FirstOrDefault();
        if (first == null) throw new PlanProblem("floor.entrance", "Provide an entrance to a shared living area or hall.", bay.Id);
        cuts.Add(new("door-" + bay.Id, "door", hall.Id, first.Id, edge, door, entry));
        HashSet<string> reached = new() { first.Id };
        if (saved != null)
        {
            string id = "door-" + bay.Id;
            if (!saved.Any(l => l.Id == id && l.Kind == "door" && l.From == hall.Id && l.To == first.Id && Math.Abs(l.Width - door) < Geo.Eps))
                throw new PlanProblem("move.access", "Keep the original entrance connected to the same room and hall.", id);
            foreach (RoomLink link in saved.Where(l => l.Id != id && l.Kind != "window")) cuts.Add(RetainLink(link, rooms));
        }
        if (approved != null)
        {
            foreach (LibraryDoor item in approved.Where(d => d.A != "@" && d.B != "@"))
            {
                Point2 at = locations[item.Key];
                PlanSpace a = rooms.Single(r => r.Id == bay.Id + "-" + item.A), b = rooms.Single(r => r.Id == bay.Id + "-" + item.B);
                Axis2 host = Contact(a.Boundary, Geo.Sides(b.Boundary)).FirstOrDefault(e => e.Contains(at, item.Width / 2));
                if (host.A == null) throw new PlanProblem("library.door", "Check approved opening widths and edges.", bay.Id);
                cuts.Add(new("door-" + bay.Id + item.Key, item.Kind, a.Id, b.Id, host, item.Width, at));
            }
        }
        if (saved != null || approved != null)
        {
            bool changed;
            do
            {
                changed = false;
                foreach (OpeningPlan cut in cuts.Where(c => c.Kind != "window" && c.From != hall.Id))
                {
                    if (reached.Contains(cut.From)) changed |= reached.Add(cut.To);
                    if (reached.Contains(cut.To)) changed |= reached.Add(cut.From);
                }
            } while (changed);
            if (reached.Count != rooms.Count)
                throw new PlanProblem(saved != null ? "floor.links" : "library.access", "The apartment interior is disconnected.", bay.Id);
        }
        while (reached.Count < rooms.Count)
        {
            static int Source(PlanSpace a, PlanSpace b)
            {
                if (b.Kind == "kitchen" && a.Kind is "living" or "living_sleeping") return -1;
                if (b.Kind is "bathroom" or "guest_wc" && a.Kind == "kitchen") return 3;
                return a.Kind == "hall" ? 0 : 1;
            }
            (PlanSpace a, PlanSpace b, Axis2 span) = Links(common.Where(r => reached.Contains(r.Id)), rooms.Where(r => !reached.Contains(r.Id)))
                .OrderBy(l => Private(l.To)).ThenBy(l => Rank(l.To)).ThenBy(l => Source(l.From, l.To))
                .ThenByDescending(l => l.Edge.Length).FirstOrDefault();
            if (a == null) throw new PlanProblem("floor.connection", "One or more rooms lack a private, door-width connection.", bay.Id);
            bool passage = !Private(b) && (b.Kind is "living" or "living_sleeping" or "foyer" or "hall" or "kitchen");
            bool open = a.Kind == "kitchen" && b.Kind.StartsWith("living") || b.Kind == "kitchen" && a.Kind.StartsWith("living");
            double width = passage ? Math.Min(span.Length - .30, open ? 3.4 : 1.35) : door;
            cuts.Add(new("door-" + b.Id, passage ? "passage" : "door", a.Id, b.Id, span, width));
            reached.Add(b.Id);
        }
        return new HomePlan(bay, rooms, cuts);
    }
}
