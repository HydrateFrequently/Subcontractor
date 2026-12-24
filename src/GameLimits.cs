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
            }
            var f = em.HasComponent<PlaceableNetData>(prefab) ? em.GetComponentData<PlaceableNetData>(prefab).m_PlacementFlags : 0;
            l.onWater = (f & (PlacementFlags.OnGround | PlacementFlags.Floating)) == PlacementFlags.Floating;
            l.neverOverWater = (f & PlacementFlags.DisallowOnWater) != 0;
            l.notInWater = (f & (PlacementFlags.OnGround | PlacementFlags.Floating | PlacementFlags.ShoreLine)) == PlacementFlags.OnGround;
            l.mustTouch = (f & PlacementFlags.RequireGroundContact) != 0;
            s_Known[prefab] = (name, l);
            return l;
        }

        /// <summary>What the game would refuse about these roads, as far as the mod can tell without asking it. gone: roads that the same step removes.</summary>
        public static List<GameRules.Broken> Check(IEnumerable<Course> courses, Fit.Land land, ICollection<string> gone = null, int most = 8) =>
            GameRules.All(courses.Select(c => new GameRules.New { curve = c.curve, a = c.A, b = c.B, fixedA = c.from != Entity.Null, fixedB = c.to != Entity.Null, limits = Of(c.prefab) }).ToList(), land, gone, most);
    }
}
