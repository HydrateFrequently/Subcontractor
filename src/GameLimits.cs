using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>The game side of GameRules: the numbers of a road type, and the check of a list of new roads.</summary>
    internal static class GameLimits
    {
        private static readonly Dictionary<Entity, (string name, GameRules.Limits limits)> s_Known = new Dictionary<Entity, (string, GameRules.Limits)>();

        public static GameRules.Limits Of(Entity prefab)
        {
            var em = City.EM; string name = City.PrefabName(prefab);
            if (s_Known.TryGetValue(prefab, out var known) && known.name == name) return known.limits;
            var l = new GameRules.Limits();
            if (em.HasComponent<NetGeometryData>(prefab))
            {
                var g = em.GetComponentData<NetGeometryData>(prefab);
                l.slope = g.m_MaxSlopeSteepness; l.length = g.m_EdgeLengthRange; l.bridge = g.m_ElevatedLength; l.width = g.m_DefaultWidth;
                l.body = g.m_DefaultHeightRange; l.raised = g.m_ElevatedHeightRange; l.lift = g.m_ElevationLimit;
                l.cuts = (g.m_Flags & Game.Net.GeometryFlags.NoCurveSplit) == 0; l.mustRise = (g.m_Flags & Game.Net.GeometryFlags.RequireElevated) != 0;
                l.middle = (g.m_Flags & Game.Net.GeometryFlags.MiddlePillars) != 0;
            }
            var f = em.HasComponent<PlaceableNetData>(prefab) ? em.GetComponentData<PlaceableNetData>(prefab).m_PlacementFlags : 0;
            l.onWater = (f & (PlacementFlags.OnGround | PlacementFlags.Floating)) == PlacementFlags.Floating;
            l.neverOverWater = (f & PlacementFlags.DisallowOnWater) != 0;
            l.notInWater = (f & (PlacementFlags.OnGround | PlacementFlags.Floating | PlacementFlags.ShoreLine)) == PlacementFlags.OnGround;
            l.mustTouch = (f & PlacementFlags.RequireGroundContact) != 0;
            float pillar = Pillar(em, prefab, 0); if (pillar > 0f) l.pillar = pillar;
            if (Mod.Diagnostics) Mod.log.Info($"pillars of {name}: half width {l.pillar:0.0} m{(pillar > 0f ? "" : " (none found, a guess)")}, in the middle of pieces too: {l.middle}, longest bridge piece {l.bridge:0} m, steepest the game allows {l.slope * 100f:0.#}%, pieces {l.length.min:0} to {l.length.max:0} m");
            s_Known[prefab] = (name, l);
            return l;
        }

        /// <summary>Half the widest upright pillar among the objects of a prefab, through placeholders, or 0.</summary>
        private static float Pillar(EntityManager em, Entity prefab, int depth)
        {
            float r = 0f;
            if (depth > 2) return r;
            // Upright pillars only: the game chooses among the variants at each node (SubObjectSystem), and the frame kinds (Horizontal)
            // are as wide as the road above, so counting them would leave no room anywhere.
            if (em.HasComponent<PillarData>(prefab) && em.HasComponent<ObjectGeometryData>(prefab) && em.GetComponentData<PillarData>(prefab).m_Type != PillarType.Horizontal) { var size = em.GetComponentData<ObjectGeometryData>(prefab).m_Size; r = math.max(size.x, size.z) / 2f; }
            if (em.HasBuffer<SubObject>(prefab)) foreach (var o in em.GetBuffer<SubObject>(prefab, true)) r = math.max(r, Pillar(em, o.m_Prefab, depth + 1));
            if (em.HasBuffer<PlaceholderObjectElement>(prefab)) foreach (var o in em.GetBuffer<PlaceholderObjectElement>(prefab, true)) r = math.max(r, Pillar(em, o.m_Object, depth + 1));
            return r;
        }

        /// <summary>What the game would refuse about these roads, as far as the mod can tell without asking it. gone: roads that the same step removes.</summary>
        public static List<GameRules.Broken> Check(IEnumerable<Course> courses, Fit.Land land, ICollection<string> gone = null, int most = 8) =>
            GameRules.All(courses.Select(c => new GameRules.New { curve = c.curve, a = c.A, b = c.B, fixedA = c.from != Entity.Null, fixedB = c.to != Entity.Null, limits = Of(c.prefab) }).ToList(), land, gone, most);
    }
}
