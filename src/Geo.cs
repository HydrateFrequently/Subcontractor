using System;

namespace CityMcp
{
    /// <summary>
    /// Plane geometry for the build tools, so that the agent gives a few numbers and the mod works out the coordinates.
    /// x is east, z is north. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Geo
    {
        public struct V
        {
            public double x, z;
            public V(double x, double z) { this.x = x; this.z = z; }
            public static V operator +(V a, V b) => new V(a.x + b.x, a.z + b.z);
            public static V operator -(V a, V b) => new V(a.x - b.x, a.z - b.z);
            public static V operator *(V a, double k) => new V(a.x * k, a.z * k);
            public double Length => Math.Sqrt(x * x + z * z);
        }

        public static double Dot(V a, V b) => a.x * b.x + a.z * b.z;

        /// <summary>The same direction with length 1. False when it has no length.</summary>
        public static bool Unit(V v, out V unit)
        {
            double l = v.Length;
            unit = l > 1e-6 ? v * (1 / l) : default;
            return l > 1e-6;
        }

        /// <summary>Whole degrees clockwise from north, 0 to 359: 90 is east (x), 0 is north (z). For the window's compass, in the agent's own directions.</summary>
        public static int Heading(double x, double z) => ((int)Math.Round(Math.Atan2(x, z) * 180 / Math.PI) % 360 + 360) % 360;

        private static readonly string[] s_Points = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        /// <summary>The compass point of a direction, such as NE.</summary>
        public static string Point(double x, double z) => s_Points[(Heading(x, z) + 22) / 45 % 8];

        /// <summary>The direction to the left of a direction: for north that is west.</summary>
        public static V Left(V dir) => new V(-dir.z, dir.x);

        /// <summary>A point given from a place on a road: so far on along the road's direction, and so far to its left (negative: right).</summary>
        public static V Relative(V at, V dir, double forward, double left) => at + dir * forward + Left(dir) * left;

        /// <summary>
        /// The direction in which a circular arc arrives at its end, when it leaves its start in a given direction: that direction
        /// mirrored in the line from start to end. False when start and end are the same place.
        /// </summary>
        public static bool ArcEnd(V start, V leave, V end, out V arrive)
        {
            arrive = default;
            if (!Unit(end - start, out var chord) || !Unit(leave, out var t)) return false;
            return Unit(chord * (2 * Dot(t, chord)) - t, out arrive);
        }

        /// <summary>The angle between two directions in degrees, 0 to 180.</summary>
        public static double Angle(V a, V b)
        {
            if (!Unit(a, out var u) || !Unit(b, out var w)) return 0;
            return Math.Acos(Math.Max(-1, Math.Min(1, Dot(u, w)))) * 180 / Math.PI;
        }

        /// <summary>How many things fit in a row from a to b at a spacing, both ends included. The same count as the game's line placement.</summary>
        public static int RowCount(V a, V b, double spacing) => (int)((b - a).Length / Math.Max(1e-6, spacing) + 1.5);

        /// <summary>How far the two inner points of a curve lie from its ends, so that it follows a circle's arc of this angle (radians).</summary>
        public static double ArcHandle(double radius, double angle) => radius * Math.Tan(angle / 4) * 4 / 3;

        /// <summary>
        /// Heights for an even slope. along: how far each point is along the road. given: the heights that stay as they are, null for the
        /// points to work out. The first and last must be given. Each run between two given heights becomes one straight ramp.
        /// </summary>
        public static double[] EvenHeights(double[] along, double?[] given)
        {
            int n = along.Length;
            if (n < 2 || given.Length != n || given[0] == null || given[n - 1] == null) throw new ArgumentException("the first and last height must be given");
            var y = new double[n];
            int from = 0;
            for (int i = 0; i < n; i++)
            {
                if (given[i] == null) continue;
                y[i] = given[i].Value;
                double run = along[i] - along[from];
                for (int k = from + 1; k < i; k++) y[k] = run < 1e-6 ? y[from] : y[from] + (y[i] - y[from]) * (along[k] - along[from]) / run;
                from = i;
            }
            return y;
        }

        /// <summary>The steepest piece of a height profile, in percent. Positive numbers only.</summary>
        public static double Steepest(double[] along, double[] y)
        {
            double worst = 0;
            for (int i = 1; i < along.Length; i++)
            {
                double run = along[i] - along[i - 1];
                if (run > 1e-6) worst = Math.Max(worst, Math.Abs(y[i] - y[i - 1]) / run * 100);
            }
            return worst;
        }
    }
}
