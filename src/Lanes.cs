using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using CarLane = Game.Net.CarLane;
using Edge = Game.Net.Edge;
using Flags = Game.Net.CarLaneFlags;
using Node = Game.Net.Node;
using SecondaryLane = Game.Net.SecondaryLane;
using SubLane = Game.Net.SubLane;

namespace CityMcp
{
    /// <summary>
    /// The lanes of a segment or junction: where each one leads, who gives way, lights and speed. Read from the lanes the game drives on,
    /// so it is right whichever mod made them. What the Traffic and Traffic Manager mods have set is marked.
    /// </summary>
    internal static class Lanes
    {
        /// <summary>The game counts speed in its own unit. This gives the numbers on the road signs, as Traffic Manager does.</summary>
        internal const float kSpeed = 1.8f;

        public static object Get(JObject a)
        {
            var em = City.EM;
            var e = City.Live(Fmt.Req(a, "id"));
            var o = new JObject { ["id"] = Fmt.Id(e) };
            var roads = new JArray();
            if (em.HasComponent<Edge>(e))
            {
                var d = em.GetComponentData<Edge>(e);
                o["prefab"] = City.PrefabOf(e);
                roads.Add(Arriving(e, d.m_End, false, null));
                roads.Add(Arriving(e, d.m_Start, true, null));
            }
            else if (em.HasComponent<Node>(e) && em.HasBuffer<ConnectedEdge>(e))
            {
                var ways = Ways(e);
                foreach (var c in em.GetBuffer<ConnectedEdge>(e, true))
                {
                    var d = em.GetComponentData<Edge>(c.m_Edge);
                    if (d.m_Start == e) roads.Add(Arriving(c.m_Edge, e, true, ways));
                    if (d.m_End == e) roads.Add(Arriving(c.m_Edge, e, false, ways));
                }
                if (em.HasComponent<Roundabout>(e)) o["roundabout"] = true;
                var lights = Lights(e);
                if (lights != null) o["traffic_lights"] = lights;
            }
            else throw new ToolError($"{Fmt.Id(e)} is not a road segment or junction.");
            o["roads"] = new JArray(roads.Where(r => ((JArray)r["lanes"]).Count > 0));
            o["mods"] = OtherMod.States(); // last, as reading can find out that a mod is not supported
            return o;
        }

        /// <summary>The connections inside a junction by the segment and lane they start from.</summary>
        private static Dictionary<(int edge, int lane), List<JObject>> Ways(Entity node)
        {
            var em = City.EM;
            var all = new Dictionary<(int, int), List<JObject>>();
            if (!em.HasBuffer<SubLane>(node)) return all;
            var edges = new Dictionary<int, Entity>();
            foreach (var c in em.GetBuffer<ConnectedEdge>(node, true)) edges[c.m_Edge.Index] = c.m_Edge;
            foreach (var s in em.GetBuffer<SubLane>(node, true))
            {
                var l = s.m_SubLane;
                bool car = em.HasComponent<CarLane>(l);
                if (!car && !em.HasComponent<Game.Net.TrackLane>(l) || em.HasComponent<MasterLane>(l) || em.HasComponent<SecondaryLane>(l)) continue;
                var lane = em.GetComponentData<Lane>(l);
                if (!edges.ContainsKey(lane.m_StartNode.GetOwnerIndex())) continue;
                var o = new JObject();
                if (edges.TryGetValue(lane.m_EndNode.GetOwnerIndex(), out var to))
                {
                    o["segment"] = Fmt.Id(to);
                    o["lane"] = lane.m_EndNode.GetLaneIndex() & 0xFF;
                }
                else o["into"] = "roundabout";
                if (!car) o["track"] = true;
                else
                {
                    var f = em.GetComponentData<CarLane>(l).m_Flags;
                    o["turn"] = (f & (Flags.UTurnLeft | Flags.UTurnRight)) != 0 ? "u-turn" : (f & Flags.TurnLeft) != 0 ? "left" : (f & Flags.TurnRight) != 0 ? "right" : (f & Flags.GentleTurnLeft) != 0 ? "slight_left" : (f & Flags.GentleTurnRight) != 0 ? "slight_right" : "straight";
                    string gives = Gives(f);
                    if (gives != null) o["priority"] = gives;
                    if ((f & Flags.Unsafe) != 0) o["unsafe"] = true;
                    if ((f & Flags.Forbidden) != 0) o["forbidden"] = true;
                }
                if (em.HasComponent<LaneSignal>(l))
                {
                    int mask = em.GetComponentData<LaneSignal>(l).m_GroupMask;
                    if (mask != 0) o["green_in"] = new JArray(Enumerable.Range(0, 16).Where(i => (mask >> i & 1) != 0).Select(i => i + 1));
                }
                var key = (lane.m_StartNode.GetOwnerIndex(), lane.m_StartNode.GetLaneIndex() & 0xFF);
                if (!all.TryGetValue(key, out var list)) all[key] = list = new List<JObject>();
                list.Add(o);
            }
            return all;
        }

        /// <summary>The directions in which one arriving lane can be left, by its number.</summary>
        internal static IEnumerable<string> Turns(Entity node, Entity edge, int lane) =>
            Ways(node).TryGetValue((edge.Index, lane), out var l) ? l.Select(o => (string)o["turn"]).Where(t => t != null).Distinct().ToList() : new List<string>();

        private static string Gives(Flags f) => (f & Flags.Stop) != 0 ? "stop" : (f & Flags.Yield) != 0 ? "yield" : (f & Flags.RightOfWay) != 0 ? "right_of_way" : null;

