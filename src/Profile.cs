using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The heights of a highway. Layout.Grade keeps the slope but not the change of slope, so a road could go from 4% up to 4% down at one
    /// node, and that looks like a roof. Here both are kept. Of all lines that keep the rules this finds the cheapest: few and small changes of
    /// grade, near the ground, no deep cuts and no needless high bridges. All rules are straight-line rules, so there is exactly one best
    /// answer, and it is found in about 15 small steps (an interior point method on a band matrix). No game types, tested outside the game.
    /// </summary>
    internal static class Profile
    {
        /// <summary>Change of grade at a node, for each 80 m of road: liked up to kSoft, never over kChange (sight lines of real roads at 85 km/h, CD 109).</summary>
        public const float kSoft = 0.015f, kChange = 0.027f, kPer = 80f;
        /// <summary>So near a fixed end the change may be up to twice as large when nothing else works: the end's height is given.</summary>
        public const float kNearEnd = 200f;
        /// <summary>Beside interchanges the road is nearly level.</summary>
        public const float kLevel = 0.02f;

        /// <summary>From from to to metres along the road it is no steeper than slope.</summary>
        public struct Level { public float from, to, slope; }

        /// <summary>What a metre costs, for each 80 m of road. outside: over fill above the ground or deeper than cut. raised: over bank above the ground, where it could come down gently: a highway lies on the land and does not stay up for a kilometre after a bridge. end: an open end that nothing is known of lies on the ground. bend: for a change of grade of 1.</summary>
        public sealed class Weights { public float cut = 6f, fill = 12f, bank = 5f, ground = 0.05f, raised = 0.2f, end = 4f, outside = 1f, bend = 200f; }
        private static readonly Weights s_Usual = new Weights();

        /// <summary>
        /// along: the places of the nodes. ground: the land there, float.NaN over water. low and high: what the road must keep at a node
        /// (float.MinValue and MaxValue: free). slope: for each piece. change: the largest change of grade at a node with pieces of 80 m, and
        /// it scales with their length. first, last: heights of fixed ends, or null. gradeFirst, gradeLast: the grade along the way of the road
        /// that goes on there, or null when it is not known. levels: stretches with a smaller slope of their own.
        /// bad: the first node that cannot be as high or low as it must, miss: by how many metres. over: near a fixed end the change of grade
        /// is larger than change, because nothing else works.
        /// </summary>
        public static float[] Best(float[] along, float[] ground, float[] low, float[] high, float[] slope, float change, float? first, float? last,
            float? gradeFirst, float? gradeLast, IList<Level> levels, Weights w, out int bad, out float miss, out bool over)
        {
            int n = along.Length;
            w = w ?? s_Usual; bad = -1; miss = 0f; over = false;
            var steep = new double[n - 1]; var len = new double[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                steep[i] = slope[i]; len[i] = Math.Max(0.1, along[i + 1] - along[i]);
                if (levels != null) foreach (var f in levels) if (along[i] < f.to - 1f && along[i + 1] > f.from + 1f) steep[i] = Math.Min(steep[i], f.slope);
            }
            var lo = new double[n]; var hi = new double[n]; var most = new double[n]; var far = new double[n];
            double end = along[n - 1];
            for (int i = 0; i < n; i++)
            {
                lo[i] = low[i] > -1e6f ? low[i] : double.NegativeInfinity; hi[i] = high[i] < 1e6f ? high[i] : double.PositiveInfinity;
                double l = i == 0 ? len[0] : i == n - 1 ? len[n - 2] : (len[i - 1] + len[i]) / 2.0;
                most[i] = change * l / kPer;
                bool near = first != null && along[i] <= kNearEnd || last != null && end - along[i] <= kNearEnd;
                far[i] = near ? 2.0 * most[i] : most[i];
            }
            if (first != null) { lo[0] = hi[0] = first.Value; }
            if (last != null) { lo[n - 1] = hi[n - 1] = last.Value; }

            // What cannot be is found first: it is quicker, and the solver tries many roads that cannot be.
            int at; double lack; double[] way;
            if (!Possible(len, lo, hi, steep, far, gradeFirst, gradeLast, out at, out lack, out way))
            {
                // From the other side it may be a road or the water in the way, which says more than the end does.
                if (at == n - 1 && last != null)
                {
                    int back; double less; double[] none;
                    if (!Possible(Turned(len), Turned(lo), Turned(hi), Turned(steep), Turned(far), -gradeLast, -gradeFirst, out back, out less, out none) && back < n - 1) { at = n - 1 - back; lack = less; }
                }
                if (lack > 1.0) { bad = at; miss = (float)lack; return null; }
                // Less than that is within the steps of the check: with a little more room it gives a start, and the search says whether it can be.
                var lower = new double[n]; var upper = new double[n]; int a0; double l0;
                for (int i = 0; i < n; i++) { lower[i] = lo[i] - 1.5; upper[i] = hi[i] + 1.5; }
                if (!Possible(len, lower, upper, steep, far, gradeFirst, gradeLast, out a0, out l0, out way)) { bad = at; miss = (float)lack; return null; }
            }

            var y = new Solver(len, ground, lo, hi, steep, most, far, first, last, gradeFirst, gradeLast, way, w).Run();
            var r = new float[n];
            for (int i = 0; i < n; i++) r[i] = (float)y[i];
            double worst = 0.05;
            for (int i = 0; i < n; i++)
            {
                double gap = Math.Max(lo[i] - y[i], y[i] - hi[i]);
                if (i + 1 < n) gap = Math.Max(gap, Math.Abs(y[i + 1] - y[i]) - steep[i] * len[i]);
                double u; if (Bend(y, len, i, gradeFirst, gradeLast, out u)) { if (Math.Abs(u) > most[i] + 2e-4) over = true; gap = Math.Max(gap, (Math.Abs(u) - far[i] - 1e-4) * kPer); }
                if (gap > worst) { worst = gap; bad = i; miss = (float)Math.Max(gap, lack); }
            }
            return bad >= 0 ? null : r;
        }

        private static double[] Turned(double[] v) { var r = (double[])v.Clone(); Array.Reverse(r); return r; }

        /// <summary>The change of grade at a node; false when there is none, at an end where nothing is known of the road beyond it.</summary>
        private static bool Bend(double[] y, double[] len, int i, float? first, float? last, out double u)
        {
            int n = y.Length; u = 0.0;
            if (i == 0 && first == null || i == n - 1 && last == null) return false;
            u = (i == n - 1 ? last.Value : (y[i + 1] - y[i]) / len[i]) - (i == 0 ? first.Value : (y[i] - y[i - 1]) / len[i - 1]);
            return true;
        }

        private const int kSteps = 12;

        /// <summary>
        /// Can it be done at all? Follows the road and keeps, for each grade that it can have, the lowest and highest place it can be at. The
        /// rules are such that everything between the two is possible as well. at: the first node that cannot be reached, lack: by how much.
        /// way: heights that keep the rules, or nearly: where the search starts.
        /// </summary>
        private static bool Possible(double[] len, double[] lo, double[] hi, double[] steep, double[] far, float? gradeFirst, float? gradeLast, out int at, out double lack, out double[] way)
        {
            int n = lo.Length, m = 2 * kSteps + 1;
            const double none = double.PositiveInfinity;
            var g = new double[m]; var a = new double[m]; var b = new double[m]; var g2 = new double[m]; var a2 = new double[m]; var b2 = new double[m];
            at = -1; lack = 0.0; way = null;
            var grade = new double[n * m]; var least = new double[n * m]; var most = new double[n * m];
            for (int i = 0; i < n - 1; i++)
            {
                double left = none, l = len[i];
                for (int k = 0; k < m; k++)
                {
                    double q = g2[k] = steep[i] * (k - kSteps) / kSteps, x = none, z = -none;
                    if (i == 0)
                    {
                        if (gradeFirst == null || Math.Abs(q - gradeFirst.Value) <= far[0] + steep[0] / kSteps / 2.0) { x = lo[0] < -1e6 ? -1e6 : lo[0]; z = hi[0] > 1e6 ? 1e6 : hi[0]; }
                    }
                    else
                    {
                        double from = q - far[i], to = q + far[i];
                        for (int j = 0; j < m; j++)
                        {
                            if (a[j] > b[j]) continue;
                            if (g[j] >= from && g[j] <= to) { if (a[j] < x) x = a[j]; if (b[j] > z) z = b[j]; }
                            if (j == 0 || a[j - 1] > b[j - 1]) continue;
                            // The edges of what is allowed lie between two steps.
                            for (int e = 0; e < 2; e++)
                            {
                                double v = e == 0 ? from : to;
                                if (g[j - 1] >= v || g[j] <= v) continue;
                                double f = (v - g[j - 1]) / (g[j] - g[j - 1]), p = a[j - 1] + (a[j] - a[j - 1]) * f, o = b[j - 1] + (b[j] - b[j - 1]) * f;
                                if (p < x) x = p; if (o > z) z = o;
                            }
                        }
                    }
                    if (x <= z)
                    {
                        x += q * l; z += q * l;
                        if (i == n - 2 && gradeLast != null && Math.Abs(gradeLast.Value - q) > far[n - 1] + steep[i] / kSteps / 2.0) { x = none; z = -none; }
                        else
                        {
                            double gap = Math.Max(lo[i + 1] - z, x - hi[i + 1]);
                            if (gap < left) left = gap;
                            x = Math.Max(x, lo[i + 1]); z = Math.Min(z, hi[i + 1]);
                        }
                    }
                    a2[k] = x; b2[k] = z;
                    int c = (i + 1) * m + k; grade[c] = g2[k]; least[c] = x; most[c] = z;
                }
                if (left > 0.0) { at = i + 1; lack = left < 1e5 ? left : Math.Max(1.0, (Math.Abs((gradeFirst ?? 0f) - (gradeLast ?? 0f)) - far[i]) * l); return false; }
                var t = g; g = g2; g2 = t; t = a; a = a2; a2 = t; t = b; b = b2; b2 = t;
            }
            // Back from the end, through the middle of what is possible.
            way = new double[n]; int now = -1; double room = -none;
            for (int k = 0; k < m; k++) { int c = (n - 1) * m + k; double r = most[c] - least[c]; if (r >= 0.0 && (r > room + 1e-6 || r > room - 1e-6 && Math.Abs(k - kSteps) < Math.Abs(now - kSteps))) { room = r; now = k; } }
            if (now < 0) { way = null; return true; }
            way[n - 1] = Math.Max(least[(n - 1) * m + now], Math.Min(most[(n - 1) * m + now], (least[(n - 1) * m + now] + most[(n - 1) * m + now]) / 2.0));
            for (int i = n - 2; i >= 0; i--)
            {
                double was = grade[(i + 1) * m + now]; way[i] = way[i + 1] - was * len[i];
                if (i == 0) break;
                int best = now; room = -none;
                for (int k = 0; k < m; k++)
                {
                    int c = i * m + k; if (least[c] > most[c]) continue;
                    double r = Math.Min(Math.Min(way[i] - least[c], most[c] - way[i]), 1.0) - Math.Max(0.0, Math.Abs(grade[c] - was) - far[i]) * 1000.0;
                    if (r > room) { room = r; best = k; }
                }
                now = best;
            }
            return true;
        }

        /// <summary>
        /// The search itself. Every rule and every cost is a hinge: nothing up to a point, then so much a metre (very much for a rule). For each
        /// hinge there are two distances and two forces, all above 0 all the time, and their products go down to 0 together.
        /// </summary>
        private sealed class Solver
        {
            private const double kRule = 1e4;
            private readonly int n, m;
            // The hinges in groups: h belongs to row row[h]. v = sign * (row's value) - at[h].
            private int count;
            private readonly int[] row; private readonly double[] sign, at, cost, t, s, z, gain, push, dt, dz;
            // The rows: height of a node, grade of a piece, change of grade at a node. Each is a sum over up to three heights.
            private readonly double[] c0, c1, c2, add, lin, quad, val, dval, hs, ks; private readonly int[] from;
            private readonly double[] y, dy, d0, d1, d2, rhs; private readonly bool fixedA, fixedB;

            private void Hinge(int r, double side, double where, double price) { row[count] = r; sign[count] = side; at[count] = side * where; cost[count] = price; count++; }

            public Solver(double[] len, float[] ground, double[] lo, double[] hi, double[] steep, double[] most, double[] far, float? first, float? last, float? gradeFirst, float? gradeLast, double[] start, Weights w)
            {
                n = lo.Length; m = 3 * n; int max = 12 * n;
                row = new int[max]; sign = new double[max]; at = new double[max]; cost = new double[max]; t = new double[max]; s = new double[max]; z = new double[max]; gain = new double[max]; push = new double[max]; dt = new double[max]; dz = new double[max];
                c0 = new double[m]; c1 = new double[m]; c2 = new double[m]; add = new double[m]; lin = new double[m]; quad = new double[m]; val = new double[m]; dval = new double[m]; hs = new double[m]; ks = new double[m]; from = new int[m];
                y = new double[n]; dy = new double[n]; d0 = new double[n]; d1 = new double[n]; d2 = new double[n]; rhs = new double[n];
                fixedA = first != null; fixedB = last != null;

                // Wanted: at most cut under the ground and fill above it, or as near to that as the slope lets it come.
                var under = new double[n]; var above = new double[n]; var bank = new double[n]; bool land = false;
                for (int i = 0; i < n; i++) { bool dry = !float.IsNaN(ground[i]); land |= dry; under[i] = dry ? ground[i] - w.cut : double.NegativeInfinity; above[i] = dry ? ground[i] + w.fill : double.NegativeInfinity; above[i] = Math.Max(above[i], lo[i]); bank[i] = Math.Max(dry ? ground[i] + w.bank : double.NegativeInfinity, lo[i]); }
                for (int i = 1; i < n; i++) { under[i] = Math.Max(under[i], under[i - 1] - steep[i - 1] * len[i - 1]); above[i] = Math.Max(above[i], above[i - 1] - steep[i - 1] * len[i - 1]); bank[i] = Math.Max(bank[i], bank[i - 1] - steep[i - 1] * len[i - 1] / 2.0); }
                for (int i = n - 2; i >= 0; i--) { under[i] = Math.Max(under[i], under[i + 1] - steep[i] * len[i]); above[i] = Math.Max(above[i], above[i + 1] - steep[i] * len[i]); bank[i] = Math.Max(bank[i], bank[i + 1] - steep[i] * len[i] / 2.0); }

                for (int i = 0; i < n; i++)
                {
                    double l = (i > 0 ? len[i - 1] : 0.0) / 2.0 + (i < n - 1 ? len[i] : 0.0) / 2.0, part = l / kPer;
                    int r = i; from[r] = Math.Min(i, n - 1); c0[r] = 1.0;
                    if (!(i == 0 && fixedA || i == n - 1 && fixedB))
                    {
                        if (lo[i] > -1e6) Hinge(r, -1.0, lo[i], kRule); if (hi[i] < 1e6) Hinge(r, 1.0, hi[i], kRule);
                        if (under[i] > -1e6) Hinge(r, -1.0, under[i], w.outside * part); if (land && above[i] > -1e6) { Hinge(r, 1.0, above[i], w.outside * part); Hinge(r, 1.0, bank[i], w.raised * part); }
                        if (!float.IsNaN(ground[i])) { double much = w.ground * part + (i == 0 || i == n - 1 ? w.end : 0.0); Hinge(r, 1.0, ground[i], 2.0 * much); lin[r] -= much; }
                    }
                    if (i < n - 1) { r = n + i; from[r] = i; c0[r] = -1.0 / len[i]; c1[r] = 1.0 / len[i]; Hinge(r, 1.0, steep[i], kRule * 100.0); Hinge(r, -1.0, -steep[i], kRule * 100.0); }
                    if (i == 0 && gradeFirst == null || i == n - 1 && gradeLast == null) continue;
                    r = 2 * n + i;
                    if (i == 0) { from[r] = 0; c0[r] = -1.0 / len[0]; c1[r] = 1.0 / len[0]; add[r] = -gradeFirst.Value; }
                    else if (i == n - 1) { from[r] = n - 2; c0[r] = 1.0 / len[n - 2]; c1[r] = -1.0 / len[n - 2]; add[r] = gradeLast.Value; }
                    else { from[r] = i - 1; c0[r] = 1.0 / len[i - 1]; c1[r] = -1.0 / len[i - 1] - 1.0 / len[i]; c2[r] = 1.0 / len[i]; }
                    // The square of it spreads a large change over a few nodes: a round crest and not a corner.
                    Hinge(r, 1.0, 0.0, 2.0 * w.bend); lin[r] -= w.bend; quad[r] = w.bend / (2.0 * most[i] * kSoft / kChange);
                    // Near a fixed end a change over the limit costs much, but it is not ruled out up to far.
                    if (far[i] > most[i] * 1.01) { Hinge(r, 1.0, most[i], w.bend * 200.0); Hinge(r, -1.0, -most[i], w.bend * 200.0); }
                    Hinge(r, 1.0, far[i], kRule * 1000.0); Hinge(r, -1.0, -far[i], kRule * 1000.0);
                }
                for (int i = 0; i < n; i++) y[i] = start[i];
                if (fixedA) y[0] = first.Value; if (fixedB) y[n - 1] = last.Value;
            }

            private void Rows(double[] of, double[] to, bool with)
            {
                for (int r = 0; r < m; r++)
                {
                    int f = from[r]; double v = c0[r] * of[f];
                    if (r >= n) { v += c1[r] * of[f + 1]; if (c2[r] != 0.0) v += c2[r] * of[f + 2]; }
                    to[r] = with ? v + add[r] : v;
                }
            }

            public double[] Run()
            {
                Rows(y, val, true);
                double goal = 1000.0; // high enough to round off every corner at first
                for (int h = 0; h < count; h++)
                {
                    // The distances at which both products are the same, written so that a small one is not the difference of two large ones.
                    double v = sign[h] * val[row[h]] - at[h], q = goal / cost[h], r = Math.Sqrt(v * v + 4.0 * q * q) + Math.Abs(v), big = q + r / 2.0, small = q + 2.0 * q * q / r;
                    t[h] = v > 0.0 ? big : small; s[h] = v > 0.0 ? small : big;
                    z[h] = Math.Min(goal / s[h], cost[h] * (1.0 - 1e-12));
                }
                double off = 1.0;
                for (int step = 0; step < 60; step++)
                {
                    double mu = 0.0;
                    for (int h = 0; h < count; h++) mu += t[h] * (cost[h] - z[h]) + s[h] * z[h];
                    mu /= 2.0 * count;
                    if (mu < 1e-3 && off < 1e-3) break;
                    goal = Math.Max(2e-4, mu * (step == 0 ? 0.3 : m_Last > 0.9 ? 0.08 : m_Last > 0.5 ? 0.25 : 0.6));
                    for (int r = 0; r < m; r++) { hs[r] = 2.0 * quad[r]; ks[r] = lin[r] + 2.0 * quad[r] * val[r]; }
                    for (int h = 0; h < count; h++)
                    {
                        double z2 = z[h], z1 = cost[h] - z2, i1 = 1.0 / z1, i2 = 1.0 / z2, g = 1.0 / (s[h] * i2 + t[h] * i1);
                        double p = goal * i2 - s[h] - goal * i1 + t[h];
                        gain[h] = g; push[h] = p; dt[h] = i1;
                        int r = row[h]; hs[r] += g; ks[r] += sign[h] * (z2 + g * p);
                    }
                    Solve();
                    Rows(dy, dval, false);
                    // As far as everything stays above 0.
                    double go = 1.0;
                    for (int h = 0; h < count; h++)
                    {
                        double z2 = z[h], dv = sign[h] * dval[row[h]], x = gain[h] * (push[h] + dv), v = (goal + t[h] * x) * dt[h] - t[h], u = v - dv;
                        if (x < 0.0) { if (-x * go > 0.995 * z2) go = -0.995 * z2 / x; } else if (x * go > 0.995 * (cost[h] - z2)) go = 0.995 * (cost[h] - z2) / x;
                        if (-v * go > 0.995 * t[h]) go = -0.995 * t[h] / v;
                        if (-u * go > 0.995 * s[h]) go = -0.995 * s[h] / u;
                        dz[h] = x; dt[h] = v; push[h] = u;
                    }
                    for (int h = 0; h < count; h++) { z[h] += go * dz[h]; t[h] += go * dt[h]; s[h] += go * push[h]; }
                    for (int i = 0; i < n; i++) y[i] += go * dy[i];
                    for (int r = 0; r < m; r++) val[r] += go * dval[r];
                    m_Last = go; off *= 1.0 - go; s_Steps++;
                }
                return y;
            }
            private double m_Last;

            /// <summary>One set of equations with two bands beside its diagonal.</summary>
            private void Solve()
            {
                for (int i = 0; i < n; i++) { d0[i] = 1e-9; d1[i] = d2[i] = rhs[i] = 0.0; }
                for (int r = 0; r < m; r++)
                {
                    double h = hs[r], k = ks[r]; int f = from[r];
                    if (h == 0.0 && k == 0.0) continue;
                    double a = c0[r]; d0[f] += h * a * a; rhs[f] -= k * a;
                    if (r < n) continue;
                    double b = c1[r]; d0[f + 1] += h * b * b; d1[f + 1] += h * a * b; rhs[f + 1] -= k * b;
                    double c = c2[r]; if (c == 0.0) continue;
                    d0[f + 2] += h * c * c; d1[f + 2] += h * b * c; d2[f + 2] += h * a * c; rhs[f + 2] -= k * c;
                }
                if (fixedA) { d0[0] = 1.0; rhs[0] = 0.0; d1[1] = 0.0; if (n > 2) d2[2] = 0.0; }
                if (fixedB) { d0[n - 1] = 1.0; rhs[n - 1] = 0.0; d1[n - 1] = 0.0; d2[n - 1] = 0.0; }
                for (int i = 0; i < n; i++)
                {
                    double x = i > 1 ? d2[i] : 0.0, z1 = d1[i];
                    if (i > 1) { double l2 = x / d0[i - 2]; z1 -= l2 * d1[i - 1] * d0[i - 2]; d0[i] -= l2 * x; rhs[i] -= l2 * rhs[i - 2]; d2[i] = l2; }
                    if (i > 0) { double l1 = z1 / d0[i - 1]; d0[i] -= l1 * z1; rhs[i] -= l1 * rhs[i - 1]; d1[i] = l1; }
                }
                for (int i = n - 1; i >= 0; i--) { double v = rhs[i] / d0[i]; if (i + 1 < n) v -= d1[i + 1] * dy[i + 1]; if (i + 2 < n) v -= d2[i + 2] * dy[i + 2]; dy[i] = v; }
            }
        }
        /// <summary>For the tests: how many steps all searches took so far.</summary>
        internal static int s_Steps;
    }
}
