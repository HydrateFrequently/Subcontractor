using System;
using System.Collections.Generic;

namespace RampSolver
{
    /// <summary>A part of a ramp: a straight of so many metres, or a bend. rest: this bend turns by whatever is left of the whole turn.</summary>
    public struct Part
    {
        public double length, turn, radius;
        public bool rest;
        /// <summary>A plain arc, as round at its ends as in its middle: for a turn at traffic lights, where cars are slow and room is short.</summary>
        public bool plain;
        public static Part Straight(double m) => new Part { length = m };
        public static Part Bend(double turn, double radius) => new Part { turn = turn, radius = radius };
        public static Part Rest(double radius) => new Part { rest = true, radius = radius };
    }

    /// <summary>
    /// The lines of ramps. A bend begins and ends gradually: it tightens evenly, holds, and opens again. Such a bend keeps its
    /// shape at every size, so everything about it is worked out once for radius 1.
    /// </summary>
    public static class Path
    {
        /// <summary>How much longer a bend of radius 1 is than a plain arc, because it begins and ends gradually. A loop keeps most of its circle.</summary>
        public static double Ease(double turn) => Math.Min(Math.Abs(turn) * 0.5, 0.7);

        /// <summary>The places of a bend of radius 1 that starts at 0,0 along x.</summary>
        private static V[] Unit(double turn, int n, bool plain = false)
        {
            double a = Math.Abs(turn), e = plain ? 0 : Ease(turn), all = a + e, h = all / n, sign = Math.Sign(turn);
            var r = new V[n + 1];
            for (int i = 1; i <= n; i++) r[i] = r[i - 1] + (V.Along(sign * Head((i - 1) * h, a, e, all)) + V.Along(sign * Head((i - 0.5) * h, a, e, all)) * 4 + V.Along(sign * Head(i * h, a, e, all))) * (h / 6);
            return r;
        }

        /// <summary>How far it has turned after so many metres.</summary>
        private static double Head(double s, double a, double e, double all) => s <= 0 ? 0 : s >= all ? a : s < e ? s * s / (2 * e) : s <= all - e ? s - e / 2 : a - (all - s) * (all - s) / (2 * e);

        /// <summary>Where a bend of radius 1 ends.</summary>
        public static V End(double turn) { var u = Unit(turn, 8 + (int)(Math.Abs(turn) * 8)); return u[u.Length - 1]; }

        /// <summary>From the corner of two lines back to where a bend of radius 1 between them begins. The other side is as long.</summary>
        public static double Tangent(double turn, bool plain) => plain ? Math.Tan(Math.Abs(turn) / 2) : Tangent(turn);
        public static double Tangent(double turn) { var e = End(turn); return e.x - e.z / Math.Tan(turn); }

        public static double Total(IEnumerable<Part> parts, double turn, out double rest)
        {
            double t = 0; foreach (var p in parts) if (!p.rest) t += p.turn;
            return rest = turn - t;
        }

        /// <summary>Where the parts lead, starting at 0,0 along x. The whole of it turns by turn.</summary>
        public static V Reach(IList<Part> parts, double turn)
        {
            Total(parts, turn, out double rest);
            var at = new V(); double h = 0;
            foreach (var p in parts)
            {
                double t = p.rest ? rest : p.turn;
                if (p.radius > 0) { if (Math.Abs(t) > 1e-6) { at += (End(t) * p.radius).Turn(h); h += t; } }
                else at += V.Along(h) * p.length;
            }
            return at;
        }

        /// <summary>The parts as a track.</summary>
        public static Track Lay(string name, V from, double heading, IList<Part> parts, double turn, double step = 5)
        {
            Total(parts, turn, out double rest);
            var pts = new List<V> { from }; var at = from; double h = heading, tight = 1e9, rough = 0, turned = 0;
            foreach (var p in parts)
            {
                double t = p.rest ? rest : p.turn;
                if (p.radius > 0)
                {
                    if (Math.Abs(t) <= 1e-6) continue;
                    var u = Unit(t, Math.Max(8, (int)((Math.Abs(t) + Ease(t)) * p.radius / 2.5)), p.plain);
                    for (int i = 1; i < u.Length; i++) pts.Add(at + (u[i] * p.radius).Turn(h));
                    at = pts[pts.Count - 1]; h += t; turned += Math.Abs(t); tight = Math.Min(tight, p.radius);
                    double soft = Math.Max(p.radius, 60); rough += 2 / (soft * soft * soft * Ease(t)); // the corner at a junction is slow anyway
                }
                else if (p.length > 1e-6) { at += V.Along(h) * p.length; pts.Add(at); }
            }
            var r = Track.Through(name, Kind.Ramp, pts, step);
            // The ends point exactly as they were asked to, and full turns count on from there.
            double full = 2 * Math.PI * Math.Round((heading - r.heading[0]) / (2 * Math.PI)); for (int i = 0; i < r.Count; i++) r.heading[i] += full;
            r.heading[0] = heading; r.heading[r.Count - 1] = heading + turn;
            r.radius = tight; r.rough = rough; r.turned = turned;
            return r;
        }

