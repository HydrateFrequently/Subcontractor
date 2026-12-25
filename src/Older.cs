using System.Collections.Generic;
using System.Linq;
using Game.Buildings;
using Game.Net;
using Game.Prefabs;
using Unity.Entities;

namespace CityMcp
{
    /// <summary>
    /// What was in the city before the agent's work. bulldoze and replace_road take roads and placed buildings of that kind only with
    /// player_agreed: the player is asked first, and that rule is kept here in the code and not only in the agent's instructions.
    /// Jobs of a plan have their own, stricter rule (Plans.Removes).
    /// </summary>
    internal static class Older
    {
        private static readonly HashSet<Entity> s_Made = new HashSet<Entity>();

        /// <summary>What a change of the agent made. An entity that is gone never matches again: its number is given out with a new version.</summary>
        public static void Made(IEnumerable<Entity> made) { lock (s_Made) foreach (var e in made) s_Made.Add(e); }

        public static bool IsMade(Entity e) { lock (s_Made) return s_Made.Contains(e); }

        /// <summary>Another city.</summary>
        public static void Forget() { lock (s_Made) s_Made.Clear(); }

        /// <summary>
        /// The ids among these that the agent did not make and that count: road segments, also those that end at a named junction, and buildings
        /// that somebody placed (signature buildings too). Zoned buildings, trees and props do not count. Main thread.
        /// </summary>
        public static List<string> Of(EntityManager em, IEnumerable<Entity> targets)
        {
            var all = new HashSet<Entity>();
            foreach (var e in targets)
            {
                if (!em.Exists(e)) continue;
                if (em.HasComponent<Edge>(e)) all.Add(e);
                else if (em.HasComponent<Node>(e) && em.HasBuffer<ConnectedEdge>(e)) { foreach (var c in em.GetBuffer<ConnectedEdge>(e, true)) { var d = em.GetComponentData<Edge>(c.m_Edge); if (d.m_Start == e || d.m_End == e) all.Add(c.m_Edge); } }
                else if (em.HasComponent<Building>(e) && em.HasComponent<PrefabRef>(e))
                {
                    var prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
                    if (!em.HasComponent<SpawnableBuildingData>(prefab) || em.HasComponent<SignatureBuildingData>(prefab)) all.Add(e);
                }
            }
            lock (s_Made) return all.Where(e => !s_Made.Contains(e)).Select(e => Fmt.Id(e)).ToList();
        }

        /// <summary>The refusal, or null when nothing of it is older or the player agreed.</summary>
        public static string Refuse(EntityManager em, IEnumerable<Entity> targets, bool agreed, string done)
        {
            if (agreed) return null;
            var older = Of(em, targets); if (older.Count == 0) return null;
            return $"Nothing was {done}. {older.Count} of these were there before your work ({string.Join(", ", older.Take(8))}{(older.Count > 8 ? ", …" : "")}). Ask the player first. When the player asked for exactly this or has agreed, call again with player_agreed true.";
        }
    }
}
