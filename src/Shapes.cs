using System;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Prefabs;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// build_shape: a circle, a polygon or a spiral ramp of roads in one call. The method is that of Mert's ToolBox by Flashbond
    /// (MIT licence, see NOTICE.md): the roads are worked out as the sub-roads of one stamp prefab that this mod makes while the
    /// game runs, and the stamp is placed as the game places a ready-made interchange. Roads of a stamp keep the exact heights they
    /// are given, which roads built point by point do not, and after placing they are the city's own roads. The circle and spiral
    /// curves are adapted from ShapeToolSystem.BuildShapeSubNets and HelixToolSystem.BuildHelixSubNets.
    /// </summary>
    internal static class Shapes
    {
        private const string kName = "Subcontractor.Shape";
        public const string Name = kName;
        private static AssetStampPrefab s_Stamp;

        /// <summary>The one stamp prefab, made at first use and never while the game loads. Nothing in a save refers to it.</summary>
        private static AssetStampPrefab Stamp()
        {
            if (s_Stamp != null) return s_Stamp;
            var stamp = UnityEngine.ScriptableObject.CreateInstance<AssetStampPrefab>();
            stamp.name = kName;
            stamp.AddComponent<ObjectSubNets>();
            stamp.AddComponent<PlaceableObject>();
            stamp.AddComponent<PlaceableNet>();
            City.Sys<PrefabSystem>().AddPrefab(stamp);
            return s_Stamp = stamp;
        }

        /// <summary>The prefab has its size and roads: the game fills them in a frame or two after a change.</summary>
        private static bool Ready(Entity e, int roads)
        {
            var em = City.EM;
            return e != Entity.Null && em.Exists(e) && em.HasComponent<ObjectGeometryData>(e) && em.GetComponentData<ObjectGeometryData>(e).m_Size.x > 0.1f
                && em.HasBuffer<Game.Prefabs.SubNet>(e) && em.GetBuffer<Game.Prefabs.SubNet>(e, true).Length == roads;
        }

        private static ObjectSubNetInfo Road(NetPrefab prefab, Bezier4x3 curve, int from, int to, bool reverse) => new ObjectSubNetInfo
        {
            m_NetPrefab = prefab,
            m_BezierCurve = reverse ? new Bezier4x3(curve.d, curve.c, curve.b, curve.a) : curve,
            m_NodeIndex = reverse ? new int2(to, from) : new int2(from, to),
            m_ParentMesh = new int2(-1, -1)
        };

        /// <summary>A ring of arcs, or with turns and rise a spiral that climbs evenly and is open at both ends.</summary>
        private static ObjectSubNetInfo[] Arcs(NetPrefab prefab, float radius, int pieces, float turns, float height, float rise, bool clockwise)
        {
            bool ring = rise == 0f;
            float step = math.PI * 2f * turns / pieces, handle = (float)Geo.ArcHandle(radius, step);
            var r = new ObjectSubNetInfo[pieces];
            for (int i = 0; i < pieces; i++)
            {
                float a = i * step, b = (i + 1) * step;
                float3 p = new float3(math.cos(a) * radius, height + rise * i / pieces, math.sin(a) * radius), q = new float3(math.cos(b) * radius, height + rise * (i + 1) / pieces, math.sin(b) * radius);
                float3 tp = new float3(-math.sin(a), 0f, math.cos(a)), tq = new float3(-math.sin(b), 0f, math.cos(b));
                float3 c1 = p + tp * handle, c2 = q - tq * handle;
                c1.y = math.lerp(p.y, q.y, 1f / 3f); c2.y = math.lerp(p.y, q.y, 2f / 3f);
                // Seen from above with x east and z north, growing angles turn anticlockwise. A one-way road runs along its curve.
                r[i] = Road(prefab, new Bezier4x3(p, c1, c2, q), i, ring ? (i + 1) % pieces : i + 1, clockwise);
            }
            return r;
        }

        private static ObjectSubNetInfo[] Polygon(NetPrefab prefab, float radius, int sides, float height, bool clockwise)
        {
            var r = new ObjectSubNetInfo[sides];
            float step = math.PI * 2f / sides;
            for (int i = 0; i < sides; i++)
            {
                float a = i * step + math.PI / 2f, b = a + step; // the first corner points north
                float3 p = new float3(math.cos(a) * radius, height, math.sin(a) * radius), q = new float3(math.cos(b) * radius, height, math.sin(b) * radius);
                r[i] = Road(prefab, Game.Net.NetUtils.StraightCurve(p, q), i, (i + 1) % sides, clockwise);
            }
            return r;
        }

        public static async Task<object> Build(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            string shape = Fmt.S(a, "shape", "circle");
            float radius = Fmt.In(a, "radius", 8f, 1000f), height = Fmt.In(a, "elevation", -200f, 200f, 0f), rise = Fmt.In(a, "rise", -300f, 300f, 0f), turns = Fmt.In(a, "turns", 0.25f, 10f, 1f);
            bool clockwise = Fmt.B(a, "clockwise");
            var at = Fmt.Pos(a);
            if (shape != "circle" && shape != "polygon" && shape != "spiral") throw new ToolError("\"shape\" is circle, polygon or spiral.");
            if (shape == "spiral" && math.abs(rise) < 1f) throw new ToolError("A spiral needs \"rise\": how many metres it climbs from its start to its end.");
            if (shape != "spiral") { rise = 0f; turns = 1f; }
            int roads = 0;
            Entity entity = Entity.Null;
            // One shape at a time, from here until it is built: all calls share one stamp, and a second one would change it under the first.
            await s_One.WaitAsync(Work.Token);
            try
            {
            await MainThreadSystem.City<object>(() =>
            {
                var found = City.Find(Fmt.Req(a, "prefab"), "road", "track", "path");
                var prefabs = City.Sys<PrefabSystem>();
                if (!prefabs.TryGetPrefab<NetPrefab>(found.entity, out var net)) throw new ToolError($"\"{found.name}\" cannot be built as a network.");
                float width = City.EM.HasComponent<NetGeometryData>(found.entity) ? City.EM.GetComponentData<NetGeometryData>(found.entity).m_DefaultWidth : 8f;
                if (radius < width) throw new ToolError($"The radius is to the middle of the road and must be at least its width, {width:0} m.");
                ObjectSubNetInfo[] nets;
                if (shape == "polygon") nets = Polygon(net, radius, Fmt.I(a, "sides", 6, 3, 24), height, clockwise);
                else
                {
                    // Pieces of about 40 m, and never more than a quarter turn each: one curve cannot follow more of a circle.
                    float length = math.PI * 2f * radius * turns;
                    int pieces = math.clamp((int)math.ceil(math.max(length / 40f, turns * 4f)), 2, 120);
                    nets = Arcs(net, radius, pieces, turns, height, rise, clockwise);
                }
                roads = nets.Length;
                var stamp = Stamp();
                // The lot in 8 m cells: the shape and half a road around it.
                stamp.m_Width = stamp.m_Depth = math.max(4, (int)math.ceil((radius * 2f + width) / 8f));
                stamp.GetComponent<ObjectSubNets>().m_SubNets = nets;
                stamp.m_ConstructionCost = 0; // the game adds up the price of the roads themselves
                stamp.m_UpKeepCost = 0;
                entity = prefabs.GetEntity(stamp);
                prefabs.UpdatePrefab(stamp, entity);
                return null;
            });
            // The game rebuilds the prefab's data over the next frames, and can give it a new entity.
            // Queued calls can all run in one frame, so wait by frames: ready only after at least two have passed, at most about 10 s.
            bool ready = false;
            int start = await MainThreadSystem.City(() => UnityEngine.Time.frameCount);
            for (int i = 0; i < 200 && !ready; i++)
            {
                await Task.Delay(50);
                ready = await MainThreadSystem.City(() => { entity = City.Sys<PrefabSystem>().GetEntity(s_Stamp); return UnityEngine.Time.frameCount - start >= 2 && Ready(entity, roads); });
            }
            if (!ready) throw new ToolError("The game did not take the shape. Nothing was built.");
            if (!dry) await Saves.BeforeWrite();
            var p3 = await MainThreadSystem.City(() => new float3(at.x, City.Ground(at), at.y));
            var r = await Tools.Build(new BuildOp
            {
                kind = OpKind.Object, prefab = entity, dryRun = dry,
                points = new[] { new ControlPoint { m_Position = p3, m_HitPosition = p3, m_Rotation = quaternion.RotateY(math.radians(Fmt.Deg(a, "rotation", 0f))), m_ElementIndex = new int2(-1, -1) } }
            });
            return r;
            }
            finally { s_One.Release(); }
        }

        private static readonly System.Threading.SemaphoreSlim s_One = new System.Threading.SemaphoreSlim(1, 1);
    }
}
