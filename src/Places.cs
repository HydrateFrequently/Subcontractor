using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Policies;
using Game.Prefabs;
using Game.Routes;
using Game.Tools;
using Game.UI;
using Game.UI.InGame;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Transform = Game.Objects.Transform;

namespace CityMcp
{
    /// <summary>Things that undo has built again have a new id. Older undo steps find them through this list.</summary>
    internal static class Reborn
    {
        private static readonly Dictionary<Entity, Entity> s_New = new Dictionary<Entity, Entity>();
        public static void Clear() { lock (s_New) s_New.Clear(); }
        public static void Add(Entity old, Entity now) { lock (s_New) s_New[old] = now; }
        public static Entity Now(Entity e) { lock (s_New) { for (int i = 0; i < 100 && s_New.TryGetValue(e, out var n); i++) e = n; return e; } }
    }

    /// <summary>Names and policies of one thing: a district, a transit line or the city. Main thread only.</summary>
    internal static class Labels
    {
        private static EntityManager EM => City.EM;

        public sealed class State { public string name; public List<Policy> policies = new List<Policy>(); }

        public static State Read(Entity e)
        {
            var s = new State();
            if (City.Sys<NameSystem>().TryGetCustomName(e, out var n)) s.name = n;
            if (EM.HasBuffer<Policy>(e)) foreach (var p in EM.GetBuffer<Policy>(e, true)) s.policies.Add(p);
            return s;
        }

        public static void Write(Entity e, State s)
        {
            if (s.name != null) City.Sys<NameSystem>().SetCustomName(e, s.name);
            foreach (var p in s.policies) if ((p.m_Flags & PolicyFlags.Active) != 0) City.Sys<PoliciesUISystem>().SetPolicy(e, p.m_Policy, true, p.m_Adjustment);
        }

        /// <summary>A name from the agent: one line, at most 80 characters, no invisible text. Null when none is given.</summary>
        public static string Clean(JObject a, string key = "name")
        {
            string s = Fmt.S(a, key);
            return s == null ? null : Fmt.Untrusted(s).Trim();
        }

        public static void Name(Entity e, string name, Undo.Entry undo)
        {
            var names = City.Sys<NameSystem>();
            string old = names.TryGetCustomName(e, out var o) ? o : "";
            if (old == name) return;
            names.SetCustomName(e, name);
            Undo.Add(undo, "old name restored", () => MainThreadSystem.City(() =>
            {
                var now = Reborn.Now(e);
                if (!Alive(now)) return UndoResult.Gone;
                if ((City.Sys<NameSystem>().TryGetCustomName(now, out var n) ? n : "") != name) return UndoResult.Theirs;
                City.Sys<NameSystem>().SetCustomName(now, old);
                return new UndoResult();
            }));
        }

        public static bool Alive(Entity e) => EM.Exists(e) && !EM.HasComponent<Deleted>(e) && !EM.HasComponent<Temp>(e);

        /// <summary>Stay inside: a name is a change too (R, 2026-12-24). Throws when the thing lies outside the area that changes are allowed in. What has no place, such as a transit line, passes.</summary>
        internal static void Within(Entity e)
        {
            if (!EM.Exists(e)) return;
            if (EM.HasComponent<Transform>(e)) Land.Inside(EM.GetComponentData<Transform>(e).m_Position.xz, 0.5f);
            else if (EM.HasComponent<Curve>(e)) Land.Inside(MathUtils.Position(EM.GetComponentData<Curve>(e).m_Bezier, 0.5f).xz, 0.5f);
            else if (EM.HasComponent<Game.Areas.Geometry>(e)) Land.Inside(EM.GetComponentData<Game.Areas.Geometry>(e).m_CenterPosition.xz, 0.5f);
        }

