using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Collections;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;

namespace CityMcp
{
    public sealed class PrefabInfo
    {
        public Entity entity;
        public string name, title, category;
        /// <summary>Can be added to an existing road with set_road_service.</summary>
        public bool service;
        public uint cost;
        public int2 lot;
        public string key;
    }

    /// <summary>Shared main-thread helpers. Every member must be called on the main thread.</summary>
    public static class City
    {
        public static Unity.Entities.World W => Unity.Entities.World.DefaultGameObjectInjectionWorld;
        public static EntityManager EM => W.EntityManager;
        public static T Sys<T>() where T : ComponentSystemBase => W.GetOrCreateSystemManaged<T>();
        public static Entity CityEntity => Sys<CitySystem>().City;
        /// <summary>
        /// For marks like Updated. They must arrive at the start of a frame: the mod's own work runs after the systems that look for them,
        /// and the game removes the marks at the end of every frame.
        /// </summary>
        public static EntityCommandBuffer Later => Sys<EndFrameBarrier>().CreateCommandBuffer();
        public static string PrefabName(Entity prefab) => Sys<PrefabSystem>().GetPrefabName(prefab);
        /// <summary>The theme a prefab belongs to ("European", "North American"...), or null when it has none: zones and many buildings come in one per theme.</summary>
        public static string ThemeOf(Entity prefab)
        {
            var em = EM;
            if (!em.HasBuffer<ObjectRequirementElement>(prefab)) return null;
            foreach (var r in em.GetBuffer<ObjectRequirementElement>(prefab, true))
                if (r.m_Requirement != Entity.Null && em.HasComponent<ThemeData>(r.m_Requirement)) return PrefabName(r.m_Requirement);
            return null;
        }
        /// <summary>The theme the city was started with.</summary>
        public static string CityTheme { get { var t = Sys<Game.City.CityConfigurationSystem>().defaultTheme; return t != Entity.Null && EM.Exists(t) ? PrefabName(t) : null; } }
        public static string PrefabOf(Entity e) => EM.HasComponent<PrefabRef>(e) ? PrefabName(EM.GetComponentData<PrefabRef>(e).m_Prefab) : null;

        private static List<PrefabInfo> s_Prefabs;
        private static Dictionary<string, PrefabInfo> s_ByName;
        private static int s_PrefabCount = -1;
        private static EntityQuery s_PrefabQuery;
        private static Unity.Entities.World s_QueryWorld;

        public static string Title(string name)
        {
            var d = GameManager.instance.localizationManager.activeDictionary;
            return d != null && d.TryGetValue("Assets.NAME[" + name + "]", out var t) ? t : null;
        }

        public static bool Locked(Entity prefab) => EM.HasComponent<Locked>(prefab) && EM.IsComponentEnabled<Locked>(prefab);

        public static List<PrefabInfo> Prefabs()
        {
            OpenQuery();
            while (!IndexStep(double.MaxValue)) { }
            return s_Prefabs;
        }

        private static Entity[] s_Todo;
        private static int s_At;
        private static List<PrefabInfo> s_NewList;
        private static Dictionary<string, PrefabInfo> s_NewByName;

        /// <summary>Builds the prefab index over several frames, so the first search does not cause a hitch.</summary>
        public static async System.Threading.Tasks.Task WarmIndex()
        {
            while (!await MainThreadSystem.City(() => { OpenQuery(); return IndexStep(1.5); })) { }
        }

        private static volatile bool s_Warming;

        /// <summary>Prepares the index in the background. Main thread, with a city loaded.</summary>
        public static void Warm()
        {
            if (s_Warming || Indexed) return;
            s_Warming = true;
            WarmIndex().ContinueWith(t => { var seen = t.Exception; s_Warming = false; }, System.Threading.Tasks.TaskScheduler.Default);
        }

        private static bool Indexed { get { OpenQuery(); return s_Prefabs != null && s_PrefabQuery.CalculateEntityCountWithoutFiltering() == s_PrefabCount; } }

        private const int MaxListed = 500; // of one category: downloads can add thousands
        private static readonly string[] s_Listed = { "road", "track", "path", "utility", "road_service", "zone", "building" };

        /// <summary>
        /// What can be built now, for the agent's chat, so that it does not have to search: lists of "name|title|cost|lot" by category.
        /// The companion gives it once per chat and then only what changed. Null until the index is ready. Main thread.
        /// </summary>
        public static JObject Catalog()
        {
            if (!Indexed) { Warm(); return null; }
            var o = new JObject();
            foreach (var c in s_Listed) o[c] = new JArray();
            var more = new Dictionary<string, int>();
            foreach (var p in s_Prefabs)
            {
                if (!(o[p.category] is JArray list) || !EM.Exists(p.entity) || Locked(p.entity)) continue;
                // A name that would not arrive unchanged is left to search_prefabs.
                if (list.Count >= MaxListed || p.name.IndexOfAny(new[] { '|', '[', ']' }) >= 0 || Fmt.Untrusted(p.name) != p.name) { more.TryGetValue(p.category, out int n); more[p.category] = n + 1; continue; }
                list.Add(Line(p));
            }
            foreach (var m in more) ((JArray)o[m.Key]).Add($"({m.Value} more: use search_prefabs)");
            return o;
        }

