using System;
using System.Collections.Generic;
using System.Linq;
using Game.City;
using Game.Prefabs;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// Gives the interchanges of Made their road types: the highway's own, the one with a lane more, a one-lane ramp and a road that crosses.
    /// They are what place_interchange falls back on where no ready-made one fits.
    /// </summary>
    internal static class MadeRoads
    {
        private const string kRamp = "Highway Oneway - 1 lane", kRoad = "Medium Road";
        private static readonly Dictionary<string, List<Design>> s_Known = new Dictionary<string, List<Design>>();

        /// <summary>"made" for any, or the name of one of them from an earlier answer.</summary>
        public static bool Is(string prefab) => Any(prefab) || prefab != null && prefab.StartsWith("Made ", StringComparison.OrdinalIgnoreCase);
        public static bool Any(string prefab) => string.Equals(prefab, "made", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Interchanges to measure for a highway of this type with its two carriageways so far apart, each kind in a few sizes. crossing: the road type
        /// of the smaller road, or null for a medium two-way one. Another highway gets the same type and gap. over: the other road passes over.
        /// Empty with a reason in why when the city has not the road types for it.
        /// </summary>
        public static List<Design> For(string joins, RoadKind highway, float gap, string crossing, out string why, bool over = true, float angle = 90f)
        {
            why = null;
            var none = new List<Design>();
            if (!highway.highway || !highway.oneway || highway.lanes < 1) { why = "An interchange is made to measure only on a highway with two carriageways."; return none; }
            bool fast = joins.StartsWith("highway", StringComparison.Ordinal), left = City.Sys<CityConfigurationSystem>().leftHandTraffic;
            var ramp = One(kRamp, k => k.highway && k.oneway && k.lanes == 1);
            var road = fast ? highway : crossing != null ? RoadKind.Of(City.Find(crossing, "road").entity) : One(kRoad, k => !k.highway && !k.oneway && k.lanes >= 2 && k.lanes <= 4);
            if (ramp == null || road == null) { why = $"This city has no {(ramp == null ? "one-lane highway ramp" : "two-way road")} unlocked yet, which an interchange made to measure needs."; return none; }
            if (!fast && road.oneway) { why = $"\"{road.name}\" is one-way. The road that crosses must be two-way."; return none; }
            if (!fast && road.highway) { why = $"\"{road.name}\" is a highway. Give a normal two-way road, or say highway_crosses or highway_ends."; return none; }
            gap = math.max(math.round(gap * 2f) / 2f, highway.width);
            var wide = Highway.Wider(highway, highway.lanes + 1);
            string key = string.Join("|", joins, highway.name, gap, road.name, ramp.name, wide?.name, left, over, math.round(angle));
            if (s_Known.TryGetValue(key, out var known) && known.All(d => Interchange.Roads(d).All(x => City.EM.Exists(x.prefab)))) return known;
            var low = over ? highway : road; var high = over ? road : highway;
            var spec = new Made.Spec
            {
                lanes = highway.lanes, width = highway.width, gap = gap, rampWidth = ramp.width, hand = left ? -1f : 1f, wider = wide != null, over = over, angle = angle,
                crossLanes = math.max(1, road.lanes), crossWidth = road.width, crossGap = fast ? gap : 0f,
                // As much as the two bodies need, and never under what a bridge over a highway looks right with.
                rise = math.clamp(math.ceil(low.above - high.below + 0.5f), 10f, 14f)
            };
            var r = new List<Design>();
            foreach (var d in Made.For(joins, spec))
            {
                var roads = new List<(Entity, CompositionFlags)>();
                foreach (var p in d.layout.pieces)
                {
                    var k = p.role == Role.Ramp ? ramp : p.role == Role.Crossing ? road : p.lanes == highway.lanes ? highway : Highway.Wider(highway, p.lanes);
                    if (k == null) break;
                    roads.Add((k.entity, default));
                }
                if (roads.Count < d.layout.pieces.Count) { why = $"There is no highway type like \"{highway.name}\" with the number of lanes that the ramps need."; continue; }
                d.roads = roads;
                r.Add(d);
            }
            if (r.Count == 0) return r;
            why = null;
            if (s_Known.Count > 60) s_Known.Clear();
            return s_Known[key] = r;
        }

        /// <summary>The road type with this name when it is unlocked, otherwise the cheapest one like it.</summary>
        internal static RoadKind One(string name, Func<RoadKind, bool> like)
        {
            var all = City.Prefabs().Where(p => p.category == "road" && !City.Locked(p.entity)).ToList();
            var known = all.FirstOrDefault(p => p.name == name);
            if (known != null && like(RoadKind.Of(known.entity))) return RoadKind.Of(known.entity);
            return all.OrderBy(p => p.cost).Select(p => RoadKind.Of(p.entity)).FirstOrDefault(like);
        }
    }
}
