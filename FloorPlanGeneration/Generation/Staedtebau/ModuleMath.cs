using System;

namespace FloorPlanGeneration.Generation.Staedtebau
{
    internal static class ModuleMath
    {
        public static ModuleBounds BoundsFor(TypeConstraint type, double depth, double grid)
        {
            int minimum = Math.Max(EpsCeil(type.MinFacadeWidth / grid), EpsCeil(type.MinArea / depth / grid));
            int maximum = Math.Max(1, EpsFloor(type.MaxArea / depth / grid));
            bool clamped = maximum < minimum;
            if (clamped)
            {
                maximum = minimum;
            }

            double targetArea = Math.Max(type.MinArea, Math.Min(type.MaxArea, type.TargetArea));
            double targetWidth = Math.Max(type.MinFacadeWidth, targetArea / depth);
            int target = (int)Math.Round(targetWidth / grid, MidpointRounding.AwayFromZero);
            target = Math.Max(minimum, Math.Min(maximum, target));
            return new ModuleBounds
            {
                Type = type.Type,
                Minimum = minimum,
                Target = target,
                Maximum = maximum,
                MaximumClamped = clamped
            };
        }

        public static int EpsFloor(double value)
        {
            return (int)Math.Floor(value + RelativeEpsilon(value));
        }

        public static int EpsCeil(double value)
        {
            return (int)Math.Ceiling(value - RelativeEpsilon(value));
        }

        private static double RelativeEpsilon(double value)
        {
            return Math.Max(1e-9, Math.Abs(value) * 1e-9);
        }
    }
}
