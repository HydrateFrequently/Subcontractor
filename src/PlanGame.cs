using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Rendering;
using Game.Simulation;
using Game.Tools;
using Game.Zones;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace CityMcp
{
    /// <summary>The game's side of a split build (Plans): outlines, contents, the check after each area, the main roads, and drawing the plan.</summary>
    public static class PlanGame
    {
        /// <summary>
        /// Edge: what of a helper's area counts as inside for the check. Join: how far a helper's road may run past its area when it ends on an existing
        /// junction, road or road end (the game test had neighbours' streets 17 to 44 m past the border). Margin: how far a helper sees past its area.
        /// </summary>
        public const float Edge = 8f, Join = 50f, Margin = 50f;
        private const float kMinAcross = 60f, kMaxAcross = Split.AgentArea, kSpare = 40f; // an outline a few metres over the limit is taken: 805 m was refused in the island run, and the whole plan written again
        private static int s_Loads;

        public static void Init()
        {
            Plans.City = () => s_Loads.ToString();
            Plans.OfficeOpen = () => Contract.Open;
            Plans.OfficeWhy = () => Contract.Why;
            Plans.CheckOutlines = CheckOutlines;
            Plans.FromParts = n => MainThreadSystem.City(() =>
            {
                PlannedFrom = Selection.Current;
                var parts = Selection.Current?.parts;
                if (parts == null) throw new ToolError("The selection has no numbered parts: give each area an outline.");
                var bad = n.FirstOrDefault(x => x > parts.Count);
                if (bad > 0) throw new ToolError($"There is no part {bad}: the selection has parts 1 to {parts.Count}.");
                var joined = Split.Join(n.Select(x => parts[x - 1]).ToList()) ?? throw new ToolError($"Parts {string.Join(", ", n)} do not make one piece: join only parts that share borders.");
                return joined.Select(p => new double[] { p.x, p.y }).ToList();
            }).GetAwaiter().GetResult();
            Plans.Contents = a => MainThreadSystem.City(() => MainThreadSystem.InCity ? Tools.AreaContents(Margin, Rows(F(a.points))) : null).GetAwaiter().GetResult();
            Plans.Joins = a => MainThreadSystem.City(() => MainThreadSystem.InCity ? JoinList(F(a.points)) : null).GetAwaiter().GetResult();
            Plans.CheckPieces = CheckPieces;
            Plans.NotYet = a => MainThreadSystem.City(() => MainThreadSystem.InCity ? PlanHighway.NotYet(a) : null).GetAwaiter().GetResult();
            Plans.Highways = a => MainThreadSystem.City(() => MainThreadSystem.InCity ? PlanHighway.Contents(a) : null).GetAwaiter().GetResult();
            Plans.Verify = Verify;
            Plans.Connected = Connected;
            Plans.BuildRoads = Plans.RoadsByTool;
            Plans.RoadsCheck = (roads, which) => MainThreadSystem.City(() => MainThreadSystem.InCity ? MissingRoads(roads, which) : "no city is loaded");
        }

        /// <summary>The plan's main roads with these numbers that are not in the city, or null when they all are: see Gaps.MainRoadGap.</summary>
        private static string MissingRoads(Newtonsoft.Json.Linq.JArray roads, List<int> which)
        {
            var plans = new List<(int n, string prefab, List<float2> pts)>();
            foreach (int n in which)
            {
                if (n < 1 || n > roads.Count || !(roads[n - 1] is Newtonsoft.Json.Linq.JObject r)) continue;
                var pts = new List<float2>();
                foreach (var q in (r["points"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
                    if (q is Newtonsoft.Json.Linq.JObject o && o["x"] != null && o["z"] != null) pts.Add(new float2((float)o["x"], (float)o["z"]));
                if (pts.Count > 0) plans.Add((n, Json.Str(r["prefab"]) ?? "road", pts));
            }
            if (plans.Count == 0) return null;
            var all = plans.SelectMany(x => x.pts).ToList();
            var near = Near(all, 100).roads.Select(x => x.pts).ToList();
            var gone = new List<string>();
            foreach (var (n, prefab, pts) in plans)
            {
                var gap = Gaps.MainRoadGap(pts, near);
                if (gap != null) gone.Add($"main road {n} ({prefab}) is not there near {gap.Value.x:0},{gap.Value.y:0}");
            }
            return gone.Count == 0 ? null : string.Join("; ", gone);
        }

        /// <summary>The selection whose parts the newest plan was made from: the plan draws those areas itself.</summary>
        public static Selection PlannedFrom;

        /// <summary>A new city or save: a plan never goes on in another one.</summary>
        public static void Loaded() => Interlocked.Increment(ref s_Loads);

        private static List<float2> F(List<double[]> p) => p.Select(q => new float2((float)q[0], (float)q[1])).ToList();

        /// <summary>The area of the running call's job, as the limit for every change, or null.</summary>
        public static List<float2> Area { get { var l = Plans.Limit; return l == null ? null : F(l); } }
        /// <summary>A job's limit: its area, or for the main roads the player's selection if Stay inside is on.</summary>
        public static List<float2> LimitOf(Plans.Job j) => j.area?.highway == true && Selection.Stay && Selection.Current != null ? Selection.Current.points : j.Limit != null ? F(j.Limit) : Selection.Stay ? Selection.Current?.points : null;

        /// <summary>The area being built as a selection, so that "selection": true means it.</summary>
        public static Selection AreaSelection
        {
            get
            {
                var l = Plans.Limit;
                if (l == null) return null;
                var p = F(l);
                Shape.Bounds(p, out var lo, out var hi);
                return new Selection { shape = "freeform", name = "area " + Plans.ActiveNumber, points = p, centre = (lo + hi) / 2f, radius = math.length(hi - lo) / 2f };
            }
        }

        /// <summary>A highway piece's places must be in the player's selection when Stay inside is on; then the selection is also its limit.</summary>
        private static string CheckPieces(List<Plans.Area> pieces)
        {
            var sel = Selection.Stay ? Selection.Current?.points : null;
            if (sel == null) return null;
            foreach (var a in pieces) foreach (var q in F(a.along)) if (!Shape.Within(sel, q, 1f)) return $"Highway piece {a.n} is outside the player's selected area at {q.x:0},{q.y:0}, and Stay inside is on.";
            return null;
        }

        /// <summary>How many roads and how many buildings a helper is told at its start: 40, and up to 100 in a large area, so that it need not ask again.</summary>
        private static int Rows(List<float2> area) => math.clamp((int)(Shape.Area(area) / 4000f), 40, 100);

        private static string CheckOutlines(List<Plans.Area> areas)
        {
            var sel = Selection.Stay ? Selection.Current?.points : null;
            var all = areas.Select(a => F(a.points)).ToList();
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                Shape.Bounds(p, out var lo, out var hi);
                float across = math.cmax(hi - lo);
                if (across < kMinAcross) return $"Area {i + 1} is only {across:0} m across; join it to a neighbour (areas are about 300 to 800 m across).";
                if (across > kMaxAcross + kSpare) return $"Area {i + 1} is {across:0} m across; split it (at most {kMaxAcross:0} m).";
                if (Shape.Triangles(p) == null) return $"The outline of area {i + 1} crosses itself.";
                if (sel != null) foreach (var q in p) if (!Shape.Within(sel, q, 1f)) return $"Area {i + 1} reaches outside the player's selected area at {q.x:0},{q.y:0}, and Stay inside is on.";
                // Its edges too: with a selection that has a notch, all corners can be inside while an edge cuts across the notch.
                if (sel != null) for (int e1 = 0, e0 = p.Count - 1; e1 < p.Count; e0 = e1++) { var leaves = Shape.Leaves(sel, p[e0], p[e1], 1f); if (leaves != null) return $"Area {i + 1} reaches outside the player's selected area at {leaves.Value.x:0},{leaves.Value.y:0}, and Stay inside is on."; }
                for (int j = 0; j < all.Count; j++)
                {
                    if (j == i) continue;
                    var o = all[j];
                    for (int k = 0, m = p.Count - 1; k < p.Count; m = k++)
                    {
                        float len = math.distance(p[m], p[k]);
                        int n = math.max(1, (int)(len / 10f));
                        for (int s = 0; s <= n; s++)
                        {
                            var q = math.lerp(p[m], p[k], s / (float)n);
                            if (Shape.Contains(o, q) && Shape.ToBorder(o, q) > 2f) return $"Areas {i + 1} and {j + 1} overlap at {q.x:0},{q.y:0}. Areas may share a border but not overlap.";
                        }
                    }
                }
            }
            return null;
        }

        /// <summary>Roads joined, zoning present, buildings with power and water. Problem, "" to wait for the game to run, or null.</summary>
        private static async Task<string> Verify(Plans.Area area, IReadOnlyCollection<string> made)
        {
            var p = F(area.points);
            if (area.highway) return await MainThreadSystem.City(() => PlanHighway.Check(area, made));
            string roads = await MainThreadSystem.City(() => Roads(p, made));
            if (roads != null) return roads;
            if (area.zone != "")
            {
                int zoned = await MainThreadSystem.City(() => Zoned(p));
                if (zoned == 0) return $"there is no zoning in the area, although the plan asks for {area.zone}.";
            }
            return await Connected(area, made);
        }

        /// <summary>Power and water of the plan's buildings in the area. Problem, "" to wait for the game to run, Plans.CityWide and what the whole city lacks, or null.</summary>
        private static async Task<string> Connected(Plans.Area area, IReadOnlyCollection<string> made)
        {
            var p = F(area.points);
            // The game connects new buildings a little later, and only while it runs.
            for (int i = 0; i < 15; i++)
            {
                var (missing, paused) = await MainThreadSystem.City(() => Utilities(p, made));
                if (missing == null) return null;
                if (paused) return "";
                string lacks = await MainThreadSystem.City(() => (string)Lacks());
                if (lacks != null && i > 1) return Plans.CityWide + "the city " + lacks;
                if (i == 14) return missing;
                await Task.Delay(2000);
            }
            return null;
        }

        private static IEnumerable<Entity> Made(EntityManager em, IReadOnlyCollection<string> made)
        {
            foreach (var id in made)
            {
                Entity e;
                try { e = Fmt.Entity(id); } catch { continue; }
                if (em.Exists(e) && !em.HasComponent<Deleted>(e) && !em.HasComponent<Temp>(e)) yield return e;
            }
        }

        private static string Roads(List<float2> area, IReadOnlyCollection<string> made)
        {
            var em = City.EM;
            var mine = new HashSet<Entity>(Made(em, made).Where(e => em.HasComponent<Edge>(e) && em.HasComponent<Road>(e) && em.HasComponent<Curve>(e)
                && Shape.Within(area, MathUtils.Position(em.GetComponentData<Curve>(e).m_Bezier.xz, 0.5f), Edge)));
            if (mine.Count == 0) return null;
            bool joined = false;
            foreach (var e in mine)
            {
                var ed = em.GetComponentData<Edge>(e);
                foreach (var n in new[] { ed.m_Start, ed.m_End })
                {
                    if (!em.HasBuffer<ConnectedEdge>(n)) continue;
                    var conn = em.GetBuffer<ConnectedEdge>(n, true);
                    for (int i = 0; i < conn.Length; i++) if (!mine.Contains(conn[i].m_Edge) && em.HasComponent<Road>(conn[i].m_Edge)) joined = true;
                }
            }
            if (!joined) return "the area's roads are not joined to any road outside them.";
            // Streets that stop short of a road ahead, on either side of the border, and main roads that end inside the plan.
            var near = Near(area, Gaps.Reach + 10f);
            var gaps = Gaps.Find(area, near.ends.Select(x => { x.mine = mine.Contains(Fmt.Entity(x.road)); return x; }).ToList(),
                near.roads.Select(x => { x.mine = mine.Contains(Fmt.Entity(x.id)); return x; }).ToList());
            return Gaps.Text(gaps) ?? LooseMain(area, near);
        }

        private sealed class Around { public readonly List<Gaps.End> ends = new List<Gaps.End>(); public readonly List<Gaps.Road> roads = new List<Gaps.Road>(); public readonly List<(Entity node, float2 at, int roads)> nodes = new List<(Entity, float2, int)>(); }

        /// <summary>The roads within d of the area, as points, their open ends with the way they point, and every node with its number of roads.</summary>
        private static Around Near(List<float2> area, float d)
        {
            var em = City.EM;
            var r = new Around();
            Shape.Bounds(area, out var lo, out var hi);
            lo -= d; hi += d;
            var seen = new HashSet<Entity>();
            using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Road>(), ComponentType.ReadOnly<Curve>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var b = em.GetComponentData<Curve>(e).m_Bezier.xz;
                    var box = MathUtils.Bounds(b);
                    if (box.max.x < lo.x || box.min.x > hi.x || box.max.y < lo.y || box.min.y > hi.y) continue;
                    float length = em.GetComponentData<Curve>(e).m_Length;
                    int n = math.clamp((int)math.ceil(length / 4f), 1, 400);
                    var pts = new float2[n + 1];
                    for (int i = 0; i <= n; i++) pts[i] = MathUtils.Position(b, i / (float)n);
                    if (!pts.Any(x => Shape.Within(area, x, d))) continue;
                    string id = Fmt.Id(e);
                    r.roads.Add(new Gaps.Road { id = id, pts = pts });
                    var ed = em.GetComponentData<Edge>(e);
                    foreach (var (node, start) in new[] { (ed.m_Start, true), (ed.m_End, false) })
                    {
                        if (!em.HasBuffer<ConnectedEdge>(node) || !em.HasComponent<Node>(node)) continue;
                        var conn = em.GetBuffer<ConnectedEdge>(node, true);
                        int roads = 0;
                        for (int i = 0; i < conn.Length; i++) if (em.HasComponent<Road>(conn[i].m_Edge)) roads++;
                        var at = em.GetComponentData<Node>(node).m_Position.xz;
                        if (seen.Add(node)) r.nodes.Add((node, at, roads));
                        if (roads == 1) r.ends.Add(new Gaps.End { id = Fmt.Id(node), road = id, at = at, dir = start ? b.a - b.b : b.d - b.c });
                    }
                }
            return r;
        }

        /// <summary>A main road of the plan that ends in this area inside the plan, not at a junction: "continue it". Null when there is none.</summary>
        private static string LooseMain(List<float2> area, Around near)
        {
            var main = new HashSet<string>(Plans.MainRoadIds());
            if (main.Count == 0) return null;
            var outer = Split.Join(Plans.AreaOutlines().Select(F).ToList()) ?? Selection.Current?.points;
            foreach (var (node, at, roads) in near.nodes)
            {
                if (!Shape.Within(area, at, Edge) || !Gaps.LooseMainEnd(outer, at, roads)) continue;
                var em = City.EM;
                var conn = em.GetBuffer<ConnectedEdge>(node, true);
                for (int i = 0; i < conn.Length; i++)
                    if (main.Contains(Fmt.Id(conn[i].m_Edge)))
                        return $"the main road {Fmt.Id(conn[i].m_Edge)} ({City.PrefabOf(conn[i].m_Edge)}) ends at {at.x:0},{at.y:0} inside the plan, not at a junction. Continue it with the same road type up to the next junction.";
            }
            return null;
        }

        /// <summary>For a helper's brief: the open road ends and junctions just past its area, and the main road ends in it, nearest the border first.</summary>
        private static object JoinList(List<float2> area)
        {
            var near = Near(area, Margin);
            var main = new HashSet<string>(Plans.MainRoadIds());
            var em = City.EM;
            var list = new List<(float d, JObject o)>();
            foreach (var (node, at, roads) in near.nodes)
            {
                bool inside = Shape.Contains(area, at);
                float d = Shape.ToBorder(area, at);
                if (!inside && d > Margin) continue;
                var conn = em.GetBuffer<ConnectedEdge>(node, true);
                string road = conn.Length > 0 ? City.PrefabOf(conn[0].m_Edge) : "";
                bool isMain = false;
                for (int i = 0; i < conn.Length; i++) isMain |= main.Contains(Fmt.Id(conn[i].m_Edge));
                string kind = inside ? (isMain && roads < 3 ? "main road end" : null) : roads == 1 ? "open end" : roads >= 3 ? "junction" : null;
                if (kind == null) continue;
                list.Add((inside ? 0f : d, new JObject { ["id"] = Fmt.Id(node), ["at"] = new JArray(Fmt.R(at.x), Fmt.R(at.y)), ["kind"] = kind, ["road"] = road, ["past_edge_m"] = Mathf.Round(inside ? 0f : d) }));
            }
            return list.Count == 0 ? null : new JArray(list.OrderBy(x => x.d).Take(80).Select(x => x.o));
        }

        private static int Zoned(List<float2> area)
        {
            var em = City.EM;
            int n = 0;
            using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<Block>(), ComponentType.ReadOnly<Cell>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var block = em.GetComponentData<Block>(e);
                    if (!Shape.Within(area, block.m_Position.xz, 60f)) continue;
                    var cells = em.GetBuffer<Cell>(e, true);
                    for (int y = 0; y < block.m_Size.y; y++)
                        for (int x = 0; x < block.m_Size.x; x++)
                        {
                            var c = cells[y * block.m_Size.x + x];
                            if (c.m_Zone.m_Index != 0 && (c.m_State & CellFlags.Visible) != 0 && Shape.Contains(area, ZoneUtils.GetCellPosition(block, new int2(x, y)).xz)) n++;
                        }
                }
            return n;
        }

        /// <summary>
        /// What the whole city makes too little of, for "the city ...", or null. The game marks a building as connected only when it gets enough, so
        /// without a power plant every building seems to be cut off. More delivered than made is an import: then a building without is really cut off.
        /// </summary>
        internal static object Lacks()
        {
            var e = City.Sys<ElectricityStatisticsSystem>();
            var w = City.Sys<WaterStatisticsSystem>();
            string power = Short(e.production, e.consumption, e.fulfilledConsumption, "power", Any<ElectricityProducer>()), water = Short(w.freshCapacity, w.freshConsumption, w.fulfilledFreshConsumption, "water", Any<WaterPumpingStation>());
            return power != null && water != null ? power + " and " + water : power ?? water;
        }

        /// <summary>The game counts only while it runs: in a city that was just loaded a plant that stands still makes 0.</summary>
        private static bool Any<T>() where T : unmanaged, IComponentData { using (var q = City.EM.CreateEntityQuery(ComponentType.ReadOnly<T>(), ComponentType.ReadOnly<Building>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>())) return !q.IsEmptyIgnoreFilter; }

        private static string Short(int made, int wanted, int got, string what, bool any) => got > made || made == 0 && any ? null : made == 0 ? "makes no " + what : made < wanted ? "makes too little " + what : null;

        private static (string missing, bool paused) Utilities(List<float2> area, IReadOnlyCollection<string> made)
        {
            var em = City.EM;
            bool paused = City.Sys<SimulationSystem>().selectedSpeed <= 0f;
            foreach (var e in Made(em, made))
            {
                if (!em.HasComponent<Building>(e) || !em.HasComponent<Game.Objects.Transform>(e) || !Shape.Within(area, em.GetComponentData<Game.Objects.Transform>(e).m_Position.xz, Edge)) continue;
                if (em.HasComponent<ElectricityConsumer>(e) && (em.GetComponentData<ElectricityConsumer>(e).m_Flags & ElectricityConsumerFlags.Connected) == 0)
                    return ($"{City.PrefabOf(e)} {Fmt.Id(e)} has no power.", paused);
                if (em.HasComponent<WaterConsumer>(e) && (em.GetComponentData<WaterConsumer>(e).m_Flags & WaterConsumerFlags.WaterConnected) == 0)
                    return ($"{City.PrefabOf(e)} {Fmt.Id(e)} has no water.", paused);
            }
            return (null, paused);
        }
    }

    /// <summary>Draws a plan's areas: numbered outlines, in the colour of their state. The numbers are drawn as strokes, since the overlay has no text.</summary>
    public partial class PlanOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem m_Overlay;

        // Seven segments of a digit 1 wide and 2 high: a top, b top right, c bottom right, d bottom, e bottom left, f top left, g middle.
        private static readonly float4[] s_Seg = { new float4(0, 2, 1, 2), new float4(1, 2, 1, 1), new float4(1, 1, 1, 0), new float4(0, 0, 1, 0), new float4(0, 0, 0, 1), new float4(0, 1, 0, 2), new float4(0, 1, 1, 1) };
        private static readonly string[] s_Digits = { "abcdef", "bc", "abged", "abgcd", "fgbc", "afgcd", "afgedc", "abc", "abcdefg", "abcdfg" };

        protected override void OnCreate() { base.OnCreate(); m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>(); }

        /// <summary>
        /// Which way is up for numbers on the ground: the camera's view direction, in steps of 90 degrees so they do not turn with every small move.
        /// The game test showed them upside down when the camera looked south.
        /// </summary>
        internal static float2 Up()
        {
            var cam = Camera.main;
            if (cam == null) return new float2(0, 1);
            var f = cam.transform.forward;
            var v = new float2(f.x, f.z);
            if (math.lengthsq(v) < 1e-6f) { var u = cam.transform.up; v = new float2(u.x, u.z); } // looking straight down: the screen's up
            return math.abs(v.x) > math.abs(v.y) ? new float2(math.sign(v.x), 0) : new float2(0, v.y < 0 ? -1 : 1);
        }

        /// <summary>A number 24 m high centred on c, as strokes for line, upright for a camera looking along up.</summary>
        internal static void Number(int n, float2 c, Action<float2, float2> line, float2 up = default)
        {
            if (math.lengthsq(up) == 0) up = new float2(0, 1);
            var right = new float2(up.y, -up.x);
            float2 To(float x, float y) => c + right * x + up * y;
            string digits = n.ToString();
            float w = 12f, gap = 6f, x0 = -(digits.Length * (w + gap) - gap) / 2f;
            for (int d = 0; d < digits.Length; d++)
                foreach (char s in s_Digits[digits[d] - '0'])
                {
                    var seg = s_Seg[s - 'a'];
                    line(To(x0 + d * (w + gap) + seg.x * w, -w + seg.y * w), To(x0 + d * (w + gap) + seg.z * w, -w + seg.w * w));
                }
        }

        protected override void OnUpdate()
        {
            if (!MainThreadSystem.InCity) return;
            var all = Plans.Outlines();
            // Once every area has run, only the areas that need the player stay drawn, and the one the player points at in the list.
            int hover = Plans.Hover;
            if (all.All(x => x.state == "done" || x.state == "failed" || x.state == "stopped" || x.state == "undone")) all = all.Where(x => x.state == "failed" || x.state == "stopped" || x.n == hover).ToList();
            if (all.Count == 0) return;
            var up = Up();
            var buffer = m_Overlay.GetBuffer(out var deps);
            deps.Complete();
            var h = City.Sys<TerrainSystem>().GetHeightData();
            float3 At(float2 v) { var q = new float3(v.x, 0, v.y); q.y = TerrainUtils.SampleHeight(ref h, q); return q; }
            foreach (var (n, pts, state) in all)
            {
                // As in the plan list: working, checking or being mended yellow, done green, needs you red, undone grey, waiting violet.
                var color = state == "done" ? new Color(0.4f, 0.9f, 0.4f, 0.9f) : state == "working" || state == "checking" || state == "mending" ? new Color(1f, 0.8f, 0.2f, 0.95f)
                    : state == "failed" || state == "stopped" ? new Color(1f, 0.35f, 0.3f, 0.95f) : state == "undone" ? new Color(0.6f, 0.6f, 0.6f, 0.7f) : new Color(0.75f, 0.55f, 1f, 0.9f);
                var p = pts.Select(q => new float2((float)q[0], (float)q[1])).ToList();
                for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) Line(color, At(p[j]), At(p[i]), 3f);
                Number(n, Split.Centre(p), (a, b) => Line(color, At(a), At(b), 2.5f), up);
            }

            void Line(Color col, float3 a, float3 b, float width)
            {
                if (math.distancesq(a.xz, b.xz) > 0.01f)
                    buffer.DrawLine(col, col, 0f, OverlayRenderSystem.StyleFlags.Projected, new Line3.Segment(a, b), width, new float2(1f, 1f));
            }
        }
    }
}