        private static string Line(PrefabInfo p) =>
            (p.name + "|" + (Fmt.Untrusted(NewTitle(p)) ?? "").Replace('|', ' ').Replace('[', '(').Replace(']', ')') + "|" + (p.cost > 0 ? p.cost.ToString(System.Globalization.CultureInfo.InvariantCulture) : "") + "|" + (p.lot.x > 0 ? p.lot.x + "x" + p.lot.y : "")).TrimEnd('|');

        /// <summary>The title, or null when it says the same as the name.</summary>
        public static string NewTitle(PrefabInfo p) => p.title == null || Letters(p.title) == Letters(p.name) ? null : p.title;
        private static string Letters(string s) => new string(s.Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());

        /// <summary>Unlocked upgrades that this building can still get, as "name|title|cost".</summary>
        public static List<string> UpgradesFor(Entity building)
        {
            var main = EM.GetComponentData<PrefabRef>(building).m_Prefab;
            var have = new HashSet<Entity>();
            foreach (var u in EM.GetBuffer<Game.Buildings.InstalledUpgrade>(building, true)) have.Add(EM.GetComponentData<PrefabRef>(u.m_Upgrade).m_Prefab);
            var l = new List<string>();
            foreach (var p in Prefabs())
            {
                if (p.category != "upgrade" || !EM.HasBuffer<ServiceUpgradeBuilding>(p.entity) || Locked(p.entity)) continue;
                if (have.Contains(p.entity) && EM.GetComponentData<ServiceUpgradeData>(p.entity).m_ForbidMultiple) continue;
                foreach (var s in EM.GetBuffer<ServiceUpgradeBuilding>(p.entity, true)) if (s.m_Building == main) { l.Add(Line(p)); break; }
            }
            return l;
        }

        private static void OpenQuery()
        {
            if (s_QueryWorld == W) return;
            s_QueryWorld = W;
            s_PrefabQuery = EM.CreateEntityQuery(ComponentType.ReadOnly<PrefabData>());
            s_PrefabCount = -1;
            s_Todo = null;
        }

        private static bool IndexStep(double ms)
        {
            int n = s_PrefabQuery.CalculateEntityCountWithoutFiltering();
            if (n == s_PrefabCount) return true;
            var t = System.Diagnostics.Stopwatch.StartNew();
            if (s_Todo == null || s_Todo.Length != n)
            {
                using (var all = s_PrefabQuery.ToEntityArray(Allocator.Temp)) s_Todo = all.ToArray();
                s_At = 0;
                s_NewList = new List<PrefabInfo>(4096);
                s_NewByName = new Dictionary<string, PrefabInfo>(4096, StringComparer.OrdinalIgnoreCase);
            }
            while (s_At < s_Todo.Length)
            {
                if (t.Elapsed.TotalMilliseconds >= ms) return false;
                var e = s_Todo[s_At++];
                if (!EM.Exists(e)) continue;
                string cat = Category(e, out uint cost, out int2 lot);
                if (cat == null) continue;
                string name = PrefabName(e);
                if (string.IsNullOrEmpty(name) || name == Shapes.Name) continue; // build_shape's own changing stamp is not for search or place_building
                string title = Title(name);
                var p = new PrefabInfo { entity = e, name = name, title = title == name ? null : title, category = cat, service = RoadServices.Is(e), cost = cost, lot = lot, key = (name + " " + title).ToLowerInvariant() };
                s_NewList.Add(p);
                if (!s_NewByName.ContainsKey(name)) s_NewByName[name] = p;
            }
            s_Prefabs = s_NewList; s_ByName = s_NewByName; s_PrefabCount = n; s_Todo = null;
            return true;
        }

