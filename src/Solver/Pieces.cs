using System;
using System.Collections.Generic;
using System.Linq;

namespace RampSolver
{
    /// <summary>A place with its height.</summary>
    public struct P
    {
        public double x, y, z;
        public P(V v, double y) { x = v.x; this.y = y; z = v.z; }
        public V Flat => new V(x, z);
    }

    /// <summary>One road between two nodes as the game builds it: a curve with four points. Traffic of a one-way road runs from a to d.</summary>
    public sealed class Bit
    {
        public string track;
        public Kind kind;
        public int lanes;
        public bool twoWay;
        /// <summary>Part of a roundabout.</summary>
        public bool ring;
        public P a, b, c, d;
        /// <summary>Numbers of its nodes. The curve ends beside the node where a road gets a lane more or parts.</summary>
        public int from, to;
        public double length;
        /// <summary>Metres that the curve is beside the planned line at most.</summary>
        public double off;
        /// <summary>From border to border, with its extra lanes.</summary>
        public double width;
        /// <summary>Turning that may not be made where it arrives at its last node, and, on a two-way road, at its first.</summary>
        public Turning banTo, banFrom;
        public double Height(double t) { double u = 1 - t; return a.y * u * u * u + 3 * b.y * u * u * t + 3 * c.y * u * t * t + d.y * t * t * t; }
        /// <summary>The length of the curve on the map, which is what the game measures.</summary>
        public double Run() { double r = 0; V was = a.Flat; for (int i = 1; i <= 24; i++) { V q = At(i / 24.0); r += (q - was).Length; was = q; } return r; }
        public V At(double t) { double u = 1 - t, i = u * u * u, j = 3 * u * u * t, k = 3 * u * t * t, l = t * t * t; return new V(a.x * i + b.x * j + c.x * k + d.x * l, a.z * i + b.z * j + c.z * k + d.z * l); }
    }

    /// <summary>
    /// Cuts the lines of a finished plan into roads. Nodes are where ramps leave and join, where a lane begins or ends, and on bridges where a pillar
    /// can stand: the game puts pillars at the nodes, so none is over another road.
    /// </summary>
    public sealed class Pieces
    {
        public readonly List<Bit> bits = new List<Bit>();
        public readonly List<P> nodes = new List<P>();
        /// <summary>The nodes that get traffic lights.</summary>
        public readonly List<int> lights = new List<int>();
        internal const double kShortest = 24;
        private const double kLongest = 140, kSame = 13, kFit = 0.35;

        private sealed class Stop { public double s; public int node; }
        private readonly Plan m_Plan;
        public Plan plan => m_Plan;
        private readonly int m_Most;
        private readonly Dictionary<Track, List<Stop>> m_Stops = new Dictionary<Track, List<Stop>>();
        private readonly List<int> m_Into = new List<int>(); // a node that became part of another one

        /// <summary>most: the most lanes that a one-way highway of this city can have.</summary>
        public Pieces(Plan plan, int most = 5)
        {
            m_Plan = plan; m_Most = most; var roads = plan.tracks.Where(t => t.kind != Kind.Fixed).ToList();
            Handover.Slide(plan); roads = plan.tracks.Where(t => t.kind != Kind.Fixed).ToList();
            foreach (var t in roads) m_Stops[t] = new List<Stop>();
            Slide(plan);
            foreach (var m in plan.mouths)
            {
                int n = Node(); Put(m.ramp, m.leaves ? m.ramp.first : m.ramp.Last, n);
                Put(m.host, m.side == Side.On ? (m.leaves ? m.host.Last : m.host.first) : m.station, n);
            }
            Ends(roads);
            // Where a lane more begins or ends.
            foreach (var m in plan.mouths)
            {
                if (m.side == Side.On || m.host.kind == Kind.Ramp) continue;
                double s = m.station + (m.leaves ? -1 : 1) * m.extra;
                if (s > m.host.first + kShortest && s < m.host.Last - kShortest && !m_Stops[m.host].Any(x => Math.Abs(x.s - s) < kShortest)) Put(m.host, s, Node());
            }
            foreach (var t in roads) Cut(t);
            Places(); Rules();
        }

