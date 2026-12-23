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
        /// <summary>How far a helper's road may run past its area to join an existing road end, and how far it sees past it.</summary>
        public const float Edge = 8f, Margin = 40f;
        private const float kMinAcross = 60f, kMaxAcross = 800f, kNear = 12f;
        private static int s_Loads;

        public static void Init()
        {
            Plans.City = () => s_Loads.ToString();
            Plans.OfficeOpen = () => Contract.Open;
            Plans.OfficeWhy = () => Contract.Why;
            Plans.CheckOutlines = CheckOutlines;
            Plans.FromParts = n => MainThreadSystem.City(() =>
            {
                var parts = Selection.Current?.parts;
                if (parts == null) throw new ToolError("The selection has no numbered parts: give each area an outline.");
                var bad = n.FirstOrDefault(x => x > parts.Count);
                if (bad > 0) throw new ToolError($"There is no part {bad}: the selection has parts 1 to {parts.Count}.");
                var joined = Split.Join(n.Select(x => parts[x - 1]).ToList()) ?? throw new ToolError($"Parts {string.Join(", ", n)} do not make one piece: join only parts that share borders.");
                return joined.Select(p => new double[] { p.x, p.y }).ToList();
            }).GetAwaiter().GetResult();
            Plans.Contents = a => MainThreadSystem.City(() => MainThreadSystem.InCity ? Tools.AreaContents(Margin) : null).GetAwaiter().GetResult();
            Plans.Verify = Verify;
            Plans.BuildRoads = BuildRoads;
        }

        /// <summary>A new city or save: a plan never goes on in another one.</summary>
        public static void Loaded() => Interlocked.Increment(ref s_Loads);

        private static List<float2> F(List<double[]> p) => p.Select(q => new float2((float)q[0], (float)q[1])).ToList();

        /// <summary>The area of the running call's job, as the limit for every change, or null.</summary>
        public static List<float2> Area { get { var l = Plans.Limit; return l == null ? null : F(l); } }
        /// <summary>A job's limit: its area, or for the main roads the player's selection if Stay inside is on.</summary>
        public static List<float2> LimitOf(Plans.Job j) => j.Limit != null ? F(j.Limit) : Selection.Stay ? Selection.Current?.points : null;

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

        private static string CheckOutlines(List<Plans.Area> areas)
        {
            var sel = Selection.Stay ? Selection.Current?.points : null;
            var all = areas.Select(a => F(a.points)).ToList();
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                Shape.Bounds(p, out var lo, out var hi);
                float across = math.cmax(hi - lo);
                if (across < kMinAcross) return $"Area {i + 1} is only {across:0} m across; join it to a neighbour (areas are about 200 to 400 m across).";
                if (across > kMaxAcross) return $"Area {i + 1} is {across:0} m across; split it (at most {kMaxAcross:0} m).";
                if (Shape.Triangles(p) == null) return $"The outline of area {i + 1} crosses itself.";
                if (sel != null) foreach (var q in p) if (!Shape.Within(sel, q, 1f)) return $"Area {i + 1} reaches outside the player's selected area at {q.x:0},{q.y:0}, and Stay inside is on.";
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

        private static async Task<string> BuildRoads(JArray roads)
        {
            var tool = Mcp.Find("do_steps");
            if (tool == null) return "do_steps is missing";
            var args = new JObject { ["steps"] = new JArray(roads.Select(r => new JObject { ["tool"] = "build_road", ["args"] = r.DeepClone() })) };
            try
            {
                Mcp.Known(tool, args);
                Work.Token = CancellationToken.None;
                var result = await tool.run(args);
                var j = JObject.FromObject(result, JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
                if ((bool?)j["ok"] == false) return string.Join("; ", (j["errors"] as JArray)?.Select(x => (string)x).Take(5) ?? new[] { "not built" }) + (j["steps_done"] != null ? $" (main roads built: {j["steps_done"]} of {roads.Count})" : "");
                return null;
            }
            catch (ToolError e) { return e.Message; }
        }

        /// <summary>Roads joined, zoning present, buildings with power and water. Problem, "" to wait for the game to run, or null.</summary>
        private static async Task<string> Verify(Plans.Area area, IReadOnlyCollection<string> made)
        {
            var p = F(area.points);
            string roads = await MainThreadSystem.City(() => Roads(p, made));
            if (roads != null) return roads;
            if (area.zone != "")
            {
                int zoned = await MainThreadSystem.City(() => Zoned(p));
                if (zoned == 0) return $"there is no zoning in the area, although the plan asks for {area.zone}.";
            }
            // The game connects new buildings a little later, and only while it runs.
            for (int i = 0; i < 15; i++)
            {
                var (missing, paused) = await MainThreadSystem.City(() => Utilities(p, made));
                if (missing == null) return null;
                if (paused) return "";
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
            var ends = new List<(Entity node, float2 at)>();
            foreach (var e in mine)
            {
                var ed = em.GetComponentData<Edge>(e);
                foreach (var n in new[] { ed.m_Start, ed.m_End })
                {
                    if (!em.HasBuffer<ConnectedEdge>(n)) continue;
                    var conn = em.GetBuffer<ConnectedEdge>(n, true);
                    for (int i = 0; i < conn.Length; i++) if (!mine.Contains(conn[i].m_Edge) && em.HasComponent<Road>(conn[i].m_Edge)) joined = true;
                    if (conn.Length == 1 && em.HasComponent<Node>(n)) ends.Add((n, em.GetComponentData<Node>(n).m_Position.xz));
                }
            }
            if (!joined) return "the area's roads are not joined to any road outside them.";
            if (ends.Count == 0) return null;
            // A cul-de-sac is fine; an end that stops just short of another road should have joined it.
            using (var q = em.CreateEntityQuery(ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Road>(), ComponentType.ReadOnly<Curve>(), ComponentType.Exclude<Deleted>(), ComponentType.Exclude<Temp>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var (node, at) in ends)
                    foreach (var e in all)
                    {
                        var ed = em.GetComponentData<Edge>(e);
                        if (ed.m_Start == node || ed.m_End == node) continue;
                        var b = em.GetComponentData<Curve>(e).m_Bezier.xz;
                        var box = MathUtils.Bounds(b);
                        if (at.x < box.min.x - kNear || at.x > box.max.x + kNear || at.y < box.min.y - kNear || at.y > box.max.y + kNear) continue;
                        float d = MathUtils.Distance(b, at, out _);
                        if (d <= kNear) return $"the road end {Fmt.Id(node)} at {at.x:0},{at.y:0} stops {d:0} m from road {Fmt.Id(e)} instead of joining it.";
                    }
            return null;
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

        /// <summary>A number 24 m high centred on c, as strokes for line.</summary>
        internal static void Number(int n, float2 c, Action<float2, float2> line)
        {
            string digits = n.ToString();
            float w = 12f, gap = 6f, x0 = c.x - (digits.Length * (w + gap) - gap) / 2f;
            for (int d = 0; d < digits.Length; d++)
                foreach (char s in s_Digits[digits[d] - '0'])
                {
                    var seg = s_Seg[s - 'a'];
                    line(new float2(x0 + d * (w + gap) + seg.x * w, c.y - w + seg.y * w), new float2(x0 + d * (w + gap) + seg.z * w, c.y - w + seg.w * w));
                }
        }

        protected override void OnUpdate()
        {
            if (!MainThreadSystem.InCity) return;
            var all = Plans.Outlines();
            if (all.Count == 0) return;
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
                Number(n, Split.Centre(p), (a, b) => Line(color, At(a), At(b), 2.5f));
            }

            void Line(Color col, float3 a, float3 b, float width)
            {
                if (math.distancesq(a.xz, b.xz) > 0.01f)
                    buffer.DrawLine(col, col, 0f, OverlayRenderSystem.StyleFlags.Projected, new Line3.Segment(a, b), width, new float2(1f, 1f));
            }
        }
    }
}
