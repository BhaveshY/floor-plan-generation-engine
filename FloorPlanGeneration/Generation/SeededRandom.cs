using System;

namespace FloorPlanGeneration.Generation
{
    internal sealed class SeededRandom
    {
        private uint _state;

        public SeededRandom(int seed)
        {
            _state = seed == 0 ? 2463534242u : unchecked((uint)seed);
        }

        public double NextDouble()
        {
            _state = unchecked((_state * 1664525u) + 1013904223u);
            return _state / (double)uint.MaxValue;
        }

        public int Next(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive)
            {
                return minInclusive;
            }

            int range = maxExclusive - minInclusive;
            int offset = (int)Math.Floor(NextDouble() * range);
            // NextDouble lands exactly on 1.0 when the LCG state hits
            // uint.MaxValue; unclamped, that draw would return the exclusive
            // bound itself and crash any caller using the result as an index.
            return offset >= range ? maxExclusive - 1 : minInclusive + offset;
        }

        public double Range(double min, double max)
        {
            return min + ((max - min) * NextDouble());
        }
    }
}