        private void Rules()
        {
            Func<V, int> at = v => { int n = 0; for (int i = 1; i < nodes.Count; i++) if ((nodes[i].Flat - v).Length < (nodes[n].Flat - v).Length) n = i; return n; };
            foreach (var v in m_Plan.lights) lights.Add(at(v));
            foreach (var x in m_Plan.bans)
            {
                int n = at(x.at); Func<V, bool> same = way => x.heading == null || way.Dot(V.Along(x.heading.Value)) > 0;
                foreach (var b in bits.Where(b => b.track == x.track)) { if (b.to == n && same(b.d.Flat - b.c.Flat)) b.banTo |= x.turns; if (b.twoWay && b.from == n && same(b.a.Flat - b.b.Flat)) b.banFrom |= x.turns; }
            }
        }

        private static Turning Mirrored(Turning t) => t & Turning.Straight | ((t & Turning.Left) != 0 ? Turning.Right : 0) | ((t & Turning.Right) != 0 ? Turning.Left : 0);

        /// <summary>The node where an extra lane begins or ends has a pillar too. Where one cannot stand there, the lane is made a little shorter or longer.</summary>
        private static void Slide(Plan plan)
        {
            foreach (var m in plan.mouths) m.extra = plan.limits.extra; plan.Mate();
            foreach (var g in plan.mouths.Where(m => m.side != Side.On && m.host.kind != Kind.Ramp && m.host.kind != Kind.Fixed).GroupBy(m => m.host).OrderBy(g => g.Key.y.Max()))
            {
                var t = g.Key; bool[] free = Solver.Free(plan, t, false), wide = Solver.Free(plan, t, true);
                foreach (var m in g.Where(m => m.mate == null))
                {
                    int way = m.leaves ? -1 : 1; double best = m.extra, least = 1e9;
                    for (double by = 0; by <= Math.Max(30, m.extra * 0.4); by += t.step)
                        foreach (int side in new[] { 1, -1 })
                        {
                            double x = m.extra + side * by; if (x < 40) continue; int i = t.Index(m.station + way * x); if (i <= 0 || i >= t.Count - 1) continue;
                            x = (t.Station(i) - m.station) * way; bool high = t.y[i] - plan.Ground(t, i) > kHigh;
                            double bad = by + (!high || wide[i] ? 0 : free[i] ? 100 : 1000); if (bad < least - 0.01) { least = bad; best = by == 0 && bad == 0 ? m.extra : x; }
                        }
                    m.extra = best;
                }
            }
        }

        private int Node() { m_Into.Add(m_Into.Count); return m_Into.Count - 1; }
        private int Root(int n) { while (m_Into[n] != n) n = m_Into[n]; return n; }

        /// <summary>Puts a node on a track, or joins it to the one that is there already.</summary>
        private void Put(Track t, double s, int node)
        {
            // The seam of a ring is no real place: it is taken out later, so nothing may be joined to it.
            if (t.level) s = Math.Max(t.first + 0.01, Math.Min(t.Last - 0.01, s));
            var near = m_Stops[t].FirstOrDefault(x => Math.Abs(x.s - s) < kSame && !(t.level && (x.s <= t.first || x.s >= t.Last)));
            if (near != null) { m_Into[Root(node)] = Root(near.node); return; }
            m_Stops[t].Add(new Stop { s = s, node = node });
        }

        /// <summary>The ends that no ramp's mouth has given a node: they meet other ends, or stand on another road.</summary>
        private void Ends(List<Track> roads)
        {
            var open = new List<Tuple<Track, bool>>();
            foreach (var t in roads) foreach (bool start in new[] { true, false }) if (!m_Stops[t].Any(x => Math.Abs(x.s - (start ? t.first : t.Last)) < 1)) open.Add(Tuple.Create(t, start));
            foreach (var e in open)
            {
                var t = e.Item1; var at = t.p[e.Item2 ? 0 : t.Count - 1]; int n = Node(); double s = e.Item2 ? t.first : t.Last;
                m_Stops[t].Add(new Stop { s = s, node = n });
                foreach (var o in roads)
                {
                    if (o == t && !t.level || o != t && !m_Plan.joints.Any(j => j.Has(t, o) && (j.at - at).Length < j.reach + 5)) continue;
                    if (o == t) { if (!e.Item2) m_Into[Root(n)] = Root(m_Stops[t].First(x => Math.Abs(x.s - t.first) < 1).node); continue; } // a ring closes
                    bool end = false;
                    if (!o.level) foreach (var x in m_Stops[o]) if ((x.s < o.first + 1 || x.s > o.Last - 1) && (o.At(x.s, out _) - at).Length < kSame) { m_Into[Root(n)] = Root(x.node); end = true; }
                    if (end || t.kind == Kind.Main && o.kind == Kind.Main) continue;
                    int k = 0; for (int i = 1; i < o.Count; i++) if ((o.p[i] - at).Length < (o.p[k] - at).Length) k = i;
                    double there = o.Station(k) + (at - o.p[k]).Dot(V.Along(o.heading[k]));
                    if ((o.At(there, out _) - at).Length < o.width / 2 + 3 && (o.level || there > o.first + kSame && there < o.Last - kSame)) Put(o, there, n);
                }
            }
        }

