using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using CarLane = Game.Net.CarLane;
using Edge = Game.Net.Edge;
using General = Game.Prefabs.CompositionFlags.General;
using Node = Game.Net.Node;
using SecondaryLane = Game.Net.SecondaryLane;
using SubLane = Game.Net.SubLane;

namespace CityMcp
{
    /// <summary>What the tools for the Traffic and Traffic Manager mods share.</summary>
    internal static class LaneTools
    {
        public static EntityManager EM => City.EM;
        public static bool Alive(Entity e) => EM.Exists(e) && Labels.Alive(e);

        public static Entity Junction(string id)
        {
            var n = City.Live(id);
            if (!EM.HasComponent<Node>(n) || !EM.HasBuffer<ConnectedEdge>(n)) throw new ToolError($"{id} is not a junction. Give a node id, such as start_node or end_node from get_entity.");
            if (EM.HasComponent<Owner>(n)) throw new ToolError($"{id} belongs to a building and cannot be changed.");
            Land.Inside(EM.GetComponentData<Node>(n).m_Position.xz, 0.5f);
            return n;
        }

        public static Entity Segment(string id)
        {
            var e = City.Live(id);
            if (!EM.HasComponent<Edge>(e) || !EM.HasComponent<Road>(e) || !EM.HasComponent<Composition>(e) || !EM.HasBuffer<SubLane>(e)) throw new ToolError($"{id} is not a road segment.");
            if (EM.HasComponent<Owner>(e)) throw new ToolError($"{id} belongs to a building and cannot be changed.");
            return e;
        }

        /// <summary>The segments that end at a junction. Those that only pass by it are left out.</summary>
        public static List<Entity> Arms(Entity node)
        {
            var l = new List<Entity>();
            foreach (var c in EM.GetBuffer<ConnectedEdge>(node, true)) { var d = EM.GetComponentData<Edge>(c.m_Edge); if (d.m_Start == node || d.m_End == node) l.Add(c.m_Edge); }
            return l;
        }

        public static bool Starts(Entity edge, Entity node) => EM.GetComponentData<Edge>(edge).m_Start == node;
        public static General Kind(Entity node) { General g = 0; foreach (var e in Arms(node)) g |= RoadServices.NodeFlags(e, Starts(e, node)); return g; }

        /// <summary>The lanes of a segment that arrive at one of its ends, or leave from it, by their number.</summary>
        public static HashSet<int> At(Entity edge, Entity node, bool arriving)
        {
            float end = Starts(edge, node) ? 0f : 1f;
            var l = new HashSet<int>();
            foreach (var s in EM.GetBuffer<SubLane>(edge, true))
            {
                var e = s.m_SubLane;
                if (!EM.HasComponent<CarLane>(e) && !EM.HasComponent<Game.Net.TrackLane>(e) || !EM.HasComponent<EdgeLane>(e) || EM.HasComponent<SecondaryLane>(e) || EM.HasComponent<MasterLane>(e)) continue;
                var d = EM.GetComponentData<EdgeLane>(e).m_EdgeDelta;
                var lane = EM.GetComponentData<Lane>(e);
                if (arriving && d.y == end) l.Add(lane.m_EndNode.GetLaneIndex() & 0xFF);
                if (!arriving && d.x == end) l.Add(lane.m_StartNode.GetLaneIndex() & 0xFF);
            }
            return l;
        }

        public static NetCompositionLane Shape(Entity edge, int index)
        {
            foreach (var c in EM.GetBuffer<NetCompositionLane>(EM.GetComponentData<Composition>(edge).m_Edge, true)) if (c.m_Index == index) return c;
            throw new ToolError($"Segment {Fmt.Id(edge)} has no lane {index}. Use get_lanes.");
        }

        public static void Updated(Entity e) => City.Later.AddComponent<Updated>(e);

