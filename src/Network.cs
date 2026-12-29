using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// build_network: a whole highway network from places and which joins which. This side reads the city, lets NetPlan work it out beside the game,
    /// asks the game about all of it in one preview, and builds it in one step, so that one undo takes it back.
    /// </summary>
    internal static class Network
    {
        private static EntityManager EM => City.EM;
        private const float kAround = 1000f, kMap = 7168f, kEnd = 150f, kHighway = 300f;
        /// <summary>How often the game is asked before what it refuses is left out, and how often after that.</summary>
        private const int kAsk = 4, kDrop = 3;
        private static readonly float[] s_Near = { 0f, 150f, -150f, 300f, -300f, 450f, -450f, 600f, -600f }, s_Far = { 800f, -800f, 1000f, -1000f, 1250f, -1250f, 1500f, -1500f };

        private sealed class Kept { public int n; public NetPlan.Net net; public RoadKind kind; public BuildResult said; public int asked; }
        private static readonly List<Kept> s_Kept = new List<Kept>();
        private static int s_Next;

        /// <summary>Another city: the old numbers are worth nothing there.</summary>
        public static void Forget() { lock (s_Kept) s_Kept.Clear(); }

        // ---- reading the question ----

        private static string Text(JObject o, string key) => Fmt.S(o, key);

        /// <summary>The sketch as places and links. Main thread.</summary>
        private static Kept Read(JObject a)
        {
            if (!(a["nodes"] is JObject nodes) || nodes.Count == 0) throw new ToolError("Give \"nodes\": places by name, such as {\"W\":{\"at\":\"Point A\",\"meets\":\"existing\"},\"X\":{\"at\":[120,380],\"junction\":\"highway_crosses\"}}.");
            if (!(a["links"] is JArray links) || links.Count == 0) throw new ToolError("Give \"links\": each highway as a list of node names from end to end, such as [[\"W\",\"X\",\"E\"]].");
            if (nodes.Count > 40 || links.Count > 30) throw new ToolError("At most 40 nodes and 30 links in one network.");
            var kind = RoadKind.Of(City.Find(Fmt.Req(a, "prefab"), "road").entity);
            if (!kind.highway || !kind.oneway) throw new ToolError($"\"{kind.name}\" is not a highway with separate carriageways. Give a one-way highway type, such as \"Highway Oneway - 2 lanes\": the mod builds both directions.");
            var net = new NetPlan.Net();
            var road = net.road;
            road.lanes = kind.lanes; road.width = kind.width; road.above = kind.above; road.below = kind.below; road.hand = City.Sys<CityConfigurationSystem>().leftHandTraffic ? -1f : 1f;
            road.slope = math.min(kind.slope, Fmt.In(a, "max_slope_percent", 1f, 15f, 4f) / 100f); road.steepest = math.max(road.slope, math.min(kind.slope, Fit.kSteep)); road.tall = Fmt.In(a, "max_height_m", 10f, 300f, Fit.kTall); road.deep = Fmt.In(a, "max_depth_m", 11f, 300f, Fit.kTunnelDeep);
            road.limits = GameLimits.Of(kind.entity);
            if (Fmt.S(a, "max_slope_percent") == null) road.lastSlope = math.min(kind.slope > 0f ? kind.slope : 1f, Highway.kLastSlope);
            road.lastFloor = Highway.kLastFloor;

            var by = new Dictionary<string, NetPlan.Node>(StringComparer.OrdinalIgnoreCase); var wish = new Dictionary<NetPlan.Node, JObject>(); var on = new List<(NetPlan.Node n, string a, string b, bool placed)>();
            Func<string, float2, NetPlan.Node> add = (name, at) => { var n = new NetPlan.Node { name = name, at = at }; net.nodes.Add(n); by[name] = n; return n; };
            foreach (var p in nodes.Properties())
            {
                var o = p.Value as JObject ?? new JObject { ["at"] = p.Value }; // a name with only its place
                foreach (var k in o.Properties()) if (Array.IndexOf(new[] { "at", "meets", "junction", "end", "on", "type", "prefab", "max_size", "toward", "crossing_road" }, k.Name) < 0) throw new ToolError($"Node {p.Name} has no \"{k.Name}\". It takes at, meets, junction, end, on, type, prefab, max_size, toward, crossing_road.");
                bool placed = o["at"] != null && o["at"].Type != JTokenType.Null; string junction = Text(o, "junction"), meets = Text(o, "meets");
                if (junction != null) Interchange.Kind(junction, out _, out _);
                if (meets != null && meets != "existing") throw new ToolError($"Node {p.Name}: \"meets\" can only be existing.");
                if (!placed && !(o["on"] is JArray) && Survey.MapPlace(p.Name) == null) throw new ToolError($"Node {p.Name} needs \"at\": [x,z] or a point's name.");
                var n = add(p.Name, placed ? Survey.Place(o["at"]) : Survey.MapPlace(p.Name) ?? default);
                n.joins = junction; n.existing = meets != null; if (o["toward"] is JToken to && to.Type != JTokenType.Null) n.toward = Survey.Place(to);
                n.named = Text(o, "type") != null || Text(o, "prefab") != null; wish[n] = o;
                if (o["on"] is JArray two) { if (two.Count != 2) throw new ToolError($"Node {p.Name}: \"on\" is the two nodes that it lies between."); if (junction == null) n.joins = "road_crosses"; on.Add((n, (string)two[0], (string)two[1], placed || Survey.MapPlace(p.Name) != null)); }
            }
            foreach (var l in links)
            {
                if (!(l is JArray list) || list.Count < 2) throw new ToolError("Each link is a list of two or more nodes, from end to end.");
                var chain = new List<object>();
                foreach (var x in list)
                {
                    if (x.Type == JTokenType.Array) { chain.Add(Fmt.Pos(x)); continue; }
                    string name = Json.Str(x) ?? throw new ToolError("A link holds names of nodes, and [x,z] for places to pass.");
                    if (!by.TryGetValue(name, out var n)) n = add(name, Survey.MapPlace(name) ?? throw new ToolError($"There is no node \"{Fmt.Cut(name, 40)}\". Nodes: {string.Join(", ", by.Keys)}."));
                    if (chain.Count == 0 || chain[chain.Count - 1] != (object)n) chain.Add(n);
                }
                if (chain.Count < 2) throw new ToolError("A link needs two different places.");
                net.links.Add(chain);
            }
            // Junctions partway: into the link between their two nodes, those already put there in between. One between others that are partway comes after them.
            for (int tries = on.Count * on.Count; on.Count > 0; tries--)
            {
                var x = on[0]; on.RemoveAt(0);
                if (!by.TryGetValue(x.a ?? "", out var from) || !by.TryGetValue(x.b ?? "", out var to)) throw new ToolError($"Node {x.n.name}: \"on\" names a node that is not there.");
                var chain = net.links.FirstOrDefault(c => c.Contains(from) && c.Contains(to));
                if (chain == null && tries > 0 && on.Count > 0) { on.Add(x); continue; }
                if (chain == null) throw new ToolError($"Node {x.n.name}: no link goes from {from.name} to {to.name}.");
                int i = chain.IndexOf(from), k = chain.IndexOf(to); if (i > k) (i, k) = (k, i);
                float2 At(int q) => chain[q] is NetPlan.Node m ? m.at : (float2)chain[q];
                if (!x.placed) x.n.at = (At(i) + At(k)) / 2f;
                int where = i + 1; float near = float.MaxValue;
                for (int q = i; q < k; q++) { float d = MathUtils.Distance(new Line2.Segment(At(q), At(q + 1)), x.n.at, out float _); if (d < near) { near = d; where = q + 1; } }
                if (!chain.Contains(x.n)) chain.Insert(where, x.n);
            }
            foreach (var n in net.nodes) if (math.any(math.abs(n.at) > kMap - 50f)) throw new ToolError($"{n.name} at {n.at.x:0},{n.at.y:0} is outside the map.");
            // Stay inside: a sketch with a place outside the area cannot be built, so it is said before anything is planned.
            var limit = Selection.Limit;
            if (limit != null)
            {
                foreach (var n in net.nodes) if (!Shape.Within(limit, n.at, 1f)) throw new ToolError($"OutsideSelectedArea at {n.at.x:0},{n.at.y:0}: {n.name} lies outside the selected area, and the player wants changes only inside it. Nothing was built. Tell the player: they can select a larger area or turn Stay inside off.");
                foreach (var p in net.links.SelectMany(c => c).OfType<float2>()) if (!Shape.Within(limit, p, 1f)) throw new ToolError($"OutsideSelectedArea at {p.x:0},{p.y:0}: this place to pass lies outside the selected area, and the player wants changes only inside it. Nothing was built. Tell the player: they can select a larger area or turn Stay inside off.");
            }

            var kept = new Kept { net = net, kind = kind };
            float? gap = null;
            // Where it meets what is there: an open end goes on, and a highway gets an interchange.
            foreach (var n in net.nodes)
            {
                int legs = net.links.Sum(c => c.Select((x, i) => x == (object)n ? i == 0 || i == c.Count - 1 ? 1 : 2 : 0).Sum());
                bool lacks = n.joins != null && legs < (n.joins == "highway_crosses" ? 3 : n.joins == "highway_ends" ? 2 : 1); // it can only be meant for a highway that is there
                if (n.joins != null && n.joins.StartsWith("road") && legs == 0 && !n.existing) lacks = true;
                if (!n.existing && !lacks)
                {
                    // A new junction on a highway that is there would lay a second highway beside it (standard test, 2026-12-24: moved 465 m off it).
                    if (n.joins != null && n.joins.StartsWith("highway") && Beside(n.at, kBeside) is string id)
                        throw new ToolError($"Nothing was built. {n.name} lies on the highway that is there ({id}), and build_network would lay a second highway beside it. For an interchange on that highway use place_interchange with highway {id}, and then build_highway or build_network from its open ends. Or give {n.name} \"meets\": \"existing\" with at most two links through it.");
                    continue;
                }
                if (legs == 1 && n.joins == null)
                {
                    var m = OpenEnds.Near(n.at, kEnd).FirstOrDefault(x => x.pair);
                    if (m != null)
                    {
                        n.existing = false; n.given = m; if (gap == null) gap = m.Gap;
                        var end = OpenEnds.At((Entity)m.keyLeave); n.open = !OpenEnds.AtInterchange(end.node, end.edge);
                        var c = EM.GetComponentData<Curve>(end.edge).m_Bezier; var d = c.d - c.c; n.grade = math.clamp(d.y / math.max(0.5f, math.length(d.xz)), -0.2f, 0.2f);
                        continue;
                    }
                }
                if (legs > 2) throw new ToolError($"{n.name} meets a highway that is there, so at most two of the links can go through it.");
                Entity best = Entity.Null; float near = kHighway;
                foreach (var e in OpenEnds.Highways(new Bounds2(n.at - near, n.at + near)))
                {
                    var k = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab); if (k.oneway && k.lanes == 1) continue; // a ramp
                    float d = MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, n.at, out float _); if (d < near) { near = d; best = e; }
                }
                if (best == Entity.Null)
                {
                    if (n.existing) throw new ToolError($"{n.name}: " + OpenEnds.None(n.at, kEnd) + " Nothing was built.");
                    continue; // a crossing where only one of the two roads is drawn: the other ends stay open
                }
                n.existing = true; if (n.joins == null) n.joins = legs == 1 ? "highway_ends" : "highway_crosses";
                MathUtils.Distance(EM.GetComponentData<Curve>(best).m_Bezier.xz, n.at, out float t);
                var line = Mainline.Find(Fmt.Id(best), t); if (gap == null && line.twin != null) gap = line.Gap;
            }
            road.gap = Fmt.In(a, "gap", kind.width, 100f, math.clamp(gap ?? kind.width + 8f, kind.width + 2f, 60f));
            foreach (var n in net.nodes) n.designs = null;
            s_Wish.Remove(net); s_Wish.Add(net, wish);
            return kept;
        }

        /// <summary>What was asked for at each node, for as long as the plan is kept.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NetPlan.Net, Dictionary<NetPlan.Node, JObject>> s_Wish = new System.Runtime.CompilerServices.ConditionalWeakTable<NetPlan.Net, Dictionary<NetPlan.Node, JObject>>();
        private static JObject Wish(NetPlan.Net net, NetPlan.Node n) => s_Wish.TryGetValue(net, out var w) && w.TryGetValue(n, out var o) ? o : new JObject();

        // ---- reading the city ----

        /// <summary>Everything that the plan needs of the land, copied in small portions: after that the game goes on while the plan is worked out.</summary>
        private static async Task Land(NetPlan.Net net)
        {
            float2 lo = net.nodes[0].at, hi = lo;
            foreach (var p in net.nodes.Select(n => n.at).Concat(net.links.SelectMany(c => c).OfType<float2>())) { lo = math.min(lo, p); hi = math.max(hi, p); }
            lo = math.max(lo - kAround, -kMap); hi = math.min(hi + kAround, kMap);
            float cell = math.max(8f, math.cmax(hi - lo) / 900f); int w = (int)math.ceil((hi.x - lo.x) / cell) + 1, h = (int)math.ceil((hi.y - lo.y) / cell) + 1;
            var ground = new float[w * h]; var surface = new float[w * h];
            for (int row = 0; row < h;)
                row = await MainThreadSystem.City(() =>
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var heights = City.Sys<TerrainSystem>().GetHeightData(); var water = City.Sys<WaterSystem>().GetSurfaceData(out var deps); deps.Complete();
                    int y = row;
                    for (; y < h && clock.ElapsedMilliseconds < 12; y++)
                        for (int x = 0; x < w; x++)
                        {
                            var p = new float3(lo.x + x * cell, 0f, lo.y + y * cell); float g = TerrainUtils.SampleHeight(ref heights, p), d = WaterUtils.SampleDepth(ref water, p);
                            ground[y * w + x] = g; surface[y * w + x] = d > 0.3f ? g + d : float.MinValue;
                        }
                    return y;
                });
            Func<float2, int4> corners = p => { var q = math.clamp((int2)math.floor((p - lo) / cell), 0, new int2(w - 2, h - 2)); int i = q.y * w + q.x; return new int4(i, i + 1, i + w, i + w + 1); };
            net.land = new Fit.Land
            {
                ground = p => { var i = corners(p); var f = math.saturate((p - lo) / cell - math.clamp(math.floor((p - lo) / cell), 0f, new float2(w - 2, h - 2))); return math.lerp(math.lerp(ground[i.x], ground[i.y], f.x), math.lerp(ground[i.z], ground[i.w], f.x), f.y); },
                water = p => { var i = corners(p); float s = math.max(math.max(surface[i.x], surface[i.y]), math.max(surface[i.z], surface[i.w])); return s == float.MinValue ? (float?)null : s; }
            };
            await MainThreadSystem.City(() =>
            {
                var box = new Bounds2(lo, hi); var ends = new HashSet<Entity>();
                foreach (var n in net.nodes) if (n.given != null) foreach (var k in new[] { n.given.keyLeave, n.given.keyEnter }) if (k is Entity e) foreach (var r in Courses.Ends(e)) ends.Add(r);
                foreach (var r in Site.Roads(box, ends)) net.land.roads.Add(new Fit.Road { curve = r.curve, body = r.body, width = r.width, name = City.PrefabOf(r.e), id = Fmt.Id(r.e) });
                Highway.Houses(net.land, box);
                return true;
            });
            await Task.Run(() =>
            {
                float big = math.max(50f, math.cmax(hi - lo) / 200f); int mw = (int)((hi.x - lo.x) / big) + 1, mh = (int)((hi.y - lo.y) / big) + 1;
                var m = net.map = new RouteSearch.Map { min = lo, cell = big, w = mw, h = mh, ground = new float[mw * mh], water = new bool[mw * mh], blocked = new bool[mw * mh], dear = new float[mw * mh] };
                for (int i = 0; i < m.ground.Length; i++) { var p = lo + new float2(i % mw, i / mw) * big; m.ground[i] = net.land.ground(p); m.water[i] = net.land.water(p) != null; }
                foreach (var b in net.land.houses)
                {
                    int reach = (int)math.ceil((math.cmax(b.half) + (b.placed ? net.road.Reach : 0f)) / big); int2 at = (int2)math.round((b.at - lo) / big);
                    for (int y = -reach; y <= reach; y++) for (int x = -reach; x <= reach; x++) { var q = at + new int2(x, y); if (q.x < 0 || q.y < 0 || q.x >= mw || q.y >= mh) continue; if (b.placed) m.blocked[q.y * mw + q.x] = true; else m.dear[q.y * mw + q.x] = 2f; }
                }
            });
        }

        /// <summary>How long Instachange may look for all junctions together, and at least and at most for one, in seconds.</summary>
        private const double kSolve = 120, kSolveLeast = 10, kSolveMost = 40;

        /// <summary>
        /// Instachange's interchanges for a junction, made to measure for its place and its roads: they come before the ready-made ones (NetPlan.Behind). decided: the
        /// roads of those at the junctions before, which it passes over or under. When there is none, the ready-made ones are left, and the reason is kept.
        /// </summary>
        private static async Task Measure(Kept k, NetPlan.Node n, JArray decided, double seconds)
        {
            var net = k.net; var o = Wish(net, n); if (Text(o, "prefab") != null) return;
            var question = await MainThreadSystem.City(() =>
            {
                string type = Text(o, "type"), crossing = Text(o, "crossing_road"); float2 first, second;
                if (n.existing)
                {
                    if (!Nearest(n, out string id, out float t)) return null;
                    var m = Mainline.Find(id, t); if (m.twin == null) return null; return NetPlan.Side(n, n.legs, m.dir, out second) ? Interchange.Question(m, id, t, n.joins, second, type, crossing) : null;
                }
                if (n.joins == "road_ends" || !NetPlan.Directions(n, out first, out second)) return null;
                var q = new JObject { ["junction"] = n.joins, ["at"] = new JArray(n.at.x, n.at.y), ["heading_deg"] = NetPlan.Compass(first), ["second_heading_deg"] = NetPlan.Compass(second), ["prefab"] = k.kind.name, ["carriageway_gap"] = math.min(net.road.gap, 80f) };
                if (type != null) q["type"] = type;
                if (n.joins == "road_crosses" && crossing != null) q["crossing_road"] = crossing;
                if (Selection.Limit != null) q["inside"] = SolveInterchange.Outline(Selection.Limit);
                return q;
            });
            if (question == null) return;
            question["seconds"] = seconds; if (decided.Count > 0) question["planned"] = decided;
            float max = Fmt.In(o, "max_size", 50f, 3000f, 3000f); Instachange.Answer found;
            try { found = await SolveInterchange.Ask(question, false); }
            catch (ToolError e) when (!e.halt) { n.problem = e.Message; return; }
            if (found.plans.Count == 0) n.problem = found.Why.FirstOrDefault();
            if (Mod.Diagnostics) Mod.log.Info($"build_network: Instachange has {found.plans.Count} for {n.name}. {string.Join("; ", found.Why.Take(4))}");
            await MainThreadSystem.City(() =>
            {
                foreach (var plan in found.plans)
                {
                    if (plan.Size > max) { n.problem = $"{plan.type} is {plan.Size:0} m large"; continue; }
                    var f = SolveInterchange.Stand(plan, out string why); if (f == null) { n.problem = $"{plan.type}: {why}"; continue; }
                    // Its order is Instachange's own, so the later ones cost a little more.
                    var x = Standing(f, 20f * n.standing.Count, 0f); n.standing.Add(x);
                    if (n.standing.Count == 1) for (int i = 0; i < x.curves.Count; i++) { var c = x.curves[i]; decided.Add(new JObject { ["curve"] = new JArray(new[] { c.a, c.b, c.c, c.d }.Select(p => new JArray(p.x, p.y, p.z))), ["width"] = x.widths[i] }); }
                }
                return true;
            });
        }

        private static NetPlan.Standing Standing(Interchange.Placed f, float score, float moved)
        {
            var x = new NetPlan.Standing { design = f.design, through = f.through, pose = f.pose, at = f.at, score = score, moved = moved, game = f, replaces = f.gone.Select(Fmt.Id).ToList() };
            foreach (var c in f.courses) { x.curves.Add(c.curve); x.widths.Add(RoadKind.Of(c.prefab).width); }
            return x;
        }

        /// <summary>The highway that is there and lies nearest to a node, ramps left out. Main thread.</summary>
        private static bool Nearest(NetPlan.Node n, out string id, out float t)
        {
            id = null; t = 0f; float near = kHighway;
            foreach (var e in OpenEnds.Highways(new Bounds2(n.at - near, n.at + near))) { var r = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab); if (r.oneway && r.lanes == 1) continue; float d = MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, n.at, out float x); if (d < near) { near = d; id = Fmt.Id(e); t = x; } }
            return id != null;
        }

        /// <summary>The interchanges to choose from at each junction, and where they can stand on highways that are there.</summary>
        private static async Task Types(Kept k)
        {
            var net = k.net; await MainThreadSystem.City(() => { NetPlan.Make(net); return true; });
            var decided = new JArray(); double seconds = math.clamp(kSolve / math.max(1, net.nodes.Count(n => n.joins != null && n.given == null && n.designs == null)), kSolveLeast, kSolveMost);
            foreach (var n in net.nodes)
            {
                if (n.joins == null || n.given != null || n.designs != null) continue;
                Work.Progress("Working out the interchange for " + n.name);
                await Measure(k, n, decided, seconds);
                Work.Progress("Reading the interchanges for " + n.name);
                var o = Wish(net, n); string type = Text(o, "type"), prefab = Text(o, "prefab"), crossing = Text(o, "crossing_road"); float max = Fmt.In(o, "max_size", 50f, 3000f, 3000f);
                n.designs = await MainThreadSystem.City(() =>
                {
                    int locked; var all = MadeRoads.Any(prefab) ? new List<Design>() : Interchange.Designs(n.joins, type, prefab, max, true, out locked);
                    if (n.existing || prefab != null && !MadeRoads.Is(prefab)) return all;
                    float turn = math.round(NetPlan.Angle(n) / 5f) * 5f;
                    foreach (float angle in new[] { 90f, turn }.Distinct())
                    {
                        if (angle < 45f || angle > 135f) continue;
                        all.AddRange(MadeRoads.For(n.joins, k.kind, net.road.gap, crossing, out _, true, angle).Where(d => d.size <= max && (prefab == null || MadeRoads.Any(prefab) || d.name.Equals(prefab, StringComparison.OrdinalIgnoreCase)) && !all.Any(x => x == d)));
                    }
                    return all;
                });
                if (!n.existing) { await MainThreadSystem.City(() => { foreach (var d in n.designs) foreach (var r in Interchange.Roads(d)) GameLimits.Of(r.prefab); return true; }); continue; }
                var toward = n.toward ?? (n.legs.Count == 1 ? n.at + n.legs[0].dir * 500f : (float2?)null);
                await Stand(n, s_Near, toward, max, crossing, prefab, n.standing);
                if (n.standing.Count == 0) await Stand(n, s_Far, toward, max, crossing, prefab, n.further);
            }
            var limits = new Dictionary<Design, GameRules.Limits[]>();
            await MainThreadSystem.City(() => { foreach (var d in net.nodes.Where(n => n.designs != null).SelectMany(n => n.designs).Distinct()) limits[d] = Interchange.Roads(d).Select(r => GameLimits.Of(r.prefab)).ToArray(); return true; });
            net.limits = (d, i) => limits[d][i];
        }

        private static async Task Stand(NetPlan.Node n, float[] shifts, float2? toward, float max, string crossing, string prefab, List<NetPlan.Standing> to)
        {
            string id = null; float t = 0f;
            foreach (float by in shifts)
                await MainThreadSystem.City(() =>
                {
                    if (id == null && !Nearest(n, out id, out t)) return false;
                    var m = Mainline.Find(id, t); if (by != 0f) m = m.Shifted(by); if (m == null) return false;
                    foreach (var f in Interchange.On(m, n.joins, toward, n.designs, n.named, true, max, crossing))
                    {
                        if (MadeRoads.Is(prefab) && !MadeRoads.Any(prefab) && !f.design.name.Equals(prefab, StringComparison.OrdinalIgnoreCase)) continue;
                        if (f.why != null) { if (n.problem == null) n.problem = $"{f.design.name}: {f.why}"; continue; }
                        string stop = Interchange.Blocked(f); if (stop != null) { n.problem = $"{f.design.name}: {stop}"; continue; }
                        to.Add(Standing(f, NetPlan.Rank(f.rank) + f.score, math.abs(by)));
                    }
                    return true;
                });
        }

        // ---- the plan as roads ----

        private static List<Course> Roads(Kept k)
        {
            var r = new List<Course>();
            foreach (var n in k.net.nodes)
            {
                if (n.chosen == null) continue;
                if (n.chosen.game is Interchange.Placed f) { r.AddRange(f.courses); continue; }
                var l = n.chosen.design.layout; var roads = Interchange.Roads(n.chosen.design);
                for (int i = 0; i < l.pieces.Count; i++) r.Add(new Course { prefab = roads[i].prefab, upgrades = roads[i].upgrades, curve = l.Placed(l.pieces[i], n.chosen.pose), nodeA = l.NodeOf(l.pieces[i], n.chosen.pose, true), nodeB = l.NodeOf(l.pieces[i], n.chosen.pose, false) });
            }
            foreach (var s in k.net.stretches)
            {
                if (s.plan == null) continue;
                Entity Key(object o) => o is Entity e ? e : Entity.Null;
                for (int i = 0; i < s.out1.Count; i++) r.Add(new Course { prefab = k.kind.entity, curve = s.out1[i], from = i == 0 ? Key(s.a.given?.keyLeave) : Entity.Null, to = i == s.out1.Count - 1 ? Key(s.b.given?.keyEnter) : Entity.Null });
                for (int i = 0; i < s.back.Count; i++) r.Add(new Course { prefab = k.kind.entity, curve = s.back[i], from = i == 0 ? Key(s.b.given?.keyLeave) : Entity.Null, to = i == s.back.Count - 1 ? Key(s.a.given?.keyEnter) : Entity.Null });
            }
            return r;
        }

        private static async Task<(BuildResult said, List<Course> courses)> Send(Kept k, bool dry)
        {
            var courses = await MainThreadSystem.City(() => Roads(k));
            if (courses.Count == 0) throw new ToolError("Nothing was built: no part of this network fits. " + Problems(k.net));
            var placed = k.net.nodes.Select(n => n.chosen?.game).OfType<Interchange.Placed>().ToList();
            var houses = k.net.nodes.Where(n => n.chosen != null).SelectMany(n => n.chosen.gone).Concat(k.net.stretches.Where(s => s.plan != null).SelectMany(s => s.plan.gone)).Select(h => (Entity)h.key).Distinct().ToList();
            var r = await Tools.Build(new BuildOp
            {
                kind = OpKind.Courses, courses = courses, dryRun = dry,
                prepare = op =>
                {
                    if (k.net.nodes.Any(n => n.given != null && new[] { n.given.keyLeave, n.given.keyEnter }.Any(x => x is Entity e && (!Courses.Alive(e) || Courses.Ends(e).Count != 1)))) throw new ToolError("An open end changed meanwhile. Call build_network again with the sketch.");
                    if (placed.Any(f => f.gone.Concat(f.keep).Any(e => !Courses.Alive(e)))) throw new ToolError("The highway changed meanwhile. Call build_network again with the sketch.");
                    op.entities = placed.SelectMany(f => f.gone).Concat(houses.Where(Courses.Alive)).Distinct().ToList();
                }
            });
            return (r, courses);
        }

        private static string Problems(NetPlan.Net net) => string.Join("; ", net.nodes.Where(n => n.problem != null && n.chosen == null).Select(n => n.name + ": " + n.problem).Concat(net.stretches.Where(s => s.plan == null && s.problem != null).Select(s => s.Name + ": " + s.problem)).Take(6));

        private static readonly Regex s_At = new Regex(@"^(\w+) at (-?\d+),(-?\d+)", RegexOptions.CultureInvariant);

        /// <summary>
        /// Plans, asks the game about all of it at once, and plans again round what it refuses. What it still refuses in the end is left out, and the
        /// rest stands. Returns with the game's yes in said.
        /// </summary>
        private static async Task Solve(Kept k)
        {
            var net = k.net; net.say = Work.Progress; var token = Work.Token; net.stop = () => token.IsCancellationRequested;
            bool again = false; // an interchange was left out: the highway goes on without it, which is a new plan
            for (int go = 0; ; go++)
            {
                bool drop = go >= kAsk - 1;
                if (go < kAsk || again) { await Task.Run(() => NetPlan.Run(net)); if (Mod.Diagnostics) Mod.log.Info("build_network: " + net.log); net.log = ""; Work.Check(); }
                if (net.stretches.All(s => s.plan == null) && net.nodes.All(n => n.chosen == null))
                {
                    var offers = NetPlan.Offers(net); if (offers.Count == 0) throw new ToolError("Nothing was built: no part of this network fits. " + Problems(net));
                    Remember(k);
                    throw new ToolError($"Nothing was built: no part of this network fits as it was asked for. {Problems(net)}. Offers: {string.Join("; ", net.nodes.Where(n => n.chosen == null && n.offer != null).Select(n => n.name + ": " + n.offer).Concat(net.stretches.Where(s => s.offer != null).Select(s => s.Name + ": " + s.offer)))}. To take them, call build_network with number {k.n} and accept {JsonConvert.SerializeObject(offers)}.");
                }
                Work.Progress(go == 0 ? "Asking the game about the whole network" : $"Asking the game again, {go + 1}");
                var r = (await Send(k, true)).said; k.asked++;
                if (r.ok) { k.said = r; return; }
                var errors = r.errors ?? new List<string>();
                if (Mod.Diagnostics) Mod.log.Info("build_network: the game says " + string.Join("; ", errors));
                var at = errors.Select(e => s_At.Match(e)).Where(m => m.Success).Select(m => (kind: m.Groups[1].Value, at: new float2(int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)))).ToList();
                // The city's money is not about any piece.
                if (errors.Any(e => e.StartsWith("NotEnoughMoney", StringComparison.Ordinal))) throw new ToolError($"Nothing was built. The network costs {r.cost} and the city has not enough money for it. Tell the player, or build a part of it.");
                // Stay inside is not about one piece either, and planning round the place would only leave out piece after piece.
                string outside = errors.FirstOrDefault(e => e.StartsWith("Outside", StringComparison.Ordinal));
                if (outside != null) throw new ToolError("Nothing was built. The network leaves the area that changes are allowed in: " + outside + ". Tell the player: they can select a larger area or turn Stay inside off. Or call build_network with a sketch that stays inside.");
                // Every piece once for each answer, whatever number of icons the game puts on it: they are matched while the plan is still whole.
                var hit = NetPlan.Pieces(net, at.Select(x => x.at)); again = false;
                foreach (var x in hit)
                {
                    if (!drop) { await Task.Run(() => NetPlan.Refuse(net, x.Key, x.Value)); continue; }
                    string kind = at.First(y => math.all(y.at == x.Value[0])).kind;
                    NetPlan.Drop(net, x.Key, x.Value, $"the game refuses it: {kind} at {x.Value[0].x:0},{x.Value[0].y:0}");
                    // Without its interchange the highway goes on through the place, which is a new plan.
                    if (x.Key is NetPlan.Node) again = true;
                }
                if (hit.Count == 0 || go >= kAsk + kDrop - 1) throw new ToolError("Nothing was built. The game refuses the network: " + string.Join("; ", errors.Take(6)));
            }
        }

        // ---- the tool ----

        public static async Task<object> Build(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run"); Kept k; bool planned = false;
            // held: the preview that was taken by its number. Until it is built or stale it goes back into the list, whatever happens here.
            Kept held = null; Action back = null; BuildResult shown = null; bool stale = false;
            var accept = (a["accept"] as JArray)?.Select(x => (string)x).ToList() ?? new List<string>();
            if (a["number"] != null && a["number"].Type != JTokenType.Null)
            {
                int number = Fmt.I(a, "number", 0, 0, int.MaxValue);
                lock (s_Kept) { k = s_Kept.FirstOrDefault(x => x.n == number); s_Kept.Remove(k); } // taken: a second call with the same number finds nothing
                if (k == null) throw new ToolError($"There is no network plan {number} any more. Call build_network with the sketch again.");
                held = k; shown = k.said;
                // Taking offers changes the plan in place: when that fails, the plan is put back as it was shown.
                if (accept.Count > 0) back = NetPlan.Keep(k.net);
                var no = NetPlan.Accept(k.net, accept);
                if (no.Count > 0) { Remember(k); throw new ToolError($"There is no offer for {string.Join(", ", no)}. Offers: {(NetPlan.Offers(k.net).Count == 0 ? "none" : string.Join(", ", NetPlan.Offers(k.net)))}."); }
                planned = accept.Count == 0;
                // Taking offers plans the network again, so it is shown again before anything is built.
                if (!planned) dry = true;
            }
            else
            {
                if (accept.Count > 0) throw new ToolError("\"accept\" goes with the \"number\" of a preview.");
                k = await MainThreadSystem.City(() => Read(a));
                Work.Progress("Reading the land"); await Land(k.net); await Types(k);
            }
            try
            {
                if (!dry) await Saves.BeforeWrite();
                if (!planned) await Solve(k);
                var replaced = await MainThreadSystem.City(() => Replaced(k));
                var missing = NotBuilt(k);
                var along = await MainThreadSystem.City(() => Alongside(k, replaced));
                // A first call without dry_run builds only a whole network. With parts missing it is shown first: nobody has seen what is left out.
                // So is one with a stretch beside a highway that is there: a second highway next to it is seldom what was meant.
                bool partly = !dry && held == null && (missing.Count > 0 || along.Count > 0);
                if (dry || partly)
                {
                    Remember(k);
                    var told = Answer(k, false); var offers = NetPlan.Offers(k.net);
                    if (replaced.Count > 0) told["replaces_existing_highway_segments"] = new JArray(replaced.Take(30));
                    if (accept.Count > 0) told["accepted"] = new JArray(accept);
                    if (missing.Count > 0) told["not_built"] = new JArray(missing);
                    if (along.Count > 0) told["runs_beside_existing_highway"] = new JArray(along);
                    told["next"] = (partly && missing.Count > 0 ? $"Nothing was built yet, because parts of what you asked for do not fit: {string.Join(", ", missing)}. This is the preview of the rest. Tell the player what is missing. " : partly ? "Nothing was built yet. " : "")
                        + (along.Count > 0 ? $"{string.Join(", ", along.Select(x => (string)x["link"]))} run{(along.Count == 1 ? "s" : "")} beside a highway that is there and stays (runs_beside_existing_highway): that is a second highway next to it. If an interchange on that highway was meant, use place_interchange instead. " : "") + $"Look at the picture. build_network with only number {k.n}" + (replaced.Count > 0 ? " and replace_highway true" : "") + (offers.Count == 0 ? "" : $", or with number {k.n} and accept {JsonConvert.SerializeObject(offers)} for the offers you want, which shows it again first,") + " builds it." + (replaced.Count > 0 ? $" It rebuilds {replaced.Count} segments of a highway that is there now: if that highway was there before your work and the player did not ask for interchanges on it, ask the player first." : "");
                    var picture = await MapImage.Plan(NetPlan.Draw(k.net)); told["picture"] = picture.note; picture.note = told.ToString(Formatting.None); return picture;
                }
                if (replaced.Count > 0 && !Fmt.B(a, "replace_highway")) { Remember(k); throw new ToolError($"Nothing was built. This network rebuilds {replaced.Count} segments of a highway that is there now ({string.Join(", ", replaced.Take(6))}{(replaced.Count > 6 ? ", …" : "")}). If that highway was there before your work and the player did not ask for interchanges on it, ask the player first. Then call build_network with number {k.n} and replace_highway true."); }
                if (planned)
                {
                    // The city may have changed since the preview: the game is asked again, and a higher price is not built unseen.
                    Work.Progress("Asking the game whether the preview still fits");
                    var again = (await Send(k, true)).said;
                    var errors = again.errors ?? new List<string>();
                    // Money missing says nothing against the plan: it stays, for when the city can pay.
                    if (!again.ok && errors.Any(e => e.StartsWith("NotEnoughMoney", StringComparison.Ordinal))) throw new ToolError($"Nothing was built. The network costs {again.cost} and the city has not enough money for it now. Tell the player. Plan {k.n} stays: call build_network with number {k.n} again when there is money.");
                    if (!again.ok) { stale = true; throw new ToolError("Nothing was built. The city changed since the preview, and the game refuses it now: " + string.Join("; ", errors.Take(6)) + ". Call build_network with the sketch again."); }
                    int before = k.said?.cost ?? 0;
                    if (again.cost > before + Math.Max(1000, before / 20)) { k.said = again; shown = again; throw new ToolError($"Nothing was built. Since the preview its price went from {before} to {again.cost}. Tell the player, then call build_network with number {k.n} again to build it at the new price."); }
                }
                Work.Progress("Building the network");
                var (r, courses) = await Send(k, false);
                stale = true; // built, or the game refuses what it accepted a moment ago
                lock (s_Kept) s_Kept.Remove(k);
                if (!r.ok) throw new ToolError("Nothing was built. The game refuses it: " + string.Join("; ", (r.errors ?? new List<string>()).Take(6)) + (planned ? ". Call build_network with the sketch again: the city changed since the preview." : ""));
                k.said = r;
                var o = Answer(k, true);
                var got = await Courses.Reached(courses); o["heights_off_by_at_most_m"] = Math.Round(got.off, 2);
                var warnings = r.warnings ?? new List<string>();
                string dark = await SolveInterchange.Lights(k.net.nodes.Select(n => n.chosen?.game).OfType<Interchange.Placed>().SelectMany(f => f.lights).ToList());
                if (dark != null) warnings.Add("Traffic lights " + dark + ".");
                string needless = await SolveInterchange.Lights(k.net.nodes.Select(n => n.chosen?.game).OfType<Interchange.Placed>().SelectMany(f => f.dark).ToList(), true);
                if (needless != null) warnings.Add("Needless traffic lights " + needless + ".");
                if (got.off > 0.5f) warnings.Add($"The game built some places up to {got.off:0.0} m higher or lower than planned.");
                if (got.lost > 0) warnings.Add($"{got.lost} ends of its pieces are not where they were planned. Look at the network with map_image.");
                if (r.zoned > 0) warnings.Add($"It demolished {r.zoned} zoned buildings, and undo_last cannot bring those back: tell the player how many.");
                if (warnings.Count > 0) o["warnings"] = new JArray(warnings.Take(8));
                if (r.ends != null) o["ends"] = JArray.FromObject(r.ends, JsonSerializer.Create(Mcp.s_Json));
                if (missing.Count > 0) o["not_built"] = new JArray(missing);
                o["next"] = (missing.Count > 0 ? $"Not built: {string.Join(", ", missing)}. Tell the player plainly that these parts are missing, and why. " : "") + "The rest is built, joined and level: do not check it piece by piece. Tell the player what is left open. One undo_last takes all of it back.";
                return o;
            }
            catch (Exception e)
            {
                // The preview that was taken by its number is still good: Stop, a failed backup save, money, a refused offer. It keeps its number.
                if (held == null || stale) throw;
                bool restored = back != null;
                if (restored) { back(); held.said = shown; }
                Remember(held);
                if (restored && e is ToolError) throw new ToolError(e.Message + $" Taking the offers did not work out, so plan {held.n} is again as it was shown: build_network with only number {held.n} still builds that.");
                throw;
            }
        }

        /// <summary>What was asked for and is not in the plan.</summary>
        private static List<string> NotBuilt(Kept k) => k.net.nodes.Where(n => (n.joins != null || n.existing) && n.chosen == null).Select(n => n.name).Concat(k.net.stretches.Where(s => s.plan == null).Select(s => s.Name)).Concat(k.net.left).Distinct().ToList();

        /// <summary>Ids of the highway segments in the city that the planned interchanges take out and build again.</summary>
        private const float kBeside = 120f;

        /// <summary>The id of a highway that is there within so many metres of a place, ramps left out, or null.</summary>
        private static string Beside(float2 at, float within)
        {
            foreach (var e in OpenEnds.Highways(new Bounds2(at - within, at + within)))
            {
                var k = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab); if (k.oneway && k.lanes == 1) continue;
                if (MathUtils.Distance(EM.GetComponentData<Curve>(e).m_Bezier.xz, at, out float _) < within) return Fmt.Id(e);
            }
            return null;
        }

        /// <summary>
        /// Stretches of the plan that run beside a highway that is there and stays: within 80 m and in about its direction, for 150 m or more.
        /// Main thread.
        /// </summary>
        private static List<JObject> Alongside(Kept k, ICollection<string> replaced)
        {
            var r = new List<JObject>();
            foreach (var st in k.net.stretches)
            {
                if (st.out1 == null) continue;
                var others = new Dictionary<string, Bezier4x3>();
                foreach (var c in st.out1)
                    foreach (var e in OpenEnds.Highways(MathUtils.Expand(MathUtils.Bounds(c.xz), 80f)))
                    {
                        string id = Fmt.Id(e); if (replaced.Contains(id) || others.ContainsKey(id)) continue;
                        var kind = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab); if (kind.oneway && kind.lanes == 1) continue;
                        others[id] = EM.GetComponentData<Curve>(e).m_Bezier;
                    }
                var metres = NetPlan.Beside(st.out1, others, 80f);
                float all = metres.Values.Sum();
                if (all >= 150f) r.Add(new JObject { ["link"] = st.Name, ["length_m"] = Math.Round(all), ["existing_highway"] = new JArray(metres.OrderByDescending(x => x.Value).Take(4).Select(x => x.Key)) });
            }
            return r;
        }

        private static List<string> Replaced(Kept k) => k.net.nodes.Select(n => n.chosen?.game).OfType<Interchange.Placed>().SelectMany(f => f.gone).Where(e => City.EM.Exists(e)).Select(e => Fmt.Id(e)).Distinct().ToList();

        private static void Remember(Kept k) { lock (s_Kept) { if (k.n == 0) k.n = ++s_Next; s_Kept.Remove(k); s_Kept.Add(k); if (s_Kept.Count > 6) s_Kept.RemoveAt(0); } }

        private static JObject Answer(Kept k, bool built)
        {
            var o = new JObject { ["ok"] = true, ["built"] = built, ["cost"] = k.said?.cost ?? 0 }; if (!built) { o["number"] = k.n; o["dry_run"] = true; }
            foreach (var p in NetPlan.Tell(k.net).Properties()) o[p.Name] = p.Value;
            return o;
        }
    }
}
