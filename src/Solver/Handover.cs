using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>
    /// Where a highway ends and goes on as a ramp, like the stem of a trumpet, there is a node, and on a bridge a pillar. When that would stand on a
    /// road below, the highway ends a little sooner, or goes on for a little longer.
    /// </summary>
    internal static class Handover
    {
        private const double kMost = 75, kTurn = 0.35, kRoom = 45;

        public static void Slide(Plan plan)
        {
            bool any = false;
            foreach (var m in plan.mouths.Where(m => m.side == Side.On && m.host.kind == Kind.Main).ToList())
            {
                int most = (int)(kMost / m.host.step), best = 0; double least = Bad(plan, m, 0); if (least == 0) continue;
                for (int k = 1; k <= most; k++)
                    foreach (int by in new[] { -k, k })
                    {
                        if (!Can(plan, m, by)) continue; double bad = Bad(plan, m, by) + k * 0.5;
                        if (bad < least - 0.01) { least = bad; best = by; }
                    }
                if (best != 0) { Move(plan, m, best); any = true; }
            }
            if (!any) return;
            plan.meetings = Levels.Meetings(plan);
            foreach (var x in plan.meetings) x.aOver = x.a.y[x.ia[x.ia.Length / 2]] > x.b.y[x.ib[x.ib.Length / 2]];
        }

        /// <summary>The place so many steps into the ramp, or back into the highway when below 0: track and number.</summary>
        private static Track Place(Mouth m, int by, out int i)
        {
            bool ramp = by >= 0; var t = ramp ? m.ramp : m.host; int n = Math.Abs(by); i = ramp == m.leaves ? n : t.Count - 1 - n; return t;
        }

        /// <summary>0 when the posts of both roads stand free with room to spare, more when they only just do, much when one stands on a road.</summary>
        private static double Bad(Plan plan, Mouth m, int by)
        {
            var t = Place(m, by, out int i); if (t.y[i] - plan.Ground(t, i) <= Pieces.kHigh) return 0;
            double off = plan.limits.Post(m.host, m.host.lanes), worst = 1e9; var right = V.Right(t.heading[i]);
            foreach (double x in off == 0 ? new[] { 0.0 } : new[] { 0, -off, off })
            {
                var q = t.p[i] + right * x;
                foreach (var low in plan.tracks)
                {
                    if (low == m.host || low == m.ramp) continue;
                    for (int j = 0; j < low.Count; j++)
                    {
                        if (Math.Abs(low.p[j].x - q.x) > 30 || Math.Abs(low.p[j].z - q.z) > 30 || low.y[j] > t.y[i] - 4) continue;
                        double aside = 0; int lanes = low.kind == Kind.Fixed ? low.lanes : plan.Lanes(low, low.Station(j), out aside, 5);
                        worst = Math.Min(worst, (low.p[j] + V.Right(low.heading[j]) * aside - q).Length - low.width / 2 - Math.Max(0, lanes - low.lanes) * plan.limits.lane / 2 - plan.limits.pillar);
                    }
                }
            }
            return worst >= 1.5 ? 0 : worst >= 0 ? 20 : 100 - worst;
        }

        /// <summary>Whether nothing else of the two roads is in the way: ramps that leave or join there, and bends that are none for a highway.</summary>
        private static bool Can(Plan plan, Mouth m, int by)
        {
            var t = by > 0 ? m.ramp : m.host; int n = Math.Abs(by); if (t.Count < n + 12) return false; Place(m, by, out int i);
            if (by > 0 && Math.Abs(t.heading[i] - t.heading[m.leaves ? 0 : t.Count - 1]) > kTurn) return false;
            double at = t.Station(i), end = by > 0 == m.leaves ? t.first : t.Last;
            foreach (var o in plan.mouths)
            {
                if (o == m) continue;
                if (o.host == t) { double s = o.station; if (Math.Abs(s - end) < Math.Abs(at - end) + kRoom) return false; }
                if (o.ramp == t && by > 0 && t.Length < n * t.step + 120) return false;
            }
            return true;
        }

        private static void Move(Plan plan, Mouth m, int by)
        {
            Track from = by > 0 ? m.ramp : m.host, to = by > 0 ? m.host : m.ramp; int n = Math.Abs(by); bool start = by > 0 == m.leaves; // the part is taken from the start of its road
            int a = start ? 0 : from.Count - 1 - n, b = start ? n : from.Count - 1; var part = from.Part(from.Station(a), from.Station(b));
            var rest = start ? from.Part(from.Station(n), from.Last) : from.Part(from.first, from.Station(from.Count - 1 - n));
            // It goes to the end of the other road where the two meet.
            double turn = start ? to.heading[to.Count - 1] - part.heading[0] : to.heading[0] - part.heading[part.Count - 1]; turn = Math.Round(turn / (2 * Math.PI)) * 2 * Math.PI;
            // The ends of the two are up to a step apart, so the part is measured out anew from the end that it goes on from.
            V end = start ? to.p[to.Count - 1] : to.p[0]; int side = start ? 0 : n; var far = new double[n + 1];
            var line = part.p.ToArray(); line[side] = end; if ((part.p[start ? 1 : n - 1] - end).Dot(part.p[start ? n : 0] - end) <= 0) line[start ? 1 : n - 1] = end;
            for (int i = 1; i <= n; i++) far[i] = far[i - 1] + (line[i] - line[i - 1]).Length;
            int steps = Math.Max(1, (int)Math.Round(far[n] / to.step)); var ys = part.y.ToArray(); ys[side] = start ? to.y[to.Count - 1] : to.y[0];
            Func<Func<int, double>, double[]> even = f => Enumerable.Range(0, steps + 1).Select(k => { double s = far[n] * k / steps; int i = 1; while (i < n && far[i] < s) i++; double u = far[i] - far[i - 1] < 1e-9 ? 1 : Math.Min(1, (s - far[i - 1]) / (far[i] - far[i - 1])); return f(i - 1) * (1 - u) + f(i) * u; }).ToArray();
            var x0 = even(i => line[i].x); var z0 = even(i => line[i].z); var y0 = even(i => ys[i]); var h = even(i => part.heading[i] + turn);
            var longer = to.Part(to.first, to.Last);
            longer.p = Joined(to.p, x0.Select((v, i) => new V(v, z0[i])).ToArray(), start); longer.heading = Joined(to.heading, h, start); longer.y = Joined(to.y, y0, start);
            if (to.floor != null) longer.floor = Joined(to.floor, y0, start);
            if (!start) longer.first = to.first - steps * to.step;
            foreach (var x in new[] { Tuple.Create(from, rest), Tuple.Create(to, longer) })
            {
                plan.tracks[plan.tracks.IndexOf(x.Item1)] = x.Item2;
                foreach (var o in plan.mouths) { if (o.host == x.Item1) o.host = x.Item2; if (o.ramp == x.Item1) o.ramp = x.Item2; }
            }
            m.station = m.leaves ? m.host.Last : m.host.first;
            var at = m.leaves ? m.ramp.p[0] : m.ramp.p[m.ramp.Count - 1]; plan.Join(at, 30, m.ramp.name, m.host.name);
        }

        /// <summary>after: the part follows the road; otherwise it comes before. The place where they meet is in both, and is kept once.</summary>
        private static T[] Joined<T>(T[] road, T[] part, bool after) => after ? road.Concat(part.Skip(1)).ToArray() : part.Take(part.Length - 1).Concat(road).ToArray();
    }
}