        public static JArray List(JObject a, string key, int max)
        {
            var l = a[key] as JArray ?? throw new ToolError($"\"{key}\" must be a list");
            if (l.Count > max) throw new ToolError($"\"{key}\" can have at most {max} entries.");
            return l;
        }
        public static JObject Item(JToken t, string key) => t as JObject ?? throw new ToolError($"Each entry of \"{key}\" must be an object.");
        public static int Index(JObject a)
        {
            float f = Fmt.In(a, "lane", 0, 255);
            return f == (int)f ? (int)f : throw new ToolError("\"lane\" must be a whole number from get_lanes.");
        }
    }

    /// <summary>Lane connections and lane priorities, as the Traffic mod keeps them.</summary>
    internal static class Junctions
    {
        private static EntityManager EM => City.EM;
        private static OtherMod Mod => OtherMod.Traffic;

        // ---- connections ----

        /// <summary>One lane with its own list of ways through the junction.</summary>
        private sealed class Ways { public object lane; public List<object> to; }

        private static List<Ways> Read(Entity node) => Mod.List("connections", node).Select(r => new Ways { lane = r, to = Mod.List("generated", (Entity)ModShape.Get(r, "modifiedConnections")) }).ToList();
        private static string Text(List<Ways> l) => string.Join("\n", l.Select(w => ModShape.Text(w.lane) + string.Join("", w.to.Select(ModShape.Text).OrderBy(x => x, StringComparer.Ordinal))).OrderBy(x => x, StringComparer.Ordinal));
        private static (Entity edge, int lane) Key(object row) => ((Entity)ModShape.Get(row, "edgeEntity"), (int)ModShape.Get(row, "laneIndex"));

        private static void Write(Entity node, List<Ways> all)
        {
            var fake = (Entity)ModShape.Static(Mod.Kind("defaults"), "FakePrefabRef");
            if (all.Count > 0 && !EM.Exists(fake)) throw new ToolError("The Traffic mod is not ready yet. Try again later.");
            foreach (var old in Mod.List("connections", node))
            {
                var e = (Entity)ModShape.Get(old, "modifiedConnections");
                if (EM.Exists(e) && Mod.Has("generated", e)) EM.DestroyEntity(e);
            }
            var rows = new List<object>();
            foreach (var w in all.OrderBy(w => Key(w.lane).edge).ThenBy(w => Key(w.lane).lane))
            {
                var e = EM.CreateEntity();
                var owner = Mod.New("owner");
                ModShape.Set(owner, "entity", node);
                Mod.Put("owner", e, owner);
                EM.AddComponentData(e, new PrefabRef(fake));
                Mod.PutRows("generated", e, w.to.OrderBy(g => (Entity)ModShape.Get(g, "targetEntity")).ThenBy(g => ((int2)ModShape.Get(g, "laneIndexMap")).y).ToList());
                ModShape.Set(w.lane, "modifiedConnections", e);
                rows.Add(w.lane);
            }
            if (rows.Count > 0) { Mod.PutRows("connections", node, rows); Mod.Mark("has_connections", node); }
            else { Mod.Drop("connections", node); Mod.Drop("has_connections", node); }
            LaneTools.Updated(node);
        }

        /// <summary>Which traffic a lane is for. The numbers are the Traffic mod's own: 1 cars, 2 train, 4 tram, 8 subway, 16 bicycles.</summary>
        private static int Users(NetCompositionLane c)
        {
            int u = 0;
            if ((c.m_Flags & LaneFlags.Road) != 0 && EM.HasComponent<CarLaneData>(c.m_Lane))
            {
                var r = EM.GetComponentData<CarLaneData>(c.m_Lane).m_RoadTypes;
                if ((r & RoadTypes.Car) != 0) u |= 1;
                if ((r & RoadTypes.Bicycle) != 0) u |= 16;
            }
            if ((c.m_Flags & LaneFlags.Track) != 0 && EM.HasComponent<TrackLaneData>(c.m_Lane)) u |= (int)EM.GetComponentData<TrackLaneData>(c.m_Lane).m_TrackTypes << 1;
            return u;
        }

