using System;
using System.Collections.Generic;
using System.Reflection;
using Game;
using Game.Prefabs;
using Game.Tools;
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
