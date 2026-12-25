using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Newtonsoft.Json.Linq;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// build_network's plan: places, and which joins which, become interchanges and the highways between them. Every interchange has many ways to
    /// stand; the plan takes those that together let every stretch fit, and only then works out the exact lines and heights (Fit). What does not
    /// fit is left out with one offer. No game types: it runs beside the game without holding it up, and is tested outside it.
    /// </summary>
    internal static class NetPlan
    {
        /// <summary>
        /// How many metres of these curves run beside each of the other roads: within so many metres, in about the same or the opposite direction,
        /// and not past the other road's end (a stretch that goes on from an open end is not beside it).
        /// </summary>
        public static Dictionary<string, float> Beside(IEnumerable<Bezier4x3> curves, IDictionary<string, Bezier4x3> others, float within)
        {
            var metres = new Dictionary<string, float>();
            foreach (var c in curves)
            {
                float length = MathUtils.Length(c.xz); int n = math.max(1, (int)(length / 25f));
                foreach (var o in others)
                {
                    var other = o.Value;
                    if (!MathUtils.Intersect(MathUtils.Expand(MathUtils.Bounds(c.xz), within), MathUtils.Bounds(other.xz))) continue;
                    for (int i = 0; i < n; i++)
                    {
                        float t = (i + 0.5f) / n; var p = MathUtils.Position(c, t).xz;
                        if (MathUtils.Distance(other.xz, p, out float u) >= within) continue;
                        var q = MathUtils.Position(other, u).xz;
                        if (u <= 0.001f && math.dot(p - q, Layout.Tangent(other, 0f)) < 0f || u >= 0.999f && math.dot(p - q, Layout.Tangent(other, 1f)) > 0f) continue;
                        if (math.abs(math.dot(Layout.Tangent(c, t), Layout.Tangent(other, u))) < 0.9f) continue;
                        metres.TryGetValue(o.Key, out float m); metres[o.Key] = m + length / n;
                    }
                }
            }
            return metres;
        }

        /// <summary>Bends on open stretches, and the tighter ones that are fine so near an interchange (R, 2026-12-24: "a compact class").</summary>
        public const float kFloor = 350f, kCompact = 250f, kNear = 300f;
        private const float kRamp = 30f, kEasy = 65f, kLarge = 900f, kFarLarger = 1.5f;
        /// <summary>How far an interchange may move along its highway, and across it where two highways cross.</summary>
        private static readonly float[] s_Along = { 0f, 150f, -150f, 300f, -300f, 450f, -450f, 600f, -600f }, s_Across = { 0f, 200f, -200f, 400f, -400f }, s_None = { 0f };
        /// <summary>So far only with the player's or the agent's word: these are the offers.</summary>
        private static readonly float[] s_Far = { 750f, -750f, 900f, -900f, 1050f, -1050f, 1200f, -1200f, 1350f, -1350f, 1500f, -1500f };
        private const int kKeep = 80, kRough = 160, kRounds = 10;

        /// <summary>The highway that the whole network is made of.</summary>
        public sealed class Road
        {
            public int lanes = 3;
            /// <summary>width: of one carriageway. gap: between the middles of the two. hand: 1 where traffic keeps right, -1 where it keeps left.</summary>
            public float width = 16f, gap = 24f, above = 5f, below = -1f, hand = 1f, slope = 0.04f, steepest = Fit.kSteep, tall = Fit.kTall, deep = Fit.kTunnelDeep;
            /// <summary>The last resort without asking the player when nothing fits with the targets; 0: none.</summary>
            public float lastSlope, lastFloor;
            /// <summary>What the game refuses about this road type, or null when that is not known.</summary>
            public GameRules.Limits limits;
            public float Reach => gap / 2f + width / 2f;
        }

        /// <summary>One way for an interchange to stand.</summary>
        public sealed class Option
        {
            public Design design;
            public Layout.Through through;
            public Layout.Pose pose;
            public float2 at;
            /// <summary>score: lower is better, with everything about the place in it. moved: metres from the place that was asked for.</summary>
            public float score, moved;
            /// <summary>The open end for each leg of its node, in their order, with the slope of the road there (out of the interchange).</summary>
            public Mouth[] mouths;
            public float[] grades;
            public Layout.Arm[] arms;
            /// <summary>The open ends that stay open.</summary>
            public List<Mouth> rest = new List<Mouth>();
            public List<Layout.Arm> restArms = new List<Layout.Arm>();
            public List<Fit.Road> roads = new List<Fit.Road>();
            public List<Fit.House> gone = new List<Fit.House>();
            /// <summary>Ids of the roads that it replaces, on a highway that is there.</summary>
            public List<string> replaces = new List<string>();
            /// <summary>What the game side knows of it.</summary>
            public object game;
            public string blocked; public bool looked;
            internal Rough rough;
        }

        /// <summary>A way for an interchange to stand on a highway that is there, worked out by the game side: it knows the segments.</summary>
        public sealed class Standing
        {
            public Design design; public Layout.Through through; public Layout.Pose pose;
            public float2 at;
            /// <summary>All its roads with the joins to the highway, and the ids of what they replace.</summary>
            public List<Bezier4x3> curves = new List<Bezier4x3>(); public List<float> widths = new List<float>(); public List<string> replaces = new List<string>();
            public float score, moved;
            public object game;
        }

        /// <summary>One end of a stretch at a node. dir: out of the node.</summary>
        public sealed class Arm { public Stretch stretch; public bool start; public float2 dir; }

        public sealed class Node
        {
            public string name;
            public float2 at;
            /// <summary>What meets here, in place_interchange's words, or null for an open end or a place to pass.</summary>
            public string joins;
            /// <summary>For a road that ends here: the side that it comes from.</summary>
            public float2? toward;
            /// <summary>An open highway end that is there, and the slope of its road, out of it.</summary>
            public Mouth given; public float? grade;
            /// <summary>It stands on a highway that is there: options come from the game side.</summary>
            public bool existing;
            /// <summary>Ways to stand that the game side worked out: on a highway that is there, and those from Instachange also for a new junction.</summary>
            public List<Standing> standing = new List<Standing>();
            /// <summary>The same for places that are further off: they are only offered.</summary>
            public List<Standing> further = new List<Standing>();
            /// <summary>An open end on plain highway, away from any interchange: no tighter bends there.</summary>
            public bool open;
            /// <summary>How many interchanges the game refused here so far.</summary>
            public int refusals;
            internal readonly List<KeyValuePair<Design, float2>> banned = new List<KeyValuePair<Design, float2>>();
            /// <summary>The types to choose from, and whether the player named the type.</summary>
            public List<Design> designs = new List<Design>(); public bool named;
            public List<Option> options;
            /// <summary>The offer was taken: it may move further.</summary>
            public bool accepted;
            /// <summary>No interchange fits, so the highway goes on without one.</summary>
            public bool failed;
            public string problem, offer;
            public readonly List<Arm> legs = new List<Arm>();
            public Option chosen;
            internal Chain chain; internal float along;
            public bool Junction => joins != null && !failed;
            internal bool Stop => Junction || given != null || existing && !failed;
        }

        public sealed class Stretch
        {
            public Node a, b;
            public List<float2> via = new List<float2>();
            public Fit.Plan plan;
            public string problem, offer;
            public bool accepted;
            /// <summary>Plans that the game refused, and where.</summary>
            public readonly List<Fit.Plan> refused = new List<Fit.Plan>(); public readonly List<float2> refusedAt = new List<float2>();
            /// <summary>Its curves in the direction of travel: first the carriageway from a to b, then the one back, each from its own start.</summary>
            public List<Bezier4x3> out1, back;
            internal readonly Arm armA = new Arm { start = true }, armB = new Arm(); internal List<Fit.Road> roads = new List<Fit.Road>(); internal string worlds;
            /// <summary>Its two nodes. A second one between the same two has a number behind it.</summary>
            internal string name; public string Name => name ?? a.name + "-" + b.name;
        }

        internal sealed class Chain { public List<object> items; public List<Stretch> stretches = new List<Stretch>(); public Layout.Route route; }

        public sealed class Net
        {
            public Road road = new Road();
            /// <summary>What is there already.</summary>
            public Fit.Land land;
            public RouteSearch.Map map;
            /// <summary>What the game refuses about one road of an interchange. Null: the same as for the highway.</summary>
            public Func<Design, int, GameRules.Limits> limits;
            internal readonly Dictionary<Design, bool> sound = new Dictionary<Design, bool>();
            public List<Node> nodes = new List<Node>();
            /// <summary>Each a list of Node and float2, from end to end.</summary>
            public List<List<object>> links = new List<List<object>>();
            public List<Stretch> stretches = new List<Stretch>();
            /// <summary>What was wrong with highways for which no road was found, by name, also when they are gone since with a junction.</summary>
            public readonly Dictionary<string, string> why = new Dictionary<string, string>();
            public double seconds = 25.0;
            public Action<string> say = s => { };
            public Func<bool> stop = () => false;
            /// <summary>Stretches by name, kept from one planning to the next: what was refused or accepted stays so.</summary>
            internal readonly Dictionary<string, Stretch> known = new Dictionary<string, Stretch>();
            internal List<Chain> chains = new List<Chain>();
            internal readonly HashSet<string> bad = new HashSet<string>();
            /// <summary>What the search over the land found, by its question: the land does not change while a plan lives.</summary>
            internal readonly Dictionary<string, List<Layout.Route>> found = new Dictionary<string, List<Layout.Route>>();
            public readonly List<string> left = new List<string>();
            public string log = "";
        }

        private static float2 Place(object o) => o is Node ? ((Node)o).at : (float2)o;

        // ---- the sketch as nodes and stretches ----

        /// <summary>Cuts the links into stretches between the places where something is, and says at each place which roads leave it.</summary>
        public static void Make(Net net)
        {
            var chains = net.links.Select(l => new Chain { items = l.ToList() }).ToList();
            foreach (var c in chains)
                foreach (int i in new[] { 0, c.items.Count - 1 })
                    if (!(c.items[i] is Node)) { var p = (float2)c.items[i]; var n = net.nodes.FirstOrDefault(x => math.distance(x.at, p) < 1f); if (n == null) net.nodes.Add(n = new Node { at = p, designs = null, name = FormattableString.Invariant($"{p.x:0},{p.y:0}") }); c.items[i] = n; }
            foreach (var n in net.nodes)
            {
                if (n.joins != null || n.given != null || n.existing || n.failed) continue;
                int k = chains.Sum(c => c.items.Select((x, i) => x == n ? i == 0 || i == c.items.Count - 1 ? 1 : 2 : 0).Sum());
                if (k >= 3) n.joins = k == 3 ? "highway_ends" : "highway_crosses";
            }
            // Two links that end at a place where nothing is are one highway.
            foreach (var n in net.nodes.Where(x => !x.Stop))
            {
                var at = chains.Where(c => c.items[0] == n || c.items[c.items.Count - 1] == n).ToList();
                if (at.Count != 2 || chains.Any(c => c.items.IndexOf(n) > 0 && c.items.IndexOf(n) < c.items.Count - 1)) continue;
                if (at[0].items[0] == n) at[0].items.Reverse();
                if (at[1].items[0] != n) at[1].items.Reverse();
                at[0].items.AddRange(at[1].items.Skip(1)); chains.Remove(at[1]);
            }
            // A highway goes on through the place of an interchange that did not fit, also when it was drawn as links that end there: the straightest pair first.
            foreach (var n in net.nodes.Where(x => x.failed && !x.existing))
                for (;;)
                {
                    var at = chains.Where(c => c.items.Count > 1 && c.items[0] != c.items[c.items.Count - 1] && (c.items[0] == n || c.items[c.items.Count - 1] == n)).ToList();
                    Func<Chain, float2> to = c => { var q = Place(c.items[0] == n ? c.items[1] : c.items[c.items.Count - 2]) - n.at; return math.normalizesafe(q); };
                    Chain one = null, two = null; float best = -0.5f;
                    for (int i = 0; i < at.Count; i++) for (int k = i + 1; k < at.Count; k++) { float dot = math.dot(to(at[i]), to(at[k])); if (dot < best) { best = dot; one = at[i]; two = at[k]; } }
                    if (one == null) break;
                    if (one.items[0] == n) one.items.Reverse();
                    if (two.items[0] != n) two.items.Reverse();
                    one.items.AddRange(two.items.Skip(1)); chains.Remove(two);
                }
            foreach (var n in net.nodes) { n.legs.Clear(); n.chain = null; }
            net.stretches.Clear(); net.left.Clear();
            foreach (var c in chains)
            {
                // Without its interchange a road that ends on a highway would only run into it.
                foreach (bool first in new[] { true, false })
                {
                    if (c.items.Count < 2) break; // its other end is cut off already
                    var n = (Node)c.items[first ? 0 : c.items.Count - 1];
                    if (!n.failed || !n.existing && !chains.Any(o => o != c && o.items.Contains(n))) continue;
                    if (!first) c.items.Reverse();
                    int next = 1; while (next < c.items.Count - 1 && !(c.items[next] is Node && ((Node)c.items[next]).Stop)) next++;
                    net.left.Add(n.name + "-" + ((Node)c.items[next]).name); c.items.RemoveRange(0, next);
                    if (!first) c.items.Reverse();
                }
                if (c.items.Count < 2) continue;
                Node from = null; Stretch s = null;
                for (int i = 0; i < c.items.Count; i++)
                {
                    var n = c.items[i] as Node; bool end = i == 0 || i == c.items.Count - 1;
                    if (n == null || !end && !n.Stop) { s.via.Add(Place(c.items[i])); continue; }
                    if (from != null) { s.b = n; string name = s.Name; for (int k = 2; net.stretches.Any(x => x.Name == name); k++) name = $"{s.a.name}-{s.b.name} {k}"; s.name = name; Stretch old; if (net.known.TryGetValue(name, out old)) { old.a = s.a; old.b = s.b; old.via = s.via; old.plan = null; old.problem = null; s = old; } net.known[name] = s; c.stretches.Add(s); net.stretches.Add(s); }
                    from = n; s = new Stretch { a = n };
                }
                var stops = c.stretches.Select(x => x.a).Concat(new[] { c.stretches[c.stretches.Count - 1].b }).ToList();
                var pts = new List<float2>(); foreach (var x in c.items) if (pts.Count == 0 || math.distance(pts[pts.Count - 1], Place(x)) > 1f) pts.Add(Place(x));
                var junctions = stops.Where(x => x.Junction && !x.existing).Select(x => x.at).ToList();
                c.route = new Layout.Route(pts, stops[0].given?.dir, stops[stops.Count - 1].given == null ? (float2?)null : -stops[stops.Count - 1].given.dir, kFloor, junctions, junctions.Select(q => new Near { at = q, reach = 600f, floor = kCompact }).ToList());
                for (int i = 0; i < stops.Count; i++)
                {
                    float best = float.MaxValue, where = 0f; float2 d;
                    for (float x = 0f; x <= c.route.Length; x += 10f) { float o = math.distance(c.route.At(x, out d), stops[i].at); if (o < best - 0.01f) { best = o; where = x; } }
                    if (i == stops.Count - 1) where = c.route.Length; else if (i == 0) where = 0f;
                    c.route.At(where, out d);
                    if (stops[i].chain == null) { stops[i].chain = c; stops[i].along = where; }
                    if (i > 0) { var x = c.stretches[i - 1]; x.armB.stretch = x; x.armB.dir = -d; stops[i].legs.Add(x.armB); }
                    if (i < stops.Count - 1) { var x = c.stretches[i]; x.armA.stretch = x; x.armA.dir = d; stops[i].legs.Add(x.armA); }
                }
            }
            net.chains = chains.Where(c => c.stretches.Count > 0).ToList();
        }

        /// <summary>
        /// For the question to Instachange about a new junction: the way of the highway that goes through, and that of the road which crosses it or comes
        /// from one side. False when the links do not say enough.
        /// </summary>
        public static bool Directions(Node n, out float2 first, out float2 second)
        {
            first = second = default(float2); if (n.legs.Count == 0) return false;
            var pair = Pairs(n)[0]; first = math.normalizesafe(pair.q == null ? pair.p.dir : pair.p.dir - pair.q.dir, pair.p.dir);
            return Side(n, n.legs.Where(l => l != pair.p && l != pair.q).ToList(), first, out second);
        }

        /// <summary>The same for the other road alone. rest: its legs. first: the way of the highway.</summary>
        public static bool Side(Node n, List<Arm> rest, float2 first, out float2 second)
        {
            var right = Layout.Right(first);
            second = rest.Count > 1 ? math.normalizesafe(rest[0].dir - rest[1].dir, rest[0].dir) : rest.Count == 1 ? rest[0].dir : n.toward != null ? math.normalizesafe(n.toward.Value - n.at, right) : right;
            return rest.Count > 0 || n.toward != null || n.joins.EndsWith("crosses", StringComparison.Ordinal);
        }

        /// <summary>From the direction of the highway to the road that crosses it at a node, clockwise in degrees, 0 to 180: which interchange made to measure would fit.</summary>
        public static float Angle(Node n)
        {
            if (n.legs.Count < 3) return 90f;
            var pair = Pairs(n)[0]; Arm p = pair.p, q = pair.q;
            var o = n.legs.First(x => x != p && x != q);
            float turn = math.degrees(Turn(p.dir, o.dir)); if (turn < 0f) turn += 180f;
            return turn;
        }

        /// <summary>By how much a turns to the right to become b, in radians.</summary>
        private static float Turn(float2 a, float2 b) => math.atan2(math.dot(b, Layout.Right(a)), math.dot(b, a));
        private static float2 Rotate(float2 d, float right) => d * math.cos(right) + Layout.Right(d) * math.sin(right);

        // ---- interchanges on new highways ----

        internal sealed class Pair { public Arm p, q; public float fine; }

        /// <summary>Which two legs can be the highway that goes through. p points along the way of the chain where there is one.</summary>
        private static List<Pair> Pairs(Node n)
        {
            var r = new List<Pair>();
            if (n.legs.Count == 1) { r.Add(new Pair { p = n.legs[0] }); return r; }
            for (int i = 0; i < n.legs.Count; i++)
                for (int k = i + 1; k < n.legs.Count; k++)
                {
                    var x = n.legs[i]; var y = n.legs[k]; float dot = math.dot(x.dir, y.dir);
                    // Make puts the two legs of one chain one after the other: the one that arrives, then the one that goes on.
                    bool one = !x.start && y.start && k == i + 1;
                    if (dot > -0.2f && !one) continue;
                    r.Add(new Pair { p = y, q = x, fine = one ? 0f : 60f });
                }
            if (r.Count == 0 && n.legs.Count > 1) r.Add(new Pair { p = n.legs[0], q = n.legs[1], fine = 100f });
            return r.OrderBy(x => x.fine).ToList();
        }

        internal sealed class Rough { public Design d; public Layout.Through t; public Pair pair; public float2 at, dir; public bool ahead; public int[] match; public float score, moved; }

        /// <summary>
        /// Every way for the interchange of a node to stand, the best first: each type, each way round, along the highway and turned a little towards the
        /// other road. why: what is wrong with the last ones when there is none.
        /// </summary>
        public static List<Option> Lay(Net net, Node n, float[] shifts, out string why)
        {
            why = null; bool fast = n.joins.StartsWith("highway", StringComparison.Ordinal), both = n.joins.EndsWith("crosses", StringComparison.Ordinal);
            if (n.designs == null || n.designs.Count == 0) { why = "there is no interchange for it in this city"; return new List<Option>(); }
            var rough = new List<Rough>();
            float least = n.designs.Where(d => d.made).Select(d => d.size).DefaultIfEmpty(float.MaxValue).Min();
            foreach (var pair in Pairs(n))
            {
                var rest = n.legs.Where(l => l != pair.p && l != pair.q).ToList();
                if (rest.Count > (both ? 2 : 1)) continue;
                bool one = pair.fine == 0f && pair.q != null;
                Chain chain = one ? net.chains.FirstOrDefault(c => c.stretches.Contains(pair.p.stretch)) : null;
                float from = 0f; if (chain != null) { from = n.along; if (chain != n.chain) { float best = float.MaxValue; for (float x = 0f; x <= chain.route.Length; x += 10f) { float2 _; float o = math.distance(chain.route.At(x, out _), n.at); if (o < best) { best = o; from = x; } } } }
                foreach (var d in n.designs)
                {
                    float bend, ramp, steep;
                    foreach (var t in d.layout.Throughs(true))
                    {
                        if (t.others.Count == 0 || t.others.Any(o => o.Fast != fast) || t.others.Count < rest.Count) continue;
                        d.layout.Bends(t, out bend, out ramp, out steep);
                        if (bend == 0f || !n.named && (bend < kFloor || ramp < kRamp)) { why = $"the ready-made ones are too compact to be realistic ({d.name})"; continue; }
                        float rank = n.named ? d.made ? 70f : 0f : d.made ? 70f : d.weave != null ? 400f : d.size > kLarge && d.size > least * kFarLarger ? 90f : d.ring ? 15f : 0f;
                        float own = Behind(n) + pair.fine + rank + d.missing * 30f + math.abs(t.a.lanes - net.road.lanes) * 8f + math.abs(t.b.lanes - net.road.lanes) * 8f + d.size / 20f + math.max(0f, kEasy - ramp) / 3f + math.max(0f, steep - 0.06f) * 1000f + d.cost / 2000f
                            + (t.others.Count > (both ? 2 : 1) ? 25f : 0f);
                        foreach (bool ahead in new[] { true, false })
                            foreach (float by in shifts)
                            {
                                float2 u, at;
                                if (chain != null) { float s = from + by; if (s < d.size * 0.4f || s > chain.route.Length - d.size * 0.4f) continue; at = chain.route.At(s, out u); }
                                else { u = math.normalizesafe(pair.q == null ? pair.p.dir : pair.p.dir - pair.q.dir, pair.p.dir); at = n.at + u * by; }
                                var turn = new Layout.Pose(t, at, ahead ? u : -u, t.a.Y, t.b.Y);
                                int[] match; float off; float2? toward = n.toward == null ? (float2?)null : math.normalizesafe(n.toward.Value - at, u);
                                if (!Match(t, turn, rest, toward, both, u, out match, out off)) { why = "the other road would leave on the wrong side"; continue; }
                                var turns = math.abs(off) > 0.05f && math.abs(off) < 0.9f ? new[] { 0f, off / 2f, off } : s_None;
                                foreach (float phi in turns)
                                    foreach (float across in both && rest.Count > 0 && math.abs(by) < 700f ? s_Across : s_None)
                                    {
                                        var x = new Rough { d = d, t = t, pair = pair, ahead = ahead, match = match, dir = Rotate(u, phi), at = at + (across == 0f ? default(float2) : rest[0].dir * across), moved = math.length(new float2(by, across)) };
                                        x.score = own + 0.12f * x.moved + 60f * (math.abs(phi) + math.abs(off - phi)) + 2f * Tilt(net.land, x);
                                        rough.Add(x);
                                    }
                            }
                    }
                }
            }
            var r = new List<Option>();
            // Not only the best type: the next one may be the one that lets the stretches fit.
            foreach (var x in rough.OrderBy(x => x.score).Take(kRough).Concat(rough.GroupBy(x => x.d).SelectMany(g => g.OrderBy(x => x.score).Take(12))).Distinct())
            {
                string no; var o = Stand(net, n, x, 0f, new Option(), out no);
                if (o == null) { why = no; continue; }
                r.Add(o);
            }
            return r.OrderBy(o => o.score).ToList();
        }

        /// <summary>
        /// What a ready-made interchange costs more at a junction that Instachange has one for (R, 2026-12-25: that is preferred): more than for weaving,
        /// and less than a highway that then does not fit.
        /// </summary>
        private static float Behind(Node n) => n.standing.Any(x => x.design.solved) ? 500f : 0f;

        /// <summary>Which open end goes to which leg, so that the pair that points furthest apart does so as little as can be. Null when one would leave on the wrong side.</summary>
        private static int[] Fitting(List<Mouth> ends, int first, List<Arm> legs, out float best)
        {
            int[] found = null; float most = 0.3f; var now = new int[legs.Count]; Action<int, float> next = null;
            next = (i, least) =>
            {
                if (i == legs.Count) { if (least > most) { most = least; found = (int[])now.Clone(); } return; }
                for (int k = first; k < ends.Count; k++) { if (Array.IndexOf(now, k, 0, i) >= 0) continue; now[i] = k; next(i + 1, math.min(least, math.dot(ends[k].dir, legs[i].dir))); }
            };
            next(0, 1f); best = most; return found;
        }

        /// <summary>The same for the ways that the game side worked out. On a highway that is there every leg gets one of the ends beside it.</summary>
        private static List<Option> Settle(Net net, Node n, out string why)
        {
            why = null; var r = new List<Option>(); 
            foreach (var x in n.accepted ? n.standing.Concat(n.further) : n.standing)
            {
                var ends = Layout.Mouths(x.through, x.pose); var arms = new List<Layout.Arm> { x.through.a, x.through.b }; arms.AddRange(x.through.others);
                float best; var match = Fitting(ends, n.existing ? 2 : 0, n.legs, out best);
                if (match == null) { why = "the new highway would leave on the wrong side"; continue; }
                var o = new Option { design = x.design, through = x.through, pose = x.pose, at = x.at, moved = x.moved, game = x.game, replaces = x.replaces, score = x.score + (x.design.solved ? 0f : Behind(n)) + 0.12f * x.moved + (1f - best) * 60f };
                o.mouths = match.Select(i => ends[i]).ToArray(); o.arms = match.Select(i => arms[i]).ToArray();
                o.grades = o.arms.Select(y => (Slope(x.design.layout, y.leave, x.pose) + Slope(x.design.layout, y.enter, x.pose)) / 2f).ToArray();
                for (int i = 0; i < ends.Count; i++) if (!match.Contains(i)) { o.rest.Add(ends[i]); o.restArms.Add(arms[i]); }
                for (int i = 0; i < x.curves.Count; i++) o.roads.Add(new Fit.Road { curve = x.curves[i], width = x.widths[i], body = new Bounds1(net.road.below, net.road.above), name = x.design.name, planned = true, owner = o });
                r.Add(o);
            }
            return r.OrderBy(o => o.score).ToList();
        }

        /// <summary>Which open end of the interchange goes to which leg, and by how much they point past each other: the turn to the right that would help.</summary>
        private static bool Match(Layout.Through t, Layout.Pose turn, List<Arm> rest, float2? toward, bool both, float2 u, out int[] match, out float off)
        {
            match = new int[rest.Count]; off = 0f;
            var dirs = t.others.Select(o => turn.Dir(o.Dir)).ToList();
            if (both) { if (!dirs.Any(d => math.dot(d, Layout.Right(u)) > 0.3f) || !dirs.Any(d => math.dot(d, Layout.Right(u)) < -0.3f)) return false; }
            else if (toward != null && !dirs.Any(d => math.dot(d, toward.Value) > 0.3f)) return false;
            float best = -1f;
            if (rest.Count == 1) { for (int i = 0; i < dirs.Count; i++) { float x = math.dot(dirs[i], rest[0].dir); if (x > best) { best = x; match[0] = i; } } }
            else if (rest.Count == 2)
                for (int i = 0; i < dirs.Count; i++) for (int k = 0; k < dirs.Count; k++) if (i != k) { float x = math.min(math.dot(dirs[i], rest[0].dir), math.dot(dirs[k], rest[1].dir)); if (x > best) { best = x; match[0] = i; match[1] = k; } }
            if (rest.Count > 0 && best < 0.3f) return false;
            for (int i = 0; i < rest.Count; i++) off += Turn(dirs[match[i]], rest[i].dir) / rest.Count;
            return true;
        }

        /// <summary>How uneven the land is under the ends and the middle, in metres: a quick look.</summary>
        private static float Tilt(Fit.Land land, Rough x)
        {
            float half = x.d.size / 2f, lo = float.MaxValue, hi = float.MinValue; var side = Layout.Right(x.dir);
            for (int i = -1; i <= 1; i++) for (int k = -1; k <= 1; k++) { var q = x.at + (x.dir * i + side * k) * (half * 0.7f); float h = land.water(q) ?? land.ground(q); lo = math.min(lo, h); hi = math.max(hi, h); }
            return hi - lo;
        }

        /// <summary>Puts it on the land: as level as the land asks for, and above the water. raise: metres higher than that.</summary>
        private static Option Stand(Net net, Node n, Rough x, float raise, Option o, out string why)
        {
            why = null; var l = x.d.layout; var t = x.t; float2 dir = x.ahead ? x.dir : -x.dir;
            var turn = new Layout.Pose(t, x.at, dir, t.a.Y, t.b.Y);
            float sum = 0f, sums = 0f, sumss = 0f, sumsz = 0f; int k = l.nodes.Count; var along = new float[k]; var ground = new float[k]; var wet = new float?[k];
            for (int i = 0; i < k; i++)
            {
                var q = turn.At(l.nodes[i]).xz; along[i] = math.dot(q - x.at, dir); ground[i] = net.land.ground(q); wet[i] = net.land.water(q);
                float z = wet[i] ?? ground[i]; sum += z; sums += along[i]; sumss += along[i] * along[i]; sumsz += along[i] * z;
            }
            float den = k * sumss - sums * sums, grade = den > 1f ? math.clamp((k * sumsz - sums * sum) / den, -0.02f, 0.02f) : 0f, zero = (sum - grade * sums) / k, up = 0f;
            for (int i = 0; i < k; i++) if (wet[i] != null) up = math.max(up, wet[i].Value + Fit.kOverWater - (zero + grade * along[i] + l.nodes[i].y));
            if (up > 12f) { why = $"it would stand in the water near {x.at.x:0},{x.at.y:0}"; return null; }
            up += raise; zero += up;
            float land = 0f, worst = 0f; for (int i = 0; i < k; i++) { float z = math.abs(zero + grade * along[i] - (wet[i] ?? ground[i])); land += z / k; worst = math.max(worst, z); }
            if (worst > 30f) { why = $"the land rises and falls too much near {x.at.x:0},{x.at.y:0}"; return null; }
            o.design = x.d; o.through = t; o.at = x.at; o.moved = x.moved; o.rough = x; o.rest.Clear(); o.restArms.Clear(); o.roads.Clear(); o.gone.Clear();
            o.pose = new Layout.Pose(t, x.at, dir, t.a.Y + zero + grade * math.dot(turn.At(new float3(t.a.At.x, 0f, t.a.At.y)).xz - x.at, dir), t.b.Y + zero + grade * math.dot(turn.At(new float3(t.b.At.x, 0f, t.b.At.y)).xz - x.at, dir));
            var arms = new List<Layout.Arm> { t.a, t.b }; arms.AddRange(t.others);
            var ends = Layout.Mouths(t, o.pose); var used = new HashSet<int>();
            o.mouths = new Mouth[n.legs.Count]; o.grades = new float[n.legs.Count]; o.arms = new Layout.Arm[n.legs.Count]; int r = 0;
            for (int i = 0; i < n.legs.Count; i++)
            {
                int which = n.legs[i] == x.pair.p ? x.ahead ? 0 : 1 : n.legs[i] == x.pair.q ? x.ahead ? 1 : 0 : 2 + x.match[r++];
                used.Add(which); o.mouths[i] = ends[which]; o.arms[i] = arms[which]; o.grades[i] = (Slope(l, arms[which].leave, o.pose) + Slope(l, arms[which].enter, o.pose)) / 2f;
            }
            for (int i = 0; i < ends.Count; i++) if (!used.Contains(i)) { o.rest.Add(ends[i]); o.restArms.Add(arms[i]); }
            foreach (var p in l.pieces) o.roads.Add(new Fit.Road { curve = l.Placed(p, o.pose), width = p.width, body = new Bounds1(net.road.below, net.road.above), name = x.d.name, planned = true, owner = o });
            o.score = x.score + 3f * land + math.max(0f, worst - 10f) * 3f + up * 5f;
            return o;
        }

        /// <summary>The slope of the road at an open end, out of the interchange.</summary>
        private static float Slope(Layout l, Layout.End e, Layout.Pose pose)
        {
            var c = l.Placed(l.pieces[e.piece], pose); var d = e.start ? c.a - c.b : c.d - c.c;
            return math.clamp(d.y / math.max(0.5f, math.length(d.xz)), -0.2f, 0.2f);
        }

        /// <summary>
        /// What stands in the way of an interchange, or null; zoned buildings only go on its list. A bridge of it that lies on a rise is no bridge for the
        /// game, and nothing passes under it: then the whole interchange stands a few metres higher.
        /// </summary>
        private static string Blocked(Net net, Node n, Option o)
        {
            if (o.looked) return o.blocked;
            o.looked = true;
            if (o.game != null && (n.existing || !o.design.solved)) return null; // the game side has looked
            o.blocked = InTheWay(net, o);
            if (o.blocked != null || net.road.limits == null || o.rough == null) return o.blocked;
            GameRules.Broken b = Broken(net, o); if (b == null) return null;
            bool sound; if (!net.sound.TryGetValue(o.design, out sound))
            {
                // A type that fails on flat land too has something that these rules do not know: the game decides about it.
                var flat = new Net { road = net.road, limits = net.limits, land = new Fit.Land { ground = _ => 0f, water = _ => null } }; string no;
                var f = Stand(flat, n, o.rough, 0f, new Option(), out no); net.sound[o.design] = sound = f != null && Broken(flat, f) == null;
            }
            if (!sound) return null;
            foreach (float raise in new[] { 3f, 6f, 9f })
            {
                string no; if (Stand(net, n, o.rough, raise, o, out no) == null) break;
                o.blocked = InTheWay(net, o); if (o.blocked != null) return o.blocked;
                b = Broken(net, o); if (b == null) return null;
            }
            return o.blocked = FormattableString.Invariant($"the land is too uneven for {o.design.name} at {b.at.x:0},{b.at.z:0}");
        }

        /// <summary>The first thing that the game would refuse about the roads of an interchange among each other and on the land.</summary>
        private static GameRules.Broken Broken(Net net, Option o)
        {
            var l = o.design.layout; var all = new List<GameRules.New>();
            for (int i = 0; i < l.pieces.Count; i++) { var p = l.pieces[i]; all.Add(new GameRules.New { curve = o.roads[i].curve, a = l.NodeOf(p, o.pose, true), b = l.NodeOf(p, o.pose, false), limits = net.limits != null ? net.limits(o.design, i) : net.road.limits }); }
            return GameRules.All(all, new Fit.Land { ground = net.land.ground, water = net.land.water }, null, 1).FirstOrDefault();
        }

        private static string InTheWay(Net net, Option o)
        {
            float2 lo = o.at, hi = o.at; foreach (var r in o.roads) { var b = MathUtils.Bounds(r.curve.xz); lo = math.min(lo, b.min); hi = math.max(hi, b.max); }
            var near = net.land.roads.Where(r => { var b = MathUtils.Bounds(r.curve.xz); return math.all(b.max >= lo - 20f) && math.all(b.min <= hi + 20f); }).ToList();
            // The buildings by cell (Fit.HouseCells): the same ones in the same order as a look at every building of the city.
            var cells = net.land.houses.Count > 0 ? Fit.HouseCells.Of(net.land.houses) : null; var close = new List<int>();
            if (near.Count == 0 && cells == null) return null;
            foreach (var r in o.roads)
            {
                int k = math.max(2, (int)math.ceil(MathUtils.Length(r.curve.xz) / 8f));
                for (int i = 0; i <= k; i++)
                {
                    var p = MathUtils.Position(r.curve, i / (float)k);
                    foreach (var x in near) { float t; if (MathUtils.Distance(x.curve.xz, p.xz, out t) < (r.width + x.width) / 2f && math.abs(MathUtils.Position(x.curve, t).y - p.y) < 7f) return $"{x.name} {x.id} at {p.x:0},{p.z:0} is in the way"; }
                    if (cells != null) cells.Near(p.xz, r.width / 2f + 1f, close);
                    foreach (int index in close)
                    {
                        var h = net.land.houses[index]; if (!(math.all(h.at >= lo - 60f) && math.all(h.at <= hi + 60f))) continue;
                        var v = p.xz - h.at; var local = math.abs(new float2(math.dot(v, Layout.Right(h.front)), math.dot(v, h.front)));
                        if (math.length(math.max(0f, local - h.half)) > r.width / 2f + 1f || p.y + r.body.min > h.top + 1f) continue;
                        if (h.placed) return $"{h.name} {h.id} at {h.at.x:0},{h.at.y:0} is in the way";
                        if (!o.gone.Contains(h)) { o.gone.Add(h); o.score += 2f; }
                    }
                }
            }
            return null;
        }

        // ---- choosing them together ----

        private struct Tip { public float2 at; public float2? dir; public float? y, grade; public Mouth mouth; }

        private static Tip End(Stretch s, bool start, Option o)
        {
            var n = start ? s.a : s.b;
            if (n.given != null) return new Tip { at = n.given.At, dir = n.given.dir, y = n.given.Y, grade = n.grade, mouth = n.given };
            if (o == null) return new Tip { at = n.at };
            int i = n.legs.FindIndex(l => l.stretch == s && l.start == start); var m = o.mouths[i];
            return new Tip { at = m.At, dir = m.dir, y = m.Y, grade = o.grades[i], mouth = m };
        }

        /// <summary>The least length of a stretch to an open end that stands free.</summary>
        private const float kStub = 100f;

        /// <summary>Both ends of a stretch. An open end that the interchange before it reaches or passes lies a little further out.</summary>
        private static void Ends(Stretch s, Option oa, Option ob, out Tip a, out Tip b)
        {
            a = End(s, true, oa); b = End(s, false, ob);
            if (a.mouth == null && b.mouth != null && s.via.Count == 0) a.at = Out(a.at, b); else if (b.mouth == null && a.mouth != null && s.via.Count == 0) b.at = Out(b.at, a);
        }
        private static float2 Out(float2 free, Tip t) => math.dot(free - t.at, t.dir.Value) < kStub && math.distance(free, t.at) < 1200f ? t.at + t.dir.Value * kStub : free;

        /// <summary>A pair of ends that was tried. What stands nearly the same fails in the same way.</summary>
        private static string Key(Stretch s, Option oa, Option ob)
        {
            Tip a = End(s, true, oa), b = End(s, false, ob);
            Func<Tip, string> at = t => t.mouth == null ? "" : FormattableString.Invariant($"{math.round(t.at.x / 60f)},{math.round(t.at.y / 60f)},{math.round(t.y.Value / 2f)},{math.round(math.atan2(t.dir.Value.x, t.dir.Value.y) * 10f)}");
            return s.Name + "|" + at(a) + "|" + at(b);
        }

        /// <summary>What a stretch would cost between two ways to stand: from its length and bends only, so that thousands can be compared.</summary>
        private static float Quick(Net net, Stretch s, Option oa, Option ob)
        {
            Tip a, b; Ends(s, oa, ob, out a, out b); var via = Via(s, a, b);
            float cost = net.bad.Contains(Key(s, oa, ob)) ? 4000f : 0f, straight = 0f; var last = a.at; foreach (var q in via) { straight += math.distance(last, q); last = q; } straight += math.distance(last, b.at);
            float length = straight, bend = 0f; cost += 0.3f * ((a.mouth == null ? math.distance(a.at, s.a.at) : 0f) + (b.mouth == null ? math.distance(b.at, s.b.at) : 0f));
            Func<float2, float2?, float2, float2?, float> way = (p, dp, q, dq) =>
            {
                float d = math.distance(p, q);
                if (dp == null && dq == null) return d;
                foreach (float r in new[] { 600f, kFloor, kCompact })
                {
                    if (dp != null && dq != null)
                    {
                        float best = float.MaxValue; foreach (var w in Dubins.Words(p, dp.Value, q, dq.Value, r, r)) if (w.Length < best && Dubins.Sane(w, p, dp.Value, q, dq.Value)) best = (float)w.Length;
                        if (best < float.MaxValue) { bend += r == 600f ? 0f : r == kFloor ? 20f : 90f; return best; }
                    }
                    else
                    {
                        var l = dp != null ? Dubins.To(p, dp.Value, q, r) : Dubins.To(q, -dq.Value, p, r);
                        if (l != null && l.Count > 0) { float sum = l.Sum(g => g.length); if (sum < d * 1.5f + 200f) { bend += r == 600f ? 0f : r == kFloor ? 20f : 90f; return sum; } }
                    }
                }
                bend += 3000f; return d;
            };
            float2? into = b.dir == null ? (float2?)null : -b.dir.Value;
            if (via.Count == 0) length = way(a.at, a.dir, b.at, into);
            else { length += way(a.at, a.dir, via[0], null) - math.distance(a.at, via[0]); length += way(via[via.Count - 1], null, b.at, into) - math.distance(via[via.Count - 1], b.at); }
            cost += bend + 0.1f * length;
            if (a.y != null && b.y != null) cost += math.max(0f, math.abs(a.y.Value - b.y.Value) - net.road.slope * 0.8f * length) * 40f;
            if (length < 120f) cost += 300f;
            return cost;
        }

        /// <summary>The places to pass, without those that lie inside or behind the interchange at an end.</summary>
        private static List<float2> Via(Stretch s, Tip a, Tip b) => s.via.Where(q => Ahead(q, a) && Ahead(q, b)).ToList();
        private static bool Ahead(float2 q, Tip t) => t.dir == null || math.distance(q, t.at) > 600f || math.distance(q, t.at) > 80f && math.dot(math.normalizesafe(q - t.at), t.dir.Value) > 0.5f;

        private static float Together(Option a, Option b)
        {
            if (a.replaces.Count > 0 && b.replaces.Count > 0 && a.replaces.Any(b.replaces.Contains)) return 100000f; // both on the same segments of a highway
            float d = math.distance(a.at, b.at), need = (a.design.size + b.design.size) / 2f;
            return d >= need ? 0f : (1f - d / need) * 3000f;
        }

        /// <summary>One interchange after the other takes the way to stand that suits its neighbours best, until nothing changes.</summary>
        private static void Choose(Net net)
        {
            var all = net.nodes.Where(n => n.options != null && n.options.Count > 0 && (n.legs.Count > 0 || n.existing)).ToList();
            foreach (var n in all) if (n.chosen == null || !n.options.Contains(n.chosen)) n.chosen = n.options.FirstOrDefault(o => Blocked(net, n, o) == null);
            for (int pass = 0; pass < 6; pass++)
            {
                bool moved = false;
                foreach (var n in all)
                {
                    // The check of all its roads takes longest, so it comes last and only for the one that would be taken.
                    var cost = new List<KeyValuePair<float, Option>>(); float sure = float.MaxValue;
                    foreach (var o in n.options)
                    {
                        if (o.looked && o.blocked != null || o.score >= sure) continue;
                        float c = o.score;
                        foreach (var m in all) if (m != n && m.chosen != null) c += Together(o, m.chosen);
                        for (int i = 0; i < n.legs.Count && c < sure; i++) { var l = n.legs[i]; var s = l.stretch; if (s.a == s.b) continue; c += Quick(net, s, l.start ? o : s.a.chosen, l.start ? s.b.chosen : o); }
                        cost.Add(new KeyValuePair<float, Option>(c, o)); if (o.looked && c < sure) sure = c;
                    }
                    var best = cost.OrderBy(x => x.Key).Select(x => x.Value).FirstOrDefault(o => Blocked(net, n, o) == null);
                    if (best != n.chosen) { n.chosen = best; moved = true; }
                }
                if (!moved) break;
            }
        }

        // ---- the stretches ----

        private static Fit.Ask Ask(Net net, Stretch s, Tip a, Tip b)
        {
            var q = new Fit.Ask { points = new List<float2> { a.at }, first = a.dir, last = b.dir == null ? (float2?)null : -b.dir.Value, ya = a.y, yb = b.y, gradeA = a.grade, gradeB = -b.grade, floor = s.accepted ? kCompact : kFloor, slope = net.road.slope, reach = net.road.Reach, above = net.road.above, below = net.road.below, tall = net.road.tall, deep = net.road.deep, owner = s, compact = new List<Near>(),
                pillar = net.road.limits?.pillar ?? 0f, side = net.road.gap / 2f, span = net.road.limits?.bridge ?? 0f, shortest = net.road.limits?.length.min ?? 0f, middle = net.road.limits?.middle ?? false, goalSlope = net.road.steepest, lastSlope = net.road.lastSlope, lastFloor = net.road.lastFloor };
            q.goalFloor = q.floor;
            q.points.AddRange(Via(s, a, b)); q.points.Add(b.at);
            foreach (var t in new[] { a, b }) if (t.mouth != null && !(t.mouth == s.a.given && s.a.open) && !(t.mouth == s.b.given && s.b.open)) q.compact.Add(new Near { at = t.at, reach = kNear + 100f, floor = kCompact });
            return q;
        }

        /// <summary>What a finished road is worth: length, bridges, houses and steepness, in metres of road.</summary>
        private static float Cost(Fit.Plan p)
        {
            float c = p.route.Length + 200f * p.gone.Count + math.max(0f, p.steepest - 0.03f) * 6000f + (p.sharp ? 200f : 0f) + p.route.off * 2f + math.max(0f, 600f - p.route.radius) * 0.4f;
            for (int i = 0; i + 1 < p.along.Length; i++) { float h = (p.y[i] - p.land[i] + p.y[i + 1] - p.land[i + 1]) / 2f; if (h > Fit.kBridge) c += (p.along[i + 1] - p.along[i]) * (1f + h / 20f); }
            // A tunnel costs too, more the deeper it runs, and more than a bridge of the same size: otherwise a straight tunnel through a
            // mountain looks as good as the way round it (R's test on 2026-12-24).
            for (int i = 0; i + 1 < p.along.Length; i++) { float d = (p.land[i] - p.y[i] + p.land[i + 1] - p.y[i + 1]) / 2f; if (d > Fit.kDeep) c += (p.along[i + 1] - p.along[i]) * (1.5f + d / 15f); }
            return c;
        }

        private static bool Fine(Net net, Stretch s, Fit.Plan p, Fit.Land real, Tip a, Tip b, ref string why)
        {
            for (int i = 0; i < s.refused.Count; i++) if (Fit.Same(s.refused[i], p, s.refusedAt[i])) { why = "the game refused a road there"; return false; }
            List<Bezier4x3> one, back; Curves(net, p, a, b, out one, out back);
            // A carriageway that has to come over to its end can bend more than the middle line.
            foreach (var c in one.Concat(back)) if (Layout.Radius(c) < kCompact * 0.8f) { why = FormattableString.Invariant($"a carriageway bends at {Layout.Radius(c):0} m near {c.a.x:0},{c.a.z:0}"); return false; }
            if (net.road.limits == null) return true;
            var all = new List<GameRules.New>();
            for (int i = 0; i < one.Count; i++) all.Add(new GameRules.New { curve = one[i], a = one[i].a, b = one[i].d, fixedA = i == 0 && a.mouth?.keyLeave != null, fixedB = i == one.Count - 1 && b.mouth?.keyEnter != null, limits = net.road.limits });
            for (int i = 0; i < back.Count; i++) all.Add(new GameRules.New { curve = back[i], a = back[i].a, b = back[i].d, fixedA = i == 0 && b.mouth?.keyLeave != null, fixedB = i == back.Count - 1 && a.mouth?.keyEnter != null, limits = net.road.limits });
            var broken = GameRules.All(all, real, null, 1); if (broken.Count == 0) return true;
            why = FormattableString.Invariant($"the game would refuse it: {broken[0].rule} at {broken[0].at.x:0},{broken[0].at.z:0}"); return false;
        }

        /// <summary>The two carriageways: from a to b, and from b to a, both in the direction of travel.</summary>
        private static void Curves(Net net, Fit.Plan p, Tip a, Tip b, out List<Bezier4x3> one, out List<Bezier4x3> back)
        {
            float off = net.road.hand * net.road.gap / 2f;
            one = Fit.Carriageway(p, off, a.mouth == null ? (Fit.Tip?)null : new Fit.Tip { at = a.mouth.leave, dir = a.dir.Value }, b.mouth == null ? (Fit.Tip?)null : new Fit.Tip { at = b.mouth.enter, dir = -b.dir.Value });
            back = Fit.Carriageway(p, -off, a.mouth == null ? (Fit.Tip?)null : new Fit.Tip { at = a.mouth.enter, dir = a.dir.Value }, b.mouth == null ? (Fit.Tip?)null : new Fit.Tip { at = b.mouth.leave, dir = -b.dir.Value });
            back = back.Select(Fit.Back).Reverse().ToList();
        }

        /// <summary>The best road for a stretch, or null and why not. Direct, a way found over the land, and then those that differ from the direct one.</summary>
        private static Fit.Plan Solve(Net net, Stretch s, Fit.Land land, Fit.Land real, double most, out string why)
        {
            why = null; var clock = System.Diagnostics.Stopwatch.StartNew();
            Tip a, b; Ends(s, s.a.chosen, s.b.chosen, out a, out b);
            if (math.distance(a.at, b.at) < 25f) { why = $"there are only {math.distance(a.at, b.at):0} m between its ends"; return null; }
            var ask = Ask(net, s, a, b); Fit.Miss miss; Fit.Plan best = null; float least = float.MaxValue; string wrong = null;
            Action<Fit.Ask> look = x => { Fit.Miss m; var p = Fit.Try(land, x, out m); if (p == null) return; float c = Cost(p) + x.cost; if (c < least && Fine(net, s, p, real, a, b, ref wrong)) { best = p; least = c; } };
            var direct = Fit.Try(land, ask, out miss);
            if (direct != null) { if (Fine(net, s, direct, real, a, b, ref wrong)) { best = direct; least = Cost(direct); } else why = wrong; } else why = miss.text;
            // The direct way is good enough when it is short, or when there is nothing to go round.
            bool plain = best != null && (best.route.Length < 600f || best.highest < Fit.kBridge && best.deepest < Fit.kDeep && best.gone.Count == 0 && best.steepest < 0.035f);
            if (!plain && net.map != null && math.distance(a.at, b.at) > 400f)
            {
                var q = new RouteSearch.Ask { from = a.at, to = b.at, dirFrom = a.dir, dirTo = b.dir == null ? (float2?)null : -b.dir.Value, radius = ask.floor, slope = ask.slope, compact = ask.compact };
                var points = Via(s, a, b); if (points.Count > 0) q.via = points.Select(v => new RouteSearch.Area { at = v, reach = 120f }).ToList();
                q.avoid = net.nodes.Where(n => n.chosen != null && n != s.a && n != s.b).Select(n => new RouteSearch.Area { at = n.chosen.at, reach = n.chosen.design.size * 0.55f }).Where(v => math.distance(v.at, a.at) > v.reach + 60f && math.distance(v.at, b.at) > v.reach + 60f).ToList();
                // The search is the slowest step, and from one try to the next most stretches ask it the same question again.
                string asked = FormattableString.Invariant($"{q.from}|{q.to}|{q.dirFrom}|{q.dirTo}|{q.radius:R}|{q.slope:R}|") + string.Join(";", q.compact.Select(v => FormattableString.Invariant($"{v.at}{v.reach:R}{v.floor:R}"))) + "|" + (q.via == null ? "" : string.Join(";", q.via.Select(v => FormattableString.Invariant($"{v.at}{v.reach:R}")))) + "|" + string.Join(";", q.avoid.Select(v => FormattableString.Invariant($"{v.at}{v.reach:R}")));
                List<Layout.Route> found; if (!net.found.TryGetValue(asked, out found)) { string no; net.found[asked] = found = RouteSearch.Several(net.map, q, 2, out no); }
                foreach (var r in found) { var x = ask.Copy(); x.given = r; look(x); }
            }
            if (best != null) return best;
            foreach (var x in Fit.Others(land, ask, net.road.steepest, false, false))
            {
                if (clock.Elapsed.TotalSeconds > most || net.stop()) break;
                look(x); if (best != null) return best;
            }
            return null;
        }

        // ---- all of it ----

        /// <summary>Works out the whole network. What cannot be built has a problem, and an offer where there is one.</summary>
        public static void Run(Net net)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int guard = 0; guard < 20; guard++)
            {
                Make(net);
                Node none = null;
                foreach (var n in net.nodes)
                {
                    if (!n.Junction && !n.existing || n.failed || n.given != null) continue;
                    if (n.existing && n.legs.Count == 0 && net.links.Any(l => l.Contains(n))) { n.options = new List<Option>(); n.chosen = null; n.offer = null; n.problem = "nothing is left to join there"; continue; }
                    net.say("Choosing an interchange for " + n.name);
                    string why = n.problem;
                    if (n.options == null)
                    {
                        n.options = Settle(net, n, out why);
                        if (!n.existing) { string no; n.options.AddRange(Lay(net, n, n.accepted ? s_Along.Concat(s_Far).ToArray() : s_Along, out no)); if (why == null) why = no; }
                        n.options.RemoveAll(o => n.banned.Any(b => b.Key == o.design && math.distance(b.Value, o.at) < 100f)); if (why == null) why = n.problem;
                    }
                    int free = 0; string first = null;
                    foreach (var o in n.options) { string no = Blocked(net, n, o); if (no == null) { free++; break; } else if (first == null) first = no; }
                    if (free > 0) continue;
                    if (n.options.Count == 0 && n.banned.Count > 0) n.problem = "the game refuses every interchange tried there"; else n.problem = $"no interchange fits within {(n.accepted ? 1500 : 600)} m: {first ?? why ?? "nothing there is free"}"; none = n; break;
                }
                if (none == null) break;
                if (!none.existing && !none.accepted) { string _; var far = Lay(net, none, s_Far, out _).FirstOrDefault(o => Blocked(net, none, o) == null); if (far != null) none.offer = FormattableString.Invariant($"{far.design.name} {far.moved:0} m from there, at {far.at.x:0},{far.at.y:0}"); }
                if (none.existing && !none.accepted && none.further.Count > 0) { var far = none.further.OrderBy(x => x.score + x.moved * 0.12f).First(); none.offer = FormattableString.Invariant($"{far.design.name} {far.moved:0} m from there, at {far.at.x:0},{far.at.y:0}"); }
                none.failed = true; none.chosen = null;
                // The others see a different network now: what leaves them may have changed.
                foreach (var n in net.nodes) n.options = null;
            }

            float bestCost = float.MaxValue; List<Option> bestOptions = null; Dictionary<Stretch, Fit.Plan> bestPlans = null;
            for (int round = 0; round < kRounds; round++)
            {
                Choose(net); net.say(round == 0 ? "Laying the highways" : $"Laying the highways, try {round + 1}");
                var gone = new HashSet<string>(net.nodes.Where(n => n.chosen != null).SelectMany(n => n.chosen.replaces));
                var real = new Fit.Land { ground = net.land.ground, water = net.land.water, houses = net.land.houses, roads = net.land.roads.Where(r => r.id == null || !gone.Contains(r.id)).ToList() };
                var land = new Fit.Land { ground = net.land.ground, water = net.land.water, houses = net.land.houses, roads = real.roads.Concat(net.nodes.Where(n => n.chosen != null).SelectMany(n => n.chosen.roads)).ToList() };
                string world = string.Join(",", net.nodes.Where(n => n.chosen != null).Select(n => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(n.chosen)));
                int failed = 0; float cost = net.nodes.Where(n => n.chosen != null).Sum(n => n.chosen.score);
                bool last = round == kRounds - 1 || clock.Elapsed.TotalSeconds > net.seconds * 0.7;
                foreach (var s in net.stretches)
                {
                    bool same = s.plan != null && s.worlds == world && !Refused(s);
                    if (!same) { string why; s.plan = Solve(net, s, land, real, last ? 2.5 : 0.6, out why); s.worlds = world; s.problem = s.plan == null ? why : null; }
                    if (s.plan == null) { failed++; net.bad.Add(Key(s, s.a.chosen, s.b.chosen)); continue; }
                    cost += 0.1f * Cost(s.plan);
                    s.roads = Fit.Curves(s.plan).Select(c => new Fit.Road { curve = c, width = 2f * net.road.Reach, body = new Bounds1(net.road.below, net.road.above), name = "highway " + s.Name, planned = true, owner = s }).ToList();
                    land.roads.AddRange(s.roads);
                }
                cost += failed * 5000f; net.log += FormattableString.Invariant($"round {round}: {failed} failed, cost {cost:0}, {clock.Elapsed.TotalSeconds:0.0} s; ");
                if (cost < bestCost) { bestCost = cost; bestOptions = net.nodes.Select(n => n.chosen).ToList(); bestPlans = net.stretches.ToDictionary(s => s, s => s.plan); }
                if (failed == 0 || last || Hopeless(net) || net.stop() || !net.nodes.Any(n => n.options != null && n.options.Count > 1)) break;
            }
            for (int i = 0; i < net.nodes.Count; i++) net.nodes[i].chosen = bestOptions[i];
            foreach (var s in net.stretches)
            {
                s.plan = bestPlans[s]; Tip a, b; Ends(s, s.a.chosen, s.b.chosen, out a, out b);
                if (s.plan != null) { s.problem = null; Curves(net, s.plan, a, b, out s.out1, out s.back); continue; }
                s.out1 = s.back = null; if (s.problem == null) s.problem = "no road fits";
                if (Climb(net, s) is string climb) { s.problem = climb; continue; } // no bend helps there
                if (s.accepted) continue;
                // The same with tighter bends all along: that is for the player to accept.
                s.accepted = true; string _;
                var gone = new HashSet<string>(net.nodes.Where(n => n.chosen != null).SelectMany(n => n.chosen.replaces));
                var real = new Fit.Land { ground = net.land.ground, water = net.land.water, houses = net.land.houses, roads = net.land.roads.Where(r => r.id == null || !gone.Contains(r.id)).ToList() };
                var land = new Fit.Land { ground = real.ground, water = real.water, houses = real.houses, roads = real.roads.Concat(net.nodes.Where(n => n.chosen != null).SelectMany(n => n.chosen.roads)).Concat(net.stretches.Where(o => o != s && o.plan != null).SelectMany(o => o.roads)).ToList() };
                var p = Solve(net, s, land, real, 1.5, out _); s.accepted = false;
                if (p != null) s.offer = FormattableString.Invariant($"a road with bends of {p.route.radius:0} m, tighter than the usual {kFloor:0}");
            }
            foreach (var s in net.stretches) if (s.plan != null) net.why.Remove(s.Name); else net.why[s.Name] = s.problem;
        }

        /// <summary>How far round a highway goes at most to win length (Fit.Others), and how far a junction moves (s_Along).</summary>
        private const float kRound = 600f;

        /// <summary>
        /// The land between two places rises more than any way that is tried here can climb, wherever their interchanges stand: why, or null.
        /// It says so only when it is sure: the longest way round, the highest bridge at the low end and the deepest cutting at the high one count.
        /// </summary>
        public static string Climb(Net net, Stretch s)
        {
            float slope = math.max(net.road.slope, math.max(net.road.steepest, net.road.lastSlope)), length = 0f; var at = s.a.at;
            foreach (var p in s.via.Concat(new[] { s.b.at })) { length += math.distance(at, p); at = p; }
            if (length < 1f || slope <= 0f) return null;
            Func<Node, float2> heights = n =>
            {
                if (n.given != null) { float y = (n.given.leave.y + n.given.enter.y) / 2f; return new float2(y, y); }
                float2 r = net.land.ground(n.at);
                if (n.Junction) for (int i = 0; i < 24; i++) { float turn = i * math.PI / 6f; float g = net.land.ground(n.at + new float2(math.cos(turn), math.sin(turn)) * (i < 12 ? kRound / 2f : kRound)); r = new float2(math.min(r.x, g), math.max(r.y, g)); }
                return r + new float2(-Fit.kDeep, net.road.tall);
            };
            float2 a = heights(s.a), b = heights(s.b); float least = math.max(a.x - b.y, b.x - a.y);
            if (least <= 2f * math.length(new float2(length / 2f, kRound)) * slope) return null;
            float ga = net.land.ground(s.a.at), gb = net.land.ground(s.b.at), rise = math.abs(gb - ga);
            return FormattableString.Invariant($"{(gb > ga ? s.b : s.a).name} lies {rise:0} m higher than {(gb > ga ? s.a : s.b).name}: that is {rise / length * 100f:0} % on this way of {length / 1000f:0.0} km, and at {slope * 100f:0.#} % the road takes at least {rise / slope / 1000f:0.0} km. Give places to pass on a longer way that winds up the slope, or other places");
        }

        /// <summary>No highway of the network fits, and at least one never can, for its climb: other interchanges do not help.</summary>
        public static bool Hopeless(Net net) => net.stretches.Count > 0 && net.stretches.All(s => s.plan == null) && net.stretches.Any(s => Climb(net, s) != null);

        /// <summary>
        /// Why nothing fits, the highways first. A junction that is left out takes its highways along, so what was wrong with them is kept in
        /// Net.why: otherwise only the junctions would be named.
        /// </summary>
        public static string Problems(Net net) => string.Join("; ", net.why.Select(w => w.Key + ": " + w.Value)
            .Concat(net.stretches.Where(s => s.plan == null && s.problem != null && !net.why.ContainsKey(s.Name)).Select(s => s.Name + ": " + s.problem))
            .Concat(net.nodes.Where(n => n.problem != null && n.chosen == null).Select(n => n.name + ": " + n.problem)).Take(8));

        private static bool Refused(Stretch s) { for (int i = 0; i < s.refused.Count; i++) if (Fit.Same(s.refused[i], s.plan, s.refusedAt[i])) return true; return false; }

        /// <summary>The piece of the plan nearest to a place, a Node or a Stretch, or null when nothing of the plan is within 60 m.</summary>
        public static object Piece(Net net, float2 at)
        {
            Stretch s = null; Node n = null; float near = 60f;
            foreach (var x in net.stretches.Where(x => x.plan != null && x.out1 != null)) foreach (var c in x.out1.Concat(x.back)) { float t, d = MathUtils.Distance(c.xz, at, out t); if (d < near) { near = d; s = x; } }
            foreach (var x in net.nodes.Where(x => x.chosen != null)) foreach (var r in x.chosen.roads) { float t, d = MathUtils.Distance(r.curve.xz, at, out t); if (d < near - 1f) { near = d; n = x; } }
            return n ?? (object)s;
        }

        /// <summary>
        /// The pieces that the game's answers are about, each once with all its places, interchanges first. The game may put several icons on one
        /// fault: they are matched while the plan is still whole, so that the second icon does not find a good neighbour of a piece that is gone.
        /// </summary>
        public static List<KeyValuePair<object, List<float2>>> Pieces(Net net, IEnumerable<float2> places)
        {
            var r = new List<KeyValuePair<object, List<float2>>>();
            foreach (var at in places)
            {
                var piece = Piece(net, at); if (piece == null) continue;
                int i = r.FindIndex(x => x.Key == piece); if (i < 0) { r.Add(new KeyValuePair<object, List<float2>>(piece, new List<float2>())); i = r.Count - 1; }
                r[i].Value.Add(at);
            }
            return r.OrderBy(x => x.Key is Node ? 0 : 1).ToList();
        }

        public static string Name(object piece) => piece is Node ? ((Node)piece).name : ((Stretch)piece).Name;

        /// <summary>The game refused something at a place: the piece nearest to it gets another way the next time. Returns its name, or null when nothing of the plan is near.</summary>
        public static string Refuse(Net net, float2 at) { var piece = Piece(net, at); if (piece == null) return null; Refuse(net, piece, new[] { at }); return Name(piece); }

        /// <summary>The same for a piece from Pieces, with every place where the game refused it.</summary>
        public static void Refuse(Net net, object piece, IEnumerable<float2> places)
        {
            var n = piece as Node; var s = piece as Stretch;
            if (n != null)
            {
                var o = n.chosen; if (o == null) return;
                n.refusals++; n.banned.Add(new KeyValuePair<Design, float2>(o.design, o.at)); if (n.options != null) n.options.RemoveAll(x => x == o || x.design == o.design && math.distance(x.at, o.at) < 100f); n.chosen = null;
                if (n.options != null && n.options.Count == 0) n.problem = "the game refuses every interchange tried there";
            }
            else if (s != null && s.plan != null) foreach (var at in places) { s.refused.Add(s.plan); s.refusedAt.Add(at); }
        }

        /// <summary>So many refused interchanges at one junction before it is left out.</summary>
        private const int kRefusals = 3;

        /// <summary>The game refused what a piece has now: is there still another interchange to try before it is left out?</summary>
        public static bool More(object piece) => piece is Node n && n.refusals < kRefusals && n.options != null && n.options.Count > 1;

        /// <summary>Leaves out the piece nearest to a place, and what hangs on it. Returns its name, or null.</summary>
        public static string Drop(Net net, float2 at, string why) { var piece = Piece(net, at); if (piece == null) return null; Drop(net, piece, new[] { at }, why); return Name(piece); }

        /// <summary>The same for a piece from Pieces.</summary>
        public static void Drop(Net net, object piece, IEnumerable<float2> places, string why)
        {
            var n = piece as Node; var s = piece as Stretch;
            if (n != null)
            {
                n.problem = why; n.chosen = null; n.failed = true;
                foreach (var l in n.legs) if (l.stretch.plan != null) { l.stretch.plan = null; l.stretch.out1 = l.stretch.back = null; l.stretch.problem = $"it ends at the interchange {n.name}, which is left out"; }
                // The others see a different network now: the order of what leaves them may have changed, and their ways to stand go by that order.
                foreach (var m in net.nodes) m.options = null;
            }
            else if (s != null)
            {
                if (s.plan == null) return; // gone already, with its interchange
                foreach (var at in places) { s.refused.Add(s.plan); s.refusedAt.Add(at); }
                s.plan = null; s.out1 = s.back = null; s.problem = why;
            }
        }

        // ---- what to tell ----

        /// <summary>Every open end and whether traffic gets from each to each other, by the direction of the roads.</summary>
        public static List<string> Missing(Net net, out int ends)
        {
            var links = new List<Ways.Link<string>>(); var all = new List<Ways.End<string>>();
            foreach (var n in net.nodes)
            {
                if (n.given != null) all.Add(new Ways.End<string> { name = n.name, enters = n.given.keyEnter == null || n.given.pair || n.given.keyLeave != null, leaves = true, enter = n.name + "#leave", leave = n.name + "#enter", at = n.at });
                else if (n.chosen != null)
                {
                    var o = n.chosen; string id = n.name + "#";
                    foreach (var p in o.design.layout.pieces) { links.Add(new Ways.Link<string>(id + p.nodes.x, id + p.nodes.y, p.Length)); if (!p.oneway) links.Add(new Ways.Link<string>(id + p.nodes.y, id + p.nodes.x, p.Length)); }
                    for (int i = 0; i < o.restArms.Count; i++) all.Add(new Ways.End<string> { name = n.name + " " + Heading(o.rest[i].dir), enters = true, leaves = true, enter = id + o.restArms[i].enter.node, leave = id + o.restArms[i].leave.node, at = o.rest[i].At });
                }
                else if (n.legs.Count == 1 && n.legs[0].stretch.plan != null) all.Add(new Ways.End<string> { name = n.name, enters = true, leaves = true, enter = n.name + "#leave", leave = n.name + "#enter", at = n.at });
            }
            foreach (var s in net.stretches)
            {
                string la, ea, lb, eb; Ids(s, true, out la, out ea); Ids(s, false, out lb, out eb);
                if (s.plan != null) { links.Add(new Ways.Link<string>(la, eb, s.plan.route.Length)); links.Add(new Ways.Link<string>(lb, ea, s.plan.route.Length)); continue; }
                // What was to be joined and is not: its ends count, so that the answer says what is cut off.
                foreach (bool start in new[] { true, false }) { var n = start ? s.a : s.b; if (n.chosen != null) all.Add(new Ways.End<string> { name = n.name + " towards " + (start ? s.b : s.a).name, enters = true, leaves = true, enter = start ? ea : eb, leave = start ? la : lb, at = n.at }); }
            }
            ends = all.Count;
            return Ways.Told(Ways.Missing(links, all), all);
        }

        private static void Ids(Stretch s, bool start, out string leave, out string enter)
        {
            var n = start ? s.a : s.b; string id = n.name + "#";
            if (n.given != null || n.chosen == null) { leave = id + "leave"; enter = id + "enter"; return; }
            var arm = n.chosen.arms[n.legs.FindIndex(l => l.stretch == s && l.start == start)];
            leave = id + arm.leave.node; enter = id + arm.enter.node;
        }

        private static string Heading(float2 d) => new[] { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" }[((int)math.round(math.degrees(math.atan2(d.x, d.y)) / 45f) + 8) % 8];

        public sealed class Run1 { public float from, to, high; public string over; }

        /// <summary>The bridges of a stretch: from where to where, how high, and what is below.</summary>
        public static List<Run1> Bridges(Net net, Stretch s)
        {
            var r = new List<Run1>(); Run1 now = null; var p = s.plan;
            for (float x = 0f; x <= p.route.Length; x += 10f)
            {
                float2 _; var q = p.route.At(x, out _); var wet = net.land.water(q); float up = p.At(x) - (wet ?? net.land.ground(q));
                if (up < Fit.kBridge && wet == null) { now = null; continue; }
                if (now == null) r.Add(now = new Run1 { from = x, over = "land" });
                now.to = x; now.high = math.max(now.high, up); if (wet != null) now.over = "water"; else if (now.over == "land" && p.crossings.Any(c => c.over && math.distance(c.at, q) < 60f)) now.over = "a road";
            }
            return r.Where(x => x.to - x.from >= 20f).ToList();
        }

        /// <summary>What an interchange type costs a choice beyond what is its own: see Interchange.Rank for the order.</summary>
        public static float Rank(int rank) => new[] { 0f, 15f, 40f, 55f, 70f, 90f, 400f }[math.clamp(rank, 0, 6)];

        private static JArray P(float2 p) => new JArray(Math.Round(p.x), Math.Round(p.y));

        /// <summary>The plan in as few words as an agent needs to judge it.</summary>
        public static JObject Tell(Net net)
        {
            var o = new JObject(); float length = 0f; var junctions = new JArray(); var stretches = new JArray(); int houses = 0;
            foreach (var n in net.nodes)
            {
                if (n.joins == null && !n.existing) continue;
                var j = new JObject { ["node"] = n.name };
                if (n.chosen != null)
                {
                    var c = n.chosen; houses += c.gone.Count;
                    j[c.design.solved ? "made_to_measure" : "prefab"] = c.design.name; j["size_m"] = Math.Round(c.design.size); j["at"] = P(c.at); if (c.moved > 1f) j["moved_m"] = Math.Round(math.distance(c.at, n.at));
                    if (c.design.weave != null) j["weaves"] = true;
                    if (c.rest.Count > 0) j["open_ends"] = new JArray(c.rest.Select(m => P(m.At)));
                }
                if (n.problem != null && n.chosen == null) { j["problem"] = n.problem; if (n.offer != null) j["offer"] = n.offer; else j["left_out"] = true; }
                junctions.Add(j);
            }
            foreach (var s in net.stretches)
            {
                var j = new JObject { ["link"] = s.Name };
                if (s.plan == null) { j["problem"] = s.problem; if (s.offer != null) j["offer"] = s.offer; stretches.Add(j); continue; }
                var p = s.plan; length += p.route.Length; houses += p.gone.Count;
                var past = Fit.Past(p, "highway"); if (past != null) j["past_targets"] = new JArray(past);
                j["length_m"] = Math.Round(p.route.Length); j["steepest_percent"] = Math.Round(p.steepest * 100f, 1); j["tightest_m"] = Math.Round(math.min(p.route.radius, 9999f));
                if (p.tunnel > 0f) j["tunnel"] = new JObject { ["length_m"] = Math.Round(p.tunnel), ["deepest_m"] = Math.Round(p.deepest) };
                var b = Bridges(net, s); if (b.Count > 0) j["bridges"] = new JArray(b.OrderByDescending(x => x.to - x.from).Take(4).Select(x => new JObject { ["over"] = x.over, ["length_m"] = Math.Round(x.to - x.from), ["height_m"] = Math.Round(x.high) }));
                if (p.route.off > 100f) j["passes_your_points_within_m"] = Math.Round(p.route.off);
                stretches.Add(j);
            }
            foreach (string s in net.left) stretches.Add(new JObject { ["link"] = s, ["problem"] = "left out: it would end on a highway without an interchange" });
            int ends; var missing = Missing(net, out ends);
            o["length_m"] = Math.Round(length); o["junctions"] = junctions; o["stretches"] = stretches; if (houses > 0) o["zoned_buildings_demolished"] = houses;
            o["checks"] = new JObject { ["all_ends_reach_each_other"] = missing.Count == 0 && net.left.Count == 0 && net.stretches.All(s => s.plan != null), ["missing"] = new JArray(missing.Take(8)) };
            return o;
        }

        /// <summary>A direction as the player reads it: 0 is north, 90 east.</summary>
        internal static double Compass(float2 d) => (Math.Atan2(d.x, d.y) * 180 / Math.PI + 360) % 360;

        /// <summary>The names whose offers can be taken.</summary>
        public static List<string> Offers(Net net) => net.nodes.Where(n => n.chosen == null && n.offer != null).Select(n => n.name).Concat(net.stretches.Where(s => s.plan == null && s.offer != null).Select(s => s.Name)).ToList();

        /// <summary>Takes offers by name. When one of them is no offer, nothing changes and the names without one are returned.</summary>
        public static List<string> Accept(Net net, IEnumerable<string> names)
        {
            var all = Offers(net); var no = names.Where(x => !all.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
            if (no.Count > 0) return no;
            foreach (string x in names)
            {
                var n = net.nodes.FirstOrDefault(y => string.Equals(y.name, x, StringComparison.OrdinalIgnoreCase) && y.offer != null);
                var s = net.stretches.FirstOrDefault(y => string.Equals(y.Name, x, StringComparison.OrdinalIgnoreCase) && y.offer != null);
                if (n != null) { n.accepted = true; n.failed = false; n.problem = n.offer = null; foreach (var m in net.nodes) m.options = null; }
                else if (s != null) { s.accepted = true; s.offer = null; }
            }
            return no;
        }

        /// <summary>
        /// Remembers the plan as it stands. The action that it returns puts it back exactly so: for a preview that is planned again (offers taken)
        /// and then fails, so that its number still builds what was shown.
        /// </summary>
        public static Action Keep(Net net)
        {
            var nodes = net.nodes.ToList(); var stretches = net.stretches.ToList(); var known = net.known.ToList(); var left = net.left.ToList(); var bad = net.bad.ToList(); var chains = net.chains;
            var ns = nodes.Select(n => new { n, n.joins, n.failed, n.accepted, n.problem, n.offer, n.chosen, options = n.options?.ToList(), banned = n.banned.ToList(), legs = n.legs.ToList(), n.chain, n.along }).ToList();
            var ss = known.Select(x => x.Value).Concat(stretches).Distinct().Select(x => new { s = x, x.a, x.b, x.via, x.plan, x.problem, x.offer, x.accepted, refused = x.refused.ToList(), refusedAt = x.refusedAt.ToList(), x.out1, x.back, x.roads, x.worlds, x.name, dirA = x.armA.dir, dirB = x.armB.dir, sA = x.armA.stretch, sB = x.armB.stretch }).ToList();
            return () =>
            {
                net.nodes.Clear(); net.nodes.AddRange(nodes); net.stretches.Clear(); net.stretches.AddRange(stretches); net.chains = chains;
                net.known.Clear(); foreach (var x in known) net.known[x.Key] = x.Value;
                net.left.Clear(); net.left.AddRange(left); net.bad.Clear(); foreach (string x in bad) net.bad.Add(x);
                foreach (var x in ns)
                {
                    var n = x.n; n.joins = x.joins; n.failed = x.failed; n.accepted = x.accepted; n.problem = x.problem; n.offer = x.offer; n.chosen = x.chosen; n.options = x.options?.ToList();
                    n.banned.Clear(); n.banned.AddRange(x.banned); n.legs.Clear(); n.legs.AddRange(x.legs); n.chain = x.chain; n.along = x.along;
                }
                foreach (var x in ss)
                {
                    var s = x.s; s.a = x.a; s.b = x.b; s.via = x.via; s.plan = x.plan; s.problem = x.problem; s.offer = x.offer; s.accepted = x.accepted; s.out1 = x.out1; s.back = x.back; s.roads = x.roads; s.worlds = x.worlds; s.name = x.name;
                    s.refused.Clear(); s.refused.AddRange(x.refused); s.refusedAt.Clear(); s.refusedAt.AddRange(x.refusedAt);
                    s.armA.dir = x.dirA; s.armB.dir = x.dirB; s.armA.stretch = x.sA; s.armB.stretch = x.sB;
                }
            };
        }

        /// <summary>The plan as a picture's lines.</summary>
        public static Overlay Draw(Net net)
        {
            var v = new Overlay();
            foreach (var s in net.stretches)
            {
                if (s.plan == null) { v.lines.Add(new Overlay.Line { kind = "problem", width = 16f, points = new[] { End(s, true, s.a.chosen).at }.Concat(s.via).Concat(new[] { End(s, false, s.b.chosen).at }).ToArray() }); continue; }
                var p = s.plan; string kind = null; var pts = new List<float2>();
                for (float x = 0f; ; x += 20f)
                {
                    bool end = x >= p.route.Length; if (end) x = p.route.Length;
                    float2 _; var q = p.route.At(x, out _); float up = p.At(x) - net.land.ground(q);
                    string k = up > Fit.kBridge || net.land.water(q) != null ? "bridge" : up < -Fit.kDeep ? "tunnel" : "road";
                    pts.Add(q);
                    if (kind == null) kind = k;
                    if (k != kind || end) { v.lines.Add(new Overlay.Line { kind = kind, width = 2f * net.road.Reach, points = pts.ToArray() }); pts = new List<float2> { q }; kind = k; }
                    if (end) break;
                }
            }
            foreach (var n in net.nodes)
            {
                if (n.chosen != null) foreach (var r in n.chosen.roads) v.lines.Add(new Overlay.Line { kind = "road", width = r.width, points = Enumerable.Range(0, 5).Select(i => MathUtils.Position(r.curve, i / 4f).xz).ToArray() });
                v.marks.Add(new Overlay.Mark { at = n.chosen != null ? n.chosen.at : n.at, label = n.name, problem = n.problem != null && n.chosen == null });
            }
            return v;
        }
    }
}