        private static object Connection(Entity from, NetCompositionLane a, Entity to, NetCompositionLane b, bool isUnsafe)
        {
            int ua = Users(a), ub = Users(b), both = ua & ub;
            string where = $"lane {a.m_Index} of {Fmt.Id(from)} to lane {b.m_Index} of {Fmt.Id(to)}";
            if (both == 0) throw new ToolError($"No vehicle can use both ends of {where}.");
            if (from == to && (both & 14) != 0) throw new ToolError($"Tracks cannot turn back on the same road: {where}.");
            if (isUnsafe && (both & 14) != 0 && (both & 17) == 0) throw new ToolError($"A track connection cannot be unsafe: {where}.");
            PathMethod m = 0;
            if ((both & 1) != 0) m |= PathMethod.Road;
            if ((both & 16) != 0) m |= PathMethod.Bicycle;
            if ((both & 14) != 0) m |= PathMethod.Track;
            // The mod marks every way between a lane for bicycles alone and one shared with cars as unsafe.
            bool mixed = (ua & 17) == 17 && (ub & 17) == 16 || (ua & 17) == 16 && (ub & 17) == 17;
            var g = Mod.New("generated");
            ModShape.Set(g, "sourceEntity", from);
            ModShape.Set(g, "targetEntity", to);
            ModShape.Set(g, "laneIndexMap", new int2(a.m_Index, b.m_Index));
            ModShape.Set(g, "carriagewayAndGroupIndexMap", new int4(a.m_Carriageway, a.m_Group, b.m_Carriageway, b.m_Group));
            ModShape.Set(g, "lanePositionMap", new float3x2(a.m_Position, b.m_Position));
            ModShape.Set(g, "method", (int)m);
            ModShape.Set(g, "isUnsafe", isUnsafe || mixed);
            return g;
        }

