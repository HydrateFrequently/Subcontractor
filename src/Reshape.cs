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

        /// <summary>Writes one definition per changed segment, the same way the game's replace tool does for an existing segment.</summary>
        internal static void Emit(EntityManager em, EntityCommandBuffer cb, BuildOp op)
        {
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
