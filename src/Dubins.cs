using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Lines between two ends whose places and directions are both given, made of exact arcs and straights. The radius goes in, and a line or
    /// a clear no comes out. Without this, the ends of two interchanges that already stood forced a bend on the highway between them, and it was
    /// refused again and again (Sonnet's run, 2026-12-24). The method is Dubins' (1957): the shortest such line is arc, straight, arc, or three arcs.
    /// Worked out in double, because a small error in a direction is metres after some kilometres.
    /// </summary>
    internal static class Dubins
    {
        private const double kTurn = Math.PI * 2.0;
        /// <summary>A line may turn this much more than the two ends ask for. A whole extra loop would be 360 degrees.</summary>
        private const double kMore = 200.0 / 180.0 * Math.PI;
        /// <summary>A line longer than this many times the direct distance goes a long way round.</summary>
        public const float kFactor = 1.6f;

        /// <summary>One line, not yet written out as legs. Radii above 0 bend to the right; rm is 0 when the middle is straight.</summary>
        public sealed class Word
        {
            internal double2 a, da, p1, u1, p2, u2;
            internal double ra, rm, rb, l1, l2, l3;
            public double Length => l1 + l2 + l3;
            /// <summary>All turning added up, in radians.</summary>
            public double Turn => l1 / Math.Abs(ra) + (rm != 0.0 ? l2 / Math.Abs(rm) : 0.0) + l3 / Math.Abs(rb);
            public float Tightest => (float)Math.Min(l1 > 1e-3 ? Math.Abs(ra) : 1e9, Math.Min(rm != 0.0 && l2 > 1e-3 ? Math.Abs(rm) : 1e9, l3 > 1e-3 ? Math.Abs(rb) : 1e9));
            public List<Leg> Legs()
            {
                var r = new List<Leg>();
                if (l1 > 1e-3) r.Add(new Leg { at = (float2)a, dir = (float2)da, length = (float)l1, radius = (float)ra });
                if (l2 > 1e-3) r.Add(new Leg { at = (float2)p1, dir = (float2)u1, length = (float)l2, radius = (float)rm });
                if (l3 > 1e-3) r.Add(new Leg { at = (float2)p2, dir = (float2)u2, length = (float)l3, radius = (float)rb });
                return r;
            }
        }

        private static double2 Right(double2 d) => new double2(d.y, -d.x);
        /// <summary>The direction whose right-hand side is n.</summary>
        private static double2 Along(double2 n) => new double2(-n.y, n.x);

        /// <summary>How far to turn from one direction to another, to the right (side above 0) or to the left: 0 to a whole turn.</summary>
        private static double Turned(double2 from, double2 to, double side)
        {
            double t = Math.Atan2(from.x * to.y - from.y * to.x, math.dot(from, to));
            if (side > 0.0) t = -t;
            if (t < 0.0) t += kTurn;
            // Not a whole turn because of the last digit.
            return kTurn - t < 3e-6 ? 0.0 : t;
        }

        /// <summary>Every arc, straight, arc and every three-arc line between the ends, shortest first. The two ends may have bends of different radius; a middle arc takes the wider one.</summary>
        public static List<Word> Words(float2 a, float2 dirA, float2 b, float2 dirB, float atA, float atB)
        {
            var r = new List<Word>(8);
            double2 pa = a, pb = b, da = math.normalizesafe((double2)dirA), db = math.normalizesafe((double2)dirB);
            for (int k = 0; k < 4; k++)
            {
                double ra = (k & 1) == 0 ? atA : -atA, rb = (k & 2) == 0 ? atB : -atB;
                double2 c1 = pa + Right(da) * ra, c2 = pb + Right(db) * rb, v = c2 - c1;
                // The straight goes from circle to circle: v is its length along u and the difference of the radii across it.
                double across = rb - ra, d2 = math.dot(v, v), l = d2 - across * across;
                if (l < 0.0) { if (Math.Abs(across) - Math.Sqrt(d2) > 1e-3) continue; l = 0.0; }
                l = Math.Sqrt(l);
                // Both ends on one circle: just the arc.
                double2 u = l < 1e-3 && Math.Abs(across) < 1e-3 ? db : math.normalizesafe(new double2(l * v.x - across * v.y, l * v.y + across * v.x), db);
                if (l < 1e-3) l = 0.0;
                r.Add(new Word { a = pa, da = da, ra = ra, rb = rb, l1 = Turned(da, u, ra) * atA, l2 = l, l3 = Turned(u, db, rb) * atB, p1 = c1 - Right(u) * ra, u1 = u, p2 = c2 - Right(u) * rb, u2 = u });
            }
            double mid = Math.Max(atA, atB);
            for (int s = 1; s >= -1; s -= 2)
            {
                double2 c1 = pa + Right(da) * (s * atA), c3 = pb + Right(db) * (s * atB), v = c3 - c1;
                double d = math.length(v), d1 = atA + mid, d3 = atB + mid;
                if (d < 1e-3 || d > d1 + d3 || d < Math.Abs(d1 - d3)) continue;
                double x = (d * d + d1 * d1 - d3 * d3) / (2.0 * d), y = Math.Sqrt(Math.Max(0.0, d1 * d1 - x * x));
                for (int o = 1; o >= -1; o -= 2)
                {
                    double2 c2 = c1 + v / d * x + Right(v / d) * (y * o);
                    double2 q1 = c1 + (c2 - c1) * (atA / d1), q2 = c3 + (c2 - c3) * (atB / d3);
                    double2 u1 = Along((c1 - q1) / (s * atA)), u2 = Along((c3 - q2) / (s * atB));
                    r.Add(new Word { a = pa, da = da, ra = s * atA, rm = -s * mid, rb = s * atB, l1 = Turned(da, u1, s) * atA, l2 = Turned(u1, u2, -s) * mid, l3 = Turned(u2, db, s) * atB, p1 = q1, u1 = u1, p2 = q2, u2 = u2 });
                }
            }
            r.Sort((x, y) => x.Length.CompareTo(y.Length));
            return r;
        }

        /// <summary>All lines with bends of this radius, shortest first. The directions are those of travel.</summary>
        public static List<List<Leg>> All(float2 a, float2 dirA, float2 b, float2 dirB, float radius) => Words(a, dirA, b, dirB, radius, radius).Select(w => w.Legs()).ToList();

        /// <summary>The shortest line with bends of this radius. There always is one, but it may loop: see Sane.</summary>
        public static List<Leg> Path(float2 a, float2 dirA, float2 b, float2 dirB, float radius) => Words(a, dirA, b, dirB, radius, radius)[0].Legs();

        /// <summary>The shortest line that leaves a in a direction and reaches b in any direction: one arc, then straight. Null when b lies inside the bend.</summary>
        public static List<Leg> To(float2 a, float2 dirA, float2 b, float radius)
        {
            double2 pa = a, pb = b, da = math.normalizesafe((double2)dirA);
            Word best = null;
            for (int s = 1; s >= -1; s -= 2)
            {
                double ra = s * (double)radius;
                double2 c = pa + Right(da) * ra, v = pb - c;
                double d2 = math.dot(v, v), l = d2 - ra * ra;
                if (l < 0.0) { if (radius - Math.Sqrt(d2) > 1e-3) continue; l = 0.0; }
                l = Math.Sqrt(l);
                double2 u = math.normalizesafe(new double2(l * v.x + ra * v.y, l * v.y - ra * v.x));
                var w = new Word { a = pa, da = da, ra = ra, rb = ra, l1 = Turned(da, u, ra) * radius, l2 = l, p1 = c - Right(u) * ra, u1 = u };
                if (best == null || w.Length < best.Length) best = w;
            }
            return best?.Legs();
        }

        /// <summary>The place after s metres of a leg, and the direction there.</summary>
        public static float2 At(Leg leg, float s, out float2 dir)
        {
            double2 p = leg.at, d = leg.dir;
            if (leg.radius == 0f) { dir = leg.dir; return (float2)(p + d * s); }
            double r = leg.radius, w = s / Math.Abs(r), sin = Math.Sin(w), cos = Math.Cos(w);
            dir = (float2)(d * cos + Right(d) * (Math.Sign(r) * sin));
            return (float2)(p + d * (Math.Abs(r) * sin) + Right(d) * (r * (1.0 - cos)));
        }

        /// <summary>Does the line look like a road somebody would build: no loop, no long way round, and never across itself?</summary>
        public static bool Sane(Word w, float2 a, float2 dirA, float2 b, float2 dirB, float factor = kFactor)
        {
            float2 v = b - a; float d = math.length(v);
            if (w.Length > factor * d + 1f) return false;
            v = math.normalizesafe(v);
            double direct = Angle(dirA, v) + Angle(v, dirB), turn = w.Turn;
            return turn <= direct + kMore && (turn < Math.PI * 1.4 || !Crosses(w.Legs()));
        }

        private static double Angle(float2 a, float2 b) => Math.Acos(math.clamp(math.dot(math.normalizesafe(a), math.normalizesafe(b)), -1f, 1f));

        private static bool Crosses(List<Leg> legs)
        {
            var p = new List<float2>();
            foreach (var l in legs) { int k = l.radius == 0f ? 1 : 1 + (int)(l.length / Math.Abs(l.radius) * 6f); for (int j = p.Count == 0 ? 0 : 1; j <= k; j++) { float2 _; p.Add(At(l, l.length * j / k, out _)); } }
            Func<float2, float2, float> cross = (x, y) => x.x * y.y - x.y * y.x;
            for (int i = 0; i + 1 < p.Count; i++)
                for (int j = i + 2; j + 1 < p.Count; j++)
                {
                    float2 u = p[i + 1] - p[i], v = p[j + 1] - p[j];
                    if (cross(u, p[j] - p[i]) * cross(u, p[j + 1] - p[i]) < 0f && cross(v, p[i] - p[j]) * cross(v, p[i + 1] - p[j]) < 0f) return true;
                }
            return false;
        }

        private static Word Shortest(float2 a, float2 dirA, float2 b, float2 dirB, float radius, float factor)
        {
            foreach (var w in Words(a, dirA, b, dirB, radius, radius)) if (Sane(w, a, dirA, b, dirB, factor)) return w;
            return null;
        }

        /// <summary>The widest bends, from least up to most metres, for which there is a line of a sane shape, and that line. 0: there is none.</summary>
        public static float WidestRadius(float2 a, float2 dirA, float2 b, float2 dirB, float most, float least, out List<Leg> legs, float factor = kFactor)
        {
            // Not every radius below one that fits also fits, so look from the top.
            float no = 0f;
            for (float r = most; ; r = math.max(least, r * 0.98f))
            {
                var w = Shortest(a, dirA, b, dirB, r, factor);
                if (w != null)
                {
                    for (int i = 0; i < 12 && no > 0f; i++) { float m = (r + no) / 2f; var x = Shortest(a, dirA, b, dirB, m, factor); if (x != null) { r = m; w = x; } else no = m; }
                    legs = w.Legs(); return r;
                }
                if (r <= least) { legs = null; return 0f; }
                no = r;
            }
        }

        public static float WidestRadius(float2 a, float2 dirA, float2 b, float2 dirB, float most, float least = 30f) { List<Leg> _; return WidestRadius(a, dirA, b, dirB, most, least, out _); }

        /// <summary>How much further apart the two ends must be, along the line between them, for bends of this radius. 0: it fits now. NaN: moving them apart does not help.</summary>
        public static float Lacks(float2 a, float2 dirA, float2 b, float2 dirB, float radius, float factor = kFactor)
        {
            if (Shortest(a, dirA, b, dirB, radius, factor) != null) return 0f;
            float2 u = math.normalizesafe(b - a, dirA);
            for (float d = 10f; d <= radius * 8f; d += 10f)
            {
                if (Shortest(a, dirA, b + u * d, dirB, radius, factor) == null) continue;
                float no = d - 10f;
                while (d - no > 0.5f) { float m = (d + no) / 2f; if (Shortest(a, dirA, b + u * m, dirB, radius, factor) != null) d = m; else no = m; }
                return d;
            }
            return float.NaN;
        }

        /// <summary>In plain words how much room is missing for bends of this radius, or null when it fits.</summary>
        public static string Shortfall(float2 a, float2 dirA, float2 b, float2 dirB, float radius, float factor = kFactor)
        {
            float d = Lacks(a, dirA, b, dirB, radius, factor);
            if (d == 0f) return null;
            return float.IsNaN(d) ? $"The two ends point the wrong way for bends of {radius:0} m: turn one of them, or take another end." : $"The two ends need {math.ceil(d):0} m more between them for bends of {radius:0} m.";
        }
    }
}