        public static async Task<object> Connect(JObject a)
        {
            var undo = Undo.Current;
            bool dry = Fmt.B(a, "dry_run");
            Func<(Entity node, List<Ways> now, object report)> plan = () =>
            {
                Mod.Need();
                var node = LaneTools.Junction(Fmt.Req(a, "node_id"));
                if ((LaneTools.Kind(node) & General.Roundabout) != 0) throw new ToolError("The Traffic mod cannot change the lanes of a roundabout.");
                bool all = Fmt.B(a, "reset_all");
                if (all && a["lanes"] != null) throw new ToolError("Give either lanes or reset_all.");
                var arms = LaneTools.Arms(node);
                var now = all ? new List<Ways>() : Read(node);
                int set = 0, reset = 0;
                var banned = new HashSet<string>();
                var seen = new HashSet<(Entity, int)>();
                if (!all) foreach (var t in LaneTools.List(a, "lanes", 100))
                {
                    var o = LaneTools.Item(t, "lanes");
                    var from = LaneTools.Segment(Fmt.Req(o, "segment"));
                    int index = LaneTools.Index(o);
                    if (!arms.Contains(from)) throw new ToolError($"{Fmt.Id(from)} does not end at this junction.");
                    if (!LaneTools.At(from, node, true).Contains(index)) throw new ToolError($"Lane {index} of {Fmt.Id(from)} does not arrive at this junction. Use get_lanes.");
                    if (!seen.Add((from, index))) throw new ToolError($"Lane {index} of {Fmt.Id(from)} is in the list twice. Give all its targets in one entry.");
                    now.RemoveAll(w => Key(w.lane) == (from, index));
                    if (Fmt.B(o, "reset")) { if (o["to"] != null) throw new ToolError("Give either to or reset for a lane."); reset++; continue; }
                    var shape = LaneTools.Shape(from, index);
                    var to = new List<object>();
                    var targets = new HashSet<(Entity, int)>();
                    foreach (var x in LaneTools.List(o, "to", 50))
                    {
                        var p = LaneTools.Item(x, "to");
                        var edge = LaneTools.Segment(Fmt.Req(p, "segment"));
                        int lane = LaneTools.Index(p);
                        if (!arms.Contains(edge)) throw new ToolError($"{Fmt.Id(edge)} does not end at this junction.");
                        if (!LaneTools.At(edge, node, false).Contains(lane)) throw new ToolError($"Lane {lane} of {Fmt.Id(edge)} does not lead away from this junction. Lanes that do: {string.Join(", ", LaneTools.At(edge, node, false).OrderBy(i => i))}.");
                        if (!targets.Add((edge, lane))) continue;
                        to.Add(Connection(from, shape, edge, LaneTools.Shape(edge, lane), Fmt.B(p, "unsafe")));
                    }
                    var row = Mod.New("connections");
                    ModShape.Set(row, "laneIndex", index);
                    ModShape.Set(row, "carriagewayAndGroup", new int2(shape.m_Carriageway, shape.m_Group));
                    ModShape.Set(row, "lanePosition", shape.m_Position);
                    ModShape.Set(row, "edgeEntity", from);
                    now.Add(new Ways { lane = row, to = to });
                    set++;
                    var bans = RoadServices.Describe(from)?[LaneTools.Starts(from, node) ? "at_start_node" : "at_end_node"]?["turn_bans"] as JArray;
                    if (bans?.Count > 0) banned.Add(Fmt.Id(from));
                }
                if (!all && set + reset == 0) throw new ToolError("\"lanes\" is empty.");
                return (node, now, new { ok = true, dry_run = dry ? true : (bool?)null, lanes_set = set, lanes_reset = all ? (object)"all" : reset, also_has_turn_bans = banned.Count > 0 ? banned.ToArray() : null });
            };
            if (dry) return await MainThreadSystem.City(() => plan().report);
            await Saves.BeforeWrite();
            return await MainThreadSystem.City(() =>
            {
                var (node, now, report) = plan();
                var old = Read(node);
                string after = Text(now);
                if (after == Text(old)) return report;
                Undo.Add(undo, "lane connections set back", () => MainThreadSystem.City(() =>
                {
                    if (!LaneTools.Alive(node)) return UndoResult.Gone;
                    if (Text(Read(node)) != after) return UndoResult.Theirs;
                    var arms = LaneTools.Arms(node);
                    Write(node, old.Where(w => arms.Contains(Key(w.lane).edge)).Select(w => new Ways { lane = w.lane, to = w.to.Where(g => arms.Contains((Entity)ModShape.Get(g, "targetEntity"))).ToList() }).ToList());
                    return new UndoResult();
                }));
                Write(node, now);
                return report;
            });
        }

        // ---- priorities ----

        private static string Text(List<object> rows) => string.Join("", rows.Select(ModShape.Text).OrderBy(x => x, StringComparer.Ordinal));

        private static void Write(Entity edge, List<object> rows)
        {
            if (rows.Count > 0) { Mod.PutRows("priorities", edge, rows); Mod.Mark("has_priorities", edge); }
            else { Mod.Drop("priorities", edge); Mod.Drop("has_priorities", edge); }
            var d = EM.GetComponentData<Edge>(edge);
            foreach (var e in new[] { edge, d.m_Start, d.m_End }) LaneTools.Updated(e);
        }