        private void Cut(Track t)
        {
            var stops = m_Stops[t].OrderBy(x => x.s).ToList(); var free = Solver.Free(m_Plan, t, false); var wide = Solver.Free(m_Plan, t, true);
            if (t.level && stops.Count > 2)
            {
                // A ring has no beginning: it starts at the first road that meets it.
                stops.RemoveAt(stops.Count - 1); stops.RemoveAt(0); int at = t.Index(stops[0].s), n = t.Count - 1; double by = stops[0].s; var was = free; var was2 = wide;
                t = t.Turned(at); free = Enumerable.Range(0, n + 1).Select(i => was[(at + i) % n]).ToArray(); wide = Enumerable.Range(0, n + 1).Select(i => was2[(at + i) % n]).ToArray();
                foreach (var x in stops) x.s -= by; stops.Add(new Stop { s = t.Last, node = stops[0].node });
            }
            for (int i = 0; i + 1 < stops.Count; i++)
            {
                double a = stops[i].s, b = stops[i + 1].s; int n = stops[i].node; double right; int lanes = m_Plan.Lanes(t, (a + b) / 2, out right, m_Most);
                if (b - a <= 1) continue;
                // Beside a ramp, until the two are apart, a road stays one piece: the game makes that stretch one surface.
                double early = kShortest, late = kShortest;
                foreach (var m in m_Plan.mouths)
                {
                    double from = m.host == t && m.side != Side.On ? m.station : m.ramp == t && m.side != Side.On ? m.leaves ? t.first : t.Last : 1e9; if (from > 1e8) continue;
                    if (m.leaves && Math.Abs(from - a) < 2) early = Math.Max(early, m_Plan.Beside(m));
                    if (!m.leaves && Math.Abs(from - b) < 2) late = Math.Max(late, m_Plan.Beside(m));
                }
                var cuts = Simple(t, a, b, right, wide, early, late) ?? Search(t, a, b, right, free, wide, early, late);
                foreach (double cut in cuts)
                {
                    int next = cut == b ? stops[i + 1].node : Node();
                    bits.Add(Make(t, a, cut, right, lanes, n, next)); n = next; a = cut;
                }
            }
        }

        /// <summary>Always the longest piece that is good, or null where that leads nowhere. The last cut is the end.</summary>
        private List<double> Simple(Track t, double a, double b, double right, bool[] wide, double early, double late)
        {
            var r = new List<double>(); double least = a + early, end = late > kShortest ? b - late : b;
            while (!(b - a < kLongest && Good(t, a, b, right, wide, true)))
            {
                double cut = Grid(t, Math.Min(a + kLongest, end - (end == b ? kShortest : 0)));
                while (cut >= least && !Good(t, a, cut, right, wide, false)) cut -= t.step;
                if (cut < least) return null;
                r.Add(cut); a = cut; least = a + kShortest;
            }
            r.Add(b); return r;
        }