        private static string Category(Entity e, out uint cost, out int2 lot)
        {
            var em = EM;
            cost = 0; lot = default;
            if (em.HasComponent<ZoneData>(e)) return "zone";
            if (em.HasComponent<TransportLineData>(e)) return "line";
            if (em.HasComponent<NetData>(e))
            {
                if (!em.HasComponent<PlaceableNetData>(e)) return null;
                cost = em.GetComponentData<PlaceableNetData>(e).m_DefaultConstructionCost;
                if (RoadServices.Only(e)) return "road_service";
                return em.HasComponent<RoadData>(e) ? "road" : em.HasComponent<TrackData>(e) ? "track"
                    : em.HasComponent<PipelineData>(e) || em.HasComponent<ElectricityConnectionData>(e) ? "utility" : "path";
            }
            if (em.HasComponent<ServiceUpgradeData>(e)) { cost = em.GetComponentData<ServiceUpgradeData>(e).m_UpgradeCost; return "upgrade"; }
            if (em.HasComponent<AssetStampData>(e))
            {
                // Ready-made road layouts such as interchanges: placed in one piece, their roads join the network (the game's Stamp mode).
                lot = em.GetComponentData<AssetStampData>(e).m_Size;
                if (em.HasComponent<PlaceableObjectData>(e)) cost = em.GetComponentData<PlaceableObjectData>(e).m_ConstructionCost;
                return "stamp";
            }
            if (!em.HasComponent<PlaceableObjectData>(e)) return null;
            cost = em.GetComponentData<PlaceableObjectData>(e).m_ConstructionCost;
            if (em.HasComponent<BuildingData>(e))
            {
                if (em.HasComponent<SpawnableBuildingData>(e) && !em.HasComponent<SignatureBuildingData>(e)) return null; // grown by zoning
                lot = em.GetComponentData<BuildingData>(e).m_LotSize;
                return "building";
            }
            if (em.HasComponent<TransportStopData>(e)) return "stop";
            return em.HasComponent<TreeData>(e) ? "tree" : "prop";
        }

        public static PrefabInfo Find(string name, params string[] categories)
        {
            Prefabs();
            if (!s_ByName.TryGetValue(name, out var p)) throw new ToolError($"No placeable prefab is named \"{name}\". Use search_prefabs.");
            if (categories.Length > 0 && !categories.Contains(p.category)) throw new ToolError($"\"{name}\" is a {p.category}, expected {string.Join(" or ", categories)}.");
            if (Locked(p.entity)) throw new ToolError($"\"{name}\" is not unlocked yet in this city.");
            return p;
        }

        public static Entity Live(string id)
        {
            var e = Fmt.Entity(id);
            if (!EM.Exists(e) || EM.HasComponent<Deleted>(e) || EM.HasComponent<Temp>(e)) throw new ToolError($"Entity {id} no longer exists. Query the area again.");
            return e;
        }

        public static float Ground(float2 xz)
        {
            var h = Sys<TerrainSystem>().GetHeightData();
            return TerrainUtils.SampleHeight(ref h, new float3(xz.x, 0, xz.y));
        }

        public static float WaterDepth(float2 xz)
        {
            var w = Sys<WaterSystem>().GetSurfaceData(out var deps);
            deps.Complete();
            return WaterUtils.SampleDepth(ref w, new float3(xz.x, 0, xz.y));
        }

        private struct TreeCollector : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>, IUnsafeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            public Bounds2 bounds;
            public NativeList<Entity> found;
            public bool Intersect(QuadTreeBoundsXZ b) => MathUtils.Intersect(b.m_Bounds.xz, bounds);
            public void Iterate(QuadTreeBoundsXZ b, Entity e) { if (MathUtils.Intersect(b.m_Bounds.xz, bounds)) found.Add(e); }
        }

        private struct BlockCollector : INativeQuadTreeIterator<Entity, Bounds2>, IUnsafeQuadTreeIterator<Entity, Bounds2>
        {
            public Bounds2 bounds;
            public NativeList<Entity> found;
            public bool Intersect(Bounds2 b) => MathUtils.Intersect(b, bounds);
            public void Iterate(Bounds2 b, Entity e) { if (MathUtils.Intersect(b, bounds)) found.Add(e); }
        }

        public static NativeList<Entity> Nets(Bounds2 b)
        {
            var tree = Sys<Game.Net.SearchSystem>().GetNetSearchTree(true, out var deps);
            deps.Complete();
            var it = new TreeCollector { bounds = b, found = new NativeList<Entity>(256, Allocator.Temp) };
            tree.Iterate(ref it);
            return it.found;
        }

        public static NativeList<Entity> Objects(Bounds2 b)
        {
            var tree = Sys<Game.Objects.SearchSystem>().GetStaticSearchTree(true, out var deps);
            deps.Complete();
            var it = new TreeCollector { bounds = b, found = new NativeList<Entity>(1024, Allocator.Temp) };
            tree.Iterate(ref it);
            return it.found;
        }

        public static NativeList<Entity> Blocks(Bounds2 b)
        {
            var tree = Sys<Game.Zones.SearchSystem>().GetSearchTree(true, out var deps);
            deps.Complete();
            var it = new BlockCollector { bounds = b, found = new NativeList<Entity>(256, Allocator.Temp) };
            tree.Iterate(ref it);
            return it.found;
        }

