using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Trees and bushes on the agent's new roads. The game hides a tree that a road is built over: the preview marks it with the
    /// overlap error at the lowest severity (ValidationHelpers), and applying hides it. With the player's Anarchy switch on, the
    /// overlap error is off (DisableToolErrorsSystem), ValidationSystem.ProcessError drops it, and the trees stay standing on the
    /// asphalt. That switch counts for the agent's tool too. So after each build the trees still standing on the new road
    /// surface are removed here, whatever the switch says. Only free-standing trees and plants: never buildings, props, or what a
    /// building or road owns, and not what the player protected with Anarchy.
    /// </summary>
    internal static class Trees
    {
        public struct Count { public int removed, kept; }

        public static bool IsPlant(EntityManager em, Entity e) =>
            (em.HasComponent<Game.Objects.Tree>(e) || em.HasComponent<Game.Objects.Plant>(e)) && em.HasComponent<Game.Objects.Transform>(e)
            && !em.HasComponent<Game.Buildings.Building>(e) && !em.HasComponent<Owner>(e);

        /// <summary>Removes the trees standing on these road segments. limit: only those inside it.</summary>
        public static Count OnRoads(EntityManager em, IEnumerable<Entity> nets, IList<float2> limit = null)
        {
            var n = new Count();
            var done = new HashSet<Entity>();
            foreach (var e in nets)
            {
                if (!em.Exists(e) || !em.HasComponent<Edge>(e) || !em.HasComponent<Curve>(e) || !em.HasComponent<Composition>(e) || em.HasComponent<Deleted>(e) || em.HasComponent<Temp>(e)) continue;
                var c = em.GetComponentData<Curve>(e).m_Bezier;
                var comp = em.GetComponentData<Composition>(e).m_Edge;
                if (!em.HasComponent<NetCompositionData>(comp)) continue;
                float w = em.GetComponentData<NetCompositionData>(comp).m_Width;
                if (w <= 0f) continue;
                var b = MathUtils.Bounds(c.xz);
                b.min -= w / 2f; b.max += w / 2f;
                using (var all = City.Objects(b))
                    foreach (var o in all)
                    {
                        if (!done.Add(o) || !em.Exists(o) || em.HasComponent<Deleted>(o) || em.HasComponent<Temp>(o) || em.HasComponent<Overridden>(o) || !IsPlant(em, o)) continue;
                        var p = em.GetComponentData<Game.Objects.Transform>(o).m_Position;
                        if (!TreeSpot.OnRoad(c, w, p)) { done.Remove(o); continue; }
                        if (limit != null && !Shape.Contains(limit, p.xz)) continue;
                        if (AnarchySystem.Protected(o)) { n.kept++; continue; }
                        em.AddComponent<Deleted>(o);
                        n.removed++;
                    }
            }
            return n;
        }
    }
}