        /// <summary>
        /// Lines from corner to corner with a bend at each corner: as wide as asked where there is room, tighter where there is not, and null with
        /// a reason where even least does not fit. through: a place and heading for each line; the first begins and the last ends there.
        /// plain: arcs, for turns at a junction. turns: below 0 for a bend that has to go to the right, above 0 to the left, also when that is the long way round.
        /// </summary>
        public static Track Corners(string name, IList<KeyValuePair<V, double>> through, IList<double> radius, double least, out string why, IList<double> turns = null, bool plain = false)
        {
            why = null;
            int n = through.Count - 1;
            var corner = new V[n + 2]; var turn = new double[n]; var r = new double[n]; var tan = new double[n];
            corner[0] = through[0].Key; corner[n + 1] = through[n].Key;
            for (int i = 0; i < n; i++)
            {
                double a = through[i].Value, b = through[i + 1].Value;
                turn[i] = Track.Wrap(b - a);
                if (turns != null && turns[i] * turn[i] < 0) turn[i] += 2 * Math.PI * Math.Sign(turns[i]); // the long way round
                V u = V.Along(a), v = V.Along(b); double x = u.Cross(v);
                if (Math.Abs(x) < 0.01) { why = $"{name}: two of its lines run side by side"; return null; }
                corner[i + 1] = through[i].Key + u * ((through[i + 1].Key - through[i].Key).Cross(v) / x);
                r[i] = radius[i]; tan[i] = Tangent(turn[i], plain);
            }
            var free = new double[n + 1];
            for (int i = 0; i <= n; i++) free[i] = (corner[i + 1] - corner[i]).Dot(V.Along(through[i].Value));
            // A bend of more than half a turn has its corner behind it: it uses up less than nothing of its lines.
            for (int pass = 0; pass < 12; pass++)
                for (int i = 0; i <= n; i++)
                {
                    double before = i > 0 ? r[i - 1] * tan[i - 1] : 0, after = i < n ? r[i] * tan[i] : 0, used = before + after;
                    if (used <= free[i] + 0.01) continue;
                    double give = Math.Max(before, 0) + Math.Max(after, 0), k = give > 0 ? 1 - (used - free[i]) / give : -1;
                    if (k <= 0) { why = FormattableString.Invariant($"{name}: {used - free[i]:0} m too little room between its ends"); return null; }
                    if (before > 0) r[i - 1] *= k; if (after > 0) r[i] *= k;
                }
            // Only a bend that was asked for as a tight one, like the corner at a junction, may be one.
            for (int i = 0; i < n; i++) if (Math.Abs(turn[i]) > 0.02 && r[i] < (radius[i] >= 100 ? Math.Max(least, 50) : least)) { why = FormattableString.Invariant($"{name}: a bend of {r[i]:0} m, and {least:0} m is the least"); return null; }
            var parts = new List<Part>(); double all = 0;
            for (int i = 0; i <= n; i++)
            {
                double l = free[i] - (i > 0 ? r[i - 1] * tan[i - 1] : 0) - (i < n ? r[i] * tan[i] : 0);
                if (l < -0.5) { why = FormattableString.Invariant($"{name}: {-l:0} m too little room between its ends"); return null; }
                parts.Add(Part.Straight(Math.Max(0, l)));
                if (i < n) { parts.Add(new Part { turn = turn[i], radius = r[i], plain = plain }); all += turn[i]; }
            }
            return Lay(name, through[0].Key, through[0].Value, parts, all);
        }
    }
}
