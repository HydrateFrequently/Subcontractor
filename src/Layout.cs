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
            /// <summary>For interchanges that the mod makes itself: what the road is for. The game side picks the road type.</summary>
            public Role role;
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
        private const float kPairAcross = 70f, kPairAlong = 60f, kRing = 700f; // kRing: the ring over the highway of the game's Roundabout Interchange has bends of 105 m, 660 m around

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
        /// The pieces that the highway itself runs over, from where it comes in to where it goes on: of all ways through, the one that turns least and
        /// stays widest. Not by lanes: roads once read as having none, and then a ramp of 24 m passed for the highway of the game's single-point
        /// interchange (runs of 2026-12-24). Null when there is no way through.
        /// </summary>
        public List<int> Highway(int from, int to, float widest)
        {
            const float kTurn = 400f; // metres of detour that one radian is worth: a ramp down and up again turns more than one
            // By the piece it arrives over, because the turn at a node depends on it. The number is negative when it is driven from its end.
            var far = new Dictionary<int, float>(); var by = new Dictionary<int, int>(); var open = new List<int>();
            Func<int, bool, float2> dir = (p, end) => { float2 d = Tangent(pieces[Math.Abs(p) - 1].curve, end == p > 0 ? 1f : 0f); return p > 0 ? d : -d; };
            Action<int, int, float> next = (n, last, had) =>
            {
                foreach (int i in m_Out[n])
                {
                    var p = pieces[i]; int key = p.nodes.x == n ? i + 1 : -(i + 1);
                    float2 mid = Tangent(p.curve, 0.5f); if (key < 0) mid = -mid;
                    float turn = Angle(dir(key, false), mid) + Angle(mid, dir(key, true)) + (last == 0 ? 0f : Angle(dir(last, true), dir(key, false)));
                    float cost = had + p.Length * (p.ring ? 20f : 1f + 3f * math.max(0f, 1f - p.width / math.max(1f, widest))) + kTurn * turn + 5f * math.abs(p.curve.d.y - p.curve.a.y), old;
                    if (far.TryGetValue(key, out old) && old <= cost) continue;
                    far[key] = cost; by[key] = last; if (!open.Contains(key)) open.Add(key);
                }
            };
            next(from, 0, 0f);
            while (open.Count > 0)
            {
                int k = open.OrderBy(x => far[x]).First(); open.Remove(k);
                int at = k > 0 ? pieces[k - 1].nodes.y : pieces[-k - 1].nodes.x;
                if (at == to) { var r = new List<int>(); for (int i = k; i != 0; i = by[i]) r.Add(Math.Abs(i) - 1); r.Reverse(); return r; }
                next(at, k, far[k]);
            }
            return null;
        }

        private static float Angle(float2 a, float2 b) => math.acos(math.clamp(math.dot(a, b), -1f, 1f));

        /// <summary>
        /// The tightest bends in metres: of the highway through it, and of its ramps and loops. Roundabouts, the last piece before one and
        /// the last piece before the smaller road do not count: traffic is slow there anyway. steep: the steepest piece of the highway, as a fraction.
        /// highway is 0 when the highway does not run through at all.
        /// </summary>
        public void Bends(Through t, out float highway, out float ramps, out float steep)
        {
            var main = new HashSet<int>();
            bool runs = true;
            foreach (var e in new[] { new int2(t.b.enter.node, t.a.leave.node), new int2(t.a.enter.node, t.b.leave.node) })
            {
                var way = Highway(e.x, e.y, math.max(pieces[t.a.leave.piece].width, pieces[t.b.leave.piece].width));
                if (way == null) runs = false; else main.UnionWith(way);
            }
            highway = runs ? float.MaxValue : 0f; ramps = float.MaxValue; steep = 0f;
            for (int i = 0; i < pieces.Count; i++)
            {
                var p = pieces[i];
                if (p.Length < 15f) continue; // too short to say
                if (main.Contains(i)) { steep = math.max(steep, math.abs(p.curve.d.y - p.curve.a.y) / p.Length); highway = math.min(highway, Radius(p.curve)); continue; }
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
        /// The way through an interchange that is laid at its place already: over the arms that end at these places, or without places over the two
        /// highway arms that lie across from each other best. Null when it has no two such arms.
        /// </summary>
        public Through Across(List<float3> places)
        {
            var hw = arms.Where(a => a.Fast && (places.Count == 0 || places.Any(p => math.distance(p.xz, a.leave.at.xz) < 1f || math.distance(p.xz, a.enter.at.xz) < 1f))).ToList();
            Arm one = null, two = null; float best = 2f;
            for (int i = 0; i < hw.Count; i++) for (int k = i + 1; k < hw.Count; k++) { float dot = math.dot(hw[i].Dir, hw[k].Dir); if (dot < best) { best = dot; one = hw[i]; two = hw[k]; } }
            return one == null ? null : new Through { a = one, b = two, others = arms.Where(x => x != one && x != two).ToList(), centre = (one.At + two.At) / 2f };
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

        /// <summary>
        /// The open ends of a placed interchange: first the highway's two, at arm a and at arm b, then those of the other roads. For a plan too, where
        /// nothing is built yet.
        /// </summary>
        public static List<Mouth> Mouths(Through t, Pose pose) => new[] { t.a, t.b }.Concat(t.others).Select(o => new Mouth
        {
            leave = pose.At(o.leave.at), enter = pose.At(o.enter.at), dir = pose.Dir(o.Dir), highway = o.highway, pair = o.Pair, lanes = o.lanes
        }).ToList();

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

        /// <summary>
        /// A piece on the map. Its ends keep their own place beside the node, as in the game: a two-lane road and a ramp that part from a
        /// three-lane one start 2 m left and 4 m right of its middle, so that every lane runs straight on. What joins them is the node, see NodeOf.
        /// </summary>
        public Bezier4x3 Placed(Piece p, Pose pose)
        {
            var c = p.curve;
            float3 a = pose.At(c.a), d = pose.At(c.d);
            a.y = NodeOf(p, pose, true).y; d.y = NodeOf(p, pose, false).y;
            return new Bezier4x3(a, pose.At(c.b), pose.At(c.c), d);
        }

        /// <summary>The place of the node at the start or the end of a piece.</summary>
        public float3 NodeOf(Piece p, Pose pose, bool start) => pose.At(nodes[start ? p.nodes.x : p.nodes.y]);

        // ---- a road through points ----

        /// <summary>
        /// The line of a highway as a player thinks of it: straight from place to place, with a round bend at each. The bends get as wide as the
        /// legs allow, up to kWide. Where a bend would be tighter than the floor, the line takes the places a little less exactly: it leaves one out,
        /// or cuts a short leg off. off says by how much.
        /// </summary>
        public sealed class Route
        {
            private const float kWide = 600f;
            /// <summary>An interchange needs about this much straight highway: its own length and the joins.</summary>
            public const float kStraight = 700f;
            private float m_Wide = kWide;
            private readonly List<float2> m_At = new List<float2>();
            private readonly List<float> m_Along = new List<float>();
            private readonly List<float2> m_Dir = new List<float2>();
            public float Length => m_Along[m_Along.Count - 1];
            /// <summary>The tightest bend in metres, and where. When a bend is too tight for its place, that one.</summary>
            public readonly float radius = float.MaxValue;
            public readonly float2 bend;
            /// <summary>Every bend is as wide as its place asks for: floor, or what a compact place there allows.</summary>
            public readonly bool fits;
            /// <summary>The same line as straights and arcs, from start to end.</summary>
            public readonly List<Leg> legs;
            /// <summary>Where bends begin and end.</summary>
            public readonly List<float> breaks = new List<float>();
            /// <summary>How far the line passes from the place that it misses most, and which place that is.</summary>
            public readonly float off;
            public readonly float2 missed;
            /// <summary>Places where an interchange comes later, but the line has no straight part for one.</summary>
            public readonly List<float2> cramped = new List<float2>();
            /// <summary>The corners of the line that was drawn, without its ends.</summary>
            public readonly List<float2> corners;

            private readonly float m_Floor;
            private IList<Near> m_Compact;
            /// <summary>The tightest bend that any compact place allows.</summary>
            private float m_Least;

            /// <summary>least: the tightest bend. part: the tightest compared with what its place asks for, 1 or more is wide enough. worst: the corner of that one.</summary>
            private sealed class Line { public List<float2> p; public float[] r; public float least = float.MaxValue, part = float.MaxValue, length; public int worst = -1; public bool Fits => part >= 1f; }

            /// <summary>The tightest bend that is fine at a place.</summary>
            internal static float FloorAt(IList<Near> compact, float floor, float2 at)
            {
                float r = floor;
                if (compact != null) foreach (var c in compact) if (c.floor < r && math.distance(c.at, at) <= c.reach) r = c.floor;
                return r;
            }

            /// <summary>What an arc has to keep to: all of it must lie at compact places to be as tight as those allow.</summary>
            internal static float FloorAt(IList<Near> compact, float floor, Leg arc)
            {
                if (compact == null || compact.Count == 0) return floor;
                float r = 0f; int k = math.max(2, (int)math.ceil(arc.length / 25f));
                for (int j = 0; j <= k && r < floor; j++) { float2 _; r = math.max(r, FloorAt(compact, floor, Dubins.At(arc, arc.length * j / k, out _))); }
                return r;
            }

            /// <summary>The arc at a corner of a line.</summary>
            private static Leg Arc(List<float2> p, int i, float r)
            {
                float2 u = math.normalize(p[i] - p[i - 1]), v = math.normalize(p[i + 1] - p[i]);
                float turn = math.acos(math.clamp(math.dot(u, v), -1f, 1f));
                return new Leg { at = p[i] - u * (r * math.tan(turn / 2f)), dir = u, length = turn * r, radius = u.x * v.y - u.y * v.x > 0f ? -r : r };
            }

            private static List<Leg> Legs(Line l)
            {
                var r = new List<Leg>(); float2 at = l.p[0], d;
                Action<float2> on = to => { float2 v = to - at; float m = math.length(v); if (m > 0.05f) r.Add(new Leg { at = at, dir = v / m, length = m }); };
                for (int i = 1; i < l.p.Count - 1; i++)
                {
                    if (l.r[i] <= 0f) continue;
                    var arc = Arc(l.p, i, l.r[i]);
                    on(arc.at); r.Add(arc); at = Dubins.At(arc, arc.length, out d);
                }
                on(l.p[l.p.Count - 1]);
                return r;
            }

            /// <summary>The radius of each corner when all are as wide as their legs allow.</summary>
            private Line Bend(List<float2> q)
            {
                var p = new List<float2>();
                foreach (var x in q) if (p.Count == 0 || math.distance(p[p.Count - 1], x) > 0.5f) p.Add(x);
                int n = p.Count;
                var l = new Line { p = p, r = new float[n] };
                if (n < 2) return l;
                var t = new float[n];
                for (int i = 1; i < n - 1; i++)
                {
                    float c = math.dot(math.normalize(p[i] - p[i - 1]), math.normalize(p[i + 1] - p[i]));
                    t[i] = c < -0.996f ? 1e6f : math.tan(math.acos(math.clamp(c, -1f, 1f)) / 2f);
                    if (t[i] < 0.002f) t[i] = 0f; // straight on
                }
                for (int i = 0; i + 1 < n; i++) l.length += math.distance(p[i], p[i + 1]);
                var f = new float[n]; // how much of a leg each of its two corners gets: the same for all at first
                for (int i = 0; i < n; i++) f[i] = 1f;
                Share(l, t, f, false);
                if (l.part >= 1f || m_Compact == null || m_Compact.Count == 0) return l;
                // The bends at compact places may be tighter, which leaves more of the leg to their neighbours.
                for (int i = 1; i < n - 1; i++) if (t[i] > 0f) { f[i] = m_Floor; foreach (var c in m_Compact) if (c.floor < f[i] && FloorAt(m_Compact, m_Floor, Arc(p, i, c.floor)) <= c.floor) f[i] = c.floor; }
                Share(l, t, f, true);
                return l;
            }

            private void Share(Line l, float[] t, float[] f, bool shrink)
            {
                var p = l.p; l.least = l.part = float.MaxValue; l.worst = -1;
                for (int i = 1; i < p.Count - 1; i++)
                {
                    if (t[i] == 0f) continue;
                    float r = math.min(m_Wide, f[i] * math.min(math.distance(p[i], p[i - 1]) / (f[i] * t[i] + f[i - 1] * t[i - 1]), math.distance(p[i], p[i + 1]) / (f[i] * t[i] + f[i + 1] * t[i + 1])));
                    float part = r / m_Floor;
                    // A wide arc may reach out of its compact place while a tighter one stays in it.
                    if (part < 1f && m_Compact != null && r >= m_Least && shrink) for (float x = r; ; x = math.max(m_Least, x * 0.9f)) { float q = x / FloorAt(m_Compact, m_Floor, Arc(p, i, x)); if (q > part) { part = q; r = x; } if (part >= 1f || x <= m_Least) break; }
                    l.r[i] = r; l.least = math.min(l.least, r);
                    if (part < l.part) { l.part = part; l.worst = i; }
                }
            }

            /// <summary>The best line through the places that leaves and arrives in the given directions: how far it goes straight on first is free.</summary>
            private Line Lead(List<float2> p, float2? first, float2? last)
            {
                var none = new[] { 0f };
                var steps = new[] { 0f, 30f, 60f, 100f, 150f, 220f, 300f, 400f, 550f, 750f, 1000f, 1400f };
                Line best = null;
                foreach (float a in first == null ? none : steps)
                    foreach (float b in last == null ? none : steps)
                    {
                        // Straight on is only right when the next place lies there.
                        if (first != null && a == 0f && math.dot(math.normalizesafe((p.Count > 2 || b == 0f ? p[1] : p[1] - last.Value * b) - p[0]), first.Value) < 0.9999f) continue;
                        if (last != null && b == 0f && math.dot(math.normalizesafe(p[p.Count - 1] - (p.Count > 2 || a == 0f ? p[p.Count - 2] : p[0] + first.Value * a)), last.Value) < 0.9999f) continue;
                        var q = new List<float2>(p);
                        if (b > 0f) q.Insert(q.Count - 1, p[p.Count - 1] - last.Value * b);
                        if (a > 0f) q.Insert(1, p[0] + first.Value * a);
                        var l = Bend(q);
                        if (best == null || Better(l, best)) best = l;
                    }
                return best;
            }

            private bool Better(Line a, Line b)
            {
                if (a.Fits != b.Fits) return a.Fits;
                return !a.Fits ? a.part > b.part : a.length + (m_Wide - math.min(m_Wide, a.least)) * 0.5f < b.length + (m_Wide - math.min(m_Wide, b.least)) * 0.5f;
            }

            private static float Off(Line l, IList<float2> places, out float2 which) { var pts = new List<float2>(); Draw(l, (q, d, edge) => pts.Add(q)); return Off(pts, places, out which); }

            private static float Off(List<float2> pts, IList<float2> places, out float2 which)
            {
                float most = 0f; which = default;
                foreach (var x in places)
                {
                    float near = float.MaxValue;
                    for (int i = 0; i + 1 < pts.Count; i++) near = math.min(near, MathUtils.Distance(new Line2.Segment(pts[i], pts[i + 1]), x, out float _));
                    if (near > most) { most = near; which = x; }
                }
                return most;
            }

            /// <summary>Hands out the points of the line, a few metres apart in bends; edge: a bend begins or ends there.</summary>
            private static void Draw(Line l, Action<float2, float2, bool> to)
            {
                var p = l.p;
                to(p[0], math.normalizesafe(p[1] - p[0]), false);
                for (int i = 1; i < p.Count - 1; i++)
                {
                    if (l.r[i] <= 0f) continue;
                    float2 u = math.normalize(p[i] - p[i - 1]), v = math.normalize(p[i + 1] - p[i]);
                    float turn = math.acos(math.clamp(math.dot(u, v), -1f, 1f)), side = u.x * v.y - u.y * v.x > 0f ? 1f : -1f;
                    float2 from = p[i] - u * (l.r[i] * math.tan(turn / 2f)), across = new float2(-u.y, u.x) * side;
                    int k = math.max(4, (int)math.ceil(turn * l.r[i] / 5f));
                    for (int j = 0; j <= k; j++)
                    {
                        float a = turn * j / k;
                        to(from + u * (l.r[i] * math.sin(a)) + across * (l.r[i] * (1f - math.cos(a))), u * math.cos(a) + across * math.sin(a), j == 0 || j == k);
                    }
                }
                to(p[p.Count - 1], math.normalizesafe(p[p.Count - 1] - p[p.Count - 2]), false);
            }

            /// <summary>first and last: the direction of travel at the two ends, or null for straight to the next place. floor: no bend tighter than this where possible. straight: places where an interchange comes later, so the line runs straight there where it can. compact: places where bends may be tighter than floor.</summary>
            public Route(IList<float2> points, float2? first, float2? last, float floor = 350f, IList<float2> straight = null, IList<Near> compact = null)
            {
                m_Floor = floor;
                Line best; List<Leg> arcs;
                // Wide bends first: the tighter ones that compact places allow are only for where nothing else fits.
                if (!Choose(points, first, last, straight, out best, out arcs) && compact != null && compact.Count > 0) { m_Compact = compact; m_Least = compact.Min(c => c.floor); Choose(points, first, last, straight, out best, out arcs); }
                if (arcs != null)
                {
                    legs = arcs;
                    Run(arcs, points, out radius, out bend, out fits, out off, out missed, out corners);
                    if (straight != null) cramped = straight.Where(q => !Room(legs, q)).ToList();
                    return;
                }
                if (straight != null) cramped = straight.Where(q => !Room(best, q)).ToList();
                fits = best.Fits; radius = fits || best.worst < 0 ? best.least : best.r[best.worst];
                if (best.worst >= 0) bend = best.p[best.worst];
                off = Off(best, points, out missed);
                corners = best.p.Skip(1).Take(best.p.Count - 2).ToList();
                legs = Legs(best);
                Draw(best, Add);
            }

            /// <summary>The best line through the places, and the exact arcs that are better than it, or null. Says whether one fits.</summary>
            private bool Choose(IList<float2> points, float2? first, float2? last, IList<float2> straight, out Line line, out List<Leg> arcs)
            {
                var best = Fit(points.ToList(), points, first, last);
                if (straight != null && straight.Count > 0)
                {
                    int most = straight.Count(q => Room(best, q));
                    var tries = new List<List<float2>> { points.ToList() };
                    for (int i = 1; i < points.Count - 1; i++) { var q = points.ToList(); q.RemoveAt(i); tries.Add(q); }
                    foreach (float wide in new[] { kWide, 450f, m_Floor })
                        foreach (var q in tries)
                        {
                            if (most == straight.Count) break;
                            m_Wide = math.max(m_Floor, wide);
                            var l = Fit(q, points, first, last);
                            int k = straight.Count(x => Room(l, x));
                            if (l.Fits && k > most && Off(l, points, out float2 _) < 150f) { best = l; most = k; }
                        }
                    m_Wide = kWide;
                }
                line = best;
                arcs = first != null && last != null ? Between(points, first.Value, last.Value, best, straight) : null;
                return best.Fits || arcs != null && arcs.All(Wide);
            }

            private bool Wide(Leg g) => g.radius == 0f || math.abs(g.radius) >= FloorAt(m_Compact, m_Floor, g) - 0.01f;

            /// <summary>A line that is worked out already, such as exact arcs between two fixed ends or a way found over the land. points: the places it was meant to pass.</summary>
            public Route(IList<Leg> legs, IList<float2> points, float floor = 350f, IList<Near> compact = null, IList<float2> straight = null)
            {
                m_Floor = floor; m_Compact = compact; this.legs = legs.ToList();
                Run(this.legs, points, out radius, out bend, out fits, out off, out missed, out corners);
                if (straight != null) cramped = straight.Where(q => !Room(this.legs, q)).ToList();
            }

            private void Add(float2 q, float2 dir, bool edge)
            {
                if (m_At.Count == 0) { m_At.Add(q); m_Along.Add(0f); m_Dir.Add(dir); return; }
                float2 from = m_At[m_At.Count - 1], was = m_Dir[m_Dir.Count - 1];
                float d = math.distance(from, q);
                int k = math.max(1, (int)math.ceil(d / 5f));
                float along = Length;
                if (d > 0.01f) for (int j = 1; j <= k; j++) { m_At.Add(math.lerp(from, q, j / (float)k)); m_Along.Add(along + d * j / k); m_Dir.Add(math.normalizesafe(math.lerp(was, dir, j / (float)k), dir)); }
                if (edge) breaks.Add(Length);
            }

            /// <summary>Hands out the points of legs in the same way.</summary>
            private static void Draw(IList<Leg> legs, Action<float2, float2, bool> to)
            {
                for (int i = 0; i < legs.Count; i++)
                {
                    var g = legs[i]; int k = g.radius == 0f ? 1 : math.max(4, (int)math.ceil(g.length / 5f));
                    to(g.at, g.dir, i > 0);
                    for (int j = 1; j <= k; j++) { float2 d, q = Dubins.At(g, g.length * j / k, out d); if (j < k || i == legs.Count - 1) to(q, d, false); }
                }
            }

            private void Run(List<Leg> legs, IList<float2> points, out float radius, out float2 bend, out bool fits, out float off, out float2 missed, out List<float2> corners)
            {
                Draw(legs, Add);
                float worst = float.MaxValue, least = float.MaxValue, bad = 0f; bend = default; corners = new List<float2>();
                foreach (var g in legs)
                {
                    if (g.radius == 0f) continue;
                    float r = math.abs(g.radius), turn = g.length / r, part = r / FloorAt(m_Compact, m_Floor, g) + 1e-4f; float2 _;
                    // A bend of more than about 130 degrees has no corner nearby: its middle does.
                    corners.Add(turn < 2.3f ? g.at + g.dir * (r * math.tan(turn / 2f)) : Dubins.At(g, g.length / 2f, out _));
                    least = math.min(least, r);
                    if (part < worst) { worst = part; bad = r; bend = Dubins.At(g, g.length / 2f, out _); }
                }
                fits = worst >= 1f; radius = fits ? least : bad;
                off = Off(m_At, points, out missed);
            }

            /// <summary>
            /// Exact arcs between two fixed ends, when they are clearly better than the line through the places: that one is too tight, or goes far
            /// round. The bend at each end gets as wide as looks right for the way round it costs.
            /// </summary>
            private List<Leg> Between(IList<float2> points, float2 first, float2 last, Line line, IList<float2> straight)
            {
                float2 a = points[0], b = points[points.Count - 1];
                float have = line.length, d = math.distance(a, b);
                for (int i = 1; i < line.p.Count - 1; i++) if (line.r[i] > 0f) { var g = Arc(line.p, i, line.r[i]); have += g.length - 2f * math.distance(g.at, line.p[i]); }
                if (d < 1f || line.Fits && have < 1.15f * d) return null;
                var radii = new List<float>();
                float least = m_Floor; if (m_Compact != null) foreach (var c in m_Compact) least = math.min(least, c.floor);
                for (float r = kWide; r > m_Floor; r -= 50f) radii.Add(r);
                if (m_Floor <= kWide || radii.Count == 0) radii.Add(m_Floor);
                for (float r = m_Floor * 0.9f; r > least; r *= 0.9f) radii.Add(r);
                if (least < m_Floor) radii.Add(least);
                List<Leg> best = null; float cost = float.MaxValue;
                foreach (float ra in radii)
                    foreach (float rb in radii)
                    {
                        // A tight bend only where one is fine.
                        if (ra < FloorAt(m_Compact, m_Floor, a) || rb < FloorAt(m_Compact, m_Floor, b)) continue;
                        foreach (var w in Dubins.Words(a, first, b, last, ra, rb))
                        {
                            float c = (float)w.Length + (kWide - math.min(kWide, w.Tightest)) * 0.5f;
                            if (c >= cost || !Dubins.Sane(w, a, first, b, last)) continue;
                            var l = w.Legs();
                            if (l.Count == 0 || !l.All(Wide)) continue;
                            best = l; cost = c;
                        }
                    }
                if (best == null)
                {
                    // Nothing fits. Say how wide the bends can be at most: that is what the player is told.
                    if (line.Fits) return null;
                    float r = Dubins.WidestRadius(a, first, b, last, m_Floor, 30f, out best);
                    return r > line.r[line.worst] * 1.01f && line.part * m_Floor < r ? best : null;
                }
                if (!line.Fits) return best;
                if (have < 1.15f * best.Sum(g => g.length)) return null;
                var pts = new List<float2>(); Draw(best, (q, dir, edge) => pts.Add(q));
                if (Off(pts, points, out float2 _) > 150f) return null;
                return straight == null || straight.Count(q => Room(best, q)) >= straight.Count(q => Room(line, q)) ? best : null;
            }

            private static bool Room(List<Leg> legs, float2 at)
            {
                foreach (var g in legs) if (g.radius == 0f && g.length >= kStraight && math.distance(g.at + g.dir * math.clamp(math.dot(at - g.at, g.dir), kStraight / 2f, g.length - kStraight / 2f), at) < 400f) return true;
                return false;
            }

            /// <summary>Is there a straight part long enough for an interchange within reach of the place?</summary>
            private static bool Room(Line l, float2 at)
            {
                for (int i = 0; i + 1 < l.p.Count; i++)
                {
                    float2 u = l.p[i + 1] - l.p[i]; float d = math.length(u); u /= d;
                    float from = Cut(l, i), to = d - Cut(l, i + 1);
                    if (to - from < kStraight) continue;
                    float2 q = l.p[i] + u * math.clamp(math.dot(at - l.p[i], u), from + kStraight / 2f, to - kStraight / 2f);
                    if (math.distance(q, at) < 400f) return true;
                }
                return false;
            }

            /// <summary>How much of the legs at a corner its bend takes.</summary>
            private static float Cut(Line l, int i)
            {
                if (i == 0 || i == l.p.Count - 1 || l.r[i] <= 0f) return 0f;
                float c = math.dot(math.normalize(l.p[i] - l.p[i - 1]), math.normalize(l.p[i + 1] - l.p[i]));
                return l.r[i] * math.tan(math.acos(math.clamp(c, -1f, 1f)) / 2f);
            }

            private Line Fit(List<float2> p, IList<float2> points, float2? first, float2? last)
            {
                var best = Lead(p, first, last);
                while (!best.Fits && p.Count > 2)
                {
                    List<float2> next = null; Line line = null; float miss = 0f;
                    Action<List<float2>> look = q =>
                    {
                        var l = Lead(q, first, last);
                        float o = Off(l, points, out float2 _);
                        bool ok = l.Fits;
                        if (line == null || ok != line.Fits ? line == null || ok : ok ? o < miss : l.part > line.part) { next = q; line = l; miss = o; }
                    };
                    for (int i = 1; i < p.Count - 1; i++) { var q = new List<float2>(p); q.RemoveAt(i); look(q); }
                    for (int i = 1; i < p.Count - 2; i++)
                    {
                        // One corner for two: where the legs before and after them meet, or half way.
                        var q = new List<float2>(p); q.RemoveAt(i + 1); q[i] = (p[i] + p[i + 1]) / 2f; look(q);
                        float2 u = p[i] - p[i - 1], v = p[i + 2] - p[i + 1], w = p[i + 1] - p[i];
                        float cross = u.x * v.y - u.y * v.x;
                        if (math.abs(cross) < 1e-3f * math.length(u) * math.length(v)) continue;
                        float t = (w.x * v.y - w.y * v.x) / cross;
                        if (t <= 0f) continue;
                        q = new List<float2>(q); q[i] = p[i] + u * t; look(q);
                    }
                    p = next; best = line;
                }
                return best;
            }

            /// <summary>Places for nodes: at most so far apart, with one where each bend begins and ends.</summary>
            public float[] Nodes(float most)
            {
                var fixedAt = new List<float> { 0f };
                foreach (float b in breaks) if (b - fixedAt[fixedAt.Count - 1] > 24f && Length - b > 24f) fixedAt.Add(b);
                fixedAt.Add(Length);
                var r = new List<float> { 0f };
                for (int i = 0; i + 1 < fixedAt.Count; i++)
                {
                    float d = fixedAt[i + 1] - fixedAt[i];
                    int k = math.max(1, (int)math.ceil(d / most - 0.01f));
                    for (int j = 1; j <= k; j++) r.Add(fixedAt[i] + d * j / k);
                }
                return r.ToArray();
            }

            public float2 At(float s, out float2 dir)
            {
                int lo = 0, hi = m_At.Count - 1;
                while (hi - lo > 1) { int m = (lo + hi) / 2; if (m_Along[m] <= s) lo = m; else hi = m; }
                float2 v = m_At[hi] - m_At[lo];
                float l = m_Along[hi] - m_Along[lo];
                float2 q = m_At[lo] + v * (l > 0f ? math.saturate((s - m_Along[lo]) / l) : 0f);
                dir = math.normalizesafe(math.lerp(m_Dir[lo], m_Dir[hi], l > 0f ? math.saturate((s - m_Along[lo]) / l) : 0f), math.normalizesafe(v));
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

        /// <summary>
        /// From a to b as an exact arc, a straight part and another arc of the same radius, where one curve (Join) would bend too sharply. The widest
        /// radius that fits, of the usual ones, or null when none of at least floor does. Pieces shorter than the game likes are left out of the choice.
        /// </summary>
        public static List<Bezier4x3> Arcs(float3 a, float2 leave, float3 b, float2 arrive, float floor, out float radius)
        {
            float chord = math.distance(a.xz, b.xz);
            foreach (float r in new[] { 2000f, 1500f, 1100f, 850f, 700f, 600f, 500f, 420f, 350f, 300f, 250f }.Where(x => x >= floor))
            {
                List<Bezier4x3> best = null; float least = chord * 1.15f + 1f;
                foreach (int first in new[] { 1, -1 })
                    foreach (int last in new[] { 1, -1 })
                    {
                        // 1: a bend to the right. The straight part w touches both circles.
                        float2 v = b.xz + Right(arrive) * (last * r) - a.xz - Right(leave) * (first * r);
                        float k = (first - last) * r, t2 = math.lengthsq(v) - k * k; if (t2 < 0f) continue;
                        float t = math.sqrt(t2); if (t2 + k * k < 1f) continue;
                        float2 w = math.normalize(v * t + Right(v) * k);
                        Func<float2, float2, int, float> turn = (from, to, side) => { float x = math.atan2(math.dot(Right(from), to), math.dot(from, to)) * side; return x < -1e-3f ? x + 2f * math.PI : math.max(0f, x); };
                        float o = turn(leave, w, first), i = turn(w, arrive, last), length = (o + i) * r + t;
                        if (o > 1.8f || i > 1.8f || length > least) continue;
                        var parts = new[] { o * r, t, i * r };
                        if (parts.Any(x => x > 0.05f && x < 25f)) continue;
                        var l = new List<Bezier4x3>(); float3 at = a; float2 d = leave; float done = 0f;
                        for (int n = 0; n < 3; n++)
                        {
                            if (parts[n] <= 0.05f) continue;
                            float s = n == 0 ? first / r : n == 1 ? 0f : last / r; int cuts = math.max(1, (int)math.ceil(parts[n] / 150f - 0.01f));
                            for (int c = 1; c <= cuts; c++)
                            {
                                float len = parts[n] / cuts, x = len * s; float2 side = Right(d);
                                float2 q = at.xz + (s == 0f ? d * len : d * (math.sin(x) / s) + side * ((1f - math.cos(x)) / s)); float2 e = math.normalize(d * math.cos(x) + side * math.sin(x));
                                done += len; var to = new float3(q.x, math.lerp(a.y, b.y, done / length), q.y);
                                l.Add(Join(at, d, to, e)); at = to; d = e;
                            }
                        }
                        if (l.Count == 0 || math.distance(at.xz, b.xz) > 0.03f) continue;
                        // The last bit of rounding goes into the last piece, so that it ends exactly on the node.
                        var z = l[l.Count - 1]; l[l.Count - 1] = Join(z.a, Tangent(z, 0f), b, arrive);
                        best = l; least = length;
                    }
                if (best != null) { radius = r; return best; }
            }
            radius = 0f; return null;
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
        /// Heights for a highway, as flat as they can be: a straight line from end to end wherever the land allows it, over valleys and water on
        /// a bridge. It goes up or down only where it would be more than cut under the ground, more than fill above it, or in the way of low and
        /// high. along: the places of its nodes. ground: the land there, float.NaN over water. low: the road must be at least this high at a
        /// node, high: at most (float.MinValue and MaxValue: free). No piece is steeper than slope, and the two ends are fixed when given.
        /// bad: the first node that cannot be as high or low as it must, miss: by how much.
        /// </summary>
        public static float[] Grade(float[] along, float[] ground, float[] low, float[] high, float slope, float? first, float? last, float cut, float fill, out int bad, out float miss)
        {
            int n = along.Length;
            // The lowest line above all of v, and the highest below, that are nowhere steeper than the slope.
            Func<float[], int, float> up = (v, i) => { float r = float.MinValue; for (int k = 0; k < n; k++) if (v[k] > -1e6f) r = math.max(r, v[k] - slope * math.abs(along[k] - along[i])); return r; };
            Func<float[], int, float> down = (v, i) => { float r = float.MaxValue; for (int k = 0; k < n; k++) if (v[k] < 1e6f) r = math.min(r, v[k] + slope * math.abs(along[k] - along[i])); return r; };
            var least = new float[n]; var most = new float[n]; // what must be
            var under = new float[n]; var over = new float[n]; // what is wanted
            for (int i = 0; i < n; i++) { bool dry = !float.IsNaN(ground[i]); under[i] = dry ? ground[i] - cut : float.MinValue; over[i] = dry ? ground[i] + fill : float.MinValue; }
            bool land = over.Any(v => v > -1e6f);
            bad = -1; miss = 0f;
            for (int i = 0; i < n; i++)
            {
                least[i] = up(low, i); most[i] = down(high, i);
                if (first != null) { least[i] = math.max(least[i], first.Value - slope * along[i]); most[i] = math.min(most[i], first.Value + slope * along[i]); }
                if (last != null) { float d = along[n - 1] - along[i]; least[i] = math.max(least[i], last.Value - slope * d); most[i] = math.min(most[i], last.Value + slope * d); }
                // Where several miss by the same, the one that something really stands at.
                float lack = least[i] - most[i];
                if (lack > 0.05f && (lack > miss + 0.01f || lack > miss - 0.01f && (low[i] > least[i] - 0.01f || high[i] < most[i] + 0.01f))) { bad = i; miss = math.max(miss, lack); }
            }
            var a = new float[n]; var b = new float[n];
            for (int i = 0; i < n; i++)
            {
                a[i] = math.max(least[i], math.min(most[i], up(under, i)));
                b[i] = math.max(a[i], math.min(most[i], land ? math.max(up(over, i), least[i]) : float.MaxValue));
            }
            var y = new float[n];
            Func<int, float> near = i => math.clamp(float.IsNaN(ground[i]) ? a[i] : ground[i], a[i], b[i]);
            y[0] = first ?? near(0); y[n - 1] = last ?? near(n - 1);
            // The shortest line between a and b: like a thread pulled tight.
            for (int i = 0; i < n - 1;)
            {
                float lo = float.MinValue, hi = float.MaxValue; int atLo = -1, atHi = -1, to = -1; float at = 0f;
                for (int k = i + 1; k < n && to < 0; k++)
                {
                    float d = along[k] - along[i], x = ((k == n - 1 ? y[k] : a[k]) - y[i]) / d, z = ((k == n - 1 ? y[k] : b[k]) - y[i]) / d;
                    if (x > hi) { to = atHi; at = b[atHi]; }
                    else if (z < lo) { to = atLo; at = a[atLo]; }
                    else { if (x > lo) { lo = x; atLo = k; } if (z < hi) { hi = z; atHi = k; } }
                }
                if (to < 0) { to = n - 1; at = y[n - 1]; }
                for (int k = i + 1; k <= to; k++) y[k] = math.lerp(y[i], at, (along[k] - along[i]) / (along[to] - along[i]));
                i = to;
            }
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
