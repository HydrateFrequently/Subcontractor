using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Interchanges made to measure, for places where no ready-made one fits: diamond, half diamond, partial cloverleaf, trumpet and turbine.
    /// All follow the same rules, which are R's: the highway gets one lane more before a ramp leaves and after a ramp joins, and that lane runs
    /// straight on as the ramp (as in Partway). Exits come before entries, so nothing weaves. Ramps are arcs and straight parts that go over into
    /// each other without a kink; beside the highway they are level with it, and they climb only where they are clear of it.
    /// The highway runs along z through the origin at height 0. Everything is worked out for traffic on the right and mirrored for the left.
    /// No game types, so it is tested outside the game (tests/MadeTest.cs).
    /// </summary>
    internal static class Made
    {
        /// <summary>What the place allows and what meets there.</summary>
        public sealed class Spec
        {
            /// <summary>The highway: lanes and width of one carriageway, and the distance between the middles of the two.</summary>
            public int lanes = 3;
            public float width = 16f, gap = 24f, rampWidth = 8f;
            /// <summary>The bends of the ramps: as wide as radius where there is room, never under least. Loops may go down to loop.</summary>
            public float radius = 160f, least = 65f, loop = 30f;
            /// <summary>Free metres from the middle: along the highway each way, to its left (x below 0) and to its right.</summary>
            public float room = 1500f, roomLeft = 1500f, roomRight = 1500f;
            /// <summary>The other road. A two-way road: all its lanes, and crossGap 0. A highway: lanes and width of one carriageway, and the gap.</summary>
            public int crossLanes = 4;
            public float crossWidth = 24f, crossGap;
            /// <summary>From the highway's direction to the other road's, clockwise in degrees: 90 crosses it squarely.</summary>
            public float angle = 90f;
            /// <summary>The other road passes over the highway, by rise metres.</summary>
            public bool over = true;
            public float rise = 10f;
            /// <summary>1 where traffic keeps right, -1 where it keeps left.</summary>
            public float hand = 1f;
            public float rampSlope = 0.06f;
            /// <summary>There is a road type with one lane more. Otherwise a ramp parts from the outer lane.</summary>
            public bool wider = true;
            /// <summary>The smaller road comes down (or up) to the highway's height before its open ends.</summary>
            public bool ground = true;
            public Spec Copy() => (Spec)MemberwiseClone();

            internal float Y => over ? rise : -rise;
            /// <summary>Where the ramp's lane is, measured from the middle of the carriageway.</summary>
            internal float Off => (wider ? lanes + 1 : lanes - 1) * kLane / 2f;
            /// <summary>How far a ramp must move aside until the highway and it are two separate roads.</summary>
            internal float Aside => math.max(1f, (width + rampWidth) / 2f + kClear + 0.5f - Off);
            /// <summary>Metres that a ramp needs for its climb, with an easy start and end.</summary>
            internal float Climb => rise / (rampSlope * 0.97f) + kEase;
            internal bool Square => math.abs(angle - 90f) < 3f;
        }

        private const float kLane = 4f, kClear = 2f, kEase = 30f, kTail = 40f, kStop = 25f, kMost = 150f, kLeast = 25f, kCross = 0.05f;
        /// <summary>The extra lane of the highway: as in Partway, and shorter where there is little room.</summary>
        private static float Extra(Spec s) => s.room < 520f ? 100f : Partway.kExtra;

        // ---- lines ----

        /// <summary>A line of arcs and straight parts, each beginning in the direction in which the last one ended.</summary>
        private sealed class Line
        {
            public readonly List<Leg> legs = new List<Leg>();
            public readonly List<float> starts = new List<float> { 0f };
            public float2 at, dir;
            public float Length => starts[starts.Count - 1];
            public Line(float2 from, float2 way) { at = from; dir = math.normalize(way); }
            /// <summary>turn in radians, above 0 to the right.</summary>
            public Line Bend(float radius, float turn)
            {
                if (math.abs(turn) < 1e-4f) return this;
                return Add(new Leg { at = at, dir = dir, length = math.abs(turn) * radius, radius = turn > 0f ? radius : -radius });
            }
            public Line Go(float length) => length < 0.01f ? this : Add(new Leg { at = at, dir = dir, length = length });
            private Line Add(Leg l) { legs.Add(l); starts.Add(Length + l.length); at = On(l, l.length, out dir); return this; }
            private static float2 On(Leg l, float s, out float2 dir)
            {
                dir = l.dir;
                if (l.radius == 0f) return l.at + l.dir * s;
                float w = s / l.radius; float2 r = Layout.Right(l.dir);
                dir = l.dir * math.cos(w) + r * math.sin(w);
                return l.at + l.dir * (l.radius * math.sin(w)) + r * (l.radius * (1f - math.cos(w)));
            }
            public float2 At(float s, out float2 dir)
            {
                int i = 0; while (i < legs.Count - 1 && s > starts[i + 1]) i++;
                return On(legs[i], math.clamp(s - starts[i], 0f, legs[i].length), out dir);
            }
            /// <summary>How much it turns between two places, in radians.</summary>
            public float Turn(float a, float b)
            {
                float r = 0f;
                for (int i = 0; i < legs.Count; i++) if (legs[i].radius != 0f) r += math.max(0f, math.min(b, starts[i + 1]) - math.max(a, starts[i])) / math.abs(legs[i].radius);
                return r;
            }
            public List<float2> Points(float a, float b, float step)
            {
                var r = new List<float2>(); int n = math.max(1, (int)math.ceil((b - a) / step)); float2 d;
                for (int i = 0; i <= n; i++) r.Add(At(math.lerp(a, b, i / (float)n), out d));
                return r;
            }
        }

        private static float Apart(List<float2> a, List<float2> b)
        {
            float r = float.MaxValue;
            foreach (var p in a) foreach (var q in b) r = math.min(r, math.distancesq(p, q));
            return math.sqrt(r);
        }

        /// <summary>Turns, mirrors and moves a part; back: its traffic runs the other way, which a mirrored part needs to keep to its side.</summary>
        private struct Map
        {
            public float2 x, z; public bool back;
            public float2 P(float2 p) => x * p.x + z * p.y;
            public static readonly Map None = new Map { x = new float2(1f, 0f), z = new float2(0f, 1f) };
            public static readonly Map MirrorX = new Map { x = new float2(-1f, 0f), z = new float2(0f, 1f), back = true };
            public static readonly Map MirrorZ = new Map { x = new float2(1f, 0f), z = new float2(0f, -1f), back = true };
            public static readonly Map Round = new Map { x = new float2(-1f, 0f), z = new float2(0f, -1f) };
            /// <summary>First the other, then this one.</summary>
            public Map After(Map o) => new Map { x = P(o.x), z = P(o.z), back = back != o.back };
            /// <summary>Quarter turns to the left.</summary>
            public static Map Quarters(int n) { var m = None; for (int i = 0; i < (n & 3); i++) m = new Map { x = new float2(0f, 1f), z = new float2(-1f, 0f) }.After(m); return m; }
        }

        // ---- roads ----

        /// <summary>A place where a ramp leaves a carriageway or joins it, along its traffic.</summary>
        private sealed class Joint { public float s; public bool leaves; public int node; }

        private sealed class Draft
        {
            public readonly Spec spec;
            public readonly List<Layout.Piece> pieces = new List<Layout.Piece>();
            private int m_Next;
            public string why;
            public Draft(Spec s) { spec = s; }
            public int Node() => m_Next++;

            private void Add(Map m, float2 a, float2 da, float ya, float2 b, float2 db, float yb, int na, int nb, Role role, int lanes, float width, bool twoWay = false)
            {
                a = m.P(a); b = m.P(b); da = m.P(da); db = m.P(db);
                var c = Layout.Join(new float3(a.x, ya, a.y), da, new float3(b.x, yb, b.y), db);
                pieces.Add(new Layout.Piece
                {
                    curve = m.back ? new Bezier4x3(c.d, c.c, c.b, c.a) : c, nodes = m.back ? new int2(nb, na) : new int2(na, nb),
                    highway = !twoWay, oneway = !twoWay, lanes = lanes, width = width, role = role
                });
            }

            /// <summary>
            /// One carriageway, straight on from a place, with its joints. Cut only where it must be: the game refused short pieces beside a ramp
            /// (see Partway.Make), so a stretch between two joints is cut into equal parts of at most kMost.
            /// </summary>
            public void Carriage(Map m, float2 from, float2 way, float length, float y, int lanes, float width, IEnumerable<Joint> joints, int first = -1, int last = -1)
            {
                var all = joints.OrderBy(j => j.s).ToList();
                float extra = Extra(spec), done = 0f; int node = first >= 0 ? first : Node(); float2 right = Layout.Right(way);
                Action<float, int, bool> to = (s, end, wide) =>
                {
                    if (s - done < 29f) { why = why ?? "its ramps leave and join too close together"; return; }
                    int n = math.max(1, (int)math.ceil((s - done) / kMost - 0.01f));
                    float2 o = from + right * (wide ? kLane / 2f : 0f);
                    for (int i = 1; i <= n; i++)
                    {
                        int next = i == n ? end : Node();
                        Add(m, o + way * math.lerp(done, s, (i - 1) / (float)n), way, y, o + way * math.lerp(done, s, i / (float)n), way, y, node, next, wide ? Role.HighwayWide : Role.Highway, wide ? lanes + 1 : lanes, wide ? width + kLane : width);
                        node = next;
                    }
                    done = s;
                };
                foreach (var j in all)
                {
                    if (!spec.wider) to(j.s, j.node, false);
                    else if (j.leaves) { to(j.s - extra, Node(), false); to(j.s, j.node, true); }
                    else { to(j.s, j.node, false); to(j.s + extra, Node(), true); }
                }
                to(length, last >= 0 ? last : Node(), false);
            }

            /// <summary>
            /// A ramp or a crossing road along a line: height ya up to from, yb after to, and one even slope with an easy start and end between
            /// them. Nodes come where a bend begins or ends and where the slope does, unless that would make a very short piece.
            /// </summary>
            public void Along(Map m, Line l, float ya, float yb, float from, float to, float slope, int na, int nb, Role role, int lanes, float width, bool twoWay = false, float most = 90f)
            {
                float rise = yb - ya, run = to - from, ease = math.min(kEase, run / 4f), steep = math.abs(rise) < 0.01f ? 0f : math.abs(rise) / math.max(1f, run - ease);
                if (steep > slope + 1e-3f) { why = why ?? "a ramp would be too steep"; return; }
                Func<float, float> y = s =>
                {
                    if (math.abs(rise) < 0.01f || s <= from) return ya; if (s >= to) return yb;
                    float x = s - from, back = to - s, g = rise / (run - ease);
                    return x < ease ? ya + g * x * x / (2f * ease) : back < ease ? yb - g * back * back / (2f * ease) : ya + g * (x - ease / 2f);
                };
                var cuts = new List<float> { 0f, l.Length };
                Action<float> cut = s => { if (cuts.All(c => math.abs(c - s) >= kLeast)) cuts.Add(s); };
                if (math.abs(rise) > 0.01f) { cut(from); cut(to); }
                foreach (float s in l.starts) cut(s);
                cuts.Sort();
                int node = na;
                for (int i = 0; i + 1 < cuts.Count; i++)
                {
                    float a = cuts[i], b = cuts[i + 1];
                    // Where it is level beside a highway or another ramp, it stays one piece for as long as it can.
                    int n = math.max((int)math.ceil((b - a) / (b <= from + 1f || a >= to - 1f ? math.max(most, kMost) : most) - 0.02f), (int)math.ceil(l.Turn(a, b) / math.radians(61f)));
                    n = math.max(1, math.min(n, (int)((b - a) / kLeast)));
                    for (int k = 1; k <= n; k++)
                    {
                        float p = math.lerp(a, b, (k - 1) / (float)n), q = math.lerp(a, b, k / (float)n); float2 dp, dq;
                        float2 u = l.At(p, out dp), v = l.At(q, out dq);
                        int next = i + 2 == cuts.Count && k == n ? nb : Node();
                        Add(m, u, dp, y(p), v, dq, y(q), node, next, role, lanes, width, twoWay);
                        node = next;
                    }
                }
            }

            public void Ramp(Map m, Line l, float ya, float yb, float from, float to, int na, int nb) => Along(m, l, ya, yb, from, to, spec.rampSlope, na, nb, Role.Ramp, 1, spec.rampWidth);

            public Design Done(string name, string title)
            {
                if (why != null) return null;
                if (spec.hand < 0f)
                {
                    Func<float3, float3> flip = p => new float3(-p.x, p.y, p.z);
                    foreach (var p in pieces) p.curve = new Bezier4x3(flip(p.curve.a), flip(p.curve.b), flip(p.curve.c), flip(p.curve.d));
                }
                var l = new Layout(pieces);
                float2 lo = l.nodes[0].xz, hi = lo;
                foreach (var p in l.nodes) { lo = math.min(lo, p.xz); hi = math.max(hi, p.xz); }
                if (math.max(-lo.y, hi.y) > spec.room + 1f || -lo.x > (spec.hand < 0f ? spec.roomRight : spec.roomLeft) + 1f || hi.x > (spec.hand < 0f ? spec.roomLeft : spec.roomRight) + 1f) return null;
                return new Design { name = name, title = title, layout = l, weave = l.Weave(), missing = l.Missing().Count, size = math.cmax(hi - lo), made = true };
            }
        }

        /// <summary>The same place seen in a mirror: everything here is worked out for traffic on the right.</summary>
        private static Spec Seen(Spec s)
        {
            if (s.hand >= 0f) return s;
            var o = s.Copy(); o.angle = 180f - s.angle; o.roomLeft = s.roomRight; o.roomRight = s.roomLeft; return o;
        }

        private static string Name(string type, float radius) => $"Made {type}, ramps {radius:0} m";

        // ---- diamond ----

        /// <summary>
        /// The line of a diamond's off-ramp: it moves shift metres aside, and arrives in the highway's direction again. It leaves at the angle at
        /// which its climb fits; where the shift is too small for that, a straight part before the end makes up for it.
        /// </summary>
        private static Line Slant(Spec s, float2 at, float shift, float radius, float before, out float level, out float up)
        {
            float need = s.Climb, had = -1f, th = 0f, r1 = 0f, r2 = 0f, mid = 0f;
            for (int deg = 34; deg >= 6; deg--)
            {
                float w = math.radians(deg), c = math.cos(w), a = math.max(math.max(radius, s.Aside / (1f - c)), 30f / w), b = math.max(radius, 30f / w), t = (shift - (a + b) * (1f - c)) / math.sin(w);
                if (t < 30f || a > 900f) continue;
                if (t + b * w > had) { had = t + b * w; th = w; r1 = a; r2 = b; mid = t; }
                if (had >= need) break;
            }
            level = up = 0f;
            if (had < 0f) return null;
            var l = new Line(at, new float2(0f, 1f)).Bend(r1, th).Go(mid).Bend(r2, -th);
            level = r1 * th;
            float more = math.max(before, need - had); // a bit of straight road that is shorter than a piece is left out
            if (more > 0f && more + kStop < 30f) more = 30f - kStop;
            l.Go(more + kStop); up = l.Length - kStop;
            return l;
        }

        /// <summary>
        /// Four ramps, and the other road on a bridge (or under the highway). The off-ramp and the on-ramp of one side meet the road at the same
        /// place, across from each other. ends: the road comes from the right side only and ends at the far ramps. half: only the ramps towards z
        /// above 0 (1) or below 0 (-1), 0 for all.
        /// </summary>
        public static Design Diamond(Spec spec, bool ends = false, int half = 0)
        {
            var s = Seen(spec); var d = new Draft(s);
            if (s.crossGap > 0f) return null; // two carriageways would need two junctions for each ramp
            float radius = math.max(s.least, s.radius), xj = s.gap / 2f + s.Off, shift = math.clamp(50f + radius * 0.2f, 60f, 115f);
            float side = math.min(s.roomLeft, s.roomRight) - xj - 60f; if (side < 32f) return null; shift = math.min(shift, side);
            float2 u = new float2(math.sin(math.radians(s.angle)), math.cos(math.radians(s.angle)));
            float2 east = u * ((xj + shift) / u.x);
            float level, up;
            var off = Slant(s, new float2(xj, 0f), shift, radius, 0f, out level, out up);
            if (off == null) return null;
            float run = off.at.y, y = s.Y; // from the joint to the crossing road, along the highway
            // The same line for all four, moved so that it ends on the road.
            float reach = run + math.abs(east.y) + Extra(s) * (s.wider ? 1f : 0f) + kTail;
            int e = d.Node(), w = d.Node();
            for (int k = 0; k < 2; k++)
            {
                var m = k == 0 ? Map.None : Map.Round; int node = k == 0 ? e : w;
                bool exit = half == 0 || half == (k == 0 ? -1 : 1), entry = half == 0 || half == (k == 0 ? 1 : -1);
                var joints = new List<Joint>();
                if (exit)
                {
                    var j = new Joint { s = reach + east.y - run, leaves = true, node = d.Node() }; joints.Add(j);
                    var l = Slant(s, new float2(xj, east.y - run), shift, radius, 0f, out level, out up);
                    d.Ramp(m, l, 0f, y, level, up, j.node, node);
                }
                if (entry)
                {
                    // The off-ramp of the same side in a mirror, with its traffic the other way.
                    var j = new Joint { s = reach + east.y + run, node = d.Node() }; joints.Add(j);
                    var l = Slant(s, new float2(xj, -east.y - run), shift, radius, 0f, out level, out up);
                    d.Ramp(m.After(Map.MirrorZ), l, 0f, y, level, up, j.node, node);
                }
                d.Carriage(m, new float2(s.gap / 2f, -reach), new float2(0f, 1f), reach * 2f, 0f, s.lanes, s.width, joints);
            }
            Cross(d, u, new[] { w, e }, new[] { -east, east }, !ends);
            return d.Done(Name(half != 0 ? "Half Diamond" : ends ? "Diamond T" : "Diamond", radius), null);
        }

        public static Design HalfDiamond(Spec s, int side) => Diamond(s, false, side >= 0 ? 1 : -1);

        /// <summary>The crossing road through its junctions, level between them, and down to the highway's height outside when that is asked for.</summary>
        private static void Cross(Draft d, float2 u, int[] nodes, float2[] places, bool left)
        {
            var s = d.spec; float y = s.Y;
            for (int i = 0; i + 1 < nodes.Length; i++)
            {
                var l = new Line(places[i], u).Go(math.distance(places[i], places[i + 1]));
                d.Along(Map.None, l, y, y, 0f, 0f, 1f, nodes[i], nodes[i + 1], Role.Crossing, s.crossLanes, s.crossWidth, true, kMost);
            }
            float down = s.rise / kCross + kEase;
            foreach (int side in left ? new[] { -1, 1 } : new[] { 1 })
            {
                int i = side < 0 ? 0 : nodes.Length - 1;
                var l = new Line(places[i], u * side).Go(s.ground ? 30f + down + kTail : 60f);
                d.Along(Map.None, l, y, s.ground ? 0f : y, 30f, 30f + down, kCross, nodes[i], d.Node(), Role.Crossing, s.crossLanes, s.crossWidth, true, 80f);
            }
        }

        // ---- partial cloverleaf ----

        /// <summary>The two ramps of one carriageway, both before the crossing road: the off-ramp around a loop that is the on-ramp.</summary>
        private sealed class Pair { public Line off, loop; public float offLevel, offUp, loopLevel, loopUp; public float2 inner, outer; public float exit, entry; }

        private static Pair Both(Spec s, float angle, float radius, float loop)
        {
            var p = new Pair(); float xj = s.gap / 2f + s.Off, sep = math.acos(math.max(0f, 1f - s.Aside / loop));
            float cot = math.cos(math.radians(angle)) / math.sin(math.radians(angle));
            // The loop: from the road back along the highway, and round to the right onto it. Its last part is level with the highway.
            float last = math.max(sep, math.radians(60f)), turn = loop * (math.PI - last), go = math.max(30f, s.Climb - turn);
            float xi = xj + 2f * loop, xo = xi + math.max(45f, s.rampWidth + 24f);
            p.inner = new float2(xi, xi * cot); p.outer = new float2(xo, xo * cot);
            p.loop = new Line(p.inner, new float2(0f, -1f)).Go(kStop + go).Bend(loop, math.PI);
            p.loopLevel = kStop; p.loopUp = kStop + go + turn; p.entry = p.loop.at.y;
            var body = p.loop.Points(0f, p.loop.Length, 5f);
            for (float before = 0f; before < 400f; before += 10f)
            {
                var l = Slant(s, new float2(xj, 0f), xo - xj, radius, before, out p.offLevel, out p.offUp);
                if (l == null) return null;
                float run = l.at.y; p.exit = p.outer.y - run;
                p.off = Slant(s, new float2(xj, p.exit), xo - xj, radius, before, out p.offLevel, out p.offUp);
                if (Apart(p.off.Points(p.offLevel, p.off.Length, 5f), body) >= s.rampWidth + 3f && p.entry - p.exit > 60f) return p;
            }
            return null;
        }

        /// <summary>
        /// Two loops and two slanted ramps, in only two of the four quarters. kind A: the loops are on-ramps, before the road. B: they are
        /// off-ramps, behind it. Folded: both pairs lie on the same side of the crossing road (z below 0), for a river or a railway on the other.
        /// </summary>
        public static Design PartialCloverleaf(Spec spec, char kind = 'A')
        {
            var s = Seen(spec); var d = new Draft(s);
            if (s.crossGap > 0f) return null;
            float radius = math.max(s.least, s.radius * 0.75f), loop = math.clamp(s.radius * 0.45f, s.loop, 75f), y = s.Y;
            float2 u = new float2(math.sin(math.radians(s.angle)), math.cos(math.radians(s.angle)));
            // The part is always worked out as the off-ramp and loop of the carriageway on the right, before the road. In a mirror the road lies at the other angle.
            var maps = kind == 'A' ? new[] { Map.None, Map.Round } : kind == 'B' ? new[] { Map.MirrorZ, Map.Round.After(Map.MirrorZ) } : new[] { Map.None, Map.MirrorX };
            var both = maps.Select(m => Both(s, m.back ? 180f - s.angle : s.angle, radius, loop)).ToArray();
            if (both.Any(p => p == null)) return null;
            float reach = both.Max(p => math.max(-p.exit, p.entry + (s.wider ? 0f : -200f)) + (s.wider ? Extra(s) : 0f)) + kTail;
            reach = math.max(reach, both.Max(p => p.entry) + Extra(s) + kTail + 1f);
            var nodes = new int[4]; var places = new float2[4]; // along the road from the left
            for (int k = 0; k < 2; k++)
            {
                var m = maps[k]; var p = both[k];
                int inner = d.Node(), outer = d.Node(), exit = d.Node(), entry = d.Node();
                float2 pi = m.P(p.inner), po = m.P(p.outer); bool right = pi.x > 0f;
                nodes[right ? 2 : 1] = inner; places[right ? 2 : 1] = pi; nodes[right ? 3 : 0] = outer; places[right ? 3 : 0] = po;
                d.Ramp(m, p.off, 0f, y, p.offLevel, p.offUp, exit, outer);
                d.Ramp(m, p.loop, y, 0f, p.loopLevel, p.loopUp, inner, entry);
                d.Carriage(m, new float2(s.gap / 2f, -reach), new float2(0f, 1f), reach * 2f, 0f, s.lanes, s.width, new[] { new Joint { s = reach + p.exit, leaves = true, node = exit }, new Joint { s = reach + p.entry, node = entry } });
            }
            Cross(d, u, nodes, places, true);
            return d.Done(Name(kind == 'F' ? "Folded Diamond" : "Partial Cloverleaf " + kind, loop), null);
        }

        // ---- trumpet ----

        /// <summary>
        /// A highway that ends at another one; it comes from the right side. One loop, one ramp around it, and two plain ramps on the near side.
        /// loopIn false: traffic that leaves the highway takes the loop. True: traffic that joins it does.
        /// </summary>
        public static Design Trumpet(Spec spec, bool loopIn = false)
        {
            var s = Seen(spec); var d = new Draft(s);
            var all = loopIn ? Map.MirrorZ : Map.None; // the other kind is this one in a mirror, with its traffic the other way
            float y = s.Y, xj = s.gap / 2f + s.Off, loop = math.clamp(s.radius * 0.4f, s.loop, 75f), wide = math.max(s.radius, 100f), cg = math.max(s.crossGap, s.rampWidth + 8f), zb = cg / 2f - kLane / 2f;
            float edge = s.gap / 2f + s.width / 2f + kLane + 4f; // the bridge has its full height from here on

            // The loop, for traffic that comes down on the left side: under the bridge, off to the right and round onto it.
            float sep = math.max(math.acos(math.max(0f, 1f - s.Aside / loop)), math.radians(50f));
            float bit = loop + xj - edge; if (bit < kLeast) bit = 0f; // the straight part before the bridge, when it is long enough for a piece
            float have = loop * (math.PI * 1.5f - sep) + bit, more = math.max(0f, s.Climb - have);
            float2 mid = new float2(-xj - loop, -zb - loop - more); // the middle of its lower half
            // The ramp around it runs at an even distance and then swings back to the highway.
            float around = 2f * zb + loop, back = 0f, t = 0f, r2 = wide;
            for (int deg = 52; deg >= 24 && t < 30f; deg -= 2)
            {
                back = math.radians(deg);
                t = (loop + around * math.cos(back) - r2 * (1f - math.cos(back))) / math.sin(back);
            }
            if (t < 30f) return null;
            // The near side: a quarter turn with a straight part in its middle, as long as the climb needs. Its first part is still beside the ramp on the bridge.
            float near = math.max(s.radius, 100f), half = near * math.PI / 4f, over = math.max(near * math.acos(math.max(0f, 1f - (s.rampWidth + 1f) / near)), kLeast);
            float lastPart = math.max(near * math.acos(math.max(0f, 1f - s.Aside / near)), kLeast), straight = math.max(30f, s.Climb - (2f * half - over - lastPart));
            float leg = near + straight / math.sqrt(2f), fork = xj + leg, joint = cg / 2f + kLane / 2f + leg;

            int split = d.Node(), meet = d.Node(), out1 = d.Node(), in1 = d.Node(), out2 = d.Node(), in2 = d.Node();
            var down = new float2(0f, -1f); var west = new float2(-1f, 0f);
            var l = new Line(new float2(-xj, mid.y), down).Bend(loop, math.PI).Go(more).Bend(loop, math.PI / 2f);
            float full = l.Length + bit; // where it has the bridge's height
            l.Go(loop + xj + fork);
            d.Ramp(all, l, 0f, y, sep * loop, full, out2, meet);

            l = new Line(new float2(fork, zb), west).Go(fork + edge);
            float first = l.Length; l.Go(xj + loop - edge).Bend(around, -math.PI / 2f).Go(more).Bend(around, -back).Go(t).Bend(r2, back);
            d.Ramp(all, l, y, 0f, first, l.Length - r2 * back, split, in2);
            float low = l.at.y;

            l = new Line(new float2(fork, cg / 2f + kLane / 2f), west).Bend(near, math.PI / 4f).Go(straight).Bend(near, math.PI / 4f);
            d.Ramp(all, l, y, 0f, over, l.Length - lastPart, split, in1);
            l = new Line(new float2(fork, cg / 2f + kLane / 2f), west).Bend(near, math.PI / 4f).Go(straight).Bend(near, math.PI / 4f);
            d.Ramp(all.After(Map.MirrorZ), l, y, 0f, over, l.Length - lastPart, meet, out1);

            float extra = s.wider ? Extra(s) : 0f, bottom = math.min(low - extra, -joint - extra) - kTail, top = math.max(joint + extra, mid.y + extra + 30f) + kTail;
            d.Carriage(all, new float2(s.gap / 2f, bottom), new float2(0f, 1f), top - bottom, 0f, s.lanes, s.width, new[] { new Joint { s = -joint - bottom, leaves = true, node = out1 }, new Joint { s = joint - bottom, node = in1 } });
            d.Carriage(all, new float2(-s.gap / 2f, top), down, top - bottom, 0f, s.lanes, s.width, new[] { new Joint { s = top - mid.y, leaves = true, node = out2 }, new Joint { s = top - low, node = in2 } });

            // The other highway: two lanes at the fork, one for each ramp.
            float two = s.crossWidth - (s.crossLanes - 2) * kLane; var none = new Joint[0];
            for (int k = 0; k < 2; k++)
            {
                var m = k == 0 ? all : all.After(Map.MirrorZ); int node = k == 0 ? split : meet, mouth = d.Node();
                bool change = s.crossLanes != 2; int before = change ? d.Node() : mouth;
                if (change) d.Carriage(m, new float2(fork + 130f, cg / 2f), west, 60f, y, s.crossLanes, s.crossWidth, none, mouth, before);
                d.Carriage(m, new float2(fork + 70f, cg / 2f), west, 70f, y, 2, two, none, before, node);
            }
            return d.Done(Name(loopIn ? "Trumpet B" : "Trumpet A", loop), null);
        }

        // ---- turbine ----

        /// <summary>What the turbine's search looks for: the ramps of one arm as lines and where they climb. The other arms are the same, turned.</summary>
        private sealed class Wheel { public Line left, right; public float exit, entry, fork, meet, from, to, rightFrom, rightTo; }

        /// <summary>
        /// The left ramp: a long slant off the highway, under (or over) the other one, a wide left bend over the first one, and back in a wide right
        /// bend. The right ramp parts from it soon after the exit and shares the last bend of the ramp from the opposite side. Null when a part does not fit.
        /// </summary>
        private static Wheel Spin(Spec s, float radius, float slant, float back, float before)
        {
            float xj = s.gap / 2f + s.Off, d1 = math.radians(15f), r1 = math.max(s.radius, s.Aside / (1f - math.cos(d1))), r2 = radius * 2f;
            var w = new Wheel { fork = r1 * d1 };
            // Laid out from the exit at z 0, then moved so that it ends on the other highway's lane.
            Func<float2, Line> lay = p => new Line(p, new float2(0f, 1f)).Bend(r1, d1).Go(slant).Bend(radius, -(math.PI / 2f + d1 + back)).Bend(r2, back);
            var l = lay(new float2(xj, 0f)); w.exit = l.at.y - xj; if (w.exit < 100f) return null; // how far before the middle
            w.left = l = lay(new float2(xj, -w.exit)); w.entry = -l.at.x; w.meet = l.Length - r2 * back; if (w.entry < 100f) return null;
            // The right ramp: from the fork to where the ramp from the opposite side begins its last bend, one bend and straight parts.
            float2 df, dm, f = l.At(w.fork, out df), m = -l.At(w.meet, out dm); dm = -dm;
            float det = df.x * dm.y - df.y * dm.x; if (math.abs(det) < 1e-3f) return null;
            float2 v = m - f; float a = (v.x * dm.y - v.y * dm.x) / det, b = (df.x * v.y - df.y * v.x) / det, turn = math.acos(math.clamp(math.dot(df, dm), -1f, 1f));
            if (a < 30f || b < 30f) return null;
            float bend = math.min(math.min(a, b) / math.tan(turn / 2f), 1200f), cut = bend * math.tan(turn / 2f); if (bend < 140f || bend * turn < 35f) return null;
            Func<float, float> part = x => x < 26f ? 0f : x; // no straight bits that are shorter than a piece
            if (part(a - cut) != a - cut && a - cut > 0.5f || part(b - cut) != b - cut && b - cut > 0.5f) return null;
            w.right = new Line(f, df).Go(a - cut).Bend(bend, turn).Go(b - cut);
            float off = s.rampWidth + kClear; // level until the two ramps are apart
            w.rightFrom = a - cut > 1f ? a - cut + kLeast : math.sqrt(2f * bend * off); w.rightTo = w.right.Length - math.sqrt(2f * radius * off);
            if (w.rightTo - w.rightFrom < s.Climb) return null;
            // Where the left ramp is clear of the other highway, and where it must have its height for the crossing after that.
            float edge = s.gap / 2f + s.width / 2f + kLane + s.rampWidth / 2f + kClear, clear = -1f, next = -1f; float2 d;
            for (float x = w.fork; x < w.meet; x += 4f) { var p = l.At(x, out d); if (clear < 0f && p.y > edge) clear = x; if (next < 0f && p.y > edge && p.x < edge) next = x; }
            if (clear < 0f || next < 0f) return null;
            w.from = clear + before; w.to = w.from + s.Climb;
            return w.to > next ? null : w;
        }

        /// <summary>Every ramp clear of every other, beside, above or below it.</summary>
        private static bool Clear(Spec s, Wheel w, float step)
        {
            const float kNear = 75f;
            float need = s.rampWidth + kClear + 1f, h = s.rise;
            Func<float, float, float, float> up = (x, a, b) => { float e = math.min(kEase, (b - a) / 4f), t = math.clamp(x - a, 0f, b - a), g = h / (b - a - e), o = b - a - t; return t < e ? g * t * t / (2f * e) : o < e ? h - g * o * o / (2f * e) : g * (t - e / 2f); };
            var left = w.left.Points(0f, w.left.Length, step); var right = w.right.Points(0f, w.right.Length, step);
            float ls = w.left.Length / (left.Count - 1), rs = w.right.Length / (right.Count - 1);
            var ly = left.Select((p, i) => up(i * ls, w.from, w.to)).ToArray(); var ry = right.Select((p, i) => up(i * rs, w.rightFrom, w.rightTo)).ToArray();
            // k: how many quarter turns the second is ahead. An odd number: it begins on the other highway, so its heights are the other way up.
            Func<List<float2>, float[], int, int, List<float2>, float[], int, int, int, bool> free = (a, ay, a0, a1, b, by, b0, b1, k) =>
            {
                var m = Map.Quarters(k);
                foreach (bool swap in new[] { false, true }) // the first one begins on the lower highway, or on the higher one
                    for (int j = b0; j < b1; j++)
                    {
                        var q = m.P(b[j]); float y = (k & 1) == 1 != swap ? h - by[j] : by[j];
                        for (int i = a0; i < a1; i++) if (math.distancesq(a[i], q) < need * need && math.abs((swap ? h - ay[i] : ay[i]) - y) < h - 0.2f) return false;
                    }
                return true;
            };
            int n = left.Count, r = right.Count;
            if (!free(left, ly, 0, n, left, ly, 0, n, 1) || !free(left, ly, 0, n, left, ly, 0, n, 2)) return false;
            // The right ramp shares its fork with the left one, and its end with the one from the opposite side.
            return free(left, ly, (int)math.ceil((w.fork + kNear) / ls), n, right, ry, (int)math.ceil(kNear / rs), r, 0) && free(left, ly, 0, (int)((w.meet - kNear) / ls), right, ry, 0, r - (int)math.ceil(kNear / rs), 2)
                && free(left, ly, 0, n, right, ry, 0, r, 1) && free(left, ly, 0, n, right, ry, 0, r, 3);
        }

        /// <summary>
        /// Two highways that cross, on two levels: each has one exit before the middle, where the ramps part, and one entry behind it. The four left
        /// ramps turn around the middle like a wheel; each one passes the other highway while it is still at its own height and only then climbs.
        /// Large, but nothing weaves and there are no loops.
        /// </summary>
        public static Design Turbine(Spec spec)
        {
            var s = Seen(spec);
            if (!s.Square || s.crossGap <= 0f || !s.wider) return null;
            // The ramps are the same all around, so both highways must be of the same kind.
            if (math.abs(s.gap - s.crossGap) > 0.5f || s.lanes != s.crossLanes || math.abs(s.width - s.crossWidth) > 0.5f) return null;
            Wheel w = null; float radius = math.max(150f, s.radius);
            // The slant goes with the angle of the last bend, so that the wheel sits around the middle: found by trying thousands (2026-12-24).
            foreach (float r in Enumerable.Range(0, 30).Select(i => radius + i * 8f))
            {
                foreach (float before in new[] { 0.45f, 0.5f, 0.4f, 0.55f, 0.35f, 0.6f })
                    foreach (float back in new[] { 55f, 54f, 56f, 53f, 57f, 52f, 58f })
                        foreach (float off in new[] { 0f, 0.03f, -0.03f, 0.06f, -0.06f, 0.09f, -0.09f })
                        {
                            if (w != null) continue;
                            var t = Spin(s, r, r * (2.24f + 0.0975f * (back - 52f) + off), math.radians(back), r * before);
                            if (t != null && Clear(s, t, 24f) && Clear(s, t, 8f)) { w = t; radius = r; } // the rough look finds most collisions, nine times faster
                        }
                if (w != null) break;
            }
            if (w == null) return null;
            var d = new Draft(s); float reach = math.max(w.exit, w.entry) + Extra(s) + kTail;
            var exit = new int[4]; var entry = new int[4]; var fork = new int[4]; var meet = new int[4];
            for (int k = 0; k < 4; k++) { exit[k] = d.Node(); entry[k] = d.Node(); fork[k] = d.Node(); meet[k] = d.Node(); }
            for (int k = 0; k < 4; k++)
            {
                // Arm k is the traffic that comes from the south, turned k quarters to the left; its left ramp joins the carriageway of the next one.
                var m = Map.Quarters(k); bool upper = (k & 1) == 1; float y = upper ? s.Y : 0f, z = upper ? 0f : s.Y;
                d.Carriage(m, new float2(s.gap / 2f, -reach), new float2(0f, 1f), reach * 2f, y, s.lanes, s.width, new[] { new Joint { s = reach - w.exit, leaves = true, node = exit[k] }, new Joint { s = reach + w.entry, node = entry[k] } });
                Func<float, float, Line> part = (a, b) => Part(w.left, a, b);
                d.Ramp(m, part(0f, w.fork), y, y, 0f, 0f, exit[k], fork[k]);
                d.Ramp(m, part(w.fork, w.meet), y, z, w.from - w.fork, w.to - w.fork, fork[k], meet[(k + 1) & 3]);
                d.Ramp(m, part(w.meet, w.left.Length), z, z, 0f, 0f, meet[(k + 1) & 3], entry[(k + 1) & 3]);
                d.Ramp(m, w.right, y, z, w.rightFrom, w.rightTo, fork[k], meet[(k + 3) & 3]);
            }
            return d.Done(Name("Turbine", radius), null);
        }

        /// <summary>The part of a line between two places where a bend begins or ends.</summary>
        private static Line Part(Line l, float a, float b)
        {
            Line r = null;
            for (int i = 0; i < l.legs.Count; i++)
            {
                if (l.starts[i] < a - 0.01f || l.starts[i + 1] > b + 0.01f) continue;
                var g = l.legs[i]; if (r == null) r = new Line(g.at, g.dir);
                if (g.radius == 0f) r.Go(g.length); else r.Bend(math.abs(g.radius), g.length / g.radius);
            }
            return r;
        }

        // ---- choice ----

        /// <summary>Every kind for what meets here, each in up to three sizes, and only those that fit the room. The easiest bends come first.</summary>
        public static List<Design> For(string joins, Spec spec)
        {
            var r = new List<Design>();
            var sizes = new[] { spec.radius, math.sqrt(math.max(spec.least, 1f) * spec.radius), spec.least }.Select(x => math.max(spec.least, math.round(x / 5f) * 5f)).Distinct().ToList();
            foreach (float x in sizes)
            {
                var s = spec.Copy(); s.radius = x;
                var some = new List<Design>();
                if (joins == "road_crosses" || joins == "road_ends")
                {
                    bool ends = joins == "road_ends";
                    some.Add(Diamond(s, ends));
                    // Where the road ends, a cloverleaf ramp would meet nothing but the end of the road at its far side.
                    if (!ends) foreach (char kind in "ABF") some.Add(PartialCloverleaf(s, kind));
                }
                else if (joins == "highway_ends") { some.Add(Trumpet(s)); some.Add(Trumpet(s, true)); }
                else if (joins == "highway_crosses") some.Add(Turbine(s));
                r.AddRange(some.Where(d => d != null && !r.Any(o => o.name == d.name)));
            }
            return r;
        }

    }
}