        public static object Priority(JObject a, Undo.Entry undo)
        {
            Mod.Need();
            var node = LaneTools.Junction(Fmt.Req(a, "node_id"));
            var kind = LaneTools.Kind(node);
            if ((kind & General.TrafficLights) != 0) throw new ToolError("This junction has traffic lights, which decide who goes first. Remove them with set_road_service before you set priorities.");
            if ((kind & (General.Roundabout | General.LevelCrossing)) != 0) throw new ToolError("The Traffic mod cannot set priorities at a roundabout or level crossing.");
            var arms = LaneTools.Arms(node);
            if (arms.Count(e => EM.HasComponent<Road>(e)) < 3) throw new ToolError("Priorities need a junction of at least three roads.");
            string given = Fmt.Req(a, "priority");
            string want = given == "default" ? "Default" : given == "right_of_way" ? "RightOfWay" : given == "yield" ? "Yield" : given == "stop" ? "Stop" : throw new ToolError("\"priority\" must be right_of_way, yield, stop or default.");
            // Everything is checked before the first change.
            var plans = new List<(Entity edge, List<object> old, List<object> now)>();
            foreach (var t in LaneTools.List(a, "segments", 20))
            {
                var edge = LaneTools.Segment((string)t);
                if (!arms.Contains(edge)) throw new ToolError($"{Fmt.Id(edge)} does not end at this junction.");
                if (plans.Any(p => p.edge == edge)) continue;
                bool start = LaneTools.Starts(edge, node);
                var at = LaneTools.At(edge, node, true);
                var lanes = a["lanes"] == null ? at.ToList() : LaneTools.List(a, "lanes", 50).Select(x => LaneTools.Index(new JObject { ["lane"] = x })).Distinct().ToList();
                if (a["lanes"] != null && a["segments"].Count() > 1) throw new ToolError("With lanes, give one segment.");
                foreach (int i in lanes) if (!at.Contains(i)) throw new ToolError($"Lane {i} of {Fmt.Id(edge)} does not arrive at this junction. Use get_lanes.");
                var old = Mod.List("priorities", edge);
                var now = old.Where(r => !((bool)ModShape.Get(r, "isEnd") != start && lanes.Contains((int)ModShape.Get(r, "laneIndex.x")))).ToList();
                if (want != "Default")
                    foreach (int i in lanes)
                    {
                        var c = LaneTools.Shape(edge, i);
                        var r = Mod.New("priorities");
                        ModShape.Set(r, "laneIndex", new int3(c.m_Index, c.m_Group, c.m_Carriageway));
                        ModShape.Set(r, "priority", want);
                        ModShape.Set(r, "isEnd", !start);
                        now.Add(r);
                    }
                plans.Add((edge, old, now));
            }
            if (plans.Count == 0) throw new ToolError("\"segments\" is empty.");
            int changed = 0;
            foreach (var p in plans)
            {
                string after = Text(p.now);
                if (after == Text(p.old)) continue;
                changed++;
                Undo.Add(undo, "lane priorities set back", () => MainThreadSystem.City(() =>
                {
                    if (!LaneTools.Alive(p.edge)) return UndoResult.Gone;
                    if (Text(Mod.List("priorities", p.edge)) != after) return UndoResult.Theirs;
                    Write(p.edge, p.old);
                    return new UndoResult();
                }));
                Write(p.edge, p.now);
            }
            return new { ok = true, segments_changed = changed };
        }
    }

    /// <summary>Speed limits and vehicle rules of lanes, as the Traffic Manager mod keeps them, and its setting for buses at stops.</summary>
    internal static class LaneRules
    {
        private static EntityManager EM => City.EM;
        private static OtherMod Mod => OtherMod.Manager;

        /// <summary>What one lane has now. Null where the mod has nothing.</summary>
        private sealed class State { public object speed, route, choice; public string Text => (speed == null || !Kept(speed) ? "-" : ModShape.Text(speed)) + ModShape.Text(route) + ModShape.Text(choice); }
        private static bool Kept(object speed) => ModShape.Get(speed, "m_Options").ToString() != "ResetToDefault";

        /// <summary>The pieces of each lane of a segment by lane number. A lane can have two, one for each half.</summary>
        private static Dictionary<int, List<Entity>> Pieces(Entity edge)
        {
            var known = new HashSet<int>();
            foreach (var c in EM.GetBuffer<NetCompositionLane>(EM.GetComponentData<Composition>(edge).m_Edge, true)) if ((c.m_Flags & LaneFlags.Road) != 0) known.Add(c.m_Index);
            var d = new Dictionary<int, List<Entity>>();
            foreach (var s in EM.GetBuffer<SubLane>(edge, true))
            {
                var e = s.m_SubLane;
                if (!EM.HasComponent<CarLane>(e) || !EM.HasComponent<EdgeLane>(e) || EM.HasComponent<SecondaryLane>(e)) continue;
                int i = EM.GetComponentData<Lane>(e).m_MiddleNode.GetLaneIndex();
                if (i > 0xFFF || !known.Contains(i & 0xFF)) continue; // side connections count down from the top
                if (!d.TryGetValue(i & 0xFF, out var l)) d[i & 0xFF] = l = new List<Entity>();
                l.Add(e);
            }
            return d;
        }

