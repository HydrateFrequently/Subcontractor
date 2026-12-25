using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>Where two tracks of a plan come closer than their widths: one surface, or one over the other.</summary>
    public sealed class Meeting
    {
        public Track a, b;
        /// <summary>Places of a and b beside each other.</summary>
        public int[] ia, ib;
        public bool same, aOver;
        public V at;
        /// <summary>Metres of each track inside the meeting.</summary>
        public double alongA, alongB;
        public Track Over => aOver ? a : b;
        public Track Under => aOver ? b : a;
    }

    /// <summary>
    /// Heights: the lowest ones that keep every slope and every clearance. Each demand only ever pushes a road up, so pushing until nothing moves gives
    /// the lowest answer. When it never stops, some roads demand of each other to be higher, and the place where it was still pushing says which.
    /// </summary>
    public static class Levels
    {
        /// <summary>Heights are smoothed over this many metres to both sides, and the demands are widened by as much, so that they hold afterwards.</summary>
        private const double kSmooth = 15;

        /// <summary>Finds the meetings of a finished plan anew, after its lines changed.</summary>
        public static void Again(Plan plan)
        {
            plan.meetings = Meetings(plan);
            foreach (var x in plan.meetings) x.aOver = x.a.y[x.ia[x.ia.Length / 2]] > x.b.y[x.ib[x.ib.Length / 2]];
        }

        public static List<Meeting> Meetings(Plan plan)
        {
            var r = new List<Meeting>(); var all = plan.tracks;
            var box = all.Select(t => new[] { t.p.Min(q => q.x), t.p.Min(q => q.z), t.p.Max(q => q.x), t.p.Max(q => q.z) }).ToArray();
            for (int i = 0; i < all.Count; i++)
                for (int j = 0; j < i; j++)
                {
                    Track a = all[i], b = all[j]; double near = (a.width + b.width) / 2 + 1.5;
                    if (box[i][0] > box[j][2] + near || box[j][0] > box[i][2] + near || box[i][1] > box[j][3] + near || box[j][1] > box[i][3] + near) continue;
                    if (a.kind == Kind.Fixed && b.kind == Kind.Fixed) continue;
                    Pair(plan, a, b, near, r);
                }
            return r;
        }

        private static void Pair(Plan plan, Track a, Track b, double near, List<Meeting> to)
        {
            // Buckets of b, as wide as the reach.
            double cell = Math.Max(near, b.step) + 0.01; var grid = new Dictionary<long, List<int>>();
            Func<int, int, long> Key = (x, z) => ((long)x << 32) ^ (uint)z;
            Func<double, int> Cell = v => (int)Math.Floor(v / cell);
            for (int k = 0; k < b.Count; k++) { long key = Key(Cell(b.p[k].x), Cell(b.p[k].z)); List<int> l; if (!grid.TryGetValue(key, out l)) grid[key] = l = new List<int>(); l.Add(k); }
            var ia = new List<int>(); var ib = new List<int>();
            Action Close = () =>
            {
                if (ia.Count == 0) return;
                var m = new Meeting { a = a, b = b, ia = ia.ToArray(), ib = ib.ToArray(), at = a.p[ia[ia.Count / 2]] };
                m.alongA = ia.Count * a.step; m.alongB = (ib.Max() - ib.Min() + 1) * b.step;
                foreach (var g in plan.joints)
                    if (g.Has(a, b) && ia.Any(i => (a.p[i] - g.at).Length < g.reach)) { m.same = true; break; }
                to.Add(m); ia.Clear(); ib.Clear();
            };
            for (int i = 0; i < a.Count; i++)
            {
                int cx = Cell(a.p[i].x), cz = Cell(a.p[i].z), best = -1; double least = near * near;
                for (int x = cx - 1; x <= cx + 1; x++) for (int z = cz - 1; z <= cz + 1; z++)
                    if (grid.TryGetValue(Key(x, z), out var l)) foreach (int k in l) { var d = a.p[i] - b.p[k]; double q = d.Dot(d); if (q < least) { least = q; best = k; } }
                // A track may meet the same other one twice in a row, at places far apart along it: two meetings.
                if (best < 0) Close(); else { if (ib.Count > 0 && Math.Abs(best - ib[ib.Count - 1]) * b.step > 60) Close(); ia.Add(i); ib.Add(best); }
            }
            Close();
        }

        /// <summary>Decides who passes over whom by rank, and tries the other way where that gives nothing or is lower. Null and a reason when nothing fits.</summary>
        public static string Solve(Plan plan, int flips)
        {
            var zones = plan.meetings = Meetings(plan);
            foreach (var m in zones)
            {
                double ra = plan.Rank(m.a, m.ia[m.ia.Length / 2]), rb = plan.Rank(m.b, m.ib[m.ib.Length / 2]);
                m.aOver = ra > rb;
            }
            string why = Heights(plan); double cost = why == null ? Cost(plan) : 1e12;
            if (flips > 0)
                for (int sweep = 0; sweep < flips; sweep++)
                {
                    bool better = false;
                    foreach (var m in zones)
                    {
                        if (m.same || plan.locked.Contains(m.a.name + "/" + m.b.name) || plan.locked.Contains(m.b.name + "/" + m.a.name)) continue;
                        m.aOver = !m.aOver;
                        string w = Heights(plan); double c = w == null ? Cost(plan) : 1e12;
                        if (c < cost - 1) { cost = c; why = null; better = true; } else m.aOver = !m.aOver;
                    }
                    if (!better) break;
                }
            string last = Heights(plan);
            if (last != null) return why ?? last;
            Smooth(plan);
            return null;
        }

        /// <summary>Metres of height, added up along every road.</summary>
        private static double Cost(Plan plan) { double c = 0; foreach (var t in plan.tracks) for (int i = 0; i < t.Count; i++) c += Math.Abs(t.y[i] - plan.Ground(t, i)) * t.step; return c; }

        private static string Heights(Plan plan)
        {
            foreach (var t in plan.tracks)
            {
                if (t.kind == Kind.Fixed) continue;
                if (t.y == null || t.y.Length != t.Count) t.y = new double[t.Count];
                for (int i = 0; i < t.Count; i++) t.y[i] = plan.Floor(t, i);
            }
            string pushed = null, high = null; double most = 0; V where = new V();
            for (int turn = 0; turn < 500; turn++)
            {
                double moved = 0;
                foreach (var m in plan.meetings)
                {
                    double[] a = m.a.y, b = m.b.y; double before = moved;
                    if (m.same)
                        for (int k = 0; k < m.ia.Length; k++)
                        {
                            double h = Math.Max(a[m.ia[k]], b[m.ib[k]]);
                            moved = Math.Max(moved, Lift(m.a, m.ia[k], h)); moved = Math.Max(moved, Lift(m.b, m.ib[k], h));
                        }
                    else
                    {
                        Track up = m.Over, low = m.Under; int[] iu = m.aOver ? m.ia : m.ib, il = m.aOver ? m.ib : m.ia;
                        int wide = (int)Math.Ceiling(kSmooth / low.step), more = (int)Math.Ceiling(kSmooth / up.step);
                        double top = -1e9; for (int i = Math.Max(0, il.Min() - wide), e = Math.Min(low.Count - 1, il.Max() + wide); i <= e; i++) top = Math.Max(top, low.y[i]);
                        top += plan.Clear(low, up);
                        if (up.kind == Kind.Fixed) { if (iu.Min(i => up.y[i]) < top - 0.05) return FormattableString.Invariant($"{low.name} does not fit under {up.name} at {m.at}: {top - iu.Min(i => up.y[i]):0.0} m too high"); }
                        else for (int i = Math.Max(0, iu.Min() - more), e = Math.Min(up.Count - 1, iu.Max() + more); i <= e; i++) moved = Math.Max(moved, Lift(up, i, top));
                    }
                    if (moved > before) { pushed = m.same ? $"{m.a.name} and {m.b.name} have to be level" : $"{m.Over.name} has to pass over {m.Under.name}"; where = m.at; }
                }
                foreach (var m in plan.meetings) if (Joint(m)) { double up = OneKind(plan, m); if (up > 0) { moved = Math.Max(moved, up); pushed = $"{m.a.name} and {m.b.name} have to join on the ground or on a bridge"; where = m.at; } }
                foreach (var t in plan.tracks)
                {
                    if (t.kind == Kind.Fixed) continue;
                    double g = plan.Slope(t) * t.step;
                    for (int i = 1; i < t.Count; i++) if (t.y[i] < t.y[i - 1] - g) t.y[i] = t.y[i - 1] - g;
                    for (int i = t.Count - 2; i >= 0; i--) if (t.y[i] < t.y[i + 1] - g) t.y[i] = t.y[i + 1] - g;
                }
                foreach (var t in plan.tracks) if (t.kind == Kind.Fixed && t.floor != null) { t.floor = null; return $"{t.name} would have to be raised: {pushed} at {where}"; }
                if (moved < 0.01)
                {
                    foreach (var t in plan.tracks) for (int i = 0; i < t.Count; i++) if (t.kind != Kind.Fixed && t.y[i] - plan.Ground(t, i) > plan.highest && plan.Counts(t, i)) return FormattableString.Invariant($"{t.name} is {t.y[i] - plan.Ground(t, i):0} m above the ground at {t.p[i]}, and {plan.highest:0} m is the most");
                    return null;
                }
                foreach (var t in plan.tracks) if (t.kind != Kind.Fixed) for (int i = 0; i < t.Count; i++) { double d = t.y[i] - plan.Floor(t, i); if (d > most && plan.Counts(t, i)) { most = d; high = $"{t.name} is already {d:0} m above the ground at {t.p[i]}"; } }
                if (most > plan.highest + 15) break; most = 0;
            }
            return $"too steep to fit: {pushed} at {where}, and there is no room to climb{(high == null ? "" : ": " + high)}";
        }

        /// <summary>A new ramp beside the highway or ramp that it leaves or joins.</summary>
        private static bool Joint(Meeting m) => m.same && !m.a.level && !m.b.level && m.a.floor == null && m.b.floor == null && (m.a.kind == Kind.Ramp || m.b.kind == Kind.Ramp) && m.a.kind != Kind.Fixed && m.b.kind != Kind.Fixed && m.a.kind != Kind.Road && m.b.kind != Kind.Road;

        /// <summary>
        /// The game cuts a road where it goes from the ground onto a bridge or into a cutting: 2, 4 and 12 m above or below the land. It refuses a joint
        /// with such a cut in the stretch where the two are one surface (seen in its test city on 2026-12-25). So that stretch lies on the ground, or is
        /// lifted until all of it is a bridge. See Limits.Beside.
        /// </summary>
        private static double OneKind(Plan plan, Meeting m)
        {
            // The land is known every 40 m only, so where it is uneven the real one can lie higher or lower than this by about a metre.
            double kGround = plan.Uneven ? 0.8 : 1.2, kBridge = plan.Uneven ? 5.5 : 5, lo = 1e9, hi = -1e9; int[] ra = Stretch(plan, m, m.a, m.b, m.ia), rb = Stretch(plan, m, m.b, m.a, m.ib);
            foreach (bool a in new[] { true, false })
            {
                Track t = a ? m.a : m.b; var r = a ? ra : rb;
                for (int i = r[0]; i <= r[1]; i++) { double y = t.y[i] - plan.Ground(t, i); lo = Math.Min(lo, y); hi = Math.Max(hi, y); }
            }
            double least = hi <= kGround ? -kGround : kBridge; if (lo >= least || hi <= -kBridge && lo > -11.5) return 0;
            double moved = 0;
            foreach (bool a in new[] { true, false })
            {
                Track t = a ? m.a : m.b; var r = a ? ra : rb;
                for (int i = r[0]; i <= r[1]; i++) moved = Math.Max(moved, Lift(t, i, plan.Ground(t, i) + least));
            }
            return moved;
        }

        /// <summary>The part of a road that has to stay of one kind at a joint: where the two are one surface, and on until their borders have met.</summary>
        private static int[] Stretch(Plan plan, Meeting m, Track t, Track other, int[] at)
        {
            int more = (int)(10 / t.step), a = at.Min() - more, b = at.Max() + more;
            foreach (var x in plan.mouths)
            {
                if (x.side == Side.On || !(x.ramp == t && x.host == other || x.host == t && x.ramp == other)) continue;
                double s = x.host == t ? x.station : x.leaves ? t.first : t.Last, far = plan.Beside(x); int i = t.Index(s), k = t.Index(s + (x.leaves ? far : -far));
                if (i < a - 2 || i > b + 2) continue; a = Math.Min(a, k); b = Math.Max(b, k);
            }
            return new[] { Math.Max(0, a), Math.Min(t.Count - 1, b) };
        }

        private static double Lift(Track t, int i, double h)
        {
            double d = h - t.y[i];
            if (d <= 0) return 0;
            if (t.kind == Kind.Fixed) { if (d > 0.05) t.floor = t.y; return 0; } // noted, and answered after this round
            t.y[i] = h;
            return d;
        }

        /// <summary>Slopes begin and end gradually. Where roads are one surface they stay level with each other.</summary>
        private static void Smooth(Plan plan)
        {
            foreach (var t in plan.tracks)
            {
                if (t.kind == Kind.Fixed) continue;
                int w = Math.Max(1, (int)Math.Round(kSmooth / t.step)); var y = new double[t.Count];
                for (int i = 0; i < t.Count; i++)
                {
                    // At its ends the window gets narrower on both sides, so that the end itself stays.
                    int k = Math.Min(w, Math.Min(i, t.Count - 1 - i)); double s = 0;
                    for (int j = i - k; j <= i + k; j++) s += t.y[j];
                    y[i] = s / (2 * k + 1);
                }
                t.y = y;
            }
            // Where roads are one surface, the one that carries on leads: a highway before a ramp, and a ramp that others fork from before those.
            // What that moves the other one by fades out along it, so that it gets no step where they part.
            var same = plan.meetings.Where(m => m.same && m.a.kind != Kind.Fixed && m.b.kind != Kind.Fixed).ToList();
            foreach (var t in plan.tracks.OrderBy(t => Depth(plan, t, 0)))
            {
                if (t.kind == Kind.Fixed) continue;
                var by = new double[t.Count]; var set = new bool[t.Count]; bool any = false;
                foreach (var m in same)
                {
                    if (m.a != t && m.b != t) continue;
                    Track lead = m.a == t ? m.b : m.a; if (plan.Leads(t, lead)) continue;
                    int[] il = m.a == t ? m.ib : m.ia, io = m.a == t ? m.ia : m.ib; int from = Math.Max(0, il.Min() - 2), to = Math.Min(lead.Count - 1, il.Max() + 2);
                    for (int i = io.Min(), e = io.Max(); i <= e; i++)
                    {
                        if (set[i]) continue;
                        int n = from; for (int k = from; k <= to; k++) if ((lead.p[k] - t.p[i]).Length < (lead.p[n] - t.p[i]).Length) n = k;
                        by[i] = lead.Height(lead.Station(n) + (t.p[i] - lead.p[n]).Dot(V.Along(lead.heading[n]))) - t.y[i]; set[i] = any = true;
                    }
                }
                if (!any) continue;
                var last = new int[t.Count]; for (int i = 0, l = -1; i < t.Count; i++) { if (set[i]) l = i; last[i] = l; }
                for (int i = t.Count - 1, next = -1; i >= 0; i--)
                {
                    if (set[i]) { next = i; continue; }
                    double before = last[i] < 0 ? 0 : by[last[i]] * Math.Max(0, 1 - (i - last[i]) * t.step / kFade), after = next < 0 ? 0 : by[next] * Math.Max(0, 1 - (next - i) * t.step / kFade);
                    t.y[i] += last[i] >= 0 && next >= 0 && (next - last[i]) * t.step < kFade ? by[last[i]] + (by[next] - by[last[i]]) * (i - last[i]) / (next - last[i]) : before + after;
                }
                for (int i = 0; i < t.Count; i++) if (set[i]) t.y[i] += by[i];
            }
        }

        private const double kFade = 80;

        /// <summary>Highways first, then normal roads, then ramps, and those that fork from another ramp after it.</summary>
        private static int Depth(Plan plan, Track t, int deep)
        {
            if (t.kind == Kind.Main) return 0; if (t.kind == Kind.Road) return 1; int r = 2;
            if (deep < 5) foreach (var m in plan.mouths) if (m.ramp == t && m.side != Side.On && m.host.kind == Kind.Ramp) r = Math.Max(r, 1 + Depth(plan, m.host, deep + 1));
            return r;
        }
    }
}
