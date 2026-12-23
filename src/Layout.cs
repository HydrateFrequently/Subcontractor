using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Reads the shape of a ready-made interchange from its roads: its open ends, which ends belong together as one road, whether traffic
    /// has to weave, and which ways through it are missing. Only the shape counts, not the name, so it works for downloads too.
    /// No game types, so it can be tested outside the game.
    /// </summary>
    public sealed class Layout
    {
        public sealed class Piece
        {
            public Bezier4x3 curve;
            /// <summary>Numbers of the nodes at its start and end. Below 0: none given.</summary>
            public int2 nodes = new int2(-1, -1);
            /// <summary>highway: highway rules. oneway: traffic runs only from the start to the end.</summary>
            public bool highway, oneway;
            public int lanes = 2;
            public float width = 16f;
            /// <summary>Part of a roundabout.</summary>
            public bool ring;
            public float Length => MathUtils.Length(curve.xz);
        }

        public sealed class End
        {
            public int piece, node;
            public bool start;
            public float3 at;
            /// <summary>Away from the interchange, length 1.</summary>
            public float2 dir;
            /// <summary>1: traffic leaves the interchange here, -1: it comes in, 0: both ways.</summary>
            public int flow;
        }

        /// <summary>One road that leaves the interchange: a two-way road, or the two carriageways of a highway.</summary>
        public sealed class Arm
        {
            public End leave, enter; // the same end for a two-way road
            public bool highway;
            public int lanes;
            public bool Pair => leave != enter;
            /// <summary>A real highway: two carriageways. The game draws the smaller road of a dumbbell or partial cloverleaf as a two-way highway.</summary>
            public bool Fast => highway && Pair;
            public float2 At => (leave.at.xz + enter.at.xz) / 2f;
            public float2 Dir => math.normalize(leave.dir + enter.dir);
            public float Y => (leave.at.y + enter.at.y) / 2f;
            public float Gap => math.distance(leave.at.xz, enter.at.xz);
        }

        /// <summary>One way to lay the existing highway through the interchange: it comes in at one arm and goes on at the other.</summary>
        public sealed class Through
        {
            public Arm a, b;
            public List<Arm> others;
            /// <summary>From b to a.</summary>
            public float2 Axis => math.normalize(a.At - b.At);
            /// <summary>Where the other road crosses the highway, or the middle.</summary>
            public float2 centre;
        }

        /// <summary>Shorter than this between an entry and the next exit is weaving (the guide: at least 500 m).</summary>
        public const float WeaveLength = 500f;
        private const float kPairAcross = 70f, kPairAlong = 60f, kRing = 400f;

        public readonly List<Piece> pieces;
        public readonly List<float3> nodes = new List<float3>();
        public readonly List<End> ends = new List<End>();
        public readonly List<Arm> arms = new List<Arm>();
        /// <summary>Ends that belong to no whole road: a single carriageway without its opposite.</summary>
        public readonly List<End> loose = new List<End>();
        private readonly List<int>[] m_Out, m_In;

        public Layout(List<Piece> all)
        {
            pieces = all;
            // The same node: the same number, or the same place. The game takes the middle of the ends that share a number.
            var byNumber = new Dictionary<int, (float3 sum, int n)>();
            // Lambdas and not local functions: the tests compile this with mcs, which has none.
            Action<int, float3> add = (i, p) => { if (i >= 0) { byNumber.TryGetValue(i, out var o); byNumber[i] = (o.sum + p, o.n + 1); } };
            foreach (var p in all) { add(p.nodes.x, p.curve.a); add(p.nodes.y, p.curve.d); }
            var known = new Dictionary<int, int>();
            Func<int, float3, int> node = (i, p) =>
            {
                if (i >= 0 && known.TryGetValue(i, out int k)) return k;
                if (i >= 0) p = byNumber[i].sum / byNumber[i].n;
                k = nodes.FindIndex(q => math.distance(p, q) < 0.5f);
                if (k < 0) { k = nodes.Count; nodes.Add(p); }
                if (i >= 0) known[i] = k;
                return k;
            };
            foreach (var p in all) p.nodes = new int2(node(p.nodes.x, p.curve.a), node(p.nodes.y, p.curve.d));

            var uses = new int[nodes.Count];
            m_Out = nodes.Select(_ => new List<int>()).ToArray();
            m_In = nodes.Select(_ => new List<int>()).ToArray();
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                uses[p.nodes.x]++; uses[p.nodes.y]++;
                m_Out[p.nodes.x].Add(i); m_In[p.nodes.y].Add(i);
                if (!p.oneway) { m_Out[p.nodes.y].Add(i); m_In[p.nodes.x].Add(i); }
            }
            for (int i = 0; i < all.Count; i++)
                foreach (bool start in new[] { true, false })
                {
                    var p = all[i];
                    int n = start ? p.nodes.x : p.nodes.y;
                    if (uses[n] != 1) continue;
                    float2 d = start ? -Tangent(p.curve, 0f) : Tangent(p.curve, 1f);
                    ends.Add(new End { piece = i, node = n, start = start, at = nodes[n], dir = d, flow = p.oneway ? start ? -1 : 1 : 0 });
                }
            foreach (var p in all) p.ring = p.oneway && Path(p.nodes.y, p.nodes.x, kRing, q => q.oneway) != null;
            foreach (var e in ends.Where(e => e.flow == 0)) arms.Add(new Arm { leave = e, enter = e, highway = all[e.piece].highway, lanes = all[e.piece].lanes });
            // The two carriageways of one road: side by side, same direction out, opposite traffic. The nearest pairs first.
            var pairs = new List<(float d, End o, End i)>();
            foreach (var o in ends.Where(e => e.flow == 1))
                foreach (var i in ends.Where(e => e.flow == -1))
                {
                    if (math.dot(o.dir, i.dir) < 0.94f) continue;
                    float2 dir = math.normalize(o.dir + i.dir), v = i.at.xz - o.at.xz;
                    float along = math.abs(math.dot(v, dir)), across = math.abs(v.x * dir.y - v.y * dir.x);
                    if (along < kPairAlong && across < kPairAcross && across > 1f) pairs.Add((across + along, o, i));
                }
            var used = new HashSet<End>();
            foreach (var pair in pairs.OrderBy(x => x.d))
            {
                End o = pair.o, i = pair.i;
                if (used.Contains(o) || used.Contains(i)) continue;
                used.Add(o); used.Add(i);
                arms.Add(new Arm { leave = o, enter = i, highway = all[o.piece].highway && all[i.piece].highway, lanes = math.max(all[o.piece].lanes, all[i.piece].lanes) });
            }
            loose.AddRange(ends.Where(e => e.flow != 0 && !used.Contains(e)));
        }

        /// <summary>The shortest way along the traffic from one node to another, at most so long, over the pieces that count. Null when there is none.</summary>
        private List<int> Path(int from, int to, float most, Func<Piece, bool> counts)
        {
            var far = new Dictionary<int, float> { [from] = 0f };
            var by = new Dictionary<int, int>();
            var open = new List<int> { from };
            while (open.Count > 0)
            {
                int n = open.OrderBy(x => far[x]).First();
                open.Remove(n);
                if (n == to)
                {
                    var r = new List<int>();
                    while (n != from) { int p = by[n]; r.Add(p); n = pieces[p].nodes.x == n ? pieces[p].nodes.y : pieces[p].nodes.x; }
                    return r;
                }
                foreach (int p in m_Out[n])
                {
                    if (!counts(pieces[p])) continue;
                    int m = pieces[p].nodes.x == n ? pieces[p].nodes.y : pieces[p].nodes.x;
                    float d = far[n] + pieces[p].Length;
                    if (d > most || far.TryGetValue(m, out float old) && old <= d) continue;
                    far[m] = d; by[m] = p;
                    if (!open.Contains(m)) open.Add(m);
                }
            }
            return null;
        }

        /// <summary>
        /// The tightest bends in metres: of the highway through it, and of its ramps and loops. Roundabouts, the last piece before one and
        /// the last piece before the smaller road do not count: traffic is slow there anyway.
        /// </summary>
        public void Bends(Through t, out float highway, out float ramps)
        {
            var main = new HashSet<int>();
            Func<Piece, bool> wide = p => !p.ring && p.lanes > 1; // the highway itself, and not a short cut over its ramps
            foreach (var e in new[] { new int2(t.b.enter.node, t.a.leave.node), new int2(t.a.enter.node, t.b.leave.node) }) main.UnionWith(Path(e.x, e.y, 1e6f, wide) ?? Path(e.x, e.y, 1e6f, p => true) ?? new List<int>());
            highway = ramps = float.MaxValue;
            for (int i = 0; i < pieces.Count; i++)
            {
                var p = pieces[i];
                if (p.Length < 15f) continue; // too short to say
                if (main.Contains(i)) { highway = math.min(highway, Radius(p.curve)); continue; }
                if (!p.oneway || !p.highway || p.ring) continue;
                bool slow = false;
                foreach (int n in new[] { p.nodes.x, p.nodes.y }) foreach (int q in m_Out[n].Concat(m_In[n])) slow |= pieces[q].ring || !pieces[q].oneway || !pieces[q].highway;
                if (!slow) ramps = math.min(ramps, Radius(p.curve));
            }
        }

        public static float2 Tangent(Bezier4x3 c, float t)
        {
            float2 d = MathUtils.Tangent(c.xz, t);
            if (math.lengthsq(d) < 1e-4f) d = c.d.xz - c.a.xz;
            return math.normalizesafe(d, new float2(0f, 1f));
        }

        /// <summary>Every pair of arms that an existing highway could run through. pair: it has two carriageways.</summary>
        public List<Through> Throughs(bool pair)
        {
            var r = new List<Through>();
            var hw = arms.Where(a => a.highway && a.Pair == pair).ToList();
            for (int i = 0; i < hw.Count; i++)
                for (int k = i + 1; k < hw.Count; k++)
                {
                    Arm a = hw[i], b = hw[k];
                    if (math.dot(a.Dir, b.Dir) > -0.94f) continue;
                    float2 v = a.At - b.At;
                    float len = math.length(v);
                    if (len < 30f || math.dot(v / len, a.Dir) < 0.94f) continue; // they face each other, or lie side by side
                    var t = new Through { a = a, b = b, others = arms.Where(x => x != a && x != b).ToList(), centre = (a.At + b.At) / 2f };
                    float2 axis = t.Axis;
                    foreach (var o in t.others)
                    {
                        float cross = axis.x * o.Dir.y - axis.y * o.Dir.x;
                        if (math.abs(cross) < 0.5f) continue;
                        float2 w = o.At - b.At;
                        float s = (w.x * o.Dir.y - w.y * o.Dir.x) / cross; // where the other road's line meets the highway's
                        if (s > len * 0.2f && s < len * 0.8f) { t.centre = b.At + axis * s; break; }
                    }
                    r.Add(t);
                }
            return r;
        }

        /// <summary>
        /// The shortest stretch of highway where joining and leaving traffic must cross: from a node where two roads join to a node
        /// further on where it splits. Null when there is none under WeaveLength.
        /// </summary>
        public float? Weave()
        {
            Func<int, bool> way = i => pieces[i].highway && pieces[i].oneway && !pieces[i].ring; // a roundabout is made for crossing over
            float? best = null;
            for (int n = 0; n < nodes.Count; n++)
            {
                if (m_In[n].Count(way) < 2 || m_Out[n].Count != 1 || !way(m_Out[n][0])) continue;
                int at = n;
                float length = 0f;
                for (int guard = 0; guard < 200 && length < WeaveLength; guard++)
                {
                    if (m_Out[at].Count != 1) { if (m_Out[at].Count(way) >= 2 && (best == null || length < best)) best = length; break; }
                    int p = m_Out[at][0];
                    if (!way(p)) break;
                    length += pieces[p].Length;
                    at = pieces[p].nodes.y;
                }
            }
            return best;
        }

        /// <summary>The pairs of arms (from, to) without a way between them. Empty: every direction is possible.</summary>
        public List<(Arm from, Arm to)> Missing()
        {
            var r = new List<(Arm, Arm)>();
            foreach (var a in arms)
            {
                var seen = new HashSet<int> { a.enter.node };
                var todo = new Queue<int>(seen);
                while (todo.Count > 0)
                {
                    int n = todo.Dequeue();
                    foreach (int p in m_Out[n]) { int m = pieces[p].nodes.x == n ? pieces[p].nodes.y : pieces[p].nodes.x; if (seen.Add(m)) todo.Enqueue(m); }
                }
                foreach (var b in arms) if (b != a && !seen.Contains(b.leave.node)) r.Add((a, b));
            }
            return r;
        }

        // ---- placing ----

        /// <summary>
        /// Puts an interchange on the map: its highway axis on a direction, its centre on a place, and tilted along the axis so that the
        /// highway's two ends come at the given heights.
        /// </summary>
        public sealed class Pose
        {
            private readonly float2 m_From, m_To, m_Axis;
            private readonly float m_Cos, m_Sin, m_B, m_Base;
            public readonly float grade;

            /// <summary>ya and yb: where the highway must be at arm a (which lies towards dir) and at arm b.</summary>
            public Pose(Through t, float2 at, float2 dir, float ya, float yb)
            {
                m_From = t.centre; m_To = at; m_Axis = t.Axis;
                m_Cos = math.dot(m_Axis, dir); m_Sin = m_Axis.x * dir.y - m_Axis.y * dir.x;
                float a = math.dot(t.a.At - m_From, m_Axis);
                m_B = math.dot(t.b.At - m_From, m_Axis);
                m_Base = yb - t.b.Y;
                grade = (ya - t.a.Y - m_Base) / (a - m_B);
            }

            public float2 Dir(float2 d) => new float2(d.x * m_Cos - d.y * m_Sin, d.x * m_Sin + d.y * m_Cos);
            /// <summary>The height that stands for the interchange's own ground at a place in it.</summary>
            public float Zero(float3 p) => m_Base + grade * (math.dot(p.xz - m_From, m_Axis) - m_B);
            public float3 At(float3 p) { float2 q = m_To + Dir(p.xz - m_From); return new float3(q.x, p.y + Zero(p), q.y); }
        }

        /// <summary>A piece on the map. Its ends lie exactly on its nodes, so that pieces that share a node join.</summary>
        public Bezier4x3 Placed(Piece p, Pose pose)
        {
            var c = p.curve;
            return new Bezier4x3(pose.At(nodes[p.nodes.x]), pose.At(c.b), pose.At(c.c), pose.At(nodes[p.nodes.y]));
        }

        // ---- a road through points ----

        /// <summary>A smooth line through points, that can be asked for its place and direction at any distance along it.</summary>
        public sealed class Route
        {
            private readonly List<float2> m_At = new List<float2>();
            private readonly List<float> m_Along = new List<float>();
            public float Length => m_Along[m_Along.Count - 1];
            /// <summary>The tightest bend in metres, and where.</summary>
            public readonly float radius = float.MaxValue;
            public readonly float2 bend;

            /// <summary>first and last: the direction of travel at the two ends, or null to let the points decide.</summary>
            public Route(IList<float2> points, float2? first, float2? last)
            {
                int n = points.Count;
                var d = new float2[n];
                for (int i = 1; i < n - 1; i++)
                {
                    // The direction at a point is that of the circle through it and its neighbours.
                    float2 u = points[i] - points[i - 1], v = points[i + 1] - points[i];
                    float lu = math.length(u), lv = math.length(v);
                    d[i] = math.normalizesafe(u / lu * lv + v / lv * lu, math.normalizesafe(v));
                }
                Func<float2, float2, float2> mirror = (at, chord) => { float2 c = math.normalize(chord); return 2f * math.dot(at, c) * c - at; };
                d[0] = first ?? (n == 2 ? last == null ? math.normalize(points[1] - points[0]) : mirror(last.Value, points[1] - points[0]) : mirror(d[1], points[1] - points[0]));
                d[n - 1] = last ?? (n == 2 ? mirror(d[0], points[1] - points[0]) : mirror(d[n - 2], points[n - 1] - points[n - 2]));
                m_At.Add(points[0]); m_Along.Add(0f);
                for (int i = 0; i + 1 < n; i++)
                {
                    var c = Join(new float3(points[i].x, 0f, points[i].y), d[i], new float3(points[i + 1].x, 0f, points[i + 1].y), d[i + 1]);
                    float r = Radius(c);
                    if (r < radius) { radius = r; bend = MathUtils.Position(c.xz, 0.5f); }
                    int k = math.clamp((int)math.ceil(math.distance(points[i], points[i + 1]) / 2f), 2, 4000);
                    for (int j = 1; j <= k; j++)
                    {
                        float2 q = MathUtils.Position(c.xz, j / (float)k);
                        m_Along.Add(Length + math.distance(q, m_At[m_At.Count - 1])); m_At.Add(q);
                    }
                }
            }

            public float2 At(float s, out float2 dir)
            {
                int lo = 0, hi = m_At.Count - 1;
                while (hi - lo > 1) { int m = (lo + hi) / 2; if (m_Along[m] <= s) lo = m; else hi = m; }
                float2 v = m_At[hi] - m_At[lo];
                float l = m_Along[hi] - m_Along[lo];
                float2 q = m_At[lo] + v * (l > 0f ? math.saturate((s - m_Along[lo]) / l) : 0f);
                // The direction over a few metres on both sides, not that of one short step.
                int i = math.max(0, lo - 1), j = math.min(m_At.Count - 1, hi + 1);
                dir = math.normalizesafe(m_At[j] - m_At[i], math.normalizesafe(v));
                return q;
            }
        }

        /// <summary>The right-hand side of a direction (x east, z north).</summary>
        public static float2 Right(float2 d) => new float2(d.y, -d.x);

        // ---- curves ----

        /// <summary>
        /// A curve that leaves a in one direction and arrives at b in another, both along the way of travel, with an even slope. For a
        /// circle's arc it is the arc.
        /// </summary>
        public static Bezier4x3 Join(float3 a, float2 leave, float3 b, float2 arrive)
        {
            float d = math.distance(a.xz, b.xz);
            float half = math.acos(math.clamp(math.dot(leave, arrive), -1f, 1f)) / 2f;
            float c = math.max(0.5f, math.cos(half / 2f));
            float h = d / (3f * c * c);
            return new Bezier4x3(a, new float3(a.x + leave.x * h, math.lerp(a.y, b.y, 1f / 3f), a.z + leave.y * h), new float3(b.x - arrive.x * h, math.lerp(a.y, b.y, 2f / 3f), b.z - arrive.y * h), b);
        }

        /// <summary>The tightest radius of a curve in metres.</summary>
        public static float Radius(Bezier4x3 c)
        {
            float worst = float.MaxValue;
            for (int i = 0; i <= 16; i++)
            {
                float t = i / 16f, u = 1f - t;
                float2 v = 3f * (u * u * (c.b.xz - c.a.xz) + 2f * u * t * (c.c.xz - c.b.xz) + t * t * (c.d.xz - c.c.xz));
                float2 w = 6f * (u * (c.c.xz - 2f * c.b.xz + c.a.xz) + t * (c.d.xz - 2f * c.c.xz + c.b.xz));
                float k = math.abs(v.x * w.y - v.y * w.x), s = math.length(v);
                if (k > 1e-6f) worst = math.min(worst, s * s * s / k);
            }
            return worst;
        }

        // ---- heights ----

        /// <summary>
        /// Heights for a road at a steady grade. along: the places of its nodes. ground: the land there. low: the road must be at least
        /// this high at a node, high: at most (float.MinValue and MaxValue: free). It cuts hills and fills dips about equally, no piece is
        /// steeper than slope, and its two ends are fixed when given. bad: the first node that cannot be as high or low as it must.
        /// </summary>
        public static float[] Grade(float[] along, float[] ground, float[] low, float[] high, float slope, float? first, float? last, out int bad)
        {
            int n = along.Length;
            Func<float[], int, float> up = (v, i) => { float r = float.MinValue; for (int k = 0; k < n; k++) if (v[k] > -1e6f) r = math.max(r, v[k] - slope * math.abs(along[k] - along[i])); return r; };
            Func<float[], int, float> down = (v, i) => { float r = float.MaxValue; for (int k = 0; k < n; k++) if (v[k] < 1e6f) r = math.min(r, v[k] + slope * math.abs(along[k] - along[i])); return r; };
            var y = new float[n];
            for (int i = 0; i < n; i++)
            {
                // Each part changes at most as fast as the slope, and so does the larger or smaller of two such parts.
                y[i] = (up(ground, i) + down(ground, i)) / 2f;
                y[i] = math.min(y[i], down(high, i));
                y[i] = math.max(y[i], up(low, i));
                if (first != null) y[i] = math.clamp(y[i], first.Value - slope * along[i], first.Value + slope * along[i]);
                if (last != null) y[i] = math.clamp(y[i], last.Value - slope * (along[n - 1] - along[i]), last.Value + slope * (along[n - 1] - along[i]));
            }
            bad = -1;
            for (int i = 0; i < n && bad < 0; i++)
                if (y[i] < low[i] - 0.05f || y[i] > high[i] + 0.05f || first != null && i == 0 && math.abs(y[i] - first.Value) > 0.05f) bad = i;
            return y;
        }

        /// <summary>
        /// How much higher the upper of two crossing roads must be. Heights of their centre lines, and how far each body reaches below
        /// (negative) and above it. needed: the distance the game wants, has: what there is.
        /// </summary>
        public static void Clearance(float mine, Bounds1 mineBody, float theirs, Bounds1 theirBody, out float needed, out float has, out bool above)
        {
            above = mine >= theirs;
            has = math.abs(mine - theirs);
            needed = above ? theirBody.max - mineBody.min : mineBody.max - theirBody.min;
        }
    }
}