        private static State Read(Entity lane) => new State { speed = Mod.Data("speed", lane), route = Mod.Data("master", lane), choice = Mod.Data("slave", lane) };

        private static void Write(Dictionary<int, List<Entity>> pieces, Dictionary<int, State> want)
        {
            foreach (var w in want)
                if (pieces.TryGetValue(w.Key, out var l))
                    foreach (var e in l)
                    {
                        if (w.Value.speed != null) Mod.Put("speed", e, w.Value.speed);
                        else if (Mod.Has("speed", e)) { var r = Mod.New("speed"); ModShape.Set(r, "m_Options", "ResetToDefault"); Mod.Put("speed", e, r); } // the mod puts the road's own limit back
                        if (w.Value.route != null) Mod.Put("master", e, w.Value.route); else Mod.Drop("master", e);
                        if (w.Value.choice != null) Mod.Put("slave", e, w.Value.choice); else Mod.Drop("slave", e);
                        LaneTools.Updated(e);
                    }
            // Vehicles on their way look for a new route.
            var t = Mod.Kind("reprocess");
            var system = City.W.GetExistingSystemManaged(t);
            if (system != null) t.GetProperty("Reprocess").SetValue(system, true);
        }

        private static object Changed(object rules, string kind, JObject vehicles, bool? keep)
        {
            var r = rules ?? Mod.New(kind);
            if (vehicles != null)
                foreach (var v in vehicles)
                {
                    string name = v.Key, rule = ((string)v.Value ?? "").ToLowerInvariant();
                    if (!ModShape.Vehicle(ref name)) throw new ToolError($"\"{Fmt.Cut(v.Key, 40)}\" is not a kind of vehicle here. Use one of: {ModShape.Vehicles}.");
                    if (rule != "prefer" && rule != "forbidden" && rule != "disallow" && rule != "none") throw new ToolError($"The rule for {name} must be prefer, disallow, forbidden or none.");
                    ModShape.Set(r, "m_VehicleRules.m_" + name + ".m_Option", char.ToUpperInvariant(rule[0]) + rule.Substring(1));
                }
            if (keep != null) ModShape.Set(r, "m_Options", keep.Value ? "KeepInLane" : "None");
            return ModShape.Text(r) == ModShape.Text(Mod.New(kind)) ? null : r;
        }

        public static object Set(JObject a, Undo.Entry undo)
        {
            Mod.Need();
            bool reset = Fmt.B(a, "reset");
            bool speedGiven = a["speed_limit"] != null && a["speed_limit"].Type != JTokenType.Null;
            float speed = speedGiven ? Fmt.In(a, "speed_limit", 5f, 240f) : 0f;
            var vehicles = a["vehicles"] == null || a["vehicles"].Type == JTokenType.Null ? null : a["vehicles"] as JObject ?? throw new ToolError("\"vehicles\" must be an object, such as {\"DeliveryTruck\":\"forbidden\"}.");
            bool? keep = a["keep_in_lane"] == null || a["keep_in_lane"].Type == JTokenType.Null ? (bool?)null : Fmt.B(a, "keep_in_lane");
            if (reset ? speedGiven || vehicles != null || keep != null : !speedGiven && vehicles == null && keep == null) throw new ToolError("Give speed_limit, vehicles or keep_in_lane, or only reset.");
            var only = a["lanes"] == null || a["lanes"].Type == JTokenType.Null ? null : new HashSet<int>(LaneTools.List(a, "lanes", 50).Select(x => LaneTools.Index(new JObject { ["lane"] = x })));
            var ids = LaneTools.List(a, "ids", 200);
            if (ids.Count == 0) throw new ToolError("\"ids\" is empty.");
            if (only != null && ids.Count > 1 && ids.Select(i => City.PrefabOf(LaneTools.Segment((string)i))).Distinct().Count() > 1) throw new ToolError("With lanes, the segments must have the same road type, because lane numbers differ between types.");