        /// <summary>
        /// The best of all ways to cut a stretch, where no simple one will do. A pillar on a road is by far the worst, and the game puts one in the middle
        /// of a bridge piece that is too long; then come lines that are off, pillars right beside a road, and short pieces.
        /// </summary>
        private List<double> Search(Track t, double a, double b, double right, bool[] free, bool[] wide, double early, double late)
        {
            const double kLeast = 16, kOnRoad = 25;
            var at = new List<double> { a }; for (double s = Grid(t, a + kLeast) + t.step; s < b - kLeast + 0.01; s += t.step) if (s >= a + kLeast) at.Add(s);
            at.Add(b); int last = at.Count - 1; var cost = Enumerable.Repeat(1e9, at.Count).ToArray(); var from = new int[at.Count]; cost[0] = 0;
            for (int j = 1; j <= last; j++)
            {
                int k = t.Index(at[j]); double end = j == last || t.y[k] - m_Plan.Ground(t, k) <= kHigh || wide[k] ? 0 : free[k] ? 1.5 : kOnRoad;
                for (int i = j - 1; i >= 0; i--)
                {
                    double s = at[i], l = at[j] - s; if (l > kLongest && !(i == 0 && j == last && l < kLongest * 1.4)) break; if (l < kLeast && last > 1) continue;
                    double c = cost[i] + end + 0.2 + (l < kShortest ? 2.5 : l < 45 ? 0.6 : 0) + (l > kLongest ? 1 : 0) + (i == 0 && j < last && l < early - 0.01 || j == last && i > 0 && l < late - 0.01 ? 8 : 0);
                    if (c >= cost[j]) continue;
                    var bit = Make(t, s, at[j], right, 1, 0, 0); c += bit.off < kFit ? 0 : bit.off + (bit.off > 1.2 ? 9 : 0);
                    if (c < cost[j] && l > m_Plan.limits.bridge * 0.8 && High(t, s, at[j]))
                    {
                        double run = bit.Run(); int parts = PostList.Cuts(run, m_Plan.limits.bridge);
                        for (int q = 1; q < parts; q++) { int x = t.Index(s + l * q / parts); c += t.y[x] - m_Plan.Ground(t, x) <= kHigh ? 0.5 : wide[x] ? 1 : free[x] ? 3 : kOnRoad; }
                    }
                    if (c < cost[j]) { cost[j] = c; from[j] = i; }
                }
            }
            var r = new List<double>(); for (int j = last; j > 0; j = from[j]) r.Insert(0, at[j]); return r;
        }

        private bool High(Track t, double a, double b)
        {
            for (int x = t.Index(a), k = t.Index(b); x <= k; x++) if (t.y[x] - m_Plan.Ground(t, x) > kHigh) return true;
            return false;
        }

        /// <summary>Below this height above the land a road has no pillars.</summary>
        internal const double kHigh = 3;

        /// <summary>The place of the line before a distance: where a pillar can stand is known for those.</summary>
        private static double Grid(Track t, double s) => t.first + Math.Floor((s - t.first) / t.step + 1e-6) * t.step;

        /// <summary>A piece from a to b follows the line closely, is not too long for a bridge, and ends where a pillar can stand.</summary>
        private bool Good(Track t, double a, double b, double right, bool[] free, bool last)
        {
            int k = t.Index(b); bool high = High(t, a, b);
            if (high && b - a > m_Plan.limits.bridge + 1) return false;
            if (!last && t.y[k] - m_Plan.Ground(t, k) > kHigh && !free[k]) return false;
            var bit = Make(t, a, b, right, 1, 0, 0); return bit.off < Math.Max(kFit, last ? t.loose : 0) && !(high && PostList.Cuts(bit.Run(), m_Plan.limits.bridge) > 1);
        }

        private Bit Make(Track t, double a, double b, double right, int lanes, int from, int to)
        {
            var bit = new Bit { track = t.name, kind = t.kind, lanes = lanes, twoWay = t.twoWay, ring = t.level, from = from, to = to, length = b - a, width = t.width + Math.Max(0, lanes - t.lanes) * m_Plan.limits.lane };
            double h0, h1; V p = t.Beside(a, right, out h0), q = t.Beside(b, right, out h1); double l = b - a;
            // As long as the line itself where it is moved to the side of a bend.
            double k = 0; int n = Math.Max(4, (int)(l / 5)); V was = p; for (int i = 1; i <= n; i++) { var x = t.Beside(a + l * i / n, right, out _); k += (x - was).Length; was = x; }
            k /= 3; double turn = Math.Abs(Track.Wrap(h1 - h0)); if (turn > 0.2 && turn < 2.6) k *= 4 * Math.Tan(turn / 4) / turn; // the handles of a round bend
            double y0 = t.Height(a), y1 = t.Height(b), s0 = Slope(t, a), s1 = Slope(t, b);
            bit.a = new P(p, y0); bit.d = new P(q, y1); bit.b = new P(p + V.Along(h0) * k, y0 + s0 * k); bit.c = new P(q - V.Along(h1) * k, y1 - s1 * k);
            for (int i = 1; i < 6; i++) { double best = 1e9; var c = bit.At(i / 6.0); for (int j = -4; j <= 4; j++) best = Math.Min(best, (t.Beside(a + l * Math.Max(0, Math.Min(1, i / 6.0 + j * 0.01)), right, out _) - c).Length); bit.off = Math.Max(bit.off, best); }
            return bit;
        }

