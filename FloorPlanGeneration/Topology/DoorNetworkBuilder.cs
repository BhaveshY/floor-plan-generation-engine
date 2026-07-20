using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Topology
{
    internal static class DoorNetworkBuilder
    {
        public static void AddDoorEdges(TopologyGraph graph, IEnumerable<DoorOpening> doors)
        {
            HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DoorOpening door in doors.Where(IsBinaryDoor))
            {
                string key = DoorKey(door);
                if (added.Add(key))
                {
                    graph.AddEdge(door.ConnectsSpaces[0], door.ConnectsSpaces[1], "has_door", door.Id);
                }
            }
        }

        public static bool Matches(TopologyGraph graph, IReadOnlyCollection<DoorOpening> doors)
        {
            if (graph == null || graph.Edges == null || doors == null)
            {
                return false;
            }

            List<AdjacencyEdge> edges = graph.Edges
                .Where(edge => string.Equals(edge.Kind, "has_door", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (edges.Count != doors.Count)
            {
                return false;
            }

            Dictionary<string, List<AdjacencyEdge>> byDoorId = edges
                .GroupBy(edge => edge.Reason ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
            return doors.All(door => IsBinaryDoor(door) &&
                byDoorId.TryGetValue(door.Id, out List<AdjacencyEdge> matches) &&
                matches.Count == 1 && SamePair(
                    matches[0].From,
                    matches[0].To,
                    door.ConnectsSpaces[0],
                    door.ConnectsSpaces[1]));
        }

        private static bool IsBinaryDoor(DoorOpening door)
        {
            return door != null && !string.IsNullOrWhiteSpace(door.Id) &&
                door.ConnectsSpaces != null && door.ConnectsSpaces.Count == 2 &&
                door.ConnectsSpaces.All(space => !string.IsNullOrWhiteSpace(space));
        }

        private static string DoorKey(DoorOpening door)
        {
            string[] spaces = door.ConnectsSpaces.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
            return door.Id + "\n" + spaces[0] + "\n" + spaces[1];
        }

        private static bool SamePair(string first, string second, string otherFirst, string otherSecond)
        {
            return (string.Equals(first, otherFirst, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(second, otherSecond, StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(first, otherSecond, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(second, otherFirst, StringComparison.OrdinalIgnoreCase));
        }
    }
}