        public static object Rename(JObject a, Undo.Entry undo)
        {
            var e = City.Live(Fmt.Req(a, "id"));
            string name = Clean(a) ?? throw new ToolError("missing \"name\"");
            Within(e);
            if (EM.HasComponent<Edge>(e))
            {
                var whole = EM.HasComponent<Aggregated>(e) ? EM.GetComponentData<Aggregated>(e).m_Aggregate : Entity.Null;
                e = Alive(whole) ? whole : throw new ToolError("This segment is not part of a named road.");
            }
            else if (!EM.HasComponent<District>(e) && !EM.HasComponent<Route>(e) && !EM.HasComponent<Building>(e) && !EM.HasComponent<Aggregate>(e) && !EM.HasComponent<Game.Routes.TransportStop>(e))
                throw new ToolError("Only roads, buildings, districts, transit stops and transit lines have a name.");
            Name(e, name, undo);
            return new { renamed = true, untrusted_name = name == "" ? null : name, note = name == "" ? "the game's own name is back" : null };
        }

        private static void Put(Entity target, Entity policy, bool active, float value)
        {
            if (target == City.CityEntity) City.Sys<PoliciesUISystem>().SetCityPolicy(policy, active, value);
            else City.Sys<PoliciesUISystem>().SetPolicy(target, policy, active, value);
        }

        private static (bool on, float value) Now(Entity target, Entity policy, float def)
        {
            if (EM.HasBuffer<Policy>(target)) foreach (var p in EM.GetBuffer<Policy>(target, true)) if (p.m_Policy == policy) return ((p.m_Flags & PolicyFlags.Active) != 0, p.m_Adjustment);
            return (false, def);
        }

        /// <summary>Turns a policy on or off, and notes how to set it back.</summary>
        public static void Set(Entity target, Entity policy, bool active, float value, string what, Undo.Entry undo)
        {
            var (was, before) = Now(target, policy, value);
            // Switching one policy of a group on switches the others off.
            var others = new List<(Entity policy, float value)>();
            if (active && !was && EM.HasComponent<ExclusivePolicyData>(policy) && EM.HasBuffer<Policy>(target))
                foreach (var p in EM.GetBuffer<Policy>(target, true))
                    if (p.m_Policy != policy && (p.m_Flags & PolicyFlags.Active) != 0 && EM.HasComponent<ExclusivePolicyData>(p.m_Policy) && EM.GetComponentData<ExclusivePolicyData>(p.m_Policy).m_Group == EM.GetComponentData<ExclusivePolicyData>(policy).m_Group) others.Add((p.m_Policy, p.m_Adjustment));
            Put(target, policy, active, value);
            Undo.Add(undo, what, () => MainThreadSystem.City(() =>
            {
                var now = Reborn.Now(target);
                if (!Alive(now)) return UndoResult.Gone;
                var (on, at) = Now(now, policy, value);
                if (on != active || active && math.abs(at - value) > 0.01f) return UndoResult.Theirs;
                Put(now, policy, was, before);
                foreach (var o in others) Put(now, o.policy, true, o.value);
                return new UndoResult();
            }));
        }
    }

    /// <summary>Districts and the work areas of farms, mines, landfills and similar.</summary>
    internal static class Areas
    {
        private static EntityManager EM => City.EM;
        private const int kMaxPoints = 128;

        private sealed class Plan { public Entity prefab, target, owner; public List<Game.Areas.Node> now, old; public Labels.State labels; public List<Entity> services; }

        public static List<float2> Ring(Entity area)
        {
            var l = new List<float2>();
            if (EM.HasBuffer<Game.Areas.Node>(area)) foreach (var n in EM.GetBuffer<Game.Areas.Node>(area, true)) l.Add(n.m_Position.xz);
            return l;
        }

        private static List<Game.Areas.Node> Ground(IEnumerable<float2> l) => l.Select(p => new Game.Areas.Node(new float3(p.x, City.Ground(p), p.y), float.MinValue)).ToList();
        private static List<Game.Areas.Node> Nodes(Entity area) { var l = new List<Game.Areas.Node>(); foreach (var n in EM.GetBuffer<Game.Areas.Node>(area, true)) l.Add(n); return l; }
        private static bool Same(List<float2> a, List<float2> b) => a.Count == b.Count && a.All(p => b.Any(q => math.distance(p, q) < 0.5f)); // an area that was built again may start at another corner

