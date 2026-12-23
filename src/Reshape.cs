using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>
    /// Moves road nodes and bends road segments in place, with Move It as the reference, but through the game's own pipeline:
    /// each changed segment gets a definition with itself as the original and its new course. The game then writes the new node
    /// positions and curves onto the existing entities (ApplyNetSystem), so ids stay, and validation, lanes and zone blocks follow.
    /// Same road type, so the game charges nothing, as with Move It.
    /// </summary>
    internal static class Reshape
    {
        private const float kMaxMove = 1000f;
        private static EntityManager EM => City.EM;
        private static bool Has<T>(Entity e) where T : unmanaged, IComponentData => EM.HasComponent<T>(e);
        private static T Get<T>(Entity e) where T : unmanaged, IComponentData => EM.GetComponentData<T>(e);

        // ---- tools ----

        public static Task<object> MoveNode(JObject a) => One(a, () =>
        {
            var n = City.Live(Fmt.Req(a, "id"));
            if (!Has<Node>(n)) throw new ToolError("This is not a road node. query_area lists them under nodes, get_entity of a segment gives start_node and end_node.");
            var to = Fmt.Pos(a);
            return new BuildOp { kind = OpKind.Reshape, moves = new Dictionary<Entity, float3> { [n] = Lift(n, to) }, bends = new Dictionary<Entity, Bezier4x3>() };
        });

        public static Task<object> MoveSegment(JObject a) => One(a, () =>
        {
            var e = City.Live(Fmt.Req(a, "id"));
            if (!Has<Edge>(e) || !Has<Curve>(e)) throw new ToolError("This is not a road segment.");
            bool straight = Fmt.B(a, "straight");
            int given = (a["through"] != null ? 1 : 0) + (a["shift"] != null ? 1 : 0) + (straight ? 1 : 0);
            if (given != 1) throw new ToolError("Give exactly one of \"through\", \"shift\" or \"straight\".");
            var d = Get<Edge>(e);
            var b = Get<Curve>(e).m_Bezier;
            var op = new BuildOp { kind = OpKind.Reshape, moves = new Dictionary<Entity, float3>(), bends = new Dictionary<Entity, Bezier4x3>() };
            if (straight) op.bends[e] = Straight(b.a, b.d);
            else if (a["through"] != null)
            {
                var p = Fmt.Pos(a["through"]);
                float span = math.distance(b.a.xz, b.d.xz);
                if (MathUtils.Distance(new Line2.Segment(b.a.xz, b.d.xz), p, out _) > span) throw new ToolError("\"through\" is too far from the segment: at most as far as the segment is long.");
                op.bends[e] = Through(b, p);
            }
            else
            {
                var s = Fmt.Pos(a["shift"]);
                if (math.length(s) > kMaxMove) throw new ToolError($"\"shift\" is at most {kMaxMove:0} m.");
                op.moves[d.m_Start] = Lift(d.m_Start, Get<Node>(d.m_Start).m_Position.xz + s);
                op.moves[d.m_End] = Lift(d.m_End, Get<Node>(d.m_End).m_Position.xz + s);
                var lift = new float3(s.x, 0f, s.y);
                op.bends[e] = new Bezier4x3(op.moves[d.m_Start], b.b + lift + new float3(0f, op.moves[d.m_Start].y - b.a.y, 0f), b.c + lift + new float3(0f, op.moves[d.m_End].y - b.d.y, 0f), op.moves[d.m_End]);
            }
            return op;
        });

        /// <summary>
        /// even_slope: existing segments that form one stretch of road get one ramp from its first node to its last. Only heights
        /// change: the nodes in between go up or down, the segments follow.
        /// </summary>
        public static async Task<object> Slope(JObject a)
        {
            List<Entity> nodes = null; double[] along = null, want = null; float[] before = null;
            var r = await One(a, () => Ramp(a, out nodes, out along, out want, out before));
            if (r is BuildResult b && b.ok && b.dry_run != true && nodes != null) await Reached(b, nodes, along, want, before);
            return r;
        }

        /// <summary>
        /// After an even_slope: the heights the nodes really have now. The first game test answered ok while nothing moved,
        /// so the answer gives the slope reached, and an error when the nodes did not go where asked.
        /// </summary>
        private static async Task Reached(BuildResult b, List<Entity> nodes, double[] along, double[] want, float[] before)
        {
            int start = await MainThreadSystem.City(() => UnityEngine.Time.frameCount);
            float[] now = null;
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(50);
                now = await MainThreadSystem.City(() => UnityEngine.Time.frameCount - start < 2 ? null : nodes.Select(n => EM.Exists(n) && !Has<Deleted>(n) ? Get<Node>(n).m_Position.y : float.NaN).ToArray());
                if (now != null) break;
            }
            if (now == null) return;
            if (Mod.Diagnostics)
                await MainThreadSystem.City(() =>
                {
                    for (int i = 0; i < nodes.Count; i++)
                        Mod.log.Info($"even_slope node {Fmt.Id(nodes[i])}: was {before[i]:0.00}, asked {want[i]:0.00}, now {now[i]:0.00}, elevation {(Has<Game.Net.Elevation>(nodes[i]) ? Get<Game.Net.Elevation>(nodes[i]).m_Elevation.ToString() : "none")}");
                    return 0;
                });
            int off = 0, gone = 0; float worst = 0;
            for (int i = 1; i < nodes.Count - 1; i++)
            {
                if (float.IsNaN(now[i])) { gone++; continue; }
                float d = math.abs(now[i] - (float)want[i]);
                if (d > 0.5f) { off++; worst = math.max(worst, d); }
            }
            double steepest = 0;
            for (int i = 1; i < nodes.Count; i++)
                if (!float.IsNaN(now[i]) && !float.IsNaN(now[i - 1]) && along[i] > along[i - 1])
                    steepest = System.Math.Max(steepest, System.Math.Abs(now[i] - now[i - 1]) / (along[i] - along[i - 1]) * 100);
            b.slope_percent = System.Math.Round(steepest, 1);
            if (off > 0 || gone > 0)
            {
                b.ok = false;
                (b.errors ?? (b.errors = new List<string>())).Add(gone > 0
                    ? $"{gone} of the nodes were replaced by the game; query the area again."
                    : $"{off} of {nodes.Count - 2} nodes did not reach the ramp (up to {worst:0.#} m off); the steepest piece is now {b.slope_percent}%. The change stays; undo_last takes it back.");
            }
        }

        private static BuildOp Ramp(JObject a, out List<Entity> nodesOut, out double[] alongOut, out double[] wantOut, out float[] beforeOut)
        {
            var ids = (a["ids"] as JArray)?.Select(x => (string)x).ToList();
            if (ids == null || ids.Count == 0 || ids.Count > 60) throw new ToolError("\"ids\" needs 1 to 60 segment ids.");
            var left = new List<Entity>();
            var seen = new Dictionary<Entity, int>();
            foreach (var id in ids)
            {
                var e = City.Live(id);
                if (!Has<Edge>(e) || !Has<Curve>(e)) throw new ToolError($"{id} is not a road segment.");
                if (left.Contains(e)) continue;
                left.Add(e);
                var d = Get<Edge>(e);
                foreach (var n in new[] { d.m_Start, d.m_End }) seen[n] = seen.TryGetValue(n, out int k) ? k + 1 : 1;
            }
            // One stretch: two nodes with one of the segments, every other node with two.
            var ends = new List<Entity>();
            foreach (var kv in seen)
            {
                if (kv.Value == 1) ends.Add(kv.Key);
                else if (kv.Value > 2) throw new ToolError($"The segments branch at {Fmt.Id(kv.Key)}. Give one stretch of road, without side roads.");
            }
            if (ends.Count != 2) throw new ToolError("The segments must form one stretch of road with two ends, each joined to the next.");
            // Along the stretch from the end that comes first in ids, so that the answer does not depend on entity numbers.
            var first = Get<Edge>(left[0]);
            var node = ends.Contains(first.m_Start) ? first.m_Start : ends.Contains(first.m_End) ? first.m_End : ends[0];
            var nodes = new List<Entity> { node };
            var order = new List<Entity>();
            var along = new List<double> { 0 };
            while (left.Count > 0)
            {
                int i = left.FindIndex(e => Get<Edge>(e).m_Start == node || Get<Edge>(e).m_End == node);
                if (i < 0) throw new ToolError("The segments must form one stretch of road, each joined to the next.");
                var d = Get<Edge>(left[i]);
                node = d.m_Start == node ? d.m_End : d.m_Start;
                along.Add(along[along.Count - 1] + MathUtils.Length(Get<Curve>(left[i]).m_Bezier.xz));
                nodes.Add(node);
                order.Add(left[i]);
                left.RemoveAt(i);
            }
            var given = new double?[nodes.Count];
            given[0] = Get<Node>(nodes[0]).m_Position.y;
            given[nodes.Count - 1] = Get<Node>(nodes[nodes.Count - 1]).m_Position.y;
            var y = Geo.EvenHeights(along.ToArray(), given);
            var op = new BuildOp { kind = OpKind.Reshape, moves = new Dictionary<Entity, float3>(), bends = new Dictionary<Entity, Bezier4x3>() };
            for (int i = 1; i < nodes.Count - 1; i++)
            {
                var p = Get<Node>(nodes[i]).m_Position;
                op.moves[nodes[i]] = new float3(p.x, (float)y[i], p.z);
            }
            for (int i = 0; i < order.Count; i++)
            {
                var b = Get<Curve>(order[i]).m_Bezier;
                bool forward = Get<Edge>(order[i]).m_Start == nodes[i];
                float from = (float)y[forward ? i : i + 1], to = (float)y[forward ? i + 1 : i];
                op.bends[order[i]] = new Bezier4x3(new float3(b.a.x, from, b.a.z), new float3(b.b.x, math.lerp(from, to, 1f / 3f), b.b.z), new float3(b.c.x, math.lerp(from, to, 2f / 3f), b.c.z), new float3(b.d.x, to, b.d.z));
            }
            nodesOut = nodes; alongOut = along.ToArray(); wantOut = y; beforeOut = nodes.Select(n => Get<Node>(n).m_Position.y).ToArray();
            return op;
        }

        private static async Task<object> One(JObject a, Func<BuildOp> make)
        {
            bool dry = Fmt.B(a, "dry_run");
            if (!dry) await Saves.BeforeWrite();
            var op = await MainThreadSystem.City(make);
            op.prepare = Check;
            op.dryRun = dry;
            var risk = await MainThreadSystem.City(() => AtRisk(op));
            var r = await Tools.Build(op);
            if (risk != null && r != null && (r.ok || dry)) (r.warnings ?? (r.warnings = new List<string>())).Add(risk);
            return r;
        }

        /// <summary>
        /// As in the game itself: zoning lies in cells along a road, and when the road moves, its cells are laid out again, so zoning
        /// and the zoned buildings on it can go. The owner chose to allow that, and to have it said before and after.
        /// </summary>
        internal static string AtRisk(BuildOp op)
        {
            int houses = 0, cells = 0;
            foreach (var e in Segments(op))
            {
                if (!EM.Exists(e)) continue;
                if (EM.HasBuffer<Game.Buildings.ConnectedBuilding>(e))
                    foreach (var c in EM.GetBuffer<Game.Buildings.ConnectedBuilding>(e, true))
                        if (EM.HasComponent<PrefabRef>(c.m_Building) && EM.HasComponent<SpawnableBuildingData>(EM.GetComponentData<PrefabRef>(c.m_Building).m_Prefab)) houses++;
                if (EM.HasBuffer<Game.Zones.SubBlock>(e))
                    foreach (var b in EM.GetBuffer<Game.Zones.SubBlock>(e, true))
                        if (EM.HasBuffer<Game.Zones.Cell>(b.m_SubBlock))
                            foreach (var cell in EM.GetBuffer<Game.Zones.Cell>(b.m_SubBlock, true))
                                if ((cell.m_State & Game.Zones.CellFlags.Visible) != 0 && cell.m_Zone.m_Index != 0) cells++;
            }
            if (houses == 0 && cells == 0) return null;
            return $"The moved roads carry {cells} zoned cells and {houses} zoned buildings. As in the game itself, moving a road lays out its zoning cells again: " +
                "zoning and zoned buildings next to it can be lost, and undo puts back only the road, not them. Tell the player before you move it.";
        }

        /// <summary>The new place of a node: same height above the ground as now, so bridges stay bridges.</summary>
        private static float3 Lift(Entity node, float2 to)
        {
            var now = Get<Node>(node).m_Position;
            if (math.distance(now.xz, to) > kMaxMove) throw new ToolError($"A node moves at most {kMaxMove:0} m at a time.");
            return new float3(to.x, City.Ground(to) + now.y - City.Ground(now.xz), to.y);
        }

        /// <summary>Refuses what the game would build wrongly or what is not a plain road. Runs on the main thread just before the op.</summary>
        private static void Check(BuildOp op)
        {
            foreach (var n in op.moves.Keys)
            {
                if (!EM.Exists(n) || Has<Deleted>(n)) throw new ToolError($"{Fmt.Id(n)} no longer exists. Query the area again.");
                if (Has<Owner>(n)) throw new ToolError($"{Fmt.Id(n)} belongs to a building or a junction asset; move that instead.");
                if (Has<Fixed>(n)) throw new ToolError($"{Fmt.Id(n)} is part of a fixed road piece, such as a bridge or tunnel entrance, and cannot be moved on its own.");
                if (Ends(n).Count == 0) throw new ToolError($"{Fmt.Id(n)} has no road segments.");
            }
            foreach (var e in Segments(op))
            {
                if (!EM.Exists(e) || Has<Deleted>(e)) throw new ToolError($"{Fmt.Id(e)} no longer exists. Query the area again.");
                if (Has<Owner>(e)) throw new ToolError($"{Fmt.Id(e)} belongs to a building; move the building instead.");
                if (Has<Fixed>(e)) throw new ToolError($"{Fmt.Id(e)} is a fixed road piece, such as a bridge span, and cannot be reshaped.");
            }
        }

        // ---- definitions ----

        /// <summary>The segments that start or end at a node, not those that only touch it.</summary>
        private static List<Entity> Ends(Entity node)
        {
            var r = new List<Entity>();
            if (!EM.HasBuffer<ConnectedEdge>(node)) return r;
            foreach (var c in EM.GetBuffer<ConnectedEdge>(node, true))
            {
                var d = Get<Edge>(c.m_Edge);
                if (d.m_Start == node || d.m_End == node) r.Add(c.m_Edge);
            }
            return r;
        }

        /// <summary>Every segment that changes: those that were asked for and all that end at a moved node.</summary>
        internal static List<Entity> Segments(BuildOp op)
        {
            var all = new List<Entity>(op.bends.Keys);
            foreach (var n in op.moves.Keys) foreach (var e in Ends(n)) if (!all.Contains(e)) all.Add(e);
            return all;
        }

        /// <summary>The new curve of a segment.</summary>
        internal static Bezier4x3 NewCurve(BuildOp op, Entity e)
        {
            if (op.bends.TryGetValue(e, out var given)) return given;
            var d = Get<Edge>(e);
            var b = Get<Curve>(e).m_Bezier;
            var a = op.moves.TryGetValue(d.m_Start, out var s) ? s : b.a;
            var z = op.moves.TryGetValue(d.m_End, out var t) ? t : b.d;
            if (IsStraight(b)) return Straight(a, z);
            // As Move It does: the control point next to a moved end moves with it, so the far end keeps its direction.
            return new Bezier4x3(a, b.b + (a - b.a), b.c + (z - b.d), z);
        }

        internal static bool IsStraight(Bezier4x3 b)
        {
            var l = new Line2.Segment(b.a.xz, b.d.xz);
            return MathUtils.Distance(l, b.b.xz, out _) < 0.5f && MathUtils.Distance(l, b.c.xz, out _) < 0.5f;
        }

        internal static Bezier4x3 Straight(float3 a, float3 d) => new Bezier4x3(a, math.lerp(a, d, 1f / 3f), math.lerp(a, d, 2f / 3f), d);

        /// <summary>A curve with the same ends that passes through p half way.</summary>
        internal static Bezier4x3 Through(Bezier4x3 b, float2 p)
        {
            float2 q = 2f * p - (b.a.xz + b.d.xz) * 0.5f; // control point of the matching quadratic curve
            float2 bb = b.a.xz + (q - b.a.xz) * (2f / 3f), cc = b.d.xz + (q - b.d.xz) * (2f / 3f);
            return new Bezier4x3(b.a, new float3(bb.x, math.lerp(b.a.y, b.d.y, 1f / 3f), bb.y), new float3(cc.x, math.lerp(b.a.y, b.d.y, 2f / 3f), cc.y), b.d);
        }

        /// <summary>
        /// A node or segment that goes up or down against the ground needs its Elevation to say so. For an existing road the game takes the
        /// Elevation from the road as it is (GenerateNodesSystem, GenerateEdgesSystem), not from the definition, and a road without one stays
        /// on the ground (seen in the game on 2026-12-23: even_slope moved no node). So the roads get theirs here, before the preview;
        /// PutBack restores it when the op is not applied.
        /// </summary>
        private static void Elevate(EntityManager em, BuildOp op)
        {
            void Set(Entity e, float2 want)
            {
                bool has = em.HasComponent<Game.Net.Elevation>(e);
                float2 now = has ? em.GetComponentData<Game.Net.Elevation>(e).m_Elevation : default;
                if (math.all(math.abs(now - want) < 0.05f)) return;
                if (op.elevBefore == null) op.elevBefore = new Dictionary<Entity, float2?>();
                if (!op.elevBefore.ContainsKey(e)) op.elevBefore[e] = has ? now : (float2?)null;
                if (math.all(math.abs(want) < 0.05f)) { if (has) em.RemoveComponent<Game.Net.Elevation>(e); }
                else if (has) em.SetComponentData(e, new Game.Net.Elevation(want));
                else em.AddComponentData(e, new Game.Net.Elevation(want));
            }
            foreach (var kv in op.moves)
            {
                if (!em.Exists(kv.Key)) continue;
                float lift = kv.Value.y - City.Ground(kv.Value.xz);
                var old = em.HasComponent<Game.Net.Elevation>(kv.Key) ? em.GetComponentData<Game.Net.Elevation>(kv.Key).m_Elevation : default;
                // A plain move keeps the height above the ground: nothing to change then.
                if (math.abs(lift - math.cmax(old)) > 0.3f && math.abs(lift - math.cmin(old)) > 0.3f) Set(kv.Key, new float2(lift));
            }
            if (op.elevBefore == null) return; // no node changes its height against the ground
            foreach (var e in Segments(op))
            {
                if (!em.Exists(e) || !op.bends.TryGetValue(e, out var b)) continue;
                Set(e, new float2(b.b.y - City.Ground(b.b.xz), b.c.y - City.Ground(b.c.xz)));
            }
        }

        /// <summary>After an op that was not applied (dry run, refused, stopped): the roads get back the Elevation they had.</summary>
        internal static void PutBack(BuildOp op)
        {
            var em = City.EM;
            foreach (var kv in op.elevBefore)
            {
                if (!em.Exists(kv.Key)) continue;
                bool has = em.HasComponent<Game.Net.Elevation>(kv.Key);
                if (kv.Value == null) { if (has) em.RemoveComponent<Game.Net.Elevation>(kv.Key); }
                else if (has) em.SetComponentData(kv.Key, new Game.Net.Elevation(kv.Value.Value));
                else em.AddComponentData(kv.Key, new Game.Net.Elevation(kv.Value.Value));
            }
            op.elevBefore = null;
        }

        /// <summary>Writes one definition per changed segment, the same way the game's replace tool does for an existing segment.</summary>
        internal static void Emit(EntityManager em, EntityCommandBuffer cb, BuildOp op)
        {
            Elevate(em, op);
            foreach (var e in Segments(op))
            {
                var d = em.GetComponentData<Edge>(e);
                var curve = NewCurve(op, e);
                var c = new CreationDefinition { m_Original = e, m_Prefab = em.GetComponentData<PrefabRef>(e).m_Prefab, m_Flags = CreationFlags.Align | CreationFlags.SubElevation };
                var course = new NetCourse
                {
                    m_Curve = curve,
                    m_Length = MathUtils.Length(curve),
                    m_FixedIndex = -1,
                    m_StartPosition = Pos(em, d.m_Start, curve.a, NetUtils.GetNodeRotation(MathUtils.StartTangent(curve)), 0f, CoursePosFlags.IsFirst),
                    m_EndPosition = Pos(em, d.m_End, curve.d, NetUtils.GetNodeRotation(MathUtils.EndTangent(curve)), 1f, CoursePosFlags.IsLast)
                };
                var def = cb.CreateEntity();
                cb.AddComponent(def, c);
                cb.AddComponent(def, default(Updated));
                cb.AddComponent(def, course);
            }
        }

        private static CoursePos Pos(EntityManager em, Entity node, float3 at, quaternion rotation, float delta, CoursePosFlags flags)
        {
            var p = new CoursePos { m_Entity = node, m_Position = at, m_Rotation = rotation, m_CourseDelta = delta, m_Flags = flags };
            if (em.HasComponent<Game.Net.Elevation>(node)) p.m_Elevation = em.GetComponentData<Game.Net.Elevation>(node).m_Elevation;
            return p;
        }
    }
}
