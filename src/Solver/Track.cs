using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    // The interchange solver. Nothing in this folder knows the game, the chat or the agent, so that another mod can compile the same files.
    // Metres and radians. Seen from above, x to the right and z up; a heading of 0 runs along x and grows to the left. Traffic keeps right;
    // for the left the place is mirrored before and the result after.

    public struct V
    {
        public double x, z;
        public V(double x, double z) { this.x = x; this.z = z; }
        public static V operator +(V a, V b) => new V(a.x + b.x, a.z + b.z);
        public static V operator -(V a, V b) => new V(a.x - b.x, a.z - b.z);
        public static V operator *(V a, double k) => new V(a.x * k, a.z * k);
        public double Dot(V b) => x * b.x + z * b.z;
        public double Cross(V b) => x * b.z - z * b.x;
        public double Length => Math.Sqrt(x * x + z * z);
        public static V Along(double heading) => new V(Math.Cos(heading), Math.Sin(heading));
        public static V Right(double heading) => new V(Math.Sin(heading), -Math.Cos(heading));
        /// <summary>This, seen from a frame that looks along heading, in the frame of the ground.</summary>
        public V Turn(double heading) { double c = Math.Cos(heading), s = Math.Sin(heading); return new V(x * c - z * s, x * s + z * c); }
        public override string ToString() => FormattableString.Invariant($"{x:0.0},{z:0.0}");
    }

    /// <summary>Main: a carriageway that ramps leave and join. Road: a road that ends or crosses here. Fixed: something that stays as it is.</summary>
    public enum Kind { Main, Ramp, Road, Fixed }

    /// <summary>One road as places at even distances, in the direction of its traffic, with its heading and height at each.</summary>
    public sealed class Track
    {
        public string name;
        public Kind kind;
        public double width = 8, step;
        public int lanes = 1;
        /// <summary>Two directions of traffic on one road.</summary>
        public bool twoWay;
        /// <summary>The distance along the track at its first place. On a highway 0 is at the crossing.</summary>
        public double first;
        public V[] p;
        public double[] heading, y;
        /// <summary>The lowest that each place may be, or null for the ground of the plan.</summary>
        public double[] floor;
        /// <summary>The tightest bend, and how much its bends change per metre, squared and added up: less looks and drives better.</summary>
        public double radius = 1e9, rough;
        /// <summary>All its bends added up, to the left and to the right.</summary>
        public double turned;
        /// <summary>A short turn at a junction: one piece, also when that is so many metres beside the line.</summary>
        public double loose;
        /// <summary>It has one height all along, like a roundabout.</summary>
        public bool level;

        public int Count => p.Length;
        public double Last => first + step * (p.Length - 1);
        public double Length => step * (p.Length - 1);
        public double Station(int i) => first + i * step;
        public int Index(double s) => Math.Max(0, Math.Min(p.Length - 1, (int)Math.Round((s - first) / step)));

        /// <summary>The place at a distance along the track. Past its ends it runs straight on.</summary>
        public V At(double s, out double h)
        {
            double f = Math.Max(0, Math.Min((s - first) / step, p.Length - 1.000001));
            int i = (int)f; f -= i;
            h = heading[i] + (heading[i + 1] - heading[i]) * f;
            double past = s < first ? s - first : s > Last ? s - Last : 0;
            return p[i] * (1 - f) + p[i + 1] * f + V.Along(h) * past;
        }

        /// <summary>How far along the track it comes nearest to a place.</summary>
        public double Nearest(V at)
        {
            int n = 0; for (int i = 1; i < p.Length; i++) if ((p[i] - at).Length < (p[n] - at).Length) n = i;
            return Math.Max(first, Math.Min(Last, Station(n) + (at - p[n]).Dot(V.Along(heading[n]))));
        }

        /// <summary>The place so many metres to the right of it.</summary>
        public V Beside(double s, double right, out double h) { var q = At(s, out h); return q + V.Right(h) * right; }

        public double Height(double s)
        {
            double f = Math.Max(0, Math.Min((s - first) / step, p.Length - 1.000001));
            int i = (int)f; f -= i;
            return y[i] * (1 - f) + y[i + 1] * f;
        }

        /// <summary>A track through places that need not be evenly spread. The heading comes from the places on both sides.</summary>
        public static Track Through(string name, Kind kind, IList<V> places, double step = 5, IList<double> heights = null)
        {
            var at = new double[places.Count];
            for (int i = 1; i < at.Length; i++) at[i] = at[i - 1] + (places[i] - places[i - 1]).Length;
            double length = at[at.Length - 1];
            if (at.Length < 2 || !(length > 1)) throw new ArgumentException(name + ": a road needs two places");
            int n = Math.Max(4, (int)Math.Round(length / step));
            var t = new Track { name = name, kind = kind, step = length / n, p = new V[n + 1], heading = new double[n + 1] };
            if (heights != null) t.y = new double[n + 1];
            for (int i = 0, k = 0; i <= n; i++)
            {
                double s = Math.Min(length, i * t.step);
                while (k < at.Length - 2 && at[k + 1] < s) k++;
                double f = at[k + 1] > at[k] ? (s - at[k]) / (at[k + 1] - at[k]) : 0;
                t.p[i] = places[k] * (1 - f) + places[k + 1] * f;
                if (heights != null) t.y[i] = heights[k] * (1 - f) + heights[k + 1] * f;
            }
            t.Head();
            return t;
        }

        /// <summary>A highway's middle line: straight, or a bend of this radius (above 0 to the left), with distance 0 at a place.</summary>
        public static Track Arc(string name, V middle, double heading, double radius, double half, double step = 5)
        {
            int n = (int)Math.Ceiling(half / step);
            var t = new Track { name = name, kind = Kind.Main, step = step, first = -n * step, p = new V[2 * n + 1], heading = new double[2 * n + 1] };
            bool bent = radius != 0 && Math.Abs(radius) < 1e6;
            for (int i = 0; i <= 2 * n; i++)
            {
                double s = (i - n) * step, h = bent ? heading + s / radius : heading;
                t.heading[i] = h;
                t.p[i] = bent ? middle + new V(Math.Sin(h) - Math.Sin(heading), Math.Cos(heading) - Math.Cos(h)) * radius : middle + V.Along(heading) * s;
            }
            if (bent) t.radius = Math.Abs(radius);
            return t;
        }

        /// <summary>A line beside this one, for the other direction when back is set. Distance 0 stays where it is across the road.</summary>
        public Track Beside(string name, double right, bool back)
        {
            int n = p.Length;
            var t = new Track { name = name, kind = kind, width = width, lanes = lanes, step = step, p = new V[n], heading = new double[n], first = back ? -Last : first };
            if (y != null) t.y = new double[n];
            for (int i = 0; i < n; i++)
            {
                int k = back ? n - 1 - i : i;
                t.p[i] = p[k] + V.Right(heading[k]) * right;
                t.heading[i] = heading[k] + (back ? Math.PI : 0);
                if (y != null) t.y[i] = y[k];
            }
            // On a bend the inner line is shorter: its places are not 5 m apart. Even steps again, with 0 where it was.
            if (radius < 1e6)
            {
                double before = 0, all = 0; int zero = Math.Max(0, Math.Min(n - 1, (int)Math.Round(-t.first / step)));
                for (int i = 1; i < n; i++) { double d = (t.p[i] - t.p[i - 1]).Length; all += d; if (i <= zero) before += d; }
                t.step = all / (n - 1); t.first = -zero * t.step;
                t.radius = Math.Max(1, radius - Math.Abs(right));
            }
            return t;
        }

        /// <summary>Mirrored (x becomes -x) and driven the other way.</summary>
        public Track Flipped(string called)
        {
            int n = p.Length; var t = (Track)MemberwiseClone(); t.name = called; t.first = -Last;
            t.p = new V[n]; t.heading = new double[n]; t.y = y == null ? null : new double[n]; t.floor = floor == null ? null : new double[n];
            for (int i = 0; i < n; i++)
            {
                int k = n - 1 - i;
                t.p[i] = new V(-p[k].x, p[k].z); t.heading[i] = -heading[k]; // pi - h for the mirror, and half a turn for the other way
                if (y != null) t.y[i] = y[k]; if (floor != null) t.floor[i] = floor[k];
            }
            return t;
        }

        /// <summary>The same track moved to its right by so many metres at each distance.</summary>
        public Track Moved(Func<double, double> right)
        {
            var t = Through(name, kind, p.Select((q, i) => q + V.Right(heading[i]) * right(Station(i))).ToList(), step, y);
            t.width = width; t.lanes = lanes; t.floor = floor == null ? null : t.y.ToArray();
            // Distance 0 stays at the place nearest to where it was.
            var zero = Beside(0, right(0), out _); int best = 0; for (int i = 1; i < t.Count; i++) if ((t.p[i] - zero).Length < (t.p[best] - zero).Length) best = i;
            t.first = -best * t.step;
            return t;
        }

        /// <summary>Moves its places to the right by so many metres at each distance, and keeps the distances.</summary>
        public void Aside(Func<double, double> right)
        {
            p = p.Select((q, i) => q + V.Right(heading[i]) * right(Station(i))).ToArray(); var old = heading; heading = new double[p.Length]; double r = radius; Head(); radius = Math.Min(r, radius);
            double turn = Math.Round((old[old.Length / 2] - heading[old.Length / 2]) / (2 * Math.PI)) * 2 * Math.PI; for (int i = 0; i < heading.Length; i++) heading[i] += turn;
        }

        /// <summary>Mirrored, and driven the same way.</summary>
        public Track Mirrored()
        {
            var t = (Track)MemberwiseClone(); t.p = p.Select(v => new V(-v.x, v.z)).ToArray(); t.heading = heading.Select(h => Math.PI - h).ToArray();
            return t;
        }

        /// <summary>A ring that begins at another of its places.</summary>
        public Track Turned(int at)
        {
            int n = p.Length - 1; var t = (Track)MemberwiseClone(); t.p = new V[n + 1]; t.heading = new double[n + 1]; t.y = y == null ? null : new double[n + 1];
            for (int i = 0; i <= n; i++) { int k = (at + i) % n; t.p[i] = p[k]; if (y != null) t.y[i] = y[k]; t.heading[i] = heading[k] + (at + i >= n ? heading[n] - heading[0] : 0); }
            return t;
        }

        /// <summary>The part between two distances, with the same distances.</summary>
        public Track Part(double from, double to)
        {
            int a = Math.Max(0, (int)Math.Ceiling((from - first) / step - 1e-6)), b = Math.Min(p.Length - 1, (int)Math.Floor((to - first) / step + 1e-6));
            if (b - a < 1) return null;
            var t = (Track)MemberwiseClone();
            t.first = first + a * step;
            t.p = Slice(p, a, b); t.heading = Slice(heading, a, b); t.y = Slice(y, a, b); t.floor = Slice(floor, a, b);
            return t;
        }

        private static T[] Slice<T>(T[] all, int a, int b)
        {
            if (all == null) return null;
            var r = new T[b - a + 1];
            Array.Copy(all, a, r, 0, r.Length);
            return r;
        }

        /// <summary>Works out the headings and the tightest bend from the places.</summary>
        public void Head()
        {
            int n = p.Length;
            for (int i = 0; i < n; i++)
            {
                var d = p[Math.Min(n - 1, i + 1)] - p[Math.Max(0, i - 1)];
                double h = Math.Atan2(d.z, d.x);
                heading[i] = i == 0 ? h : heading[i - 1] + Wrap(h - heading[i - 1]);
            }
            radius = 1e9;
            for (int i = 2; i < n - 2; i++) radius = Math.Min(radius, 2 * step / Math.Max(1e-9, Math.Abs(heading[i + 1] - heading[i - 1])));
        }

        /// <summary>An angle between half a turn to the right and half a turn to the left.</summary>
        public static double Wrap(double a) { a %= 2 * Math.PI; return a > Math.PI ? a - 2 * Math.PI : a <= -Math.PI ? a + 2 * Math.PI : a; }
    }
}
