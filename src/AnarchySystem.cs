using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game;
using Game.Prefabs;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;

namespace CityMcp
{
    /// <summary>
    /// Overlaps and the Anarchy mod. Anarchy switches the game's placement checks off for every tool, so also for the agent's.
    /// The player wants only overlaps from it here. This runs just before the game validates a preview, and only while the agent's tool
    /// holds the tool slot: it puts every other check back as the game ships it. The overlap check stays as Anarchy has set it.
    /// Without Anarchy there is nothing to put back. The player's own tools are never touched.
    /// </summary>
    public partial class AnarchySystem : GameSystemBase
    {
        private EntityQuery m_Query;

        /// <summary>True when the last preview was validated with overlaps allowed.</summary>
        public static bool Overlap { get; private set; }

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Query = GetEntityQuery(ComponentType.ReadWrite<ToolErrorData>());
        }

        protected override void OnUpdate()
        {
            if (AgentToolSystem.Instance?.Holding != true) return;
            var prefabs = City.Sys<PrefabSystem>();
            bool overlap = false;
            using (var all = m_Query.ToEntityArray(Allocator.Temp))
                foreach (var e in all)
                {
                    var d = EntityManager.GetComponentData<ToolErrorData>(e);
                    if ((d.m_Flags & ToolErrorFlags.DisableInGame) == 0) continue;
                    if (d.m_Error == ErrorType.OverlapExisting) { overlap = true; continue; }
                    // The prefab object still has the game's own setting; some checks are off in the normal game too.
                    if (!prefabs.TryGetPrefab<PrefabBase>(e, out var p) || !p.TryGet<Game.Prefabs.ToolError>(out var own) || own.m_DisableInGame) continue;
                    d.m_Flags &= ~ToolErrorFlags.DisableInGame;
                    EntityManager.SetComponentData(e, d);
                }
            Overlap = overlap;
        }

        // ---- protecting and locking single objects ----

        private static Type Bridge => AppDomain.CurrentDomain.GetAssemblies().LastOrDefault(a => a.GetName().Name == "Anarchy")?.GetType("Anarchy.Bridge.AnarchyBridge");

        /// <summary>The player's Anarchy switch: null without the mod. It counts for the agent's builds too: overlaps go unchecked, and the game leaves trees standing on new roads.</summary>
        public static bool? On
        {
            get
            {
                var m = Bridge?.GetMethod("GetAnarchyToggleState", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (m == null || m.ReturnType != typeof(bool)) return null;
                try { return (bool)m.Invoke(null, null); } catch { return null; }
            }
        }

        private static object Ask(string method, params object[] args)
        {
            var b = Bridge ?? throw new ToolError("This needs the Anarchy mod, which is not turned on. The player can add it in the game's mod list.");
            var m = b.GetMethod(method, BindingFlags.Public | BindingFlags.Static, null, Type.GetTypeArray(args), null) ?? throw new ToolError("This version of the Anarchy mod is not supported yet.");
            try { return m.Invoke(null, args); }
            catch (TargetInvocationException x) { Mod.log.Warn("Anarchy's interface failed: " + x.InnerException?.Message); throw new ToolError("The Anarchy mod did not work as expected."); }
        }

        private static bool Marked(Entity e, bool locked) => City.EM.HasComponent(e, (ComponentType)Ask(locked ? "GetTransformLockComponentType" : "GetAnarchyComponentType"));
        /// <summary>True when Anarchy keeps the object where it is.</summary>
        public static bool Locked(Entity e) => Bridge != null && Marked(e, true);
        public static bool Protected(Entity e) => Bridge != null && Marked(e, false);

        private static bool Mark(Entity e, bool locked, bool on)
        {
            if (!on) { Ask(locked ? "RemoveTransformLockComponent" : "RemoveAnarchyComponent", e); return true; }
            return (bool)(locked ? Ask("TryAddTransformLockComponent", e, City.EM.GetComponentData<Game.Objects.Transform>(e)) : Ask("TryAddAnarchyComponent", e));
        }

        public static object Protect(JObject a, Undo.Entry undo)
        {
            bool Given(string k) => a[k] != null && a[k].Type != JTokenType.Null;
            if (!Given("protect") && !Given("lock")) throw new ToolError("Give protect, lock or both.");
            var all = LaneTools.List(a, "ids", 200).Select(i => City.Live((string)i)).Distinct().ToList();
            if (all.Count == 0) throw new ToolError("\"ids\" is empty.");
            foreach (var e in all)
            {
                if (!City.EM.HasComponent<Game.Objects.Transform>(e)) throw new ToolError($"{Fmt.Id(e)} is not an object on the map.");
                Land.Inside(City.EM.GetComponentData<Game.Objects.Transform>(e).m_Position.xz, 0.5f);
            }
            int changed = 0;
            var refused = new List<string>();
            foreach (var e in all)
                foreach (bool locked in new[] { false, true })
                {
                    string key = locked ? "lock" : "protect";
                    if (!Given(key)) continue;
                    bool on = Fmt.B(a, key);
                    if (Marked(e, locked) == on) continue;
                    if (!Mark(e, locked, on)) { refused.Add(Fmt.Id(e) + " " + key); continue; }
                    changed++;
                    Undo.Add(undo, locked ? on ? "object unlocked" : "object locked again" : on ? "protection removed" : "protection restored", () => MainThreadSystem.City(() =>
                    {
                        if (!Labels.Alive(e)) return UndoResult.Gone;
                        if (Marked(e, locked) != on) return UndoResult.Theirs;
                        return Mark(e, locked, !on) ? new UndoResult() : new UndoResult { done = false, why = "Anarchy refused it" };
                    }));
                }
            return new { ok = refused.Count == 0, changed, refused_by_anarchy = refused.Count > 0 ? refused : null };
        }

        private static Func<Entity, bool> s_Keep;
        private static bool s_Looked;

        /// <summary>The game hides trees and props that overlap something. Anarchy's own mark prevents that, as it does for the player's tools.</summary>
        public static void Keep(IEnumerable<Entity> built)
        {
            if (!Overlap) return;
            try
            {
                if (!s_Looked)
                {
                    s_Looked = true;
                    foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (a.GetName().Name != "Anarchy") continue;
                        var m = a.GetType("Anarchy.Bridge.AnarchyBridge")?.GetMethod("TryAddAnarchyComponent", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Entity) }, null);
                        if (m != null && m.ReturnType == typeof(bool)) s_Keep = (Func<Entity, bool>)Delegate.CreateDelegate(typeof(Func<Entity, bool>), m);
                    }
                    if (s_Keep == null) Mod.log.Warn("Overlaps are allowed, but Anarchy's interface was not found: overlapping trees and props can be hidden by the game.");
                }
                if (s_Keep != null) foreach (var e in built) s_Keep(e);
            }
            catch (Exception e) { s_Keep = null; Mod.log.Warn("Anarchy's interface failed and is not used any more: " + e.Message); }
        }
    }
}