        /// <summary>The wanted outline from "points" or the player's selection, or null when neither is given.</summary>
        private static List<Game.Areas.Node> Outline(JObject a, Entity prefab)
        {
            List<float2> l;
            if (Fmt.B(a, "selection")) l = new List<float2>(Selection.Need().points);
            else if (a["points"] is JArray p)
            {
                if (p.Count < 3 || p.Count > kMaxPoints) throw new ToolError($"\"points\" needs 3 to {kMaxPoints} points.");
                l = p.Select(Fmt.Pos).ToList();
            }
            else return null;
            // The game refuses points that are closer together than this.
            float gap = EM.HasComponent<AreaGeometryData>(prefab) ? AreaUtils.GetMinNodeDistance(EM.GetComponentData<AreaGeometryData>(prefab)) + 0.5f : 8.5f;
            l = Shape.Spread(l, gap);
            if (l.Count < 3 || Shape.Triangles(l) == null) throw new ToolError($"The outline is too small or crosses itself. Points must be at least {gap:0} m apart.");
            return Ground(l);
        }

        private static async Task<BuildResult> Run(Plan p, List<Game.Areas.Node> nodes, bool dry)
        {
            return await Tools.Build(new BuildOp
            {
                kind = OpKind.Area, dryRun = dry, nodes = nodes, remove = nodes == null,
                prepare = op =>
                {
                    op.prefab = p.prefab; op.target = Reborn.Now(p.target); op.owner = p.owner;
                    if (op.target != Entity.Null && !Labels.Alive(op.target)) op.skip = true;
                }
            });
        }

        /// <summary>made: the outline right after the agent's change.</summary>
        private static async Task<UndoResult> Back(Plan p, List<Game.Areas.Node> nodes, List<float2> made)
        {
            try
            {
                var no = await MainThreadSystem.City(() => { var e = Reborn.Now(p.target); return !Labels.Alive(e) ? UndoResult.Gone : !Same(Ring(e), made) ? UndoResult.Theirs : null; });
                if (no != null) return no;
                var r = await Run(p, nodes, false);
                return new UndoResult { done = r.ok, why = r.ok ? null : string.Join("; ", r.errors ?? new List<string>()), cost = r.cost };
            }
            catch (ToolError e) when (!e.halt) { return new UndoResult { done = false, why = e.Message }; }
        }

        // ---- districts ----

