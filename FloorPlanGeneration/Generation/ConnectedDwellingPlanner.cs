using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Generation
{
    /// <summary>
    /// Search over a family of rectangular subdivisions. The entrance is on
    /// the left in local coordinates. Two rows share a hall that can stop at
    /// either end room. Access and the actual kitchen connection determine
    /// which subdivisions survive. Only the finalists need walls and graphs.
    /// </summary>
    internal sealed partial class ConnectedDwellingPlanner
    {
        private const string UnitId = "unit-dwelling-01";
        private static readonly string[] Sides = { "west", "east", "south", "north" };
        private static readonly Dictionary<string, RoomTypeRule> Furniture =
            FurnitureDefaults.StandardTable().ToDictionary(rule => rule.Type, StringComparer.OrdinalIgnoreCase);
        private readonly CleanedInput _input;
        private readonly DwellingProgram _program;
        private readonly string _type;
        private readonly Bounds2 _plate;
        private readonly RuleSet _rules;
        private readonly SeededRandom _random;
        private readonly Dictionary<string, RoomTypeRule> _limits;
        private readonly Dictionary<string, Option> _best = new Dictionary<string, Option>(StringComparer.Ordinal);

        public ConnectedDwellingPlanner(CleanedInput input, UnitMixPlanner mix)
        {
            _input = input;
            _program = input.Source.Program.Dwelling;
            _type = UnitType(_program, mix);
            _plate = input.Floorplate.Bounds();
            _rules = input.Source.Rules;
            _random = new SeededRandom(input.Source.Project.Seed);
            _limits = new Dictionary<string, RoomTypeRule>(StringComparer.OrdinalIgnoreCase);
            foreach (RoomTypeRule rule in input.Source.Program.RoomTypes) _limits[rule.Type] = rule;
        }

        public static bool Enabled(DwellingProgram program)
        {
            return program != null && (program.ConnectedPlan || program.OpenKitchen || program.CompactHall ||
                program.Ensuite || program.GuestWc || Restricted(program.EntrySide) || Restricted(program.LivingSide));
        }

        private static bool Restricted(string side) => !string.IsNullOrEmpty(side) && side != "auto";

        private static string UnitType(DwellingProgram program, UnitMixPlanner mix)
        {
            string[] names = { "studio", "one_bed", "two_bed", "three_bed", "four_bed" };
            return program.Bedrooms < 0 ? DwellingTemplateGenerator.DwellingType(mix) : names[program.Bedrooms];
        }

        public IEnumerable<Diagnostic> Feasibility()
        {
            if (_input.Holes.Count > 0 || _input.FixedElements.Any(e => e.BlocksGeneration) ||
                !_input.Floorplate.IsOrthogonal(_input.Tolerance) ||
                Math.Abs(_input.Floorplate.Area() - _plate.Area) > 0.000001)
            {
                yield return Diagnostic.Error("dwelling.rectangle_required",
                    "Connected plans require a rectangular apartment without holes or blocking cores. Use a building layout for a complex plate.",
                    "floorplate");
            }
            Point2 entry = _input.Source.Access.EntryPoints.FirstOrDefault();
            if (entry != null && !Sides.Any(side => (!Restricted(_program.EntrySide) || _program.EntrySide == side) &&
                EntryEdge(_plate, side).Covers(entry, _rules.DoorWidth + 0.2, 0.000001)))
            {
                yield return Diagnostic.Error("dwelling.entry_position",
                    "Place the entrance on the selected outside wall and leave space on both sides for the door jambs.", "access.entryPoints");
            }
            FacadeInput facade = _input.Source.Facade;
            foreach (FacadeSegmentInput segment in facade.Segments)
            {
                PlanEdge edge = new PlanEdge(segment.Start, segment.End);
                if (edge.Length < 0.000001 || edge.Offset(segment.End) > 0.000001 ||
                    !Sides.Any(side => EntryEdge(_plate, side).Covers(edge.At(edge.Mid), edge.Length, 0.000001) && edge.OnSide(_plate, side)))
                    yield return Diagnostic.Error("dwelling.facade_segment", "Align each daylight segment with an outside wall.", segment.Id);
            }
            foreach (string key in facade.DaylightCapableEdges.Concat(facade.NonDaylightEdges))
            {
                if (string.IsNullOrWhiteSpace(key) || !Sides.Contains(key) && !facade.Segments.Any(s => s.Id == key))
                    yield return Diagnostic.Error("dwelling.facade_ref", "Use a façade segment ID or north, east, south or west.", "facade");
            }
            if (Restricted(_program.LivingSide))
            {
                PlanEdge edge = EntryEdge(_plate, _program.LivingSide);
                if (!_input.DaylightEdges.Any(run => edge.Shared(run)?.Length >= 1))
                {
                    yield return Diagnostic.Error("dwelling.living_facade",
                        "The selected living room side has no daylight segment at least 1 m long. Change its orientation or the façade.", "facade.segments");
                }
            }
            if (_input.Source.Access.EntryPoints.Count > 1)
            {
                yield return Diagnostic.Error("dwelling.single_entry",
                    "Specify at most one exterior entry point, or leave it empty to search for an entrance.", "access.entryPoints");
            }
            if (!string.Equals(_input.Source.Project.Units, "m", StringComparison.OrdinalIgnoreCase))
            {
                yield return Diagnostic.Error("dwelling.units", "Supply the apartment dimensions in metres (m).", "project.units");
            }
            string[] rooms = RoomList(_program, _type).ToArray();
            if (_program.Ensuite && !rooms.Contains("bedroom"))
            {
                yield return Diagnostic.Error("dwelling.ensuite_bedroom",
                    "An en suite needs a separate bedroom. Add a bedroom or turn off the en suite.", "program.dwelling.ensuite");
            }
            double lowerBound = rooms.Sum(MinimumArea) + _program.Balcony * 1.4 * 1.2;
            if (lowerBound > _plate.Area + 0.001)
            {
                string message = string.Format(CultureInfo.InvariantCulture,
                    "The rooms need at least {0:0.#} m² before the hall. The plate has {1:0.#} m². Enlarge it or remove a room.",
                    lowerBound, _plate.Area);
                yield return Diagnostic.Error("dwelling.area_shortfall", message, "floorplate");
            }
        }

        private sealed class Option
        {
            public List<RoomLayout> Rooms;
            public List<DoorOpening> Doors;
            public double Score;
            public string Family;
        }

        public List<LayoutVariant> Generate(int requested, List<Diagnostic> diagnostics)
        {
            string[] rooms = RoomList(_program, _type).ToArray();
            SearchOrientations(rooms, false);
            if (_best.Count < requested) SearchOrientations(rooms, true);

            // Prefer different room arrangements before varying dimensions.
            // Ordering is stable even when several mirrored alternatives tie.
            List<Option> ordered = _best.Values.OrderByDescending(option => option.Score).ToList();
            HashSet<string> families = new HashSet<string>(StringComparer.Ordinal);
            List<Option> selected = ordered.Where(option => families.Add(option.Family)).Take(requested).ToList();
            if (selected.Count < requested)
            {
                selected.AddRange(ordered.Except(selected).Take(requested - selected.Count));
            }
            if (selected.Count == 0)
            {
                diagnostics.Add(Diagnostic.Error("dwelling.no_connected_plan",
                    "No layout fits all rooms with private access. Try a wider plate, set an orientation to Auto or remove an extra room.",
                    "program.dwelling"));
            }
            else if (selected.Count < requested)
            {
                diagnostics.Add(Diagnostic.Warning("dwelling.limited_alternatives",
                    "Fewer distinct layouts fit than requested. No rooms were omitted.", "program.dwelling"));
            }
            return selected.Select(Materialize).ToList();
        }

        private void SearchOrientations(string[] rooms, bool transverse)
        {
            foreach (string side in Sides)
            {
                if (Restricted(_program.EntrySide) && _program.EntrySide != side) continue;
                bool turn = side == "north" || side == "south";
                double width = turn ? _plate.Height : _plate.Width;
                double depth = turn ? _plate.Width : _plate.Height;
                Point2 entry = _input.Source.Access.EntryPoints.FirstOrDefault();
                if (entry != null && !EntryEdge(_plate, side).Covers(entry, _rules.DoorWidth + 0.2, 0.000001)) continue;
                double? offset = entry == null ? (double?)null : EntryEdge(_plate, side).Along(entry) -
                    (turn ? _plate.MinX : _plate.MinY);
                if (transverse) SearchAcross(side, width, depth, offset, rooms);
                else Search(side, width, depth, offset, rooms);
            }
        }

        private static IEnumerable<string> RoomList(DwellingProgram program, string type)
        {
            int bedrooms = program.Bedrooms < 0 ? DwellingTemplateGenerator.BedroomsFor(type) : program.Bedrooms;
            return Enumerable.Repeat("guest_wc", program.GuestWc ? 1 : 0)
                .Concat(Enumerable.Repeat("bathroom", Math.Max(1, program.Bathrooms)))
                .Concat(Enumerable.Repeat("utility", program.Utility))
                .Concat(Enumerable.Repeat("store", program.Store))
                .Concat(Enumerable.Repeat("pooja", program.Pooja))
                .Concat(Enumerable.Repeat("bedroom", bedrooms))
                .Concat(Enumerable.Repeat("study", program.Study))
                .Concat(Enumerable.Repeat("dining", program.Dining))
                .Concat(Enumerable.Repeat("kitchen", Math.Max(1, program.Kitchens)))
                .Concat(Enumerable.Repeat(bedrooms == 0 ? "living_sleeping" : "living", Math.Max(1, program.Livings)));
        }

        private void Search(string side, double width, double depth, double? offset, string[] rooms)
        {
            double hall = Math.Max(Math.Max(1.3, _rules.DoorWidth + 0.34), _rules.MinCorridorWidth);
            if (_limits.TryGetValue("foyer", out RoomTypeRule foyer)) hall = Math.Max(hall, foyer.MinWidth);
            if (rooms.Length == 3 && rooms.Contains("living_sleeping")) SearchStudio(side, width, depth, hall);
            if (rooms.Sum(MinSpan) > 2 * width + 0.000001 || depth < hall + 2.7) return;
            List<double> splits = new List<double>();
            if (offset.HasValue)
            {
                splits.Add(offset.Value - hall / 2);
            }
            else
            {
                foreach (double ratio in new[] { 0.5, 0.44, 0.56, 0.39, 0.61 })
                {
                    double split = (depth - hall) * ratio;
                    splits.Add(Grid.SnapWithin(split, 2, depth - hall - 2, 0, _rules.GridModule));
                    if (ratio == 0.5) splits.Add(split);
                }
            }

            foreach (string[][] order in Orders(rooms))
            {
                string[] first = order[0];
                string[] second = order[1];
                if (first.Sum(MinSpan) > width + 0.000001 || second.Sum(MinSpan) > width + 0.000001) continue;
                foreach (double low in splits.Distinct())
                {
                    double high = low + hall;
                    if (low <= 0 || high >= depth) continue;
                    double[] a = Divide(first, width, low);
                    double[] b = Divide(second, width, depth - high);
                    if (a == null || b == null) continue;
                    for (int cap = 0; cap < 3; cap++)
                    {
                        double run = cap == 0 ? a[first.Length - 1] : cap == 1 ? b[second.Length - 1] : width;
                        if (run < 1.25) continue;
                        List<RoomLayout> layout = new List<RoomLayout>();
                        AddRoom(layout, side, "foyer", 0, low, run, high);
                        for (int i = 0; i < first.Length; i++)
                        {
                            AddRoom(layout, side, first[i], a[i], 0, a[i + 1], cap == 0 && i == first.Length - 1 ? high : low);
                        }
                        for (int i = 0; i < second.Length; i++)
                        {
                            AddRoom(layout, side, second[i], b[i], cap == 1 && i == second.Length - 1 ? low : high, b[i + 1], depth);
                        }
                        Consider(layout, side, string.Join(",", first) + "/" + string.Join(",", second), cap);
                    }
                }
            }
        }

        // Enumerate small programs exactly. For larger programs, sample a
        // bounded set of assignments so the cost cannot grow exponentially.
        private IEnumerable<string[][]> Orders(string[] rooms)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            int combinations = 1 << Math.Min(rooms.Length, 8);
            for (int i = 0; i < combinations; i++)
            {
                int mask = rooms.Length > 8 ? _random.Next(1, 1 << rooms.Length) : i;
                List<string> a = new List<string>();
                List<string> b = new List<string>();
                for (int k = 0; k < rooms.Length; k++) ((mask & (1 << k)) != 0 ? a : b).Add(rooms[k]);
                if (a.Count == 0 || b.Count == 0) continue;
                for (int p = 0; p < 4; p++)
                {
                    string[] first = p == 0 || p == 2 ? a.ToArray() : a.AsEnumerable().Reverse().ToArray();
                    string[] second = p == 0 || p == 1 ? b.ToArray() : b.AsEnumerable().Reverse().ToArray();
                    string key = string.Join(",", first) + "/" + string.Join(",", second);
                    if (seen.Add(key)) yield return new[] { first, second };
                }
            }
        }

        private double MinSpan(string type)
        {
            double min = type == "bedroom" ? 2.7 : type.StartsWith("living", StringComparison.Ordinal) ? 3.0 :
                type == "bathroom" ? 1.6 : type == "kitchen" ? 1.9 : type == "study" ? 2.4 : 1.35;
            if (type == "bedroom" || type.StartsWith("living", StringComparison.Ordinal)) min = Math.Max(min, _rules.MinRoomWidth);
            if (_limits.TryGetValue(type, out RoomTypeRule rule)) min = Math.Max(min, rule.MinWidth);
            return Math.Max(_rules.DoorWidth + 0.25, min);
        }

        private double MinimumArea(string type)
        {
            double width = MinSpan(type);
            bool day = type.StartsWith("living", StringComparison.Ordinal) || type == "bedroom" || type == "study";
            double length = day ? Math.Max(width, _rules.MinRoomDepth) : width;
            double minimum = type == "bedroom" ? 9 : type.StartsWith("living", StringComparison.Ordinal) ? 14 : 0;
            if (_limits.TryGetValue(type, out RoomTypeRule rule))
            {
                length = Math.Max(length, rule.MinDepth);
                minimum = Math.Max(minimum, rule.MinArea);
            }
            return Math.Max(minimum, width * length);
        }

        private static double Target(string type)
        {
            switch (type)
            {
                case "living_sleeping": return 24;
                case "living": return 26;
                case "bedroom": return 14;
                case "kitchen": return 11;
                case "study": case "dining": return 10;
                case "bathroom": return 5.5;
                case "guest_wc": return 2.5;
                case "balcony": return 6;
                default: return 4;
            }
        }

        private double[] Divide(string[] row, double width, double depth)
        {
            double[] spans = new double[row.Length];
            double[] weights = new double[row.Length];
            for (int i = 0; i < row.Length; i++)
            {
                string type = row[i];
                double minimum = MinSpan(type);
                double minArea = MinimumArea(type);
                spans[i] = Math.Max(minimum, minArea / depth);
                weights[i] = Math.Max(0.2, Target(type) / depth - spans[i]) + 0.12 * Target(type);
            }
            double spare = width - spans.Sum();
            if (spare < -0.000001) return null;
            double totalWeight = weights.Sum();
            double[] cuts = new double[row.Length + 1];
            double cursor = 0;
            double reserve = width - spare;
            for (int i = 0; i < row.Length - 1; i++)
            {
                cursor += spans[i] + spare * weights[i] / totalWeight;
                reserve -= spans[i];
                double floor = cuts[i] + spans[i];
                double raw = Math.Max(floor, Math.Min(cursor, width - reserve));
                cuts[i + 1] = Math.Round(Grid.SnapWithin(raw, floor, width - reserve, 0, _rules.GridModule), 6);
            }
            cuts[row.Length] = width;
            return cuts;
        }

        private void AddRoom(List<RoomLayout> rooms, string side, string type, double x0, double y0, double x1, double y1)
        {
            if (side == "east" || side == "north")
            {
                double width = side == "east" ? _plate.Width : _plate.Height;
                double old = x0;
                x0 = width - x1;
                x1 = width - old;
            }
            bool turn = side == "south" || side == "north";
            Bounds2 bounds = new Bounds2(_plate.MinX + (turn ? y0 : x0), _plate.MinY + (turn ? x0 : y0),
                _plate.MinX + (turn ? y1 : x1), _plate.MinY + (turn ? x1 : y1));
            rooms.Add(new RoomLayout
            {
                RoomType = type,
                UnitId = UnitId,
                Id = UnitId + "-" + type + "-" + (rooms.Count + 1).ToString("00", CultureInfo.InvariantCulture),
                Bounds = bounds
            });
        }

        private void Consider(List<RoomLayout> rooms, string side, string family, int cap)
        {
            if (Restricted(_program.LivingSide) && !rooms.Any(r => IsLiving(r) && OnSide(r.Bounds, _plate, _program.LivingSide))) return;
            bool longitudinal = side == "south" || side == "north";
            if (_program.Balcony > 0 && !AddBalconies(rooms, longitudinal != rooms.Any(r => r.RoomType == "hall"))) return;
            foreach (RoomLayout room in rooms)
            {
                if (!Fits(room)) return;
                room.Area = Math.Round(room.Bounds.Area, 4);
                room.Dimensions = new SpaceDimensions { Width = Math.Round(room.Bounds.Width, 4), Depth = Math.Round(room.Bounds.Height, 4) };
                bool lit = IsHabitable(room) || _limits.TryGetValue(room.RoomType, out RoomTypeRule rule) && rule.RequiresDaylight;
                room.Daylight = (lit || room.RoomType == "kitchen") && HasExposure(room, _input, rooms);
                if (lit && !room.Daylight) return;
            }
            if (Restricted(_program.LivingSide) && !rooms.Any(r => IsLiving(r) && HasExposure(r, _input, rooms, _program.LivingSide))) return;
            List<DoorOpening> doors = Connect(rooms, side);
            if (doors == null) return;
            string signature = side + ":" + family + ":" + cap.ToString(CultureInfo.InvariantCulture);
            double score = Quality(rooms, _input);
            // Use the project seed only to resolve ties between comparable arrangements.
            score += _random.NextDouble() * 0.0001;
            if (!_best.TryGetValue(signature, out Option previous) || previous.Score < score)
            {
                _best[signature] = new Option { Rooms = rooms, Doors = doors, Family = family, Score = score };
            }
        }

        private bool Fits(RoomLayout room)
        {
            Bounds2 b = room.Bounds;
            double small = Math.Min(b.Width, b.Height);
            double large = Math.Max(b.Width, b.Height);
            bool service = Circulation(room) || room.RoomType == "balcony";
            double minimum = service ? 1.2 : MinSpan(room.RoomType);
            if (Circulation(room)) minimum = Math.Max(minimum, _rules.MinCorridorWidth);
            if (room.RoomType == "guest_wc" && large < 1.8 - 0.00001) return false;
            if (small < minimum - 0.00001 || !service && large / small > (IsHabitable(room) ? 2.15 : 3.15)) return false;
            if (!service && b.Area < MinimumArea(room.RoomType) - 0.00001) return false;
            if (IsHabitable(room) && large < _rules.MinRoomDepth - 0.00001) return false;
            if (!_limits.TryGetValue(room.RoomType, out RoomTypeRule rule)) return true;
            return small >= rule.MinWidth - 0.00001 && large >= rule.MinDepth - 0.00001 &&
                b.Area >= rule.MinArea - 0.00001 && (rule.MaxArea <= 0 || b.Area <= rule.MaxArea + 0.00001) &&
                (rule.MaxAspect <= 0 || large / small <= rule.MaxAspect + 0.00001);
        }

        private bool AddBalconies(List<RoomLayout> rooms, bool vertical)
        {
            int remaining = _program.Balcony;
            foreach (RoomLayout owner in rooms.Where(r => IsLiving(r) || r.RoomType == "bedroom").OrderByDescending(IsLiving).ToList())
            {
                Bounds2 b = owner.Bounds;
                double length = vertical ? b.Width : b.Height;
                if (length < 1.4 + MinSpan(owner.RoomType)) continue;
                bool near = Math.Abs(vertical ? b.MinX - _plate.MinX : b.MinY - _plate.MinY) < 0.000001;
                Bounds2 balcony = new Bounds2(b.MinX, b.MinY, b.MaxX, b.MaxY);
                if (vertical && near) balcony.MaxX = b.MinX = b.MinX + 1.4;
                else if (vertical) balcony.MinX = b.MaxX = b.MaxX - 1.4;
                else if (near) balcony.MaxY = b.MinY = b.MinY + 1.4;
                else balcony.MinY = b.MaxY = b.MaxY - 1.4;
                rooms.Add(new RoomLayout
                {
                    RoomType = "balcony", UnitId = UnitId, Bounds = balcony,
                    Id = UnitId + "-balcony-" + remaining.ToString(CultureInfo.InvariantCulture)
                });
                if (--remaining == 0) return true;
            }
            return false;
        }

        private LayoutVariant Materialize(Option option)
        {
            LayoutVariant variant = new LayoutVariant();
            UnitLayout unit = new UnitLayout
            {
                Id = UnitId, Type = _type, Rooms = option.Rooms, Area = Math.Round(_plate.Area, 4),
                FacadeLength = 2 * (_plate.Width + _plate.Height), Score = Math.Round(Quality(option.Rooms, _input), 4),
                Polygon = GeometryCleaner.ToPolygonInput(Polygon2.Rectangle(UnitId, _plate.MinX, _plate.MinY, _plate.MaxX, _plate.MaxY))
            };
            variant.Units.Add(unit);
            variant.Rooms.AddRange(unit.Rooms);
            foreach (RoomLayout room in unit.Rooms)
            {
                Bounds2 b = room.Bounds;
                room.Polygon = GeometryCleaner.ToPolygonInput(Polygon2.Rectangle(room.Id, b.MinX, b.MinY, b.MaxX, b.MaxY));
            }
            foreach ((PlanEdge edge, string kind) in WallRuns(unit.Rooms, _plate))
            {
                string id = "wall-" + (variant.Walls.Count + 1).ToString("00", CultureInfo.InvariantCulture);
                variant.Walls.Add(new WallLayout
                {
                    Id = id, LayerType = kind, Thickness = kind == "unit_demising" ? 0.2 : 0.1,
                    Centerline = new LineInput { Id = id, Start = edge.At(edge.Lo), End = edge.At(edge.Hi) }
                });
            }
            foreach (DoorOpening door in option.Doors)
            {
                door.HostWall = variant.Walls.First(wall =>
                    new PlanEdge(wall.Centerline.Start, wall.Centerline.End).Covers(door.Location, door.Width, 0.00001)).Id;
                variant.DoorsOpenings.Add(door);
            }
            variant.Labels.AddRange(DwellingTemplateGenerator.CreateLabels(unit));
            return variant;
        }
    }
}
