using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FloorPlanGeneration.Geometry;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Generation
{
    internal sealed partial class ConnectedDwellingPlanner
    {
        // Small studios can put the entrance, bath and kitchen in a short
        // service strip and give the entire remaining frontage to the living room.
        private void SearchStudio(string side, double width, double depth, double hall)
        {
            if (_program.Balcony > 0 || width < 5 || depth < 4.9) return;
            foreach (double band in new[] { 1.95, 2.1, 2.4, 2.7, 3.0 })
            {
                if (depth - band < 3 || band < hall) continue;
                foreach (double entry in new[] { Math.Max(hall, 1.6), Math.Max(hall, 2.0) }.Distinct())
                {
                    double bath = Math.Max(1.8, MinimumArea("bathroom") / band);
                    if (width - entry - bath < MinSpan("kitchen")) continue;
                    foreach (bool low in new[] { true, false })
                    {
                        double a = low ? 0 : depth - band;
                        double b = a + band;
                        List<RoomLayout> rooms = new List<RoomLayout>();
                        AddRoom(rooms, side, "foyer", 0, a, entry, b);
                        AddRoom(rooms, side, "bathroom", entry, a, entry + bath, b);
                        AddRoom(rooms, side, "kitchen", entry + bath, a, width, b);
                        AddRoom(rooms, side, "living_sleeping", 0, low ? b : 0, width, low ? depth : a);
                        Consider(rooms, side, low ? "studio-low" : "studio-high", entry > 1.8 ? 1 : 0);
                    }
                }
            }
        }

        // When the entrance is on the long side, trying to squeeze the entire
        // program into two short rows can fail. A transverse hall and a small
        // vestibule allow both rows to run parallel to that longer façade.
        private void SearchAcross(string side, double width, double depth, double? anchor, string[] rooms)
        {
            double hall = Math.Max(1.3, Math.Max(_rules.MinCorridorWidth, _rules.DoorWidth + 0.34));
            double entrance = Math.Max(1.65, hall);
            if (width < hall + 4 || rooms.Sum(MinSpan) + entrance > 2 * depth) return;
            foreach (string[][] order in Orders(rooms))
            {
                string[] front = order[0], back = order[1];
                if (front.Sum(MinSpan) + entrance > depth || back.Sum(MinSpan) > depth) continue;
                foreach (double ratio in new[] { 0.5, 0.43, 0.57, 0.37, 0.63 })
                {
                    double near = Grid.SnapWithin((width - hall) * ratio, 2, width - hall - 2, 0, _rules.GridModule);
                    double far = near + hall;
                    double[] rearCuts = Divide(back, depth, width - far);
                    double[] frontCuts = Divide(front, depth - entrance, near);
                    if (rearCuts == null || frontCuts == null) continue;
                    for (int slot = 0; slot <= front.Length; slot++)
                    {
                        double start = anchor.HasValue ? anchor.Value - entrance / 2 : frontCuts[slot];
                        if (start < -0.00001 || start + entrance > depth + 0.00001) continue;
                        if (slot == 0 && start > 0.00001 || slot == front.Length && start + entrance < depth - 0.00001) continue;
                        double[] cuts = (double[])frontCuts.Clone();
                        cuts[slot] = start;
                        if (slot > 0 && cuts[slot - 1] >= start || slot < front.Length && cuts[slot + 1] <= start) continue;

                        List<RoomLayout> layout = new List<RoomLayout>();
                        AddRoom(layout, side, "foyer", 0, start, near, start + entrance);
                        AddRoom(layout, side, "hall", near, 0, far, depth);
                        for (int i = 0; i < front.Length; i++)
                        {
                            double shift = i >= slot ? entrance : 0;
                            AddRoom(layout, side, front[i], 0, cuts[i] + shift, near, cuts[i + 1] + shift);
                        }
                        for (int i = 0; i < back.Length; i++)
                            AddRoom(layout, side, back[i], far, rearCuts[i], width, rearCuts[i + 1]);
                        string family = "cross-" + slot.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(",", front) + "/" + string.Join(",", back);
                        Consider(layout, side, family, 0);
                    }
                }
            }
        }
    }
}
