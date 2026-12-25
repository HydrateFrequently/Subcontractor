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
        public const float kPiece = 80f, kOverWater = 6f, kSpare = 1f, kOff = 150f;
        /// <summary>Steeper than this is not offered as a solution.</summary>
        public const float kSteep = 0.06f;
        /// <summary>Over a mountain a road at 4% stood 93 m above the ground (standard test, 2026-12-24): costly, and no player builds it unasked.</summary>
        public const float kTall = 40f;

        /// <summary>
        /// A road to cross. planned: it does not stand yet, but it is part of the same plan and is crossed like any other. owner: whose piece it is;
        /// an Ask with the same owner does not look at it.
        /// </summary>
        public sealed class Road { public Bezier4x3 curve; public Bounds1 body; public float width; public string name, id; public bool planned; public object owner; internal float2 lo, hi; internal bool known; }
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
            /// <summary>The deepest that a tunnel may run under the ground.</summary>
            public float deep = kTunnelDeep;
            /// <summary>
            /// Pillars: half the width of the road type's pillar, 0 when it is not known (then the nodes are not placed for pillars). side:
            /// metres from the middle to each carriageway, 0 for one. span: the longest piece of a bridge. shortest: the shortest piece.
            /// </summary>
            public float pillar, side, span, shortest;
            public bool middle;
            /// <summary>
            /// The targets (steepest grade, widest bend) and the last resort that may be used without asking the player when nothing fits
            /// with the targets (R, 2026-12-24: "allowed to be broken when needed"). 0: no going past the targets.
            /// </summary>
            public float goalSlope, goalFloor, lastSlope, lastFloor;
            public List<float2> later = new List<float2>();
            /// <summary>Places where tighter bends than floor are fine: beside interchanges (R, 2026-12-24). Null: none.</summary>
            public List<Near> compact;
            /// <summary>Places where the road stays nearly level because an interchange stands or comes there. Null: none.</summary>
            public List<Flat> flats;
            /// <summary>The line is chosen already (exact arcs between two fixed ends, or a found way over the land): only heights and obstacles are worked out.</summary>
            public Layout.Route given;
            /// <summary>The grade of the road that goes on at an open end, along the way from the first point to the last, or null when it is not known.</summary>
            public float? gradeA, gradeB;
            /// <summary>The points between the ends are corners of a worked-out line and not places that somebody asked for, so the line need not pass near them.</summary>
            public bool exact;
            /// <summary>Whose road this is, see Road.owner.</summary>
            public object owner;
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
            /// <summary>Metres of it in a tunnel (more than kDeep under the ground).</summary>
            public float tunnel;
            /// <summary>Near a fixed end the grade changes faster than looks good, because nothing else reaches the height of the end.</summary>
            public bool sharp;
            /// <summary>There was no way to keep it nearly level at the places of later interchanges.</summary>
            public bool notLevel;
            public List<Crossing> crossings = new List<Crossing>();
            /// <summary>The spans over roads below, with the places of their pillars, or null.</summary>
            public List<Pillars.Span> spans;
            /// <summary>Zoned buildings that it is built over.</summary>
            public List<House> gone = new List<House>();
            public float At(float s) { int i = 0; while (i < along.Length - 2 && s > along[i + 1]) i++; return math.lerp(y[i], y[i + 1], math.saturate((s - along[i]) / (along[i + 1] - along[i]))); }
        }

        /// <summary>Why it does not fit: bend, line, steep or building; where, and by how many metres.</summary>
        public sealed class Miss { public string kind, text; public float2 at; public float by; }

        /// <summary>Not deeper than this into the ground: at three times 4 m the game makes a tunnel of a road, and nobody asked for one.</summary>
        public const float kDeep = 11f;
        /// <summary>
        /// A tunnel: at most this deep under the ground and this long, unless the player asks for more (max_depth_m). From a fixed end the
        /// road may run deeper than kDeep to reach the end's height, but not without limit: R's test on 2026-12-24 built an open end 380 m
        /// under a mountain. An open end is at most kOpen under the ground.
        /// </summary>
        public const float kTunnelDeep = 40f, kTunnelLong = 1500f, kOpen = 10f;
        /// <summary>From 8 m above the ground on the game makes a bridge; a little more for safety.</summary>
        public const float kBridge = 8.2f;

        private static Miss No(string kind, float2 at, float by, string text) => new Miss { kind = kind, at = at, by = by, text = text };

        public static Plan Try(Land land, Ask a, out Miss miss)
        {
            miss = null;
            var route = Line(a);
            if (route.Length > 12000f) { miss = No("line", route.At(0f, out float2 _), 0f, $"This is {route.Length / 1000f:0.0} km. At most 12 km in one call."); return null; }
            if (a.given == null)
            {
                if (!route.fits) { float2 tight = route.bend; float radius = route.radius, floor = Floor(a, tight); miss = No("bend", tight, floor - radius, $"There is no room for bends of {floor:0} m or more: the widest that fits is {radius:0} m, near {tight.x:0},{tight.y:0}."); return null; }
                if (!a.exact && route.off > kOff) { miss = No("line", route.missed, route.off, $"With bends of {a.floor:0} m or more the road cannot pass nearer than {route.off:0} m to {route.missed.x:0},{route.missed.y:0}."); return null; }
            }
            var along = route.Nodes(Piece(a, route.radius));
            // Every road it crosses, with its full width, and the places where a pillar can stand: the cuts go there before the heights are
            // worked out, so that no pillar stands on a road below (Pillars).
            List<Pillars.Zone> crossed = null;
            if (a.pillar > 0f)
            {
                float2 s0 = route.At(0f, out float2 o0), s1 = route.At(route.Length, out float2 i1);
                Func<Road, float, float2, bool> skip = (r, s, p) =>
                {
                    if (r.owner != null && r.owner == a.owner) return true;
                    float t; MathUtils.Distance(r.curve.xz, p, out t); var q = MathUtils.Position(r.curve, t).xz;
                    if (Behind(a, s, route.Length - s, q, s0, o0, s1, i1)) return true;
                    return r.planned && (s <= kShared && Joined(a, r, s0, a.ya) || route.Length - s <= kShared && Joined(a, r, s1, a.yb));
                };
                var zones = Pillars.Zones(route, land.roads, a.side, a.pillar, skip);
                float span = (a.span > 0f ? a.span : kPiece) * 0.95f;
                var placed = Pillars.Place(along, route.Length, zones, Piece(a, route.radius), span, math.max(8f, a.shortest), out Pillars.Zone failed, out crossed, a.middle);
                if (placed == null)
                {
                    miss = No("pillar", failed.at, failed.to - failed.from - span, $"No place for pillars where it crosses {failed.what} at {failed.at.x:0},{failed.at.y:0}: it runs over that road for {failed.to - failed.from:0} m, and a bridge piece is at most {span:0} m long. Cross it more squarely or at another place.");
                    return null;
                }
                along = placed;
            }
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
            // Everything that it meets, once: the heights are then worked out over and under it without looking again.
            var wet = new List<Meet>(); var hits = new List<Meet>();
            int piece = 0, block = 0; var beside = new List<Road>(); var beginning = new Dictionary<Road, float>();
            for (float s = 0f; s <= route.Length; s += 5f)
            {
                var p = route.At(s, out float2 d);
                while (piece < n - 1 && s > along[piece + 1]) piece++;
                float need = float.MinValue, rest = route.Length - s;
                // Near an open end it may still be low over the water: its height is given there.
                float clear = kOverWater;
                if (a.ya != null) clear = math.min(clear, math.lerp(1f, kOverWater, math.saturate(s / 250f)));
                if (a.yb != null) clear = math.min(clear, math.lerp(1f, kOverWater, math.saturate(rest / 250f)));
                for (int side = -1; side <= 1; side++) { var w = land.water(p + Layout.Right(d) * (side * a.reach)); if (w != null) need = math.max(need, w.Value + clear - a.below); }
                if (need > float.MinValue) wet.Add(new Meet { s = s, piece = piece, need = need });
                // The roads near the next 50 m of it, so that not every road is looked at every 5 m.
                if (block++ % 10 == 0) { beside.Clear(); var middle = route.At(math.min(s + 25f, route.Length), out float2 _); foreach (var r in land.roads) if (Near(r, middle, a.reach + 27f)) beside.Add(r); }
                foreach (var r in beside)
                {
                    if (!Near(r, p, a.reach) || r.owner != null && r.owner == a.owner) continue;
                    float t; if (MathUtils.Distance(r.curve.xz, p, out t) > a.reach + r.width / 2f) continue;
                    var q = MathUtils.Position(r.curve, t);
                    if (r.planned)
                    {
                        // Two pieces of one plan that start at the same place lie side by side until they have parted; from there on they count.
                        float upto; if (!beginning.TryGetValue(r, out upto)) upto = Joined(a, r, start, a.ya) ? 0f : -1000f;
                        if (s <= kShared && s - upto < 11f) { beginning[r] = s; continue; }
                    }
                    if (Behind(a, s, rest, q.xz, start, out0, end, in1)) continue;
                    float under = q.y + r.body.min - a.above - kSpare;
                    // under a high bridge: only when it does not have to be dug for
                    float over = q.y + r.body.max - a.below + kSpare;
                    // Over a road on the ground it must be a real bridge, on a hillside too: the game lets nothing pass under a road on a bank.
                    if (q.y - land.ground(q.xz) < kBridge) { var side = Layout.Right(d) * a.reach; over = math.max(over, math.max(land.ground(p - side), land.ground(p + side)) + kBridge); }
                    hits.Add(new Meet { s = s, piece = piece, road = r, at = q, need = over, most = under >= mean[piece] - 1f && under >= mean[piece + 1] - 1f ? under : float.MaxValue });
                }
            }
            // The same at the end, from there back.
            if (hits.Any(h => h.road.planned))
            {
                var ending = new Dictionary<Road, float>();
                for (int i = hits.Count - 1; i >= 0; i--)
                {
                    var h = hits[i]; if (!h.road.planned) continue;
                    float rest = route.Length - h.s, upto; if (!ending.TryGetValue(h.road, out upto)) upto = Joined(a, h.road, end, a.yb) ? a.yb != null ? 50f : 0f : -1000f; // nearer than that Behind may have left it out
                    if (rest <= kShared && rest - upto < 11f) { ending[h.road] = rest; hits.RemoveAt(i); }
                }
            }
            foreach (var h in wet) Limit(low, along, h.piece, h.s, h.need, a, n, true);
            var tall = new float[n + 1];
            for (int i = 0; i <= n; i++)
            {
                // Near an open end that is high itself the road cannot be low yet.
                float up = math.max(mean[i], land.water(route.At(along[i], out float2 _)) ?? float.MinValue);
                tall[i] = up + a.tall;
                if (a.ya != null) tall[i] = math.max(tall[i], a.ya.Value - a.slope * (along[i] - 150f) + 1f);
                if (a.yb != null) tall[i] = math.max(tall[i], a.yb.Value - a.slope * (route.Length - along[i] - 150f) + 1f);
                float down = mean[i] - kDeep;
                if (a.ya != null) down = math.min(down, a.ya.Value + a.slope * (along[i] - 150f) - 1f);
                if (a.yb != null) down = math.min(down, a.yb.Value + a.slope * (route.Length - along[i] - 150f) - 1f);
                low[i] = math.max(low[i], math.max(down, mean[i] - a.deep));
            }
            // A free end does not stay under the ground: at most kOpen below it (a free end high over a valley is a bridge, as before).
            float2 q0 = route.At(0f, out float2 d0), q1 = route.At(route.Length, out float2 d1);
            if (a.ya == null && land.water(q0) == null) { float g = land.ground(q0); low[0] = math.max(low[0], g - kOpen); }
            if (a.yb == null && land.water(q1) == null) { float g = land.ground(q1); low[n] = math.max(low[n], g - kOpen); }
            var steep = new float[n]; for (int i = 0; i < n; i++) steep[i] = a.slope;
            // Sight lines go with the square of the speed, and so do bends: a ramp with tight bends may also change its grade faster.
            float change = Profile.kChange * math.clamp(350f / math.max(a.floor, 1f), 1f, 4f);
            var levels = Levels(route, a.flats, null); var all = a.later == null || a.later.Count == 0 ? levels : Levels(route, a.flats, a.later);
            int bad = -1; float lack = 0f; bool sharp = false;
            Func<bool, bool, List<Profile.Level>, float[]> heights = (over, free, flat) =>
            {
                var lo = (float[])low.Clone(); var hi = (float[])high.Clone();
                foreach (var h in hits) if (over || h.most == float.MaxValue) Limit(lo, along, h.piece, h.s, h.need, a, n, true);
                foreach (var h in hits) if (!over && h.most < float.MaxValue) Limit(hi, along, h.piece, h.s, h.most, a, n, false);
                // To go under a bridge it may be dug deeper.
                for (int i = 0; i <= n; i++) if (hi[i] < lo[i] && lo[i] <= mean[i] - 1f) lo[i] = float.MinValue;
                if (!free) for (int i = 0; i <= n; i++) if (tall[i] > lo[i]) hi[i] = math.min(hi[i], tall[i]);
                return Profile.Best(along, dry, lo, hi, steep, change, a.ya, a.yb, a.gradeA, a.gradeB, flat, null, out bad, out lack, out sharp);
            };
            var y = heights(false, false, all); bool dropped = false;
            if (y == null)
            {
                // First without the level places that only a later interchange wants, then over what it was to go under.
                int first = bad; float by = lack; bool bridges = hits.Any(h => h.most < float.MaxValue);
                if (all.Count > levels.Count) { y = heights(false, false, levels); dropped = y != null; }
                if (y == null && bridges) y = heights(true, false, all);
                if (y == null && bridges && all.Count > levels.Count) { y = heights(true, false, levels); dropped = y != null; }
                if (y == null && (a.gradeA != null || a.gradeB != null))
                {
                    // Rather a kink where it joins the old road than no road.
                    var b = a.Copy(); b.gradeA = b.gradeB = null;
                    var other = Try(land, b, out miss);
                    if (other != null) { other.ask = a; other.sharp = true; }
                    return other;
                }
                if (y == null)
                {
                    var high1 = heights(false, true, levels) ?? (bridges ? heights(true, true, levels) : null);
                    if (high1 == null)
                    {
                        var p = route.At(along[first], out float2 _);
                        miss = No("steep", p, by, $"Too steep: at {p.x:0},{p.y:0} the road is {by:0.0} m from the height it needs, at {a.slope * 100f:0.0}% at most and without a kink in its slope.");
                        // One end far higher than the other: say how much road the climb takes, so that a longer way can be given.
                        float h0 = a.ya ?? land.ground(q0), h1 = a.yb ?? land.ground(q1), rise = math.abs(h1 - h0), least = rise / math.max(a.slope, 0.001f);
                        if (least > route.Length * 0.9f)
                            miss.text = $"The end at {(h1 > h0 ? "the last point" : "the first point")} is {rise:0} m higher: at {a.slope * 100f:0.#}% that takes at least {least / 1000f:0.0} km of road, this way is {route.Length / 1000f:0.0} km. Give points for a longer way that winds up the slope, or an end lower down.";
                        return null;
                    }
                    int top = 0; for (int i = 1; i <= n; i++) if (high1[i] - tall[i] > high1[top] - tall[top]) top = i;
                    var q = route.At(along[top], out float2 way); float much = high1[top] - math.max(mean[top], land.water(q) ?? float.MinValue);
                    miss = No("high", q, much - a.tall, $"Too high: at {q.x:0},{q.y:0} the road would stand {much:0} m above the ground, and bridges stay under {a.tall:0} m. The ground falls away faster than {a.slope * 100f:0.0}% there.");
                    return null;
                }
            }
            var plan = new Plan { ask = a, route = route, along = along, y = y, land = mean, sharp = sharp, notLevel = dropped };
            if (crossed != null && crossed.Count > 0) plan.spans = Pillars.Told(route, along, crossed);
            for (int i = 0; i < n; i++) plan.steepest = math.max(plan.steepest, math.abs(y[i + 1] - y[i]) / (along[i + 1] - along[i]));
            for (int i = 0; i <= n; i++) { plan.highest = math.max(plan.highest, y[i] - mean[i]); plan.deepest = math.max(plan.deepest, mean[i] - y[i]); }
            plan.tunnel = Tunnel(plan, land);
            if (plan.tunnel > kTunnelLong * math.max(1f, a.deep / kTunnelDeep))
            {
                var deepAt = route.At(along[Enumerable.Range(0, n + 1).OrderByDescending(i => mean[i] - y[i]).First()], out float2 _);
                miss = No("tunnel", deepAt, plan.tunnel - kTunnelLong, $"It would run {plan.tunnel:0} m in a tunnel, up to {plan.deepest:0} m under the ground at {deepAt.x:0},{deepAt.y:0}; tunnels stay under {kTunnelLong:0} m and {kTunnelDeep:0} m deep (max_depth_m, if the player wants more). Choose another end or a way round the hill.");
                return null;
            }

            // What it crosses, and the buildings in its way.
            var met = new Dictionary<Road, Crossing>();
            var hit = new HashSet<House>();
            foreach (var m in hits)
            {
                float h = plan.At(m.s);
                bool over = h > m.at.y;
                float spare = over ? h + a.below - (m.at.y + m.road.body.max) : m.at.y + m.road.body.min - (h + a.above);
                Crossing c;
                if (!met.TryGetValue(m.road, out c) || spare < c.spare) met[m.road] = new Crossing { road = m.road, at = m.at.xz, over = over, spare = spare };
            }
            // Only the buildings in the cells round each place, in the order of the list: the same answer as looking at every building.
            var cells = land.houses.Count > 0 ? HouseCells.Of(land.houses) : null; var close = new List<int>();
            if (cells != null) for (float s = 0f; s <= route.Length; s += 5f)
            {
                var p = route.At(s, out float2 _);
                float h = plan.At(s);
                cells.Near(p, a.reach + 1f, close);
                foreach (int index in close)
                {
                    var b = land.houses[index];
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

        /// <summary>
        /// The buildings of a list by the 128 m cells that they reach into, so that a place is compared with the few near it and not with all of a
        /// city. Kept with the list for as long as that lives; a list that has grown is sorted again.
        /// </summary>
        internal sealed class HouseCells
        {
            private const float kCell = 128f;
            private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<House>, HouseCells> s_All = new System.Runtime.CompilerServices.ConditionalWeakTable<List<House>, HouseCells>();
            private Dictionary<long, List<int>> m_Cells; private int m_Count = -1;
            private static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

            public static HouseCells Of(List<House> houses)
            {
                var c = s_All.GetValue(houses, _ => new HouseCells());
                lock (c)
                {
                    if (c.m_Count == houses.Count) return c;
                    var cells = new Dictionary<long, List<int>>();
                    for (int i = 0; i < houses.Count; i++)
                    {
                        var b = houses[i]; float r = math.length(b.half) + 0.5f;
                        int2 lo = (int2)math.floor((b.at - r) / kCell), hi = (int2)math.floor((b.at + r) / kCell);
                        for (int y = lo.y; y <= hi.y; y++) for (int x = lo.x; x <= hi.x; x++) { List<int> l; if (!cells.TryGetValue(Key(x, y), out l)) cells[Key(x, y)] = l = new List<int>(); l.Add(i); }
                    }
                    c.m_Cells = cells; c.m_Count = houses.Count;
                    return c;
                }
            }

            /// <summary>Into "into": the numbers of all buildings that can lie within reach of p, each once, lowest first. More than those may be in it.</summary>
            public void Near(float2 p, float reach, List<int> into)
            {
                into.Clear(); var cells = m_Cells;
                int2 lo = (int2)math.floor((p - reach) / kCell), hi = (int2)math.floor((p + reach) / kCell); bool several = false;
                for (int y = lo.y; y <= hi.y; y++) for (int x = lo.x; x <= hi.x; x++) { List<int> l; if (!cells.TryGetValue(Key(x, y), out l)) continue; if (into.Count > 0) several = true; into.AddRange(l); }
                if (!several) return;
                into.Sort(); int n = 0; for (int i = 0; i < into.Count; i++) if (i == 0 || into[i] != into[i - 1]) into[n++] = into[i];
                into.RemoveRange(n, into.Count - n);
            }
        }

        /// <summary>A place where the road meets water or another road. most: how high it may be to go under it, or MaxValue.</summary>
        private struct Meet { public float s; public int piece; public float need, most; public Road road; public float3 at; }

        private static Layout.Route Line(Ask a) => a.given ?? new Layout.Route(a.points, a.first, a.last, a.floor, a.later, a.compact);

        /// <summary>The smallest radius that is fine at a place.</summary>
        public static float Floor(Ask a, float2 at)
        {
            float f = a.floor;
            if (a.compact != null) foreach (var c in a.compact) if (math.distance(c.at, at) <= c.reach) f = math.min(f, c.floor);
            return f;
        }

        /// <summary>
        /// How far apart nodes may be: the game cuts a bridge that is longer than 80 m in two, and the carriageway on the outside of a bend is
        /// longer than the middle. Without this one carriageway has twice as many pillars as the other (CourseSplitSystem). Route.Nodes takes up to 1% more.
        /// </summary>
        private static float Piece(Ask a, float radius) => kPiece / 1.01f * (1f - math.min(0.3f, a.reach / math.max(radius, 1f)));

        /// <summary>The level places as metres along the line. A place far from the line counts for nothing.</summary>
        private static List<Profile.Level> Levels(Layout.Route route, IList<Flat> flats, IList<float2> later)
        {
            var r = new List<Profile.Level>();
            Action<float2, float, float> add = (at, half, slope) =>
            {
                float best = 400f, where = -1f;
                for (float s = 0f; s <= route.Length; s += 10f) { float2 _; float d = math.distance(route.At(s, out _), at); if (d < best) { best = d; where = s; } }
                if (where >= 0f) r.Add(new Profile.Level { from = where - half, to = where + half, slope = slope });
            };
            if (flats != null) foreach (var f in flats) add(f.at, f.half, f.slope);
            if (later != null) foreach (var q in later) add(q, Layout.Route.kStraight / 2f, Profile.kLevel);
            return r;
        }

        /// <summary>
        /// The places of later interchanges where the road could not be kept nearly level, with its slope and height there: none fits on it. Null when
        /// all are level.
        /// </summary>
        public static List<string> NotLevel(Plan p)
        {
            if (!p.notLevel) return null;
            var r = new List<string>();
            foreach (var q in p.ask.later)
                foreach (var l in Levels(p.route, null, new[] { q }))
                {
                    float from = math.max(0f, l.from), to = math.min(p.route.Length, l.to), steep = 0f;
                    for (int i = 0; i + 1 < p.along.Length; i++) if (p.along[i + 1] > from && p.along[i] < to) steep = math.max(steep, math.abs(p.y[i + 1] - p.y[i]) / (p.along[i + 1] - p.along[i]));
                    if (steep <= Profile.kLevel + 0.002f) continue;
                    float s = (from + to) / 2f, up = p.At(s) - p.land[Enumerable.Range(0, p.along.Length).OrderBy(i => math.abs(p.along[i] - s)).First()];
                    r.Add(FormattableString.Invariant($"{q.x:0},{q.y:0}: up to {steep * 100f:0.#}% steep there and {math.abs(up):0} m {(up < 0f ? "below" : "above")} the ground. It could not be kept level, so an interchange will hardly fit: choose another place for it"));
                }
            return r.Count == 0 ? null : r;
        }

        /// <summary>Does a planned road begin or end where this one does?</summary>
        private static bool Joined(Ask a, Road r, float2 end, float? y)
        {
            foreach (var q in new[] { r.curve.a, r.curve.d }) if (math.distance(q.xz, end) < a.reach + 2f && (y == null || math.abs(q.y - y.Value) < 3f)) return true;
            return false;
        }
        private const float kShared = 300f;

        /// <summary>Would the one road be refused where the other was? They pass the place at nearly the same line and height.</summary>
        public static bool Same(Plan a, Plan b, float2 at)
        {
            float2 pa, pb; float ha, hb;
            if (!Pass(a, at, out pa, out ha) || !Pass(b, at, out pb, out hb)) return false;
            return math.distance(pa, pb) < 4f && math.abs(ha - hb) < 1f;
        }

        private static bool Pass(Plan p, float2 at, out float2 where, out float y)
        {
            float best = p.ask.reach + 60f, on = -1f; where = default(float2); y = 0f;
            for (float s = 0f; s <= p.route.Length; s += 4f) { float2 _; var q = p.route.At(s, out _); float d = math.distance(q, at); if (d < best) { best = d; on = s; where = q; } }
            if (on >= 0f) y = p.At(on);
            return on >= 0f;
        }

        /// <summary>The middle line of a plan as curves from node to node.</summary>
        public static List<Bezier4x3> Curves(Plan p)
        {
            var r = new List<Bezier4x3>();
            for (int i = 0; i + 1 < p.along.Length; i++)
            {
                float2 da, db; var a = p.route.At(p.along[i], out da); var b = p.route.At(p.along[i + 1], out db);
                r.Add(Layout.Join(new float3(a.x, p.y[i], a.y), da, new float3(b.x, p.y[i + 1], b.y), db));
            }
            return r;
        }

        /// <summary>Where a carriageway begins or ends, and the direction of travel along the plan there.</summary>
        public struct Tip { public float3 at; public float2 dir; }

        /// <summary>The metres over which a carriageway that begins beside its usual place comes to it.</summary>
        public const float kBlend = 160f;

        /// <summary>
        /// One carriageway of a plan as curves from its start to its end. usual: how far to the right of the middle line it runs. s and e: the ends that
        /// are there already, or null.
        /// </summary>
        public static List<Bezier4x3> Carriageway(Plan plan, float usual, Tip? s, Tip? e)
        {
            var route = plan.route; var along = plan.along; int n = along.Length - 1;
            Func<Tip?, float, float> beside = (o, w) => { float2 d; var c = route.At(w, out d); return o == null ? usual : math.dot(o.Value.at.xz - c, Layout.Right(d)); };
            Func<float, float> ease = x => { x = math.saturate(x); return x * x * (3f - 2f * x); };
            float offA = beside(s, 0f), offB = beside(e, route.Length), blend = math.min(kBlend, route.Length / 2f);
            var at = new float3[n + 1]; var dir = new float2[n + 1];
            for (int i = 0; i <= n; i++)
            {
                float wa = 1f - ease(along[i] / blend), wb = 1f - ease((route.Length - along[i]) / blend);
                var q = route.At(along[i], out dir[i]); q += Layout.Right(dir[i]) * (usual + (offA - usual) * wa + (offB - usual) * wb);
                at[i] = new float3(q.x, plan.y[i] + (s != null ? (s.Value.at.y - plan.ask.ya.Value) * wa : 0f) + (e != null ? (e.Value.at.y - plan.ask.yb.Value) * wb : 0f), q.y);
            }
            if (s != null) { at[0] = s.Value.at; dir[0] = s.Value.dir; }
            if (e != null) { at[n] = e.Value.at; dir[n] = e.Value.dir; }
            var r = new List<Bezier4x3>();
            for (int i = 0; i < n; i++) r.Add(Layout.Join(at[i], dir[i], at[i + 1], dir[i + 1]));
            return r;
        }

        /// <summary>The same curve driven the other way.</summary>
        public static Bezier4x3 Back(Bezier4x3 c) => new Bezier4x3(c.d, c.c, c.b, c.a);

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
            // A chosen line has no other ways: the caller chooses the next one.
            if (a.given != null) { foreach (float s in new[] { 0.05f, kSteep }) if (s > a.slope + 0.001f && s <= steepest + 0.0001f) { var x = a.Copy(); x.slope = s; x.cost = (s - a.slope) * 4500f; x.change = $"up to {s * 100f:0}% steep"; r.Add(x); } Relaxed(a, r, from, to, length); return r.OrderBy(x => x.cost).ToList(); }
            foreach (float s in new[] { 0.05f, kSteep }) if (s > a.slope + 0.001f && s <= steepest + 0.0001f) slopes.Add(s);
            foreach (float s in slopes)
            {
                float more = (s - a.slope) * 4500f;
                string with = s > a.slope ? $"up to {s * 100f:0}% steep" : null;
                if (with != null) { var x = a.Copy(); x.slope = s; x.cost = more; x.change = with; r.Add(x); }
                // Bends laid exactly from the one end to the other: they fit where a bend that is only tried does not.
                if (a.first != null && a.last != null && a.points.Count == 2)
                    foreach (float wide in new[] { 1f, 1.3f, 1.7f, 2.2f })
                        foreach (var way in Exact(from, a.first.Value, to, a.last.Value, a.floor * wide))
                        {
                            float extra = -length; for (int i = 0; i + 1 < way.Count; i++) extra += math.distance(way[i], way[i + 1]);
                            var x = a.Copy(); x.points = way; x.exact = true; x.slope = s; x.cost = 30f + more + math.max(0f, extra) * 0.2f;
                            x.change = $"with bends of {a.floor * wide:0} m laid exactly between the two ends" + (with != null ? ", " + with : "");
                            r.Add(x);
                        }
                foreach (float side in new[] { 40f, 60f, 90f, 120f, 160f, 200f, 250f, 300f, 375f, 450f, 600f })
                {
                    // All of the middle part to one side, round something long.
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        if (length < 1200f || side > length / 3f) continue;
                        var x = a.Copy(); var via = math.round(from + u * (length * 0.3f) + across * (side * sign)); var next = math.round(from + u * (length * 0.7f) + across * (side * sign));
                        x.points = new List<float2> { from, via, next, to }; x.slope = s; x.cost = side * 1.2f + more + (a.points.Count > 2 ? 100f : 0f);
                        x.change = $"by way of {via.x:0},{via.y:0} and {next.x:0},{next.y:0}" + (with != null ? ", " + with : "");
                        r.Add(x);
                    }
                    foreach (float f in new[] { 0.5f, 0.33f, 0.67f, 0.2f, 0.8f })
                        for (int sign = -1; sign <= 1; sign += 2)
                        {
                            if (side > length) continue;
                            var x = a.Copy(); var via = math.round(from + u * (length * f) + across * (side * sign));
                            x.points = new List<float2> { from, via, to }; x.slope = s; x.cost = side + more + (a.points.Count > 2 ? 100f : 0f);
                            x.change = $"by way of {via.x:0},{via.y:0}" + (with != null ? ", " + with : "");
                            r.Add(x);
                        }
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
            Relaxed(a, r, from, to, length);
            return r.OrderBy(x => x.cost).ToList();
        }

        /// <summary>Steps past the targets, the gentlest first: after every way that keeps to them, each step costing more.</summary>
        public const int kSteps = 4;
        private static void Relaxed(Ask a, List<Ask> r, float2 from, float2 to, float length)
        {
            float goalS = math.max(a.goalSlope, a.slope), goalF = a.goalFloor > 0f ? math.min(a.goalFloor, a.floor) : a.floor;
            if (a.lastSlope <= goalS + 0.001f && (a.lastFloor <= 0f || a.lastFloor >= goalF - 1f)) return;
            for (int i = 1; i <= kSteps; i++)
            {
                float k = i / (float)kSteps;
                float s = a.lastSlope > goalS ? goalS + (a.lastSlope - goalS) * k : a.slope, f = a.lastFloor > 0f && a.lastFloor < goalF ? goalF - (goalF - a.lastFloor) * k : a.floor;
                float cost = 700f + i * 200f;
                string with = $"past the targets: up to {s * 100f:0.#}% steep, bends from {f:0} m";
                Func<Ask> make = () => { var x = a.Copy(); x.slope = s; x.floor = f; if (x.compact != null) x.compact = x.compact.Select(c => new Near { at = c.at, reach = c.reach, floor = math.min(c.floor, f) }).ToList(); x.cost = cost; x.change = with; return x; };
                r.Add(make());
                if (a.given == null && a.first != null && a.last != null && a.points.Count == 2)
                    foreach (var way in Exact(from, a.first.Value, to, a.last.Value, f))
                    {
                        var x = make(); x.points = way; x.exact = true; x.cost = cost + 30f; x.change = with + ", laid exactly between the two ends"; r.Add(x);
                    }
            }
        }

        /// <summary>Metres of the plan that run more than kDeep under the ground, sampled every 10 m.</summary>
        public static float Tunnel(Plan p, Land land)
        {
            float r = 0f;
            for (float x = 5f; x < p.route.Length; x += 10f) { var q = p.route.At(x, out float2 _); if (land.ground(q) - p.At(x) > kDeep) r += 10f; }
            return r;
        }

        /// <summary>Where the plan goes past its targets and by how much, in one short line each; null when it keeps to them.</summary>
        public static List<string> Past(Plan p, string what)
        {
            var r = new List<string>();
            float goal = p.ask.goalSlope;
            if (goal > 0f && p.steepest > goal + 0.002f)
            {
                float over = 0f; int top = 0; float topG = 0f;
                for (int i = 0; i + 1 < p.along.Length; i++) { float g = math.abs(p.y[i + 1] - p.y[i]) / (p.along[i + 1] - p.along[i]); if (g > goal + 0.002f) over += p.along[i + 1] - p.along[i]; if (g > topG) { topG = g; top = i; } }
                var at = p.route.At(p.along[top], out float2 _);
                r.Add($"{what} {topG * 100f:0.#}% for {over:0} m at {at.x:0},{at.y:0} (target {goal * 100f:0.#}%)");
            }
            if (p.ask.goalFloor > 0f && p.ask.floor < p.ask.goalFloor - 1f && p.route.radius < p.ask.goalFloor - 1f)
                r.Add($"{what} bend of {p.route.radius:0} m at {p.route.bend.x:0},{p.route.bend.y:0} (target {p.ask.goalFloor:0} m)");
            return r.Count == 0 ? null : r;
        }

        /// <summary>
        /// The corners of the lines that leave from in one direction and arrive at to in another with a bend of exactly this radius at each end
        /// and a straight part between them (the shortest such lines are Dubins paths). Up to four: each bend can go left or right.
        /// </summary>
        public static List<List<float2>> Exact(float2 from, float2 leave, float2 to, float2 arrive, float radius)
        {
            var found = new List<List<float2>>();
            float r = radius * 1.003f; // a hair wider, so that rounding does not make it too tight
            for (int s0 = -1; s0 <= 1; s0 += 2)
                for (int s1 = -1; s1 <= 1; s1 += 2)
                {
                    float2 c0 = from + Layout.Right(leave) * (r * s0), c1 = to + Layout.Right(arrive) * (r * s1), w = c1 - c0, u;
                    float h = r * (s1 - s0), d2 = math.lengthsq(w);
                    if (d2 < 1f || d2 <= h * h) continue;
                    // The straight part touches both circles: w is its length along u and h across it.
                    u = math.normalize((w * math.sqrt(d2 - h * h) - Layout.Right(w) * h) / d2);
                    float t0 = Turn(leave, u) * s0, t1 = Turn(u, arrive) * s1;
                    if (t0 < -0.002f) t0 += 2f * math.PI; if (t1 < -0.002f) t1 += 2f * math.PI;
                    if (t0 > 3.5f || t1 > 3.5f) continue; // nearly a loop
                    var p = new List<float2> { from };
                    Corners(p, from, leave, t0, s0, r);
                    Corners(p, c1 - Layout.Right(u) * (r * s1), u, t1, s1, r);
                    p.Add(to); found.Add(p);
                }
            return found;
        }

        /// <summary>By how much a turns to the right to become b.</summary>
        private static float Turn(float2 a, float2 b) => math.atan2(math.dot(b, Layout.Right(a)), math.dot(b, a));

        /// <summary>The corners of an arc, no more than 100 degrees in one. Returns where it ends.</summary>
        private static float2 Corners(List<float2> to, float2 at, float2 dir, float turn, int side, float r)
        {
            if (turn < 0.01f) return at;
            int k = (int)math.ceil(turn / 1.75f); float part = turn / k, cut = r * math.tan(part / 2f);
            for (int i = 0; i < k; i++)
            {
                at += dir * cut; to.Add(at);
                dir = math.normalize(dir * math.cos(part) + Layout.Right(dir) * (math.sin(part) * side));
                at += dir * cut;
            }
            return at;
        }
    }
}
