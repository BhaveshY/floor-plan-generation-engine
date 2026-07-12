using System;
using System.Collections.Generic;
using System.Linq;
using FloorPlanGeneration.Schema;

namespace FloorPlanGeneration.Generation.Staedtebau
{
    internal static class MixPlanning
    {
        public static List<string> Parse(string raw, string wingId, List<Diagnostic> diagnostics)
        {
            List<string> result = new List<string>();
            string[] tokens = (raw ?? string.Empty).Split(new[] { ',', ';', '/', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string token in tokens)
            {
                string normalized = Normalize(token);
                if (normalized.Length == 0)
                {
                    diagnostics.Add(Diagnostic.Issue(
                        "warning",
                        "staedtebau.mix_token_ignored",
                        "Ignored unknown apartment mix token '" + token + "'.",
                        wingId,
                        "mix",
                        null,
                        "1Z, 2Z or 3Z"));
                }
                else
                {
                    result.Add(normalized);
                }
            }

            return result;
        }

        public static List<MixCandidate> SelectRanked(WingPlan wing, IReadOnlyDictionary<string, ModuleBounds> bounds, double grid)
        {
            List<MixCandidate> candidates = new List<MixCandidate>();
            int maximumLength = Math.Min(14, wing.TotalModules);
            for (int length = 1; length <= maximumLength; length++)
            {
                for (int one = 0; one <= length; one++)
                {
                    for (int two = 0; two <= length - one; two++)
                    {
                        int three = length - one - two;
                        if ((one > 0 && bounds["1z"].MaximumClamped) ||
                            (two > 0 && bounds["2z"].MaximumClamped) ||
                            (three > 0 && bounds["3z"].MaximumClamped))
                        {
                            continue;
                        }
                        int minimum = one * bounds["1z"].Minimum + two * bounds["2z"].Minimum + three * bounds["3z"].Minimum;
                        if (minimum > wing.TotalModules)
                        {
                            continue;
                        }

                        int maximum = one * bounds["1z"].Maximum + two * bounds["2z"].Maximum + three * bounds["3z"].Maximum;
                        int target = one * bounds["1z"].Target + two * bounds["2z"].Target + three * bounds["3z"].Target;
                        double score = 3.0 * Math.Max(0, wing.TotalModules - maximum);
                        score += 1.5 * Math.Abs(target - Math.Min(wing.TotalModules, maximum));
                        score += Math.Abs(length - Math.Max(1.0, (wing.MaxX - wing.MinX) / 6.0));
                        score += wing.MaxX - wing.MinX > 14.0 && (one == length || two == length || three == length) ? 2.0 : 0.0;
                        score += 0.4 * Math.Max(0, one - 2);
                        MixCandidate candidate = new MixCandidate { Score = score };
                        AddRepeated(candidate.Sequence, "3z", three);
                        AddRepeated(candidate.Sequence, "2z", two);
                        AddRepeated(candidate.Sequence, "1z", one);
                        candidates.Add(candidate);
                    }
                }
            }

            return candidates.OrderBy(c => c.Score)
                .ThenBy(c => c.Sequence.Count)
                .ThenByDescending(c => c.Sequence.Count(t => t == "3z"))
                .ThenByDescending(c => c.Sequence.Count(t => t == "2z"))
                .ThenBy(c => string.Join(",", c.Sequence), StringComparer.Ordinal)
                .Take(20)
                .ToList();
        }

        public static List<string> Fit(
            List<string> mix,
            WingPlan wing,
            IReadOnlyDictionary<string, ModuleBounds> bounds,
            List<Diagnostic> diagnostics)
        {
            List<string> fitted = new List<string>(mix);
            while (fitted.Count > 0 && fitted.Sum(t => bounds[t].Minimum) > wing.TotalModules)
            {
                string removed = fitted[fitted.Count - 1];
                fitted.RemoveAt(fitted.Count - 1);
                diagnostics.Add(Diagnostic.Issue(
                    "warning",
                    "staedtebau.mix_truncated",
                    "Removed trailing " + removed.ToUpperInvariant() + " because the mix does not fit the wing.",
                    wing.Id,
                    "mix",
                    wing.TotalModules,
                    "sum of minimum modules <= available modules"));
            }

            return fitted;
        }

        public static AllocationResult Allocate(
            IReadOnlyList<string> mix,
            int totalModules,
            IReadOnlyDictionary<string, ModuleBounds> bounds,
            double grid)
        {
            AllocationResult result = new AllocationResult();
            foreach (string type in mix)
            {
                result.Apartments.Add(new ApartmentAllocation { Type = type, Modules = bounds[type].Minimum });
            }

            int remaining = totalModules - result.Apartments.Sum(a => a.Modules);
            while (remaining > 0)
            {
                ApartmentAllocation eligible = result.Apartments
                    .Select((a, index) => new { Apartment = a, Index = index })
                    .Where(x => x.Apartment.Modules < bounds[x.Apartment.Type].Target)
                    .OrderByDescending(x => bounds[x.Apartment.Type].Target - x.Apartment.Modules)
                    .ThenBy(x => x.Index)
                    .Select(x => x.Apartment)
                    .FirstOrDefault();
                if (eligible == null)
                {
                    break;
                }

                eligible.Modules++;
                remaining--;
            }

            while (remaining > 0)
            {
                int chosen = Enumerable.Range(0, result.Apartments.Count)
                    .Where(i => result.Apartments[i].Modules < bounds[result.Apartments[i].Type].Maximum)
                    .OrderByDescending(i => TypePriority(result.Apartments[i].Type) * 100 - result.Apartments[i].Modules)
                    .ThenBy(i => i)
                    .DefaultIfEmpty(-1)
                    .First();
                if (chosen < 0)
                {
                    break;
                }

                result.Apartments[chosen].Modules++;
                remaining--;
            }

            foreach (ApartmentAllocation apartment in result.Apartments)
            {
                apartment.Width = apartment.Modules * grid;
            }

            result.UnusedModules = remaining;
            return result;
        }

        private static string Normalize(string token)
        {
            string value = token.Trim().ToLowerInvariant();
            if (value == "1" || value == "1z") return "1z";
            if (value == "2" || value == "2z") return "2z";
            if (value == "3" || value == "3z") return "3z";
            return string.Empty;
        }

        private static int TypePriority(string type)
        {
            if (type == "3z") return 3;
            if (type == "2z") return 2;
            return 1;
        }

        private static void AddRepeated(List<string> sequence, string type, int count)
        {
            for (int i = 0; i < count; i++) sequence.Add(type);
        }
    }
}
