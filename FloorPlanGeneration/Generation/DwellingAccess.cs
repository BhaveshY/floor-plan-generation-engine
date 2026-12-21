using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Generation
{
    internal sealed partial class ConnectedDwellingPlanner
    {
        private static bool Circulation(RoomLayout room) => room.RoomType == "foyer" || room.RoomType == "hall";
        private static bool IsLiving(RoomLayout room) => room.RoomType == "living" || room.RoomType == "living_sleeping";
        internal static bool IsHabitable(RoomLayout room) => IsLiving(room) || room.RoomType == "bedroom" || room.RoomType == "study";

        private static PlanEdge EntryEdge(Bounds2 bounds, string side)
        {
            bool vertical = side == "west" || side == "east";
            return vertical
                ? new PlanEdge(true, side == "west" ? bounds.MinX : bounds.MaxX, bounds.MinY, bounds.MaxY)
                : new PlanEdge(false, side == "south" ? bounds.MinY : bounds.MaxY, bounds.MinX, bounds.MaxX);
        }

        private static bool OnSide(Bounds2 room, Bounds2 plate, string side) => EntryEdge(room, side).OnSide(plate, side);

        private static bool HasExposure(RoomLayout room, CleanedInput input, List<RoomLayout> rooms, string required = null)
        {
            Bounds2 plate = input.Floorplate.Bounds();
            foreach (string side in Sides)
            {
                if (Restricted(required) && required != side) continue;
                PlanEdge edge = EntryEdge(room.Bounds, side);
                if (!edge.OnSide(plate, side))
                {
                    RoomLayout balcony = rooms.FirstOrDefault(b => b.RoomType == "balcony" &&
                        EntryEdge(b.Bounds, side).OnSide(plate, side) &&
                        PlanEdge.Between(b.Bounds, room.Bounds) is PlanEdge contact && edge.Shared(contact)?.Length >= 1.0);
                    if (balcony == null) continue;
                    edge = EntryEdge(balcony.Bounds, side);
                }
                if (edge.Length >= 1 && input.DaylightEdges.Any(run => edge.Shared(run)?.Length >= 1)) return true;
            }
            return false;
        }

        private List<DoorOpening> Connect(List<RoomLayout> rooms, string side)
        {
            RoomLayout foyer = rooms[0];
            RoomLayout hall = rooms.FirstOrDefault(r => r.RoomType == "hall") ?? foyer;
            PlanEdge entry = EntryEdge(foyer.Bounds, side);
            Point2 anchor = _input.Source.Access.EntryPoints.FirstOrDefault() ?? entry.At(entry.Mid);
            if (!entry.Covers(anchor, _rules.DoorWidth + 0.2, 0.000001)) return null;
            List<DoorOpening> doors = new List<DoorOpening>
            {
                new DoorOpening
                {
                    Id = "door-entry", Width = _rules.DoorWidth, Location = anchor.Clone(),
                    ConnectsSpaces = new List<string> { "outside", foyer.Id }
                }
            };
            // Give the largest eligible adjacent bedroom private access.
            // Every other bathroom remains reachable from the shared hall.
            RoomLayout ensuite = null, bedroom = null;
            if (_program.Ensuite)
            {
                foreach (RoomLayout bed in rooms.Where(r => r.RoomType == "bedroom").OrderByDescending(r => r.Area))
                {
                    ensuite = rooms.FirstOrDefault(bath => bath.RoomType == "bathroom" &&
                        PlanEdge.Between(bath.Bounds, bed.Bounds)?.Length >= _rules.DoorWidth + 0.24);
                    if (ensuite == null) continue;
                    bedroom = bed;
                    break;
                }
                if (ensuite == null) return null;
            }
            foreach (RoomLayout room in rooms.Skip(1))
            {
                bool kitchen = room.RoomType == "kitchen";
                bool balcony = room.RoomType == "balcony";
                bool open = room == hall || kitchen && _program.OpenKitchen;
                RoomLayout from = room == ensuite ? bedroom : room == hall ? foyer : hall;
                PlanEdge? span = PlanEdge.Between(room.Bounds, from.Bounds);
                if (kitchen || balcony || room.RoomType == "dining")
                {
                    RoomLayout living = rooms.Where(r => IsLiving(r) || (balcony && r.RoomType == "bedroom"))
                        .OrderByDescending(r => PlanEdge.Between(r.Bounds, room.Bounds)?.Length ?? 0)
                        .FirstOrDefault();
                    PlanEdge? common = living == null ? null : PlanEdge.Between(room.Bounds, living.Bounds);
                    if (open || balcony || common?.Length >= _rules.DoorWidth + 0.25)
                    {
                        from = living;
                        span = common;
                    }
                }
                if (!span.HasValue || span.Value.Length < _rules.DoorWidth + 0.24) return null;
                PlanEdge edge = span.Value;
                double width = open ? Math.Min(edge.Length - 0.28, 4.2) : _rules.DoorWidth;
                if (open && width < Math.Max(_rules.DoorWidth, kitchen ? 1.6 : 1.2)) return null;
                doors.Add(new DoorOpening
                {
                    Id = "door-" + room.Id, Kind = open ? "passage" : null,
                    Width = Math.Round(width, 6), Location = edge.At(edge.Mid),
                    ConnectsSpaces = new List<string> { from.Id, room.Id }
                });
            }
            return doors;
        }

        // Recompute the criteria from coordinates after edits. Coverage and
        // gross area alone are identical for every apartment subdivision.
        public static double Quality(List<RoomLayout> rooms, CleanedInput input)
        {
            if (rooms.Count == 0 || rooms.Any(r => r.Bounds == null || r.Bounds.Area <= 0)) return 0;
            double area = rooms.Sum(r => r.Bounds.Area);
            double hall = rooms.Where(Circulation).Sum(r => r.Bounds.Area) / area;
            double proportion = 0;
            double fit = 0;
            int count = 0;
            foreach (RoomLayout room in rooms.Where(r => !Circulation(r)))
            {
                Bounds2 b = room.Bounds;
                double aspect = Math.Max(b.Width, b.Height) / Math.Min(b.Width, b.Height);
                proportion += Math.Min(1, Math.Max(0, (aspect - 1.25) / 1.6));
                double ratio = b.Area / Target(room.RoomType);
                fit += Math.Min(1, Math.Abs(1 - ratio) * (ratio < 1 ? 1.5 : 0.65));
                if (input.Source.Rules.ApplyFurnitureMinimums && Furniture.TryGetValue(room.RoomType, out RoomTypeRule guide))
                {
                    double width = Math.Min(b.Width, b.Height), depth = Math.Max(b.Width, b.Height);
                    fit += Math.Max(0, 1 - width / guide.MinWidth) + Math.Max(0, 1 - depth / guide.MinDepth);
                }
                count++;
            }
            bool adjacent = rooms.Any(k => k.RoomType == "kitchen" &&
                rooms.Any(l => IsLiving(l) && PlanEdge.Between(k.Bounds, l.Bounds)?.Length > 1.5));
            bool wetPair = rooms.Any(b => b.RoomType == "bathroom" &&
                rooms.Any(r => (r.RoomType == "bathroom" || r.RoomType == "kitchen") && PlanEdge.Between(b.Bounds, r.Bounds)?.Length > 1));
            double circulation = input.Source.Program.Dwelling.CompactHall ? 1.65 : 0.8;
            double penalty = circulation * hall + (0.32 * proportion + 0.28 * fit) / Math.Max(1, count) +
                (adjacent ? 0 : 0.09) + (input.Source.Rules.WetRoomAdjacencyPreferred && !wetPair ? 0.05 : 0);
            return Math.Max(0, 1 - penalty);
        }

        // A loggia is carved out of the envelope. Split the façade at the
        // balcony's ends so the whole storey does not become an opaque wall.
        private static IEnumerable<(PlanEdge, string)> WallRuns(List<RoomLayout> rooms, Bounds2 plate)
        {
            List<PlanEdge> full = new List<PlanEdge>(), guards = new List<PlanEdge>();
            foreach (RoomLayout room in rooms)
            {
                foreach (PlanEdge edge in PlanEdge.Ring(room.Polygon))
                {
                    bool low = room.RoomType == "balcony" && Sides.Any(side => edge.OnSide(plate, side));
                    (low ? guards : full).Add(edge);
                }
            }
            foreach (PlanEdge edge in PlanEdge.Union(full))
                yield return (edge, Sides.Any(side => edge.OnSide(plate, side)) ? "unit_demising" : "room_partition");
            foreach (PlanEdge edge in PlanEdge.Union(guards)) yield return (edge, "balcony_guard");
        }

        private static bool MatchesWalls(LayoutVariant variant, Bounds2 plate)
        {
            List<(PlanEdge Edge, string Kind)> expected = WallRuns(variant.Rooms, plate).ToList();
            if (variant.Walls.Count != expected.Count) return false;
            foreach (WallLayout wall in variant.Walls)
            {
                if (wall.Centerline?.Start == null || wall.Centerline.End == null || wall.Thickness <= 0) return false;
                PlanEdge edge = new PlanEdge(wall.Centerline.Start, wall.Centerline.End);
                if (edge.Offset(wall.Centerline.End) > 0.00001) return false;
                int index = expected.FindIndex(item => item.Kind == wall.LayerType && item.Edge.Vertical == edge.Vertical &&
                    Math.Abs(item.Edge.Axis - edge.Axis) < 0.00001 && Math.Abs(item.Edge.Lo - edge.Lo) < 0.00001 &&
                    Math.Abs(item.Edge.Hi - edge.Hi) < 0.00001);
                if (index < 0) return false;
                expected.RemoveAt(index);
            }
            return true;
        }

        private static bool IsSuitePair(RoomLayout a, RoomLayout b) =>
            a.RoomType == "bedroom" && b.RoomType == "bathroom" || a.RoomType == "bathroom" && b.RoomType == "bedroom";

        private static bool LegalConnection(RoomLayout a, RoomLayout b, DwellingProgram program)
        {
            if (program.Ensuite && IsSuitePair(a, b)) return true;
            if (a.RoomType == "balcony" || b.RoomType == "balcony")
            {
                RoomLayout owner = a.RoomType == "balcony" ? b : a;
                return IsLiving(owner) || owner.RoomType == "bedroom";
            }
            if (a.RoomType == "kitchen" || b.RoomType == "kitchen")
            {
                RoomLayout link = a.RoomType == "kitchen" ? b : a;
                return IsLiving(link) || !program.OpenKitchen && Circulation(link);
            }
            if (a.RoomType == "dining" && IsLiving(b) || b.RoomType == "dining" && IsLiving(a)) return true;
            return Circulation(a) || Circulation(b);
        }

        private string FitMessage(RoomLayout room, List<RoomLayout> rooms)
        {
            List<RoomLayout> siblings = rooms.Where(r => r.RoomType == room.RoomType).ToList();
            string title = char.ToUpperInvariant(room.RoomType[0]) + room.RoomType.Substring(1).Replace('_', ' ');
            if (siblings.Count > 1) title += " " + (siblings.IndexOf(room) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            double actual = Math.Min(room.Bounds.Width, room.Bounds.Height);
            double min = Circulation(room) ? Math.Max(1.2, _rules.MinCorridorWidth) : room.RoomType == "balcony" ? 1.2 : MinSpan(room.RoomType);
            if (_limits.TryGetValue(room.RoomType, out RoomTypeRule rule)) min = Math.Max(min, rule.MinWidth);
            if (actual < min - 0.00001)
                return FormattableString.Invariant($"{title} is {actual:0.##} m wide. The plan requires at least {min:0.##} m.");
            if (!Circulation(room) && room.RoomType != "balcony" && room.Bounds.Area < MinimumArea(room.RoomType) - 0.00001)
                return FormattableString.Invariant($"{title} has {room.Bounds.Area:0.##} m². It needs at least {MinimumArea(room.RoomType):0.##} m².");
            return title + " is outside the configured size or proportion limits. Adjust a shared wall or undo the change.";
        }

        public IEnumerable<Diagnostic> Check(LayoutVariant variant)
        {
            foreach (Diagnostic error in Feasibility()) yield return error;
            List<RoomLayout> rooms = variant.Rooms;
            List<DoorOpening> doors = variant.DoorsOpenings;
            IEnumerable<string> expected = RoomList(_program, _type)
                .Concat(Enumerable.Repeat("balcony", _program.Balcony)).Concat(new[] { "foyer" });
            if (rooms.Any(r => r.RoomType == "hall")) expected = expected.Concat(new[] { "hall" });
            if (variant.Units.Count != 1 || variant.Units[0].Type != _type ||
                !expected.OrderBy(t => t, StringComparer.Ordinal)
                .SequenceEqual(rooms.Select(r => r.RoomType).OrderBy(t => t, StringComparer.Ordinal)) ||
                Math.Abs(rooms.Sum(r => r.Area) - _plate.Area) > 0.01)
            {
                yield return Diagnostic.Error("dwelling_program", "Rooms must fill the apartment and match the requested counts.", "program.dwelling");
            }
            if (rooms.Any(r => r.Bounds == null || r.Bounds.Area <= 0 || r.Polygon == null || string.IsNullOrEmpty(r.RoomType))) yield break;
            if (!MatchesWalls(variant, _plate))
                yield return Diagnostic.Error("dwelling_walls", "Each room edge needs exactly one continuous matching wall. Reset this edit.", "walls");
            if (doors.Count != rooms.Count || doors.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() != doors.Count)
                yield return Diagnostic.Error("dwelling_connections", "Provide a unique entry and one connection for each room.", "doorsOpenings");
            if (Restricted(_program.LivingSide) && !rooms.Any(r => IsLiving(r) && HasExposure(r, _input, rooms, _program.LivingSide)))
            {
                yield return Diagnostic.Error("living_exposure", "The living room lost its requested façade.", "program.dwelling.livingSide");
            }
            foreach (RoomLayout room in rooms)
            {
                if (!Fits(room) || Math.Abs(room.Bounds.Area - room.Area) > 0.01)
                {
                    yield return Diagnostic.Error("dwelling_room_fit", FitMessage(room, rooms), room.Id);
                }
                bool lit = IsHabitable(room) || _limits.TryGetValue(room.RoomType, out RoomTypeRule rule) && rule.RequiresDaylight;
                if (lit && (!room.Daylight || !HasExposure(room, _input, rooms)))
                {
                    yield return Diagnostic.Error("dwelling_daylight", "Habitable rooms need an exterior window or balcony.", room.Id);
                }
                if (Circulation(room) && Math.Min(room.Bounds.Width, room.Bounds.Height) < _rules.MinCorridorWidth - 0.00001)
                {
                    yield return Diagnostic.Error("hall_width", "Hall width is below the requested minimum.", room.Id);
                }
                if (room.RoomType == "kitchen" && _program.OpenKitchen &&
                    !doors.Any(d => d.Kind == "passage" && d.Width >= 1.6 && d.ConnectsSpaces.Contains(room.Id) &&
                        rooms.Any(r => IsLiving(r) && d.ConnectsSpaces.Contains(r.Id))))
                {
                    yield return Diagnostic.Error("open_kitchen", "An open kitchen needs a wide passage to the living room.", room.Id);
                }
            }
            if (rooms.Any(r => r.RoomType == "hall") && !doors.Any(d => d.Kind == "passage" && d.Width >= 1.2 &&
                rooms.Count(r => Circulation(r) && d.ConnectsSpaces.Contains(r.Id)) == 2))
                yield return Diagnostic.Error("hall_link", "Provide a clear passage from the entry to the hall.", "doorsOpenings");
            List<DoorOpening> entries = doors.Where(d => d.ConnectsSpaces.Contains("outside")).ToList();
            Point2 required = _input.Source.Access.EntryPoints.FirstOrDefault();
            RoomLayout foyer = rooms.FirstOrDefault(r => r.RoomType == "foyer");
            if (entries.Count != 1 || entries[0].Location == null || foyer == null || !entries[0].ConnectsSpaces.Contains(foyer.Id) ||
                (required != null && required.DistanceTo(entries[0].Location) > 0.00001) ||
                !Sides.Any(side => (!Restricted(_program.EntrySide) || side == _program.EntrySide) && OnSide(foyer.Bounds, _plate, side) &&
                    EntryEdge(foyer.Bounds, side).Covers(entries[0].Location, entries[0].Width + 0.18, 0.00001)))
            {
                yield return Diagnostic.Error("dwelling_entrance", "One exterior door must enter the hall at the requested position.", "access");
            }
            foreach (DoorOpening door in doors)
            {
                WallLayout host = variant.Walls.FirstOrDefault(w => w.Id == door.HostWall);
                if (host?.Centerline?.Start == null || host.Centerline.End == null || door.Location == null ||
                    !new PlanEdge(host.Centerline.Start, host.Centerline.End).Covers(door.Location, door.Width, 0.00001))
                    yield return Diagnostic.Error("door_on_axis", "Keep each opening on the axis of its host wall.", door.Id);
                bool passage = door.Kind == "passage";
                bool hallLink = rooms.Count(r => Circulation(r) && door.ConnectsSpaces.Contains(r.Id)) == 2;
                bool kitchenLink = _program.OpenKitchen && rooms.Any(r => r.RoomType == "kitchen" && door.ConnectsSpaces.Contains(r.Id));
                if (passage ? !hallLink && !kitchenLink : hallLink || door.Kind != null && door.Kind != "door")
                    yield return Diagnostic.Error("door_kind", "Use an open passage between halls and for the open kitchen only.", door.Id);
                if (door.Location != null && doors.Any(d => d != door && d.HostWall == door.HostWall && d.Location != null &&
                    d.Location.DistanceTo(door.Location) < (door.Width + d.Width) * 0.5 - 0.00001))
                    yield return Diagnostic.Error("door_overlap", "Two openings overlap. Move one along its wall.", door.Id);
            }
            int suites = 0;
            foreach (DoorOpening door in doors.Where(d => !d.ConnectsSpaces.Contains("outside") && d.Location != null))
            {
                List<RoomLayout> pair = rooms.Where(r => door.ConnectsSpaces.Contains(r.Id)).ToList();
                if (pair.Count != 2)
                {
                    yield return Diagnostic.Error("door_pair", "An interior door must join exactly two rooms.", door.Id);
                    continue;
                }
                PlanEdge? span = PlanEdge.Between(pair[0].Bounds, pair[1].Bounds);
                if (!span.HasValue || !span.Value.Covers(door.Location, door.Width + 0.18, 0.00001))
                {
                    yield return Diagnostic.Error("door_clearance", "The full opening and jambs must fit the shared wall.", door.Id);
                }
                if (IsSuitePair(pair[0], pair[1]))
                {
                    suites++;
                    RoomLayout bath = pair.First(r => r.RoomType == "bathroom");
                    if (doors.Count(d => d.ConnectsSpaces.Contains(bath.Id)) != 1)
                        yield return Diagnostic.Error("ensuite_access", "An en suite must have only one bedroom door.", bath.Id);
                }
                if (!LegalConnection(pair[0], pair[1], _program))
                    yield return Diagnostic.Error("private_access", "Private rooms require independent hall access.", door.Id);
            }
            if (suites != (_program.Ensuite ? 1 : 0))
                yield return Diagnostic.Error("ensuite_count", "The private bathroom access does not match the brief.", "program.dwelling.ensuite");
        }
    }
}
