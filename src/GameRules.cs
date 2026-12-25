using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// The game's own checks of a new road as plain arithmetic, so that the solver can throw out hundreds of roads without the game's tool and
    /// without waiting for frames. The game's preview stays the last word: what the two disagree about is logged with diagnostics on.
    /// Copied: steep, short and long pieces, folded sides, too low, in water, touching the ground, roads over, under and into each other.
    /// NOT copied, because the game works them out from shapes it only has inside its preview: the surface of junctions and nodes and what
    /// overlaps that, pillars of bridges and what they hit, buildings and other objects (Fit looks at buildings itself), tiles that the player
    /// does not own, tight bends of tracks, nodes of a fixed size, the lots of buildings a road belongs to, tunnels.
    /// </summary>
    internal static class GameRules
    {
        /// <summary>What a road type allows, read once from its prefab (GameLimits.Of).</summary>
        public sealed class Limits
        {
            /// <summary>The steepest that is allowed, 0 for no limit.</summary>
            public float slope;
            /// <summary>Shortest and longest piece on the ground, and the longest piece of a bridge.</summary>
            public Bounds1 length = new Bounds1(0f, 200f);
            public float bridge = 80f;
            public float width = 8f;
            /// <summary>How far the road reaches under and over its line on the ground, and as a bridge.</summary>
            public Bounds1 body = new Bounds1(-1f, 5f), raised = new Bounds1(-3f, 5f);
            /// <summary>From twice this height on both sides on it is a bridge.</summary>
            public float lift = 4f;
            /// <summary>false: the game does not cut it at a turn of more than 90 degrees.</summary>
            public bool cuts = true;
            public bool mustRise, mustTouch, onWater, notInWater = true, neverOverWater;
            /// <summary>Half the width of its pillars, read from the game (or a guess of 2.5 m when none is found), and whether it has
            /// pillars in the middle of its pieces too (GeometryFlags.MiddlePillars).</summary>
            public float pillar = 2.5f;
            public bool middle;
            /// <summary>The edges of the world, or null.</summary>
            public Bounds2? world;
        }

        /// <summary>rule: the game's own name for the error, so that both can be compared. by: metres, or for SteepSlope the slope that is too much.</summary>
        public sealed class Broken { public string rule; public float3 at; public float by; public string other; }

        /// <summary>The highest slope check of the game lets half of a piece be twice as steep as the whole.</summary>
        private const float kSlopeSlack = 0.0005f, kLengthSlack = 0.16f, kWet = 0.2f;

        // ---- how the game cuts a road ----

        /// <summary>
        /// The pieces that the game makes of one road (CourseSplitSystem): cut in the middle of its turn when that is more than 90 degrees, and then
        /// in equal parts that are short enough. A bridge has shorter pieces than a road on the ground.
        /// </summary>
        public static List<Bezier4x3> Pieces(Bezier4x3 c, Limits l, Fit.Land land)
        {
            var r = new List<Bezier4x3>();
            float2 a = Layout.Tangent(c, 0f), b = Layout.Tangent(c, 1f);
            if (l.cuts && math.dot(a, b) < -0.001f)
            {
                float2 half = math.normalizesafe(a + b, Layout.Right(a)); float lo = 0f, hi = 1f, side = math.sign(Cross(a, half));
                // Where the direction is the one between the first and the last.
                if (math.dot(half, Layout.Tangent(c, 0.5f)) < 0f) { half = -half; side = -side; }
                for (int i = 0; i < 16; i++) { float m = (lo + hi) / 2f; if (Cross(Layout.Tangent(c, m), half) * side > 0f) lo = m; else hi = m; }
                Bezier4x3 one, two; MathUtils.Divide(c, out one, out two, (lo + hi) / 2f);
                Cut(one, l, land, r); Cut(two, l, land, r);
            }
            else Cut(c, l, land, r);
            return r;
        }

        private static float Cross(float2 a, float2 b) => a.x * b.y - a.y * b.x;

        private static void Cut(Bezier4x3 c, Limits l, Fit.Land land, List<Bezier4x3> to)
        {
            float length = MathUtils.Length(c.xz), most = Raised(c, l.width, l.lift, land) ? l.bridge : l.length.max;
            int n = most > 0f ? math.max(1, (int)math.ceil((length - kLengthSlack) / most)) : 1;
            float from = 0f;
            for (int i = 1; i <= n; i++)
            {
                float upto = 1f;
                if (i < n) { var t = new Bounds1(0f, 1f); MathUtils.ClampLength(c.xz, ref t, length * i / n); upto = t.max; }
                to.Add(n == 1 ? c : MathUtils.Cut(c, new float2(from, upto)));
                from = upto;
            }
        }

        /// <summary>
        /// Is a piece a bridge? Both sides of it must be twice lift above the ground in the middle, or at the lower side of its higher end
        /// (GetElevationFlags). Only a bridge lets another road pass under it: two roads on the ground collide however far apart in height.
        /// </summary>
        public static bool Raised(Bezier4x3 c, float width, float lift, Fit.Land land)
        {
            float2 a = Above(c, 0f, width, land), m = Above(c, 0.5f, width, land), d = Above(c, 1f, width, land);
            return math.all(math.max(math.max(math.cmin(a), math.cmin(d)), m) >= lift * 2f);
        }

        /// <summary>The height of both sides above the ground.</summary>
        private static float2 Above(Bezier4x3 c, float t, float width, Fit.Land land)
        {
            var p = MathUtils.Position(c, t); float2 side = Layout.Right(Layout.Tangent(c, t)) * (width / 2f);
            return p.y - new float2(land.ground(p.xz - side), land.ground(p.xz + side));
        }

        // ---- one road ----

        /// <summary>What the game would refuse about a road by itself.</summary>
        public static List<Broken> Edge(Bezier4x3 curve, Limits l, Fit.Land land)
        {
            var r = new List<Broken>();
            foreach (var c in Pieces(curve, l, land)) One(c, l, land, r);
            return r;
        }

        private static void One(Bezier4x3 c, Limits l, Fit.Land land, List<Broken> r)
        {
            bool raised = Raised(c, l.width, l.lift, land);
            float length = MathUtils.Length(c.xz); var middle = MathUtils.Position(c, 0.5f);
            if (length < l.length.min) r.Add(new Broken { rule = "ShortDistance", at = middle, by = l.length.min - length });
            if (l.length.max > 0f && length > l.length.max * 1.1f) r.Add(new Broken { rule = "LongDistance", at = middle, by = length - l.length.max * 1.1f });
            if (l.slope > 0f)
            {
                Bezier4x3 one, two; MathUtils.Divide(c, out one, out two, 0.5f);
                float whole = Slope(c), x = Slope(one), z = Slope(two);
                if (whole >= l.slope + kSlopeSlack) r.Add(new Broken { rule = "SteepSlope", at = middle, by = whole - l.slope });
                else if (x >= l.slope * 2f) r.Add(new Broken { rule = "SteepSlope", at = MathUtils.Position(c, 0.25f), by = x - l.slope * 2f });
                else if (z >= l.slope * 2f) r.Add(new Broken { rule = "SteepSlope", at = MathUtils.Position(c, 0.75f), by = z - l.slope * 2f });
            }
            if (l.mustRise && !raised) r.Add(new Broken { rule = "LowElevation", at = middle, by = l.lift * 2f - math.cmin(Above(c, 0.5f, l.width, land)) });
            Shape(c, l, r);
            Surface(c, l, land, raised, r);
            if (l.world != null)
                for (int i = 0; i <= 4; i++)
                {
                    var p = MathUtils.Position(c, i / 4f); var w = l.world.Value;
                    float over = math.cmax(math.max(w.min - p.xz, p.xz - w.max)) + l.width / 2f;
                    if (over > 0f) { r.Add(new Broken { rule = "ExceedsCityLimits", at = p, by = over }); break; }
                }
        }

        private static float Slope(Bezier4x3 c) => math.abs(c.d.y - c.a.y) / math.max(0.1f, MathUtils.Length(c.xz));

        /// <summary>The sides of a road run back where a bend is tighter than half its width: the game looks at eight steps of each half of a piece.</summary>
        private static void Shape(Bezier4x3 c, Limits l, List<Broken> r)
        {
            const int steps = 16; float half = l.width / 2f;
            float2 a = default(float2), b = default(float2);
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps; var p = MathUtils.Position(c, t); float2 side = Layout.Right(Layout.Tangent(c, t)) * half, d = p.xz - side, e = p.xz + side;
                if (i > 0)
                {
                    float2 u = d - a, v = e - b;
                    if (math.lengthsq(u) < 1e-4f) u = default(float2); if (math.lengthsq(v) < 1e-4f) v = default(float2);
                    // side by side they must both go forward, seen from the line across the road
                    float x = Cross(b - a, u), z = Cross(e - d, v);
                    if (x < 0f || z < 0f) { r.Add(new Broken { rule = "InvalidShape", at = p, by = math.max(0f, half - Layout.Radius(c)) }); return; }
                }
                a = d; b = e;
            }
        }

        /// <summary>Every few metres over the whole width: under the water, or not on the ground where it must be.</summary>
        private static void Surface(Bezier4x3 c, Limits l, Fit.Land land, bool raised, List<Broken> r)
        {
            bool dry = l.notInWater || l.neverOverWater, touch = l.mustTouch && !raised;
            if (!dry && !touch && !l.onWater) return;
            float under = raised ? l.raised.min : l.body.min, worst = 0f; float3 at = default(float3); string rule = null;
            int n = math.max(2, (int)math.ceil(MathUtils.Length(c.xz) / 8f)), k = math.max(2, (int)math.ceil(l.width / 8f));
            for (int i = 0; i < n; i++)
            {
                float t = (i + 0.5f) / n; var p = MathUtils.Position(c, t); float2 side = Layout.Right(Layout.Tangent(c, t)) * l.width;
                for (int j = 0; j < k; j++)
                {
                    float2 q = p.xz + side * ((j + 0.5f) / k - 0.5f); var w = land.water(q); float ground = land.ground(q);
                    // Land.water already leaves out what is very shallow; the game starts at 0.2 m.
                    bool wet = w != null && w.Value - ground >= kWet;
                    if (dry && wet && (l.neverOverWater || w.Value > p.y + under)) { float by = math.max(0.01f, w.Value - p.y - under); if (by > worst) { worst = by; at = new float3(q.x, p.y, q.y); rule = "InWater"; } }
                    if (l.onWater && !wet && worst < 0.01f) { worst = 0.01f; at = new float3(q.x, p.y, q.y); rule = "NoWater"; }
                    if (touch && p.y + under > ground + 0.5f && p.y + under - ground - 0.5f > worst) { worst = p.y + under - ground - 0.5f; at = new float3(q.x, p.y, q.y); rule = "SteepSlope"; }
                }
            }
            if (rule != null) r.Add(new Broken { rule = rule, at = at, by = worst });
        }

        // ---- two roads ----

        /// <summary>A road with its body, for the checks between two.</summary>
        public struct Solid { public Bezier4x3 curve; public float width; public Bounds1 body; public bool raised; }

        public static Solid Of(Bezier4x3 piece, Limits l, Fit.Land land)
        {
            bool up = Raised(piece, l.width, l.lift, land);
            return new Solid { curve = piece, width = l.width, body = up ? l.raised : l.body, raised = up };
        }

        /// <summary>
        /// Where two roads collide, or null. skip: so many metres at the start and the end of a do not count, because it joins something there.
        /// It says so only when it is sure of it (the roads count as half a metre narrower), so what it lets through the game may still refuse.
        /// </summary>
        public static Broken Overlap(Solid a, Solid b, float2 skip)
        {
            float reach = (a.width + b.width) / 2f - 0.5f;
            var box = MathUtils.Expand(MathUtils.Bounds(a.curve.xz), reach);
            if (!MathUtils.Intersect(box, MathUtils.Bounds(b.curve.xz))) return null;
            float length = MathUtils.Length(a.curve.xz); int n = math.max(4, (int)math.ceil(length / 4f));
            Broken worst = null;
            for (int i = 0; i <= n; i++)
            {
                float t = i / (float)n, s = length * t;
                if (s < skip.x || length - s < skip.y) continue;
                var p = MathUtils.Position(a.curve, t); float u;
                if (MathUtils.Distance(b.curve.xz, p.xz, out u) >= reach) continue;
                var q = MathUtils.Position(b.curve, u);
                // Beside the end of the other road there is nothing of it.
                if (u <= 0.001f && math.dot(p.xz - q.xz, Layout.Tangent(b.curve, 0f)) < 0f || u >= 0.999f && math.dot(p.xz - q.xz, Layout.Tangent(b.curve, 1f)) > 0f) continue;
                float needed, has; bool above; Layout.Clearance(p.y, a.body, q.y, b.body, out needed, out has, out above);
                bool ground = !a.raised && !b.raised; // neither lets anything pass under it
                if (!ground && has >= needed) continue;
                // The game speaks of clearance when the lower road's line is still free, and of an overlap when they run through each other.
                float lower = above ? a.body.min : b.body.min;
                bool narrow = !ground && has + lower >= 0f && (above ? a.raised : b.raised);
                float by = ground ? math.max(1f, needed - has) : needed - has;
                if (worst == null || by > worst.by) worst = new Broken { rule = narrow ? "NotEnoughClearance" : "OverlapExisting", at = p, by = by };
            }
            return worst;
        }

        // ---- many roads ----

        /// <summary>One new road and where it joins others. a and b: the places of its nodes. fixedA and fixedB: a node that exists already.</summary>
        public struct New { public Bezier4x3 curve; public float3 a, b; public bool fixedA, fixedB; public Limits limits; }

        /// <summary>
        /// Everything that the game would refuse about new roads: each by itself, against the roads on the land, and against each other.
        /// gone: ids of roads that the same step takes away. The first few are enough: it stops at most.
        /// </summary>
        public static List<Broken> All(IList<New> roads, Fit.Land land, ICollection<string> gone = null, int most = 8)
        {
            var r = new List<Broken>(); var solids = new List<List<Solid>>();
            foreach (var x in roads)
            {
                var pieces = Pieces(x.curve, x.limits, land); var own = new List<Solid>();
                foreach (var p in pieces) { if (r.Count < most) One(p, x.limits, land, r); own.Add(Of(p, x.limits, land)); }
                solids.Add(own);
                if (r.Count >= most) return r;
            }
            for (int i = 0; i < roads.Count; i++)
            {
                var x = roads[i];
                var box = MathUtils.Expand(MathUtils.Bounds(x.curve.xz), x.limits.width + 40f);
                foreach (var o in land.roads)
                {
                    if (gone != null && o.id != null && gone.Contains(o.id) || !MathUtils.Intersect(box, MathUtils.Bounds(o.curve.xz))) continue;
                    // The game does not compare roads that share a node; which node that is, is known only by its place. Beside it lie the ramps of the same junction.
                    if (Touches(o.curve, x.a) || Touches(o.curve, x.b)) continue;
                    var other = new Solid { curve = o.curve, width = o.width, body = o.body, raised = Raised(o.curve, o.width, 4f, land) };
                    var b = Against(solids[i], other, new float2(x.fixedA ? kBeside : 0f, x.fixedB ? kBeside : 0f));
                    if (b != null) { b.other = o.id; r.Add(b); if (r.Count >= most) return r; }
                }
                for (int k = 0; k < i; k++)
                {
                    var y = roads[k];
                    if (Close(x.a, y.a) || Close(x.a, y.b) || Close(x.b, y.a) || Close(x.b, y.b) || !MathUtils.Intersect(box, MathUtils.Bounds(y.curve.xz))) continue;
                    foreach (var s in solids[k]) { var b = Against(solids[i], s, default(float2)); if (b != null) { r.Add(b); if (r.Count >= most) return r; break; } }
                }
            }
            return r;
        }

        private const float kBeside = 30f;
        private static bool Close(float3 a, float3 b) => math.distance(a, b) < 1f;
        private static bool Touches(Bezier4x3 c, float3 p) => math.distance(c.a, p) < 9f && math.distance(c.a.xz, p.xz) < 6f || math.distance(c.d, p) < 9f && math.distance(c.d.xz, p.xz) < 6f;

        /// <summary>The pieces of one road against one other piece; skip counts from the ends of the whole road.</summary>
        private static Broken Against(List<Solid> mine, Solid other, float2 skip)
        {
            Broken worst = null; float all = 0f, done = 0f;
            if (skip.y > 0f) foreach (var m in mine) all += MathUtils.Length(m.curve.xz);
            foreach (var m in mine)
            {
                float l = mine.Count == 1 && skip.y > 0f ? all : skip.x > 0f || skip.y > 0f ? MathUtils.Length(m.curve.xz) : 0f;
                var b = Overlap(m, other, new float2(skip.x - done, skip.y > 0f ? skip.y - (all - done - l) : 0f)); done += l;
                if (b != null && (worst == null || b.by > worst.by)) worst = b;
            }
            return worst;
        }
    }
}
