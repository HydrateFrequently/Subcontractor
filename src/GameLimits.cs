using System;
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

        /// <summary>Diagnostics: every pillar the game can put under these road types, with the numbers that decide where it stands and what it
        /// hits (ObjectGeometryData size, legs, PillarData). Read from the loaded prefabs; one line a road type.</summary>
        public static string PillarSizes(IEnumerable<string> roads)
        {
            var em = City.EM; var all = City.Prefabs(); var lines = new List<string>();
            foreach (var road in roads)
            {
                var info = all.FirstOrDefault(x => x.name == road);
                if (info == null) { lines.Add(road + ": not found"); continue; }
                var g = em.HasComponent<NetGeometryData>(info.entity) ? em.GetComponentData<NetGeometryData>(info.entity) : default;
                var seen = new HashSet<Entity>(); var parts = new List<string>();
                void Walk(Entity e, int depth)
                {
                    if (depth > 3 || !seen.Add(e)) return;
                    if (em.HasComponent<PillarData>(e))
                    {
                        var pd = em.GetComponentData<PillarData>(e);
                        var o = em.HasComponent<ObjectGeometryData>(e) ? em.GetComponentData<ObjectGeometryData>(e) : default;
                        float anchor = em.HasComponent<PlaceableObjectData>(e) ? em.GetComponentData<PlaceableObjectData>(e).m_PlacementOffset.y : 0f;
                        parts.Add(System.FormattableString.Invariant($"{City.PrefabName(e)} {pd.m_Type} size {o.m_Size.x:0.##}x{o.m_Size.y:0.##}x{o.m_Size.z:0.##} (across x, high, along z) legs {o.m_LegSize.x:0.##}x{o.m_LegSize.y:0.##}x{o.m_LegSize.z:0.##} leg offset {o.m_LegOffset.x:0.##},{o.m_LegOffset.y:0.##} flags {o.m_Flags} offset range {pd.m_OffsetRange.min:0.##}..{pd.m_OffsetRange.max:0.##} anchor {anchor:0.##}"));
                    }
                    if (em.HasBuffer<SubObject>(e)) foreach (var x in em.GetBuffer<SubObject>(e, true)) Walk(x.m_Prefab, depth + 1);
                    if (em.HasBuffer<PlaceholderObjectElement>(e)) foreach (var x in em.GetBuffer<PlaceholderObjectElement>(e, true)) Walk(x.m_Object, depth + 1);
                }
                var subs = new List<string>();
                if (em.HasBuffer<SubObject>(info.entity))
                    foreach (var x in em.GetBuffer<SubObject>(info.entity, true))
                    {
                        subs.Add(System.FormattableString.Invariant($"{City.PrefabName(x.m_Prefab)} pos {x.m_Position.x:0.##},{x.m_Position.y:0.##},{x.m_Position.z:0.##} flags {x.m_Flags}"));
                        Walk(x.m_Prefab, 0);
                    }
                lines.Add(System.FormattableString.Invariant($"{road}: width {g.m_DefaultWidth:0.##}, elevated width {g.m_ElevatedWidth:0.##}, flags {g.m_Flags}; placed: {string.Join("; ", subs)}; pillars: {(parts.Count == 0 ? "none" : string.Join("; ", parts))}"));
            }
            return string.Join("\n", lines);
        }

        /// <summary>What the game would refuse about these roads, as far as the mod can tell without asking it. gone: roads that the same step removes.</summary>
        /// <param name="of">The numbers of the road types, read before: then it can run beside the game.</param>
        public static List<GameRules.Broken> Check(IEnumerable<Course> courses, Fit.Land land, ICollection<string> gone = null, int most = 8, Func<Entity, GameRules.Limits> of = null) =>
            GameRules.All(courses.Select(c => new GameRules.New { curve = c.curve, a = c.A, b = c.B, fixedA = c.from != Entity.Null, fixedB = c.to != Entity.Null, limits = (of ?? Of)(c.prefab) }).ToList(), land, gone, most);
    }
}