        /// <summary>The lanes of a segment that lead to one of its ends, from left to right for the driver.</summary>
        private static JObject Arriving(Entity edge, Entity node, bool start, Dictionary<(int, int), List<JObject>> ways)
        {
            var em = City.EM;
            var lanes = new List<(float x, JObject o)>();
            var road = new JObject { ["segment"] = Fmt.Id(edge), ["to_node"] = Fmt.Id(node) };
            var custom = new HashSet<int>(OtherMod.Traffic.List("connections", node).Where(c => ((Entity)ModShape.Get(c, "edgeEntity")) == edge && (Entity)ModShape.Get(c, "modifiedConnections") != Entity.Null).Select(c => (int)ModShape.Get(c, "laneIndex")));
            var signs = new Dictionary<int, string>();
            foreach (var p in OtherMod.Traffic.List("priorities", edge))
                if ((bool)ModShape.Get(p, "isEnd") != start) signs[(int)ModShape.Get(p, "laneIndex.x")] = ModShape.Get(p, "priority").ToString();
            var shared = new JArray();
            if (em.HasBuffer<SubLane>(edge) && em.HasComponent<Composition>(edge))
            {
                var shape = em.GetBuffer<NetCompositionLane>(em.GetComponentData<Composition>(edge).m_Edge, true);
                foreach (var s in em.GetBuffer<SubLane>(edge, true))
                {
                    var l = s.m_SubLane;
                    bool car = em.HasComponent<CarLane>(l);
                    if (!car && !em.HasComponent<Game.Net.TrackLane>(l) || !em.HasComponent<EdgeLane>(l) || em.HasComponent<SecondaryLane>(l)) continue;
                    if (em.GetComponentData<EdgeLane>(l).m_EdgeDelta.y != (start ? 0f : 1f)) continue;
                    if (em.HasComponent<MasterLane>(l))
                    {
                        var m = OtherMod.Manager.Data("master", l);
                        var group = m == null ? null : ModShape.VehicleRules(m);
                        if (group?.Count > 0) shared.Add(JObject.FromObject(group));
                        continue;
                    }
                    int index = em.GetComponentData<Lane>(l).m_EndNode.GetLaneIndex() & 0xFF;
                    float x = 0f;
                    LaneFlags f = 0;
                    foreach (var c in shape) if (c.m_Index == index) { x = c.m_Position.x; f = c.m_Flags; }
                    var o = new JObject { ["lane"] = index };
                    o["for"] = !car ? "track" : (f & LaneFlags.BicyclesOnly) != 0 ? "bicycles" : (f & LaneFlags.PublicOnly) != 0 ? "public_transport" : (f & LaneFlags.Track) != 0 ? "cars_and_track" : "cars";
                    if (car) o["speed_limit"] = Math.Round(em.GetComponentData<CarLane>(l).m_SpeedLimit * kSpeed);
                    var limit = OtherMod.Manager.Data("speed", l);
                    if (limit != null && ModShape.Get(limit, "m_Options").ToString() != "ResetToDefault") o["speed_set_by_traffic_manager"] = true;
                    var rules = OtherMod.Manager.Data("slave", l);
                    if (rules != null)
                    {
                        var v = ModShape.VehicleRules(rules);
                        if (v.Count > 0) o["vehicle_rules"] = JObject.FromObject(v);
                        if (ModShape.Get(rules, "m_Options").ToString() == "KeepInLane") o["keep_in_lane"] = true;
                    }
                    var route = em.HasComponent<SlaveLane>(l) ? null : OtherMod.Manager.Data("master", l);
                    if (route != null) o["vehicle_rules"] = JObject.FromObject(ModShape.VehicleRules(route));
                    if (signs.TryGetValue(index, out var sign) && sign != "Default") o["priority_set_by_traffic"] = sign;
                    if (custom.Contains(index)) o["connections_set_by_traffic"] = true;
                    if (ways != null) o["leads_to"] = new JArray(ways.TryGetValue((edge.Index, index), out var w) ? w : new List<JObject>());
                    lanes.Add((start ? -x : x, o));
                }
            }
            road["lanes"] = new JArray(lanes.OrderBy(l => l.x).Select(l => l.o));
            if (shared.Count > 0) road["vehicle_rules_for_lane_groups"] = shared;
            return road;
        }

        private static JObject Lights(Entity node)
        {
            var em = City.EM;
            if (!em.HasComponent<TrafficLights>(node)) return null;
            var t = em.GetComponentData<TrafficLights>(node);
            var o = new JObject { ["phases"] = t.m_SignalGroupCount, ["now_green"] = t.m_CurrentSignalGroup };
            var member = OtherMod.Manager.Data("member", node);
            if (member == null) return o;
            var group = (Entity)ModShape.Get(member, "m_TrafficLightGroup");
            var phases = OtherMod.Manager.List("phases", group);
            if (phases.Count > 0)
                o["phases_set_by_traffic_manager"] = new JArray(phases.Select((p, i) => new JObject
                {
                    ["phase"] = i + 1, ["untrusted_name"] = Fmt.Untrusted(ModShape.Get(p, "m_Name").ToString()),
                    ["min_duration"] = Convert.ToInt32(ModShape.Get(p, "m_MinimumDuration")), ["max_duration"] = Convert.ToInt32(ModShape.Get(p, "m_MaximumDuration")),
                    ["linked_with_next"] = (Convert.ToUInt32(ModShape.Get(p, "m_Options")) & 1) != 0
                }));
            var others = OtherMod.Manager.List("members", group).Select(m => (Entity)ModShape.Get(m, "m_TrafficLightMember")).Where(m => m != node).Select(Fmt.Id).ToArray();
            if (others.Length > 0) o["same_lights_as"] = new JArray(others);
            return o;
        }
    }
}
