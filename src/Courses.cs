using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    /// <summary>One new road with its exact curve in the world. Traffic of a one-way road runs from the start to the end.</summary>
    public sealed class Course
    {
        public Entity prefab;
        public Bezier4x3 curve;
        /// <summary>Existing nodes that it ends on, or Null. Roads of one step join where their nodes are at the same place.</summary>
        public Entity from, to;
        /// <summary>Where its nodes are, when the road ends beside them: lanes that run straight on where a road parts or gets a lane more.</summary>
        public float3? nodeA, nodeB;
        public float3 A => nodeA ?? curve.a;
        public float3 B => nodeB ?? curve.d;
        public CompositionFlags upgrades;
        /// <summary>null: the heights of the curve count exactly. Otherwise metres above the ground at both ends, and the road follows the
        /// ground between them as the player's own do.</summary>
        public float2? elevation;
        /// <summary>Which road and piece of a plan it is, with a tab between them, for the records of a test.</summary>
        public string name;
        /// <summary>For a road that undo builds again: the one that it stands for, and whether that was the agent's.</summary>
        internal Heirs.Id? was;
        public bool made;
    }

    /// <summary>
    /// Builds roads whose curves and heights the mod worked out, all in one preview, and in the same step takes away the roads they replace.
    /// They are definitions as the game's own tools write them, so prices, checks, bridges, cuttings and joins are the game's.
    /// </summary>
    internal static class Courses
    {
        private static EntityManager EM => City.EM;

        public static void Emit(EntityManager em, EntityCommandBuffer cb, BuildOp op)
        {
            if (op.entities != null && op.entities.Count > 0) new Bulldozer(em, cb).Run(op.entities);
            var random = new Unity.Mathematics.Random((uint)Environment.TickCount | 1u);
            foreach (var c in op.courses)
            {
                float limit = em.HasComponent<NetGeometryData>(c.prefab) ? em.GetComponentData<NetGeometryData>(c.prefab).m_ElevationLimit : 4f;
                // The game lets a road follow the ground between its ends. A start at or over the elevation limit makes the line between the
                // ends the lowest it may go, an end at or under minus the limit makes it the highest (CourseSplitSystem.CourseHeightData).
                // Both together keep it exactly on that line. The game then works out the real elevation from the ground (CalculateElevation).
                // SubElevation is what the game's road tool sets: without it the new roads cost nothing (GenerateEdgesSystem, CostSystem; R's run on 2026-12-24).
                var def = cb.CreateEntity();
                cb.AddComponent(def, new CreationDefinition { m_Prefab = c.prefab, m_RandomSeed = random.NextInt(), m_Flags = op.free ? 0 : CreationFlags.SubElevation });
                cb.AddComponent(def, default(Updated));
                cb.AddComponent(def, new NetCourse
                {
                    m_Curve = c.curve, m_Length = MathUtils.Length(c.curve), m_FixedIndex = -1,
                    m_StartPosition = new CoursePos { m_Entity = c.from, m_Position = c.A, m_Rotation = NetUtils.GetNodeRotation(MathUtils.StartTangent(c.curve)), m_Elevation = c.elevation?.x ?? limit, m_CourseDelta = 0f, m_ParentMesh = -1, m_Flags = CoursePosFlags.IsFirst },
                    m_EndPosition = new CoursePos { m_Entity = c.to, m_Position = c.B, m_Rotation = NetUtils.GetNodeRotation(MathUtils.EndTangent(c.curve)), m_Elevation = c.elevation?.y ?? -limit, m_CourseDelta = 1f, m_ParentMesh = -1, m_Flags = CoursePosFlags.IsLast }
                });
                if (c.upgrades != default(CompositionFlags)) cb.AddComponent(def, new Upgraded { m_Flags = c.upgrades });
            }
        }

        public static bool Alive(Entity e) => e != Entity.Null && EM.Exists(e) && !EM.HasComponent<Deleted>(e) && !EM.HasComponent<Temp>(e);

        /// <summary>The roads that end at a node, without those that only touch it.</summary>
        public static List<Entity> Ends(Entity node)
        {
            var r = new List<Entity>();
            if (!EM.HasBuffer<ConnectedEdge>(node)) return r;
            foreach (var c in EM.GetBuffer<ConnectedEdge>(node, true))
            {
                if (!Alive(c.m_Edge)) continue;
                var d = EM.GetComponentData<Edge>(c.m_Edge);
                if (d.m_Start == node || d.m_End == node) r.Add(c.m_Edge);
            }
            return r;
        }

        /// <summary>The road node at a place, or Null.</summary>
        public static Entity NodeAt(float3 p, float within = 1f)
        {
            Entity best = Entity.Null;
            using (var near = City.Nets(new Bounds2(p.xz - within, p.xz + within)))
                foreach (var e in near)
                {
                    if (!Alive(e) || !EM.HasComponent<Edge>(e) || EM.HasComponent<Owner>(e) || !EM.HasComponent<RoadData>(EM.GetComponentData<PrefabRef>(e).m_Prefab)) continue;
                    var d = EM.GetComponentData<Edge>(e);
                    foreach (var n in new[] { d.m_Start, d.m_End })
                    {
                        float x = math.distance(EM.GetComponentData<Node>(n).m_Position, p);
                        if (x < within) { within = x; best = n; }
                    }
                }
            return best;
        }

        /// <summary>
        /// After a build: how far the nodes are from the heights that were asked for, in metres, from the game's own nodes. lost: ends without a node.
        /// </summary>
        public static async System.Threading.Tasks.Task<(float off, int lost)> Reached(List<Course> built)
        {
            int start = await MainThreadSystem.City(() => UnityEngine.Time.frameCount);
            for (int i = 0; i < 40; i++)
            {
                await System.Threading.Tasks.Task.Delay(50);
                if (await MainThreadSystem.City(() => UnityEngine.Time.frameCount - start >= 3)) break;
            }
            return await MainThreadSystem.City(() =>
            {
                float off = 0f; int lost = 0;
                foreach (var c in built)
                    foreach (var p in new[] { c.A, c.B })
                    {
                        var n = NodeAt(p, 18f);
                        var at = n == Entity.Null ? default : EM.GetComponentData<Node>(n).m_Position;
                        if (n == Entity.Null || math.distance(at.xz, p.xz) > (c.nodeA != null || c.nodeB != null ? 8f : 3f)) { lost++; continue; }
                        off = math.max(off, math.abs(at.y - p.y));
                        if (Mod.Diagnostics) Mod.log.Info($"height at {p.x:0},{p.z:0} ({Fmt.Id(n)}): asked {p.y:0.00}, now {at.y:0.00}");
                    }
                return (off, lost);
            });
        }

        /// <summary>A road as it is now, so that it can be built again.</summary>
        public static Course Of(Entity e) => new Course
        {
            prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab, curve = EM.GetComponentData<Curve>(e).m_Bezier,
            upgrades = EM.HasComponent<Upgraded>(e) ? EM.GetComponentData<Upgraded>(e).m_Flags : default,
            nodeA = EM.GetComponentData<Node>(EM.GetComponentData<Edge>(e).m_Start).m_Position, nodeB = EM.GetComponentData<Node>(EM.GetComponentData<Edge>(e).m_End).m_Position,
            elevation = new float2(Above(EM.GetComponentData<Edge>(e).m_Start), Above(EM.GetComponentData<Edge>(e).m_End)),
            was = Restore.Who(e), made = Older.IsMade(e)
        };

        private static float Above(Entity node) => EM.HasComponent<Elevation>(node) ? math.csum(EM.GetComponentData<Elevation>(node).m_Elevation) / 2f : 0f;

        /// <summary>The op that builds removed roads again, joined to what is left at their ends.</summary>
        public static BuildOp Again(List<Course> old) => new BuildOp
        {
            kind = OpKind.Courses, brief = true, free = true,
            prepare = op => op.courses = old.Select(c => new Course { prefab = c.prefab, curve = c.curve, upgrades = c.upgrades, elevation = c.elevation, nodeA = c.nodeA, nodeB = c.nodeB, was = c.was, made = c.made, from = NodeAt(c.A, 2.5f), to = NodeAt(c.B, 2.5f) }).ToList()
        };
    }

    /// <summary>What the tools for highways need to know about a road type.</summary>
    internal sealed class RoadKind
    {
        public Entity entity;
        public string name;
        public bool road, highway, oneway;
        public int lanes;
        public float width, slope, above, below;

        private static readonly Dictionary<Entity, RoadKind> s_Known = new Dictionary<Entity, RoadKind>();

        public static RoadKind Of(Entity prefab)
        {
            var em = City.EM;
            if (s_Known.TryGetValue(prefab, out var known) && known.name == City.PrefabName(prefab)) return known;
            var k = new RoadKind { entity = prefab, name = City.PrefabName(prefab), road = em.HasComponent<RoadData>(prefab), width = 8f, slope = 0.1f, above = 5f, below = -1f };
            if (k.road)
            {
                var f = em.GetComponentData<RoadData>(prefab).m_Flags;
                k.highway = (f & Game.Prefabs.RoadFlags.UseHighwayRules) != 0;
                k.oneway = (f & (Game.Prefabs.RoadFlags.DefaultIsForward | Game.Prefabs.RoadFlags.DefaultIsBackward)) != 0;
            }
            if (em.HasComponent<NetGeometryData>(prefab))
            {
                var g = em.GetComponentData<NetGeometryData>(prefab);
                k.width = g.m_DefaultWidth; k.slope = g.m_MaxSlopeSteepness;
                k.above = math.max(g.m_DefaultHeightRange.max, g.m_ElevatedHeightRange.max); k.below = math.min(g.m_DefaultHeightRange.min, g.m_ElevatedHeightRange.min);
            }
            // Roads have no DefaultNetLane (it read as 0 lanes for every road in the game, 2026-12-24), so the lanes are counted in their parts.
            if (em.HasBuffer<NetGeometrySection>(prefab))
            {
                var sys = AgentToolSystem.Instance;
                using (var parts = new NativeList<NetCompositionPiece>(32, Allocator.Temp))
                {
                    NetCompositionHelpers.GetCompositionPieces(parts, em.GetBuffer<NetGeometrySection>(prefab, true).AsNativeArray(), default, sys.GetBufferLookup<NetSubSection>(true), sys.GetBufferLookup<NetSectionPiece>(true));
                    foreach (var p in parts.AsArray())
                        if (em.HasBuffer<NetPieceLane>(p.m_Piece))
                            foreach (var l in em.GetBuffer<NetPieceLane>(p.m_Piece, true))
                            {
                                var f = l.m_ExtraFlags | (em.HasComponent<NetLaneData>(l.m_Lane) ? em.GetComponentData<NetLaneData>(l.m_Lane).m_Flags : 0);
                                if ((f & LaneFlags.Road) != 0 && (f & (LaneFlags.Master | LaneFlags.BicyclesOnly)) == 0) k.lanes++;
                            }
                }
            }
            if (k.lanes == 0 && k.highway) { var m = System.Text.RegularExpressions.Regex.Match(k.name ?? "", @"(\d+) lane"); if (m.Success) k.lanes = int.Parse(m.Groups[1].Value); }
            s_Known[prefab] = k;
            return k;
        }
    }

    /// <summary>An existing highway around a place on it: both carriageways, followed along the way as far as needed.</summary>
    internal sealed class Mainline
    {
        /// <summary>One carriageway, or the whole of a two-way highway. forward: its traffic runs along dir.</summary>
        public sealed class Way { public Entity edge; public bool forward; public float t; public RoadKind kind; public float3 at; }

        public Way mine, twin; // twin: null for a two-way highway
        public float2 centre, dir;
        public IEnumerable<Way> Ways { get { yield return mine; if (twin != null) yield return twin; } }

        /// <summary>Between the middles of the two carriageways, 0 for a two-way highway.</summary>
        public float Gap => twin == null ? 0f : math.distance(mine.at.xz, twin.at.xz);

        private static EntityManager EM => City.EM;
        private static Bezier4x3 CurveOf(Entity e) => EM.GetComponentData<Curve>(e).m_Bezier;

        public static Mainline Find(string id, float t)
        {
            var e = City.Live(id);
            if (!EM.HasComponent<Edge>(e) || !EM.HasComponent<Curve>(e)) throw new ToolError($"{id} is not a road segment.");
            if (EM.HasComponent<Owner>(e)) throw new ToolError($"{id} is part of a building.");
            var kind = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab);
            if (!kind.highway) throw new ToolError($"{id} is a {kind.name}, not a highway. Give a highway segment.");
            var c = CurveOf(e);
            var m = new Mainline { mine = new Way { edge = e, forward = true, t = t, kind = kind, at = MathUtils.Position(c, t) }, dir = Layout.Tangent(c, t) };
            m.centre = m.mine.at.xz;
            if (!kind.oneway) return m;
            m.twin = Opposite(m.mine.at, m.dir) ?? throw new ToolError($"No carriageway in the other direction within 70 m of {id}. An interchange needs both; build the other one first.");
            m.centre = (m.mine.at.xz + m.twin.at.xz) / 2f;
            return m;
        }

        /// <summary>The nearest one-way highway beside a place, with traffic the other way.</summary>
        public static Way Opposite(float3 at, float2 dir)
        {
            Way best = null;
            float near = 70f;
            using (var all = City.Nets(new Bounds2(at.xz - near, at.xz + near)))
                foreach (var e in all)
                {
                    if (!Courses.Alive(e) || !EM.HasComponent<Edge>(e) || EM.HasComponent<Owner>(e)) continue;
                    var c = CurveOf(e);
                    float d = MathUtils.Distance(c.xz, at.xz, out float t);
                    if (d >= near || d < 1f) continue;
                    var k = RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab);
                    if (!k.highway || !k.oneway || math.dot(Layout.Tangent(c, t), dir) > -0.94f) continue;
                    var p = MathUtils.Position(c, t);
                    if (math.abs(math.dot(p.xz - at.xz, dir)) > 10f || math.abs(p.y - at.y) > 6f) continue; // beside it, and not a ramp passing over
                    near = d;
                    best = new Way { edge = e, forward = false, t = t, kind = k, at = p };
                }
            return best;
        }

        /// <summary>Where a carriageway is cut: the segment and the place on it, or the node where it ends.</summary>
        public sealed class Cut
        {
            public List<Entity> gone = new List<Entity>();
            public float3 at;
            /// <summary>The way away from the interchange.</summary>
            public float2 away;
            public Entity node; // the node that stays, or Null when nothing goes on from here
            public float along;
            public bool open;   // the highway ends here
            public string why;
        }

        /// <summary>
        /// Follows a carriageway from the centre along way (dir or against it), to the first node that is at least so far along that
        /// direction: only whole segments are replaced. A junction or ramp before that stops it, and the text why says where.
        /// </summary>
        public Cut Follow(Way w, float2 way, float far)
        {
            var cut = new Cut();
            var e = w.edge;
            bool up = math.dot(Layout.Tangent(CurveOf(e), w.t), way) > 0f; // along the curve's own direction
            for (int guard = 0; guard < 60; guard++)
            {
                var c = CurveOf(e);
                cut.gone.Add(e);
                var node = up ? EM.GetComponentData<Edge>(e).m_End : EM.GetComponentData<Edge>(e).m_Start;
                cut.at = EM.GetComponentData<Node>(node).m_Position;
                cut.away = Layout.Tangent(c, up ? 1f : 0f) * (up ? 1f : -1f);
                cut.along = math.dot(cut.at.xz - centre, way);
                if (EM.HasComponent<Game.Net.OutsideConnection>(node)) { cut.why = $"the edge of the map is too near, {cut.along:0} m from the middle (free highway needed: {far:0} m)"; return cut; }
                var next = Courses.Ends(node);
                if (next.Count == 1) { cut.open = true; return cut; }
                if (cut.along >= far) { cut.node = node; return cut; }
                if (next.Count > 2) { cut.why = $"a ramp or junction at {cut.at.x:0},{cut.at.z:0}, {cut.along:0} m from the middle, is in the way (free highway needed: {far:0} m)"; return cut; }
                e = next[0] == e ? next[1] : next[0];
                if (!RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab).highway || EM.HasComponent<Owner>(e)) { cut.why = $"the highway turns into another road at {cut.at.x:0},{cut.at.z:0}"; return cut; }
                up = EM.GetComponentData<Edge>(e).m_Start == node;
            }
            cut.why = "the highway is cut into too many pieces here";
            return cut;
        }

        /// <summary>The highway so many metres further along (or back, when negative), or null when it ends or branches before that.</summary>
        public Mainline Shifted(float by)
        {
            var e = mine.edge; float t = mine.t; bool up = by > 0f; float left = math.abs(by);
            for (int guard = 0; guard < 60; guard++)
            {
                var c = CurveOf(e); float length = MathUtils.Length(c.xz), here = (up ? 1f - t : t) * length;
                if (left <= here) { t += (up ? 1f : -1f) * left / math.max(1f, length); try { return Find(Fmt.Id(e), math.saturate(t)); } catch (ToolError) { return null; } }
                left -= here;
                var node = up ? EM.GetComponentData<Edge>(e).m_End : EM.GetComponentData<Edge>(e).m_Start;
                var next = Courses.Ends(node);
                if (next.Count != 2) return null;
                e = next[0] == e ? next[1] : next[0];
                if (EM.HasComponent<Owner>(e) || !RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab).highway) return null;
                up = EM.GetComponentData<Edge>(e).m_Start == node; t = up ? 0f : 1f;
            }
            return null;
        }

        /// <summary>The height of a carriageway so far along a direction, or null when it does not reach so far.</summary>
        public float? HeightAt(Way w, float2 way, float far)
        {
            var c = Follow(w, way, far);
            if (c.why != null) return null;
            if (c.along < far) return c.at.y;
            var curve = CurveOf(c.gone[c.gone.Count - 1]);
            MathUtils.Distance(curve.xz, w.at.xz + way * far, out float t);
            return MathUtils.Position(curve, t).y;
        }
    }

    /// <summary>What is on the land where a road is to go.</summary>
    internal static class Site
    {
        private static EntityManager EM => City.EM;

        /// <summary>The surface of the water there, or null on land.</summary>
        public static float? Water(float2 p) { float d = City.WaterDepth(p); return d > 0.3f ? City.Ground(p) + d : (float?)null; }

        /// <summary>
        /// The ground and the water of a rectangle, copied in small portions: then a plan can be worked out beside the game, which goes on
        /// meanwhile. cell: metres from one height to the next, more where the rectangle is large. Its roads and houses are still to be added.
        /// </summary>
        public static async Task<Fit.Land> Copy(float2 lo, float2 hi, float cell)
        {
            cell = math.max(cell, math.cmax(hi - lo) / 900f); int w = (int)math.ceil((hi.x - lo.x) / cell) + 1, h = (int)math.ceil((hi.y - lo.y) / cell) + 1;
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
            return new Fit.Land
            {
                ground = p => { var i = corners(p); var f = math.saturate((p - lo) / cell - math.clamp(math.floor((p - lo) / cell), 0f, new float2(w - 2, h - 2))); return math.lerp(math.lerp(ground[i.x], ground[i.y], f.x), math.lerp(ground[i.z], ground[i.w], f.x), f.y); },
                water = p => { var i = corners(p); float s = math.max(math.max(surface[i.x], surface[i.y]), math.max(surface[i.z], surface[i.w])); return s == float.MinValue ? (float?)null : s; }
            };
        }

        /// <summary>Existing roads and tracks in a rectangle that are not among those left out.</summary>
        public static List<(Entity e, Bezier4x3 curve, Bounds1 body, float width)> Roads(Bounds2 b, ICollection<Entity> without)
        {
            var r = new List<(Entity, Bezier4x3, Bounds1, float)>();
            using (var near = City.Nets(b))
                foreach (var e in near)
                {
                    if (!Courses.Alive(e) || !EM.HasComponent<Edge>(e) || without.Contains(e)) continue;
                    var prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab;
                    if (!EM.HasComponent<RoadData>(prefab) && !EM.HasComponent<TrackData>(prefab)) continue;
                    if (Clear.Body(e, out var c, out var body, out float width)) r.Add((e, c, body, width));
                }
            return r;
        }

        /// <summary>The first existing road that a new one would meet at about the same height, or Null.</summary>
        public static Entity Meets(Bezier4x3 c, float width, float2 skip, List<(Entity e, Bezier4x3 curve, Bounds1 body, float width)> roads, out float3 at)
        {
            at = default;
            float length = MathUtils.Length(c.xz);
            int n = math.max(2, (int)(length / 6f));
            foreach (var r in roads)
            {
                float reach = (width + r.width) / 2f;
                if (!MathUtils.Intersect(MathUtils.Expand(MathUtils.Bounds(c.xz), reach), MathUtils.Bounds(r.curve.xz))) continue;
                for (int i = 0; i <= n; i++)
                {
                    float s = length * i / n;
                    if (s < skip.x || length - s < skip.y) continue; // near the node where it joins the old highway
                    var p = MathUtils.Position(c, i / (float)n);
                    if (MathUtils.Distance(r.curve.xz, p.xz, out float t) < reach && math.abs(MathUtils.Position(r.curve, t).y - p.y) < 5f) { at = p; return r.e; }
                }
            }
            return Entity.Null;
        }
    }
}