        /// <summary>Control point on the closest connectable node, else edge, else on the ground.</summary>
        public static ControlPoint NetPoint(Entity netPrefab, float2 xz, float elevation, float snap, string entity, float t)
        {
            var em = EM;
            if (entity != null)
            {
                var e = Live(entity);
                if (em.HasComponent<Owner>(e) && (em.HasComponent<Node>(e) || em.HasComponent<Edge>(e))) throw new ToolError($"{entity} is part of a building. Connect to the road it faces instead: buildings take pipes and cables from there.");
                if (em.HasComponent<Node>(e)) return AtNode(e);
                if (em.HasComponent<Edge>(e)) return AtEdge(e, math.saturate(t));
                throw new ToolError($"{entity} is not a road segment or node.");
            }
            // As the game's own tool does (NetToolSystem.FixElevation): within the net's height range, so pipes and cables are 10 m down.
            if (em.HasComponent<PlaceableNetData>(netPrefab)) elevation = MathUtils.Clamp(elevation, em.GetComponentData<PlaceableNetData>(netPrefab).m_ElevationRange);
            if (snap > 0f)
            {
                if (!em.HasComponent<NetData>(netPrefab)) throw new ToolError("This prefab cannot be built as a network.");
                var net = em.GetComponentData<NetData>(netPrefab);
                float ground = Ground(xz);
                Entity best = Entity.Null, bestEdge = Entity.Null;
                float dNode = snap, dEdge = snap, tEdge = 0f;
                var near = Nets(new Bounds2(xz - snap, xz + snap));
                foreach (var e in near)
                {
                    // Not the pipes and cables inside a building: the game links a building through its road. A pipe ending on one of
                    // those, 10 m down in the building, reshaped the ground beside it (seen in the game on 2026-12-22).
                    if (!em.HasComponent<Edge>(e) || em.HasComponent<Temp>(e) || em.HasComponent<Deleted>(e) || em.HasComponent<Owner>(e)) continue;
                    var other = em.GetComponentData<PrefabRef>(e).m_Prefab;
                    if (!em.HasComponent<NetData>(other) || !NetUtils.CanConnect(net, em.GetComponentData<NetData>(other))) continue;
                    var curve = em.GetComponentData<Curve>(e).m_Bezier;
                    float d = MathUtils.Distance(curve.xz, xz, out float at);
                    if (math.abs(MathUtils.Position(curve, at).y - ground - elevation) > 6f) continue;
                    if (d < dEdge) { dEdge = d; bestEdge = e; tEdge = at; }
                    var ends = em.GetComponentData<Edge>(e);
                    Check(ends.m_Start); Check(ends.m_End);
                }
                near.Dispose();
                if (best != Entity.Null) return AtNode(best);
                if (bestEdge != Entity.Null) return AtEdge(bestEdge, tEdge);

                void Check(Entity n)
                {
                    float d = math.distance(em.GetComponentData<Node>(n).m_Position.xz, xz);
                    if (d < dNode) { dNode = d; best = n; }
                }
            }
            float y = Ground(xz);
            if (elevation > 0f) y += math.max(0f, WaterDepth(xz));
            return Point(new float3(xz.x, y + elevation, xz.y), elevation);
        }

        /// <summary>Pipes and underground cables: nets that are always under the ground.</summary>
        public static bool Underground(Entity netPrefab)
        {
            return EM.HasComponent<PlaceableNetData>(netPrefab) && EM.GetComponentData<PlaceableNetData>(netPrefab).m_ElevationRange.max < 0f;
        }

        private static ControlPoint Point(float3 p, float elevation) => new ControlPoint
        { m_Position = p, m_HitPosition = p, m_Rotation = quaternion.identity, m_Elevation = elevation, m_ElementIndex = new int2(-1, -1) };

        private static ControlPoint AtNode(Entity n)
        {
            var c = Point(EM.GetComponentData<Node>(n).m_Position, 0f);
            if (EM.HasComponent<Game.Net.Elevation>(n)) c.m_Elevation = math.cmin(EM.GetComponentData<Game.Net.Elevation>(n).m_Elevation);
            c.m_OriginalEntity = n;
            return c;
        }

        private static ControlPoint AtEdge(Entity e, float t)
        {
            var c = Point(MathUtils.Position(EM.GetComponentData<Curve>(e).m_Bezier, t), 0f);
            if (EM.HasComponent<Game.Net.Elevation>(e)) c.m_Elevation = math.cmin(EM.GetComponentData<Game.Net.Elevation>(e).m_Elevation);
            c.m_OriginalEntity = e;
            c.m_CurvePosition = t;
            return c;
        }
    }
}
