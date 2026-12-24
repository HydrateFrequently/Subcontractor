using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The road calculator: does a road fit between two places, and when it does not, which road that differs least from it does?
    /// Knows nothing of the game: what stands on the land comes in through Land, so all of this is tested outside the game.
    /// </summary>
    internal static class Fit
    {
        public const float kPiece = 80f, kOverWater = 6f, kSpare = 1f, kCut = 6f, kFill = 12f, kOff = 150f;
        /// <summary>Steeper than this is not offered as a solution.</summary>
        public const float kSteep = 0.06f;
        /// <summary>Over a mountain a road at 4% stood 93 m above the ground (standard test, 2026-12-24): costly, and no player builds it unasked.</summary>
        public const float kTall = 40f;

        public sealed class Road { public Bezier4x3 curve; public Bounds1 body; public float width; public string name, id; internal float2 lo, hi; internal bool known; }
        public sealed class House { public float2 at, front, half; public float bottom, top; public bool placed; public string name, id; public object key; }

        public sealed class Land
        {
            public Func<float2, float> ground;
            public Func<float2, float?> water;
            public List<Road> roads = new List<Road>();
            public List<House> houses = new List<House>();
        }

        /// <summary>What was asked for. points run from end to end along the middle; the directions and heights are those of open ends, or null.</summary>
        public sealed class Ask
        {
            public List<float2> points;
            public float2? first, last;
            public float? ya, yb;
            /// <summary>reach: from the middle to the outer side. above and below: the body of the road itself.</summary>
            public float floor, slope, reach, above, below;
            /// <summary>The highest that a bridge may stand above the ground or the water.</summary>
            public float tall = kTall;
            public List<float2> later = new List<float2>();
            /// <summary>Places where tighter bends than floor are fine: beside interchanges (R, 2026-12-24). Null: none.</summary>
            public List<Near> compact;
            /// <summary>Places where the road stays nearly level because an interchange stands or comes there. Null: none.</summary>
            public List<Flat> flats;
            /// <summary>The line is chosen already (exact arcs between two fixed ends, or a found way over the land): only heights and obstacles are worked out.</summary>
            public Layout.Route given;
            /// <summary>How far an end was moved from where it is: the road can then only be built after that.</summary>
            public float2 movedA, movedB;
            public bool Moved => math.any(movedA != 0f) || math.any(movedB != 0f);
            /// <summary>In words, what differs from the question.</summary>
            public string change;
            public float cost;
            public Ask Copy() { var a = (Ask)MemberwiseClone(); a.points = points.ToList(); return a; }
        }

        public sealed class Crossing { public Road road; public float2 at; public bool over; public float spare; }

        public sealed class Plan
        {
            public Ask ask;
            public Layout.Route route;
            public float[] along, y, land;
            public float steepest, highest, deepest;
            public List<Crossing> crossings = new List<Crossing>();
            /// <summary>Zoned buildings that it is built over.</summary>
            public List<House> gone = new List<House>();
            public float At(float s) { int i = 0; while (i < along.Length - 2 && s > along[i + 1]) i++; return math.lerp(y[i], y[i + 1], math.saturate((s - along[i]) / (along[i + 1] - along[i]))); }
        }

        /// <summary>Why it does not fit: bend, line, steep or building; where, and by how many metres.</summary>
        public sealed class Miss { public string kind, text; public float2 at; public float by; }

        private static Miss No(string kind, float2 at, float by, string text) => new Miss { kind = kind, at = at, by = by, text = text };

        public static Plan Try(Land land, Ask a, out Miss miss)
        {
            miss = null;
            var route = new Layout.Route(a.points, a.first, a.last, a.floor, a.later);
            if (route.Length > 12000f) { miss = No("line", a.points[0], 0f, $"This is {route.Length / 1000f:0.0} km. At most 12 km in one call."); return null; }
            if (route.radius < a.floor) { miss = No("bend", route.bend, a.floor - route.radius, $"There is no room for bends of {a.floor:0} m or more: the widest that fits is {route.radius:0} m, near {route.bend.x:0},{route.bend.y:0}."); return null; }
            if (route.off > kOff) { miss = No("line", route.missed, route.off, $"With bends of {a.floor:0} m or more the road cannot pass nearer than {route.off:0} m to {route.missed.x:0},{route.missed.y:0}."); return null; }
            var along = route.Nodes(kPiece);
            int n = along.Length - 1;
            // mean: the ground there. dry: the same for the heights, but nothing over water, or the bed of a channel would pull the road down.
            var mean = new float[n + 1]; var dry = new float[n + 1]; var low = new float[n + 1]; var high = new float[n + 1];
            for (int i = 0; i <= n; i++)
            {
                float sum = 0f, on = 0f; int k = 0, kd = 0;
                for (float s = math.max(0f, along[i] - 40f); s <= math.min(route.Length, along[i] + 40f) + 0.01f; s += 10f)
                {
                    float2 d; var q = route.At(s, out d); float h = land.ground(q); sum += h; k++;
                    if (land.water(q) == null) { on += h; kd++; }
                }
                mean[i] = sum / k; dry[i] = kd * 2 > k ? on / kd : float.NaN; low[i] = float.MinValue; high[i] = float.MaxValue;
            }

            float2 start = route.At(0f, out float2 out0), end = route.At(route.Length, out float2 in1);
            int piece = 0;
            for (float s = 0f; s <= route.Length; s += 5f)
            {
                var p = route.At(s, out float2 d);
                while (piece < n - 1 && s > along[piece + 1]) piece++;
                float need = float.MinValue, most = float.MaxValue, rest = route.Length - s;
                // Near an open end it may still be low over the water: its height is given there.
                float clear = kOverWater;
                if (a.ya != null) clear = math.min(clear, math.lerp(1f, kOverWater, math.saturate(s / 250f)));
                if (a.yb != null) clear = math.min(clear, math.lerp(1f, kOverWater, math.saturate(rest / 250f)));
                for (int side = -1; side <= 1; side++) { var w = land.water(p + Layout.Right(d) * (side * a.reach)); if (w != null) need = math.max(need, w.Value + clear - a.below); }
                foreach (var r in land.roads)
                {
                    if (!Near(r, p, a.reach)) continue;
                    float t; if (MathUtils.Distance(r.curve.xz, p, out t) > a.reach + r.width / 2f) continue;
                    var q = MathUtils.Position(r.curve, t);
                    if (Behind(a, s, rest, q.xz, start, out0, end, in1)) continue;
                    float under = q.y + r.body.min - a.above - kSpare;
                    if (under >= mean[piece] - 1f && under >= mean[piece + 1] - 1f) most = math.min(most, under); // a high bridge: go below it
                    else need = math.max(need, q.y + r.body.max - a.below + kSpare);
                }
                if (need > float.MinValue) Limit(low, along, piece, s, need, a, n, true);
                if (most < float.MaxValue) Limit(high, along, piece, s, most, a, n, false);
            }

            var y = Layout.Grade(along, dry, low, high, a.slope, a.ya, a.yb, kCut, kFill, out int bad, out float lack);
            if (bad >= 0)
            {
                var p = route.At(along[bad], out float2 _);
                miss = No("steep", p, lack, $"Too steep: at {p.x:0},{p.y:0} the road is {lack:0.0} m from the height it needs, at {a.slope * 100f:0.0}% at most.");
                return null;
            }
            var plan = new Plan { ask = a, route = route, along = along, y = y, land = mean };
            for (int i = 0; i < n; i++) plan.steepest = math.max(plan.steepest, math.abs(y[i + 1] - y[i]) / (along[i + 1] - along[i]));
            for (int i = 0; i <= n; i++) { plan.highest = math.max(plan.highest, y[i] - mean[i]); plan.deepest = math.max(plan.deepest, mean[i] - y[i]); }

            // Near an open end that is high itself the road cannot be low yet.
            int top = -1; float much = 0f;
            for (int i = 0; i <= n; i++)
            {
                var q = route.At(along[i], out float2 _);
                var w = land.water(q);
                float up = y[i] - math.max(mean[i], w ?? float.MinValue), may = a.tall;
                if (a.ya != null) may = math.max(may, up + a.ya.Value - a.slope * along[i] - y[i] + 1f);
                if (a.yb != null) may = math.max(may, up + a.yb.Value - a.slope * (route.Length - along[i]) - y[i] + 1f);
                if (up > may && up > much) { top = i; much = up; }
            }
            if (top >= 0)
            {
                var p = route.At(along[top], out float2 _);
                miss = No("high", p, much - a.tall, $"Too high: at {p.x:0},{p.y:0} the road would stand {much:0} m above the ground, and bridges stay under {a.tall:0} m. The ground falls away faster than {a.slope * 100f:0.0}% there.");
                return null;
            }

            // What it crosses, and the buildings in its way.
            var met = new Dictionary<Road, Crossing>();
            var hit = new HashSet<House>();
            for (float s = 0f; s <= route.Length; s += 5f)
            {
                var p = route.At(s, out float2 _);
                float h = plan.At(s);
                foreach (var r in land.roads)
                {
                    if (!Near(r, p, a.reach)) continue;
                    float t; if (MathUtils.Distance(r.curve.xz, p, out t) > a.reach + r.width / 2f) continue;
                    var q = MathUtils.Position(r.curve, t);
                    if (Behind(a, s, route.Length - s, q.xz, start, out0, end, in1)) continue;
                    bool over = h > q.y;
                    float spare = over ? h + a.below - (q.y + r.body.max) : q.y + r.body.min - (h + a.above);
                    Crossing c;
                    if (!met.TryGetValue(r, out c) || spare < c.spare) met[r] = new Crossing { road = r, at = q.xz, over = over, spare = spare };
                }
                foreach (var b in land.houses)
                {
                    if (hit.Contains(b)) continue;
                    float2 v = p - b.at;
                    float2 local = math.abs(new float2(math.dot(v, Layout.Right(b.front)), math.dot(v, b.front)));
                    if (math.length(math.max(0f, local - b.half)) > a.reach + 1f) continue;
                    if (h + a.below > b.top + 1f || h + a.above < b.bottom - 1f) continue; // passes over or under it
                    if (b.placed) { miss = No("building", b.at, 0f, $"{b.name} ({b.id}) at {b.at.x:0},{b.at.y:0} is in the way. Somebody placed it, so it stays."); return null; }
                    hit.Add(b);
                }
            }
            plan.crossings = met.Values.ToList();
            plan.gone = hit.ToList();
            return plan;
        }

        private static bool Near(Road r, float2 p, float reach)
        {
            if (!r.known)
            {
                r.lo = math.min(math.min(r.curve.a.xz, r.curve.b.xz), math.min(r.curve.c.xz, r.curve.d.xz)); r.hi = math.max(math.max(r.curve.a.xz, r.curve.b.xz), math.max(r.curve.c.xz, r.curve.d.xz));
                r.known = true;
            }
            float m = reach + r.width / 2f;
            return p.x >= r.lo.x - m && p.y >= r.lo.y - m && p.x <= r.hi.x + m && p.y <= r.hi.y + m;
        }

        /// <summary>
        /// The road that an open end belongs to, and the ramps beside it, are behind the end. They are not crossed: comparing with them
        /// refused highways at the end of an interchange as 8 m too low, at any slope (R's run on 2026-12-24).
        /// </summary>
        private static bool Behind(Ask a, float s, float rest, float2 q, float2 start, float2 out0, float2 end, float2 in1) =>
            a.ya != null && s < 60f && math.dot(q - start, out0) < 6f || a.yb != null && rest < 60f && math.dot(end - q, in1) < 6f;

        /// <summary>
        /// A height needed between two nodes counts for both, because the road is straight between them. The height of an open end is given,
        /// so there its neighbour has to be high enough for the line between them.
        /// </summary>
        private static void Limit(float[] v, float[] along, int i, float s, float h, Ask a, int n, bool low)
        {
            float from = along[i], to = along[i + 1], l = to - from;
            bool fixedA = i == 0 && a.ya != null && s - from > 15f, fixedB = i + 1 == n && a.yb != null && to - s > 15f;
            float x = h, z = h;
            if (fixedA && !fixedB) { x = low ? float.MinValue : float.MaxValue; z = a.ya.Value + (h - a.ya.Value) * l / (s - from); }
            else if (fixedB && !fixedA) { z = low ? float.MinValue : float.MaxValue; x = a.yb.Value + (h - a.yb.Value) * l / (to - s); }
            if (low) { v[i] = math.max(v[i], x); v[i + 1] = math.max(v[i + 1], z); }
            else { v[i] = math.min(v[i], x); v[i + 1] = math.min(v[i + 1], z); }
        }

        /// <summary>
        /// Other roads to try when one does not fit, those that differ least first: a little steeper, another way round, or one end moved.
        /// An end only moves with the interchange it belongs to, so that counts as more than a way round of the same size.
        /// </summary>
        public static List<Ask> Others(Land land, Ask a, float steepest, bool moveA, bool moveB)
        {
            var r = new List<Ask>();
            float2 from = a.points[0], to = a.points[a.points.Count - 1], u = math.normalizesafe(to - from), across = Layout.Right(u);
            float length = math.distance(from, to);
            var slopes = new List<float> { a.slope };
            foreach (float s in new[] { 0.05f, kSteep }) if (s > a.slope + 0.001f && s <= steepest + 0.0001f) slopes.Add(s);
            foreach (float s in slopes)
            {
                float more = (s - a.slope) * 4500f;
                string with = s > a.slope ? $"up to {s * 100f:0}% steep" : null;
                if (with != null) { var x = a.Copy(); x.slope = s; x.cost = more; x.change = with; r.Add(x); }
                foreach (float side in new[] { 60f, 120f, 200f, 300f, 450f, 600f })
                    foreach (float f in new[] { 0.5f, 0.33f, 0.67f })
                        for (int sign = -1; sign <= 1; sign += 2)
                        {
                            if (side > length) continue;
                            var x = a.Copy(); var via = math.round(from + u * (length * f) + across * (side * sign));
                            x.points = new List<float2> { from, via, to }; x.slope = s; x.cost = side + more + (a.points.Count > 2 ? 100f : 0f);
                            x.change = $"by way of {via.x:0},{via.y:0}" + (with != null ? ", " + with : "");
                            r.Add(x);
                        }
                for (int e = 0; e < 2; e++)
                {
                    if (e == 0 ? !moveA : !moveB) continue;
                    foreach (float far in new[] { 20f, 40f, 60f, 80f, 100f, 150f, 200f, 300f, 400f, 600f })
                        for (int k = 0; k < 8; k++)
                        {
                            float2 way = (e == 0 ? a.first : a.last) ?? u;
                            float turn = k * math.PI / 4f;
                            float2 by = math.round((way * math.cos(turn) + Layout.Right(way) * math.sin(turn)) * far);
                            var x = a.Copy(); x.slope = s; x.cost = 150f + far + more;
                            if (e == 0) { if (x.ya != null) x.ya += land.ground(from + by) - land.ground(from); x.points[0] = from + by; x.movedA = by; }
                            else { if (x.yb != null) x.yb += land.ground(to + by) - land.ground(to); x.points[x.points.Count - 1] = to + by; x.movedB = by; }
                            if (land.water(e == 0 ? from + by : to + by) != null) continue;
                            x.change = $"with {(e == 0 ? "from_ends" : "to_ends")} moved by [{by.x:0},{by.y:0}], {far:0} m" + (with != null ? ", " + with : "");
                            r.Add(x);
                        }
                }
            }
            return r.OrderBy(x => x.cost).ToList();
        }
    }
}