        /// <summary>
        /// The slope of a road at a place, one for the pieces on both sides of a node. Where a ramp leaves or joins it is that of the road there: a slope
        /// that begins or ends right at a joint gives an ugly surface.
        /// </summary>
        private double Slope(Track t, double s)
        {
            double near = t.step * 2;
            if (!t.level && (s < t.first + 1 || s > t.Last - 1))
            {
                bool leaves = s < t.first + 1;
                foreach (var m in m_Plan.mouths) if (m.ramp == t && m.leaves == leaves && !m.host.level && (m.side != Side.On || t.kind == Kind.Ramp && m.host.kind != Kind.Ramp)) return Slope(m.host, m.side == Side.On ? (m.leaves ? m.host.Last : m.host.first) : m.station);
            }
            double a = Math.Max(t.first, s - near), b = Math.Min(t.Last, s + near); return (t.Height(b) - t.Height(a)) / (b - a);
        }

        /// <summary>Numbers the nodes from 0. Each is in the middle of the ends that meet there, except on a road that carries on, whose line it is on.</summary>
        private void Places()
        {
            var number = new Dictionary<int, int>(); var ends = new List<List<P>>(); var through = new List<List<P>>();
            Func<int, P, bool, int> Give = (n, at, main) => { n = Root(n); int k; if (!number.TryGetValue(n, out k)) { number[n] = k = ends.Count; ends.Add(new List<P>()); through.Add(new List<P>()); } (main ? through : ends)[k].Add(at); return k; };
            foreach (var b in bits) { b.from = Give(b.from, b.a, b.kind == Kind.Road); b.to = Give(b.to, b.d, b.kind == Kind.Road); }
            for (int k = 0; k < ends.Count; k++) { var l = through[k].Count > 1 ? through[k] : ends[k].Concat(through[k]).ToList(); nodes.Add(new P(new V(l.Average(p => p.x), l.Average(p => p.z)), l.Average(p => p.y))); }
            // A ramp that ends at a normal road ends in its middle.
            Func<Bit, P, bool> beside = (b, p) => m_Plan.joints.Any(j => j.beside && Array.IndexOf(j.names, b.track) >= 0 && (j.at - p.Flat).Length < j.reach);
            foreach (var b in bits) if (b.kind == Kind.Ramp) { if (through[b.from].Count > 1 && !beside(b, b.a)) b.a = nodes[b.from]; if (through[b.to].Count > 1 && !beside(b, b.d)) b.d = nodes[b.to]; }
        }

        /// <summary>For traffic on the left: everything back out of the mirror.</summary>
        public void Mirror()
        {
            Func<P, P> f = p => new P(new V(-p.x, p.z), p.y);
            foreach (var b in bits) { b.a = f(b.a); b.b = f(b.b); b.c = f(b.c); b.d = f(b.d); b.banTo = Mirrored(b.banTo); b.banFrom = Mirrored(b.banFrom); }
            for (int i = 0; i < nodes.Count; i++) nodes[i] = f(nodes[i]);
        }

        /// <summary>Whether traffic gets from one road to another. The names are those of tracks; a two-way road can be driven both ways.</summary>
        public bool Drives(string from, string to, bool toEnd = true)
        {
            var seen = new HashSet<int>(); var next = new Queue<int>();
            var first = bits.Where(b => b.track == from).ToList(); if (first.Count == 0) return false;
            next.Enqueue(first[0].from); seen.Add(first[0].from);
            while (next.Count > 0) { int n = next.Dequeue(); foreach (var b in bits) { if (b.from == n && seen.Add(b.to)) next.Enqueue(b.to); if (b.twoWay && b.to == n && seen.Add(b.from)) next.Enqueue(b.from); } }
            var last = bits.Last(b => b.track == to); return seen.Contains(last.to);
        }
    }
}