            var plans = new List<(Entity edge, Dictionary<int, State> old, Dictionary<int, State> now)>();
            foreach (var t in ids)
            {
                var edge = LaneTools.Segment((string)t);
                if (plans.Any(p => p.edge == edge)) continue;
                var curve = EM.GetComponentData<Curve>(edge).m_Bezier;
                for (int i = 0; i <= 10; i++) Land.Inside(MathUtils.Position(curve, i / 10f).xz, 0.5f);
                var pieces = Pieces(edge);
                if (only != null) foreach (int i in only) if (!pieces.ContainsKey(i)) throw new ToolError($"Segment {Fmt.Id(edge)} has no lane {i} for road vehicles. Use get_lanes.");
                var old = new Dictionary<int, State>();
                var now = new Dictionary<int, State>();
                foreach (var p in pieces)
                {
                    var e = p.Value[0];
                    bool slave = EM.HasComponent<SlaveLane>(e);
                    if (only != null && !only.Contains(p.Key)) continue;
                    old[p.Key] = Read(e);
                    if (reset) { now[p.Key] = new State(); continue; }
                    var s = Read(e);
                    if (speedGiven) { s.speed = Mod.New("speed"); ModShape.Set(s.speed, "m_SpeedLimit", speed / Lanes.kSpeed); }
                    // A road with several lanes in one direction has rules for the route on the whole group, and rules for the choice between its lanes.
                    if (!slave) s.route = vehicles == null ? s.route : Changed(s.route, "master", vehicles, null);
                    else if (only != null || keep != null) s.choice = Changed(s.choice, "slave", only != null ? vehicles : null, keep);
                    now[p.Key] = s;
                }
                plans.Add((edge, old, now));
            }
            int changed = 0;
            foreach (var p in plans)
            {
                if (p.now.All(n => n.Value.Text == p.old[n.Key].Text)) continue;
                changed++;
                Undo.Add(undo, "lane rules set back", () => MainThreadSystem.City(() =>
                {
                    if (!LaneTools.Alive(p.edge)) return UndoResult.Gone;
                    var pieces = Pieces(p.edge);
                    if (p.now.Any(n => !pieces.TryGetValue(n.Key, out var l) || Read(l[0]).Text != n.Value.Text)) return UndoResult.Theirs;
                    Write(pieces, p.old);
                    return new UndoResult();
                }));
                Write(Pieces(p.edge), p.now);
            }
            return new { ok = true, segments_changed = changed, unchanged = plans.Count - changed };
        }

        public static object Boarding(JObject a, Undo.Entry undo)
        {
            Mod.Need();
            bool on = Fmt.B(a, "several_buses_at_once");
            if (a["several_buses_at_once"] == null) throw new ToolError("missing \"several_buses_at_once\"");
            var settings = ModShape.Static(Mod.Kind("mod"), "s_Settings") as Game.Settings.Setting ?? throw new ToolError("The settings of the Traffic Manager mod were not found.");
            var p = Mod.Kind("settings").GetProperty("EnableConcurrentBusBoarding");
            bool was = (bool)p.GetValue(settings);
            if (was != on)
            {
                Action<bool> set = v => { p.SetValue(settings, v); settings.ApplyAndSave(); };
                Undo.Add(undo, "bus boarding set back", () => MainThreadSystem.City(() => { if ((bool)p.GetValue(settings) != on) return UndoResult.Theirs; set(was); return new UndoResult(); }));
                set(on);
            }
            return new { ok = true, several_buses_at_once = on, before = was, note = "This setting of the Traffic Manager mod counts for every city, not only this one." };
        }
    }
}