        private static Entity DistrictPrefab()
        {
            using (var q = EM.CreateEntityQuery(ComponentType.ReadOnly<DistrictData>(), ComponentType.ReadOnly<PrefabData>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all) if (!City.Locked(e) && City.Sys<PrefabSystem>().TryGetPrefab<PrefabBase>(e, out var p) && p is DistrictPrefab) return e;
            throw new ToolError("Districts are not unlocked yet in this city.");
        }

        public static Entity District(string id)
        {
            var e = City.Live(id);
            return EM.HasComponent<District>(e) ? e : throw new ToolError($"{id} is not a district. Use get_districts.");
        }

        public static object List()
        {
            var t = new Table("id", "untrusted_name", "centre", "area_m2", "active_policies");
            using (var q = EM.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<District>(), ComponentType.ReadOnly<Game.Areas.Geometry>() }, None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() } }))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var g = EM.GetComponentData<Game.Areas.Geometry>(e);
                    var on = new List<string>();
                    if (EM.HasBuffer<Policy>(e)) foreach (var p in EM.GetBuffer<Policy>(e, true)) if ((p.m_Flags & PolicyFlags.Active) != 0) on.Add(City.PrefabName(p.m_Policy));
                    t.Add(200, Fmt.Id(e), Fmt.Untrusted(City.Sys<NameSystem>().GetRenderedLabelName(e)), Fmt.XZ(g.m_CenterPosition), math.round(g.m_SurfaceArea), on);
                }
            return t;
        }

        public static async Task<object> SetDistrict(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run"), remove = Fmt.B(a, "remove");
            string id = Fmt.S(a, "id"), name = Labels.Clean(a);
            var undo = Undo.Current;
            var plan = await MainThreadSystem.City(() =>
            {
                var p = new Plan { target = id == null ? Entity.Null : District(id) };
                p.prefab = p.target == Entity.Null ? DistrictPrefab() : EM.GetComponentData<PrefabRef>(p.target).m_Prefab;
                if (p.target != Entity.Null) { p.old = Nodes(p.target); p.labels = Labels.Read(p.target); if (remove) p.services = Services(p.target); }
                if (!remove) p.now = Outline(a, p.prefab);
                return p;
            });
            if (remove && id == null) throw new ToolError("Give the \"id\" of the district to remove.");
            if (!remove && id == null && plan.now == null) throw new ToolError("A new district needs \"points\" or \"selection\".");
            if (!remove && plan.now == null && name == null) throw new ToolError("Nothing to change: give \"points\", \"selection\", \"name\" or \"remove\".");
            // Only a new name: no outline goes through the game's check, so the place is checked here.
            if (!remove && plan.now == null && id != null) await MainThreadSystem.City<object>(() => { Labels.Within(plan.target); return null; });
            if (!dry) await Saves.BeforeWrite();
            var r = new BuildResult { ok = true, dry_run = dry ? true : (bool?)null };
            if (remove || plan.now != null)
            {
                r = await Run(plan, remove ? null : plan.now, dry);
                if (!r.ok || dry) return r;
            }
            else if (dry) return r;
            var target = id == null ? r.created != null ? Fmt.Entity(r.created[0]) : throw new ToolError("The district was made, but its id was not found. Use get_districts.") : plan.target;
            if (remove)
            {
                var again = new Plan { prefab = plan.prefab, owner = plan.target, labels = plan.labels }; // owner only carries the old id here
                again.services = plan.services;
                Undo.Add(undo, "district restored", () => Again(again, plan.old));
                if (plan.labels.name == null) Undo.Lost(undo, "automatic district name (it may get another one)", 1);
                return new { ok = true, removed = id };
            }
            bool built = id == null || plan.now != null;
            var made = built ? await MainThreadSystem.City(() => Ring(target), true) : null;
            if (id == null) Undo.Add(undo, "new district removed", () => Back(new Plan { prefab = plan.prefab, target = target }, null, made));
            else if (built) Undo.Add(undo, "district outline restored", () => Back(plan, plan.old, made));
            // Finished also after Stop when the district is built already. A name alone is a change of its own, which Stop prevents.
            if (name != null) await MainThreadSystem.City<object>(() => { Labels.Name(target, name, undo); return null; }, built);
            return new { ok = true, id = Fmt.Id(target), r.warnings };
        }

        /// <summary>Builds a removed district again and gives it its name and policies back.</summary>
        private static async Task<UndoResult> Again(Plan p, List<Game.Areas.Node> nodes)
        {
            try
            {
                var r = await Run(new Plan { prefab = p.prefab }, nodes, false);
                if (r.ok && r.created != null)
                    await MainThreadSystem.City<object>(() => { var e = Fmt.Entity(r.created[0]); Reborn.Add(p.owner, e); Labels.Write(e, p.labels); Serve(e, p.services); return null; }, true);
                return new UndoResult { done = r.ok, why = r.ok ? null : string.Join("; ", r.errors ?? new List<string>()), cost = r.cost };
            }
            catch (ToolError e) when (!e.halt) { return new UndoResult { done = false, why = e.Message }; }
        }

        /// <summary>Service buildings that work for this district only. The game takes a removed district off their lists.</summary>
        private static List<Entity> Services(Entity district)
        {
            var r = new List<Entity>();
            using (var q = EM.CreateEntityQuery(ComponentType.ReadOnly<ServiceDistrict>(), ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>()))
            using (var all = q.ToEntityArray(Allocator.Temp))
                foreach (var e in all) foreach (var d in EM.GetBuffer<ServiceDistrict>(e, true)) if (d.m_District == district) { r.Add(e); break; }
            return r;
        }

        private static void Serve(Entity district, List<Entity> buildings)
        {
            foreach (var old in buildings ?? new List<Entity>())
            {
                var e = Reborn.Now(old);
                if (!Labels.Alive(e) || !EM.HasBuffer<ServiceDistrict>(e)) continue;
                bool has = false;
                foreach (var d in EM.GetBuffer<ServiceDistrict>(e, true)) has |= d.m_District == district;
                if (!has) { EM.GetBuffer<ServiceDistrict>(e).Add(new ServiceDistrict(district)); City.Later.AddComponent<Updated>(e); }
            }
        }

        // ---- work areas ----

        /// <summary>The areas of a building that the player can redraw: fields, mines, landfills.</summary>
        public static List<Entity> WorkAreas(Entity building)
        {
            var r = new List<Entity>();
            var seen = new HashSet<Entity>();
            void Of(Entity e)
            {
                if (!seen.Add(e) || !EM.Exists(e)) return;
                if (EM.HasBuffer<Game.Areas.SubArea>(e)) foreach (var s in EM.GetBuffer<Game.Areas.SubArea>(e, true)) if (Editable(s.m_Area)) r.Add(s.m_Area);
                if (EM.HasComponent<Game.Objects.Attachment>(e)) Of(EM.GetComponentData<Game.Objects.Attachment>(e).m_Attached);
                if (EM.HasComponent<Game.Objects.Attached>(e)) { var p = EM.GetComponentData<Game.Objects.Attached>(e).m_Parent; if (EM.Exists(p) && EM.HasComponent<Building>(p)) Of(p); }
                if (EM.HasBuffer<InstalledUpgrade>(e)) foreach (var u in EM.GetBuffer<InstalledUpgrade>(e, true)) Of(u.m_Upgrade);
            }
            Of(building);
            return r;
        }

        private static bool Editable(Entity area)
        {
            if (!EM.Exists(area) || !EM.HasComponent<Game.Areas.Lot>(area) || !EM.HasComponent<Area>(area) || !EM.HasComponent<PrefabRef>(area)) return false;
            if ((EM.GetComponentData<Area>(area).m_Flags & AreaFlags.Slave) != 0) return false;
            var prefab = EM.GetComponentData<PrefabRef>(area).m_Prefab;
            return EM.HasComponent<LotData>(prefab) && EM.GetComponentData<LotData>(prefab).m_AllowEditing;
        }

        public static JArray Describe(Entity building) => new JArray(WorkAreas(building).Select(e => new JObject
        {
            ["id"] = Fmt.Id(e), ["prefab"] = City.PrefabOf(e), ["area_m2"] = math.round(math.abs(Shape.Area(Ring(e)))),
            ["max_distance_from_building"] = EM.GetComponentData<LotData>(EM.GetComponentData<PrefabRef>(e).m_Prefab).m_MaxRadius,
            ["outline"] = new JArray(Ring(e).Select(p => new JArray(Fmt.R(p.x), Fmt.R(p.y))))
        }));

        public static async Task<object> SetWorkArea(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            var undo = Undo.Current;
            var plan = await MainThreadSystem.City(() =>
            {
                var e = City.Live(Fmt.Req(a, "id"));
                if (!Editable(e))
                {
                    var l = WorkAreas(e);
                    if (l.Count == 0) throw new ToolError("This has no work area that can be drawn.");
                    if (l.Count > 1) throw new ToolError("This building has several work areas. Give the id of one: " + string.Join(", ", l.Select(x => $"{Fmt.Id(x)} ({City.PrefabOf(x)})")));
                    e = l[0];
                }
                var p = new Plan { target = e, prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab, owner = EM.HasComponent<Owner>(e) ? EM.GetComponentData<Owner>(e).m_Owner : Entity.Null, old = Nodes(e) };
                p.now = Outline(a, p.prefab) ?? throw new ToolError("Give \"points\" or \"selection\".");
                return p;
            });
            if (!dry) await Saves.BeforeWrite();
            var r = await Run(plan, plan.now, dry);
            if (!r.ok || dry) return r;
            var made = await MainThreadSystem.City(() => Ring(plan.target), true);
            Undo.Add(undo, "work area restored", () => Back(plan, plan.old, made));
            return r;
        }
    }
}
