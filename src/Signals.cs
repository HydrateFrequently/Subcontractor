using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Game.Net;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Game.UI;

namespace CityMcp
{
    /// <summary>
    /// Light phases of junctions, as the Traffic Manager mod keeps them: a group of junctions has a list of phases, and each junction has
    /// for every road and direction the phases in which it is green. Several junctions in one group change together.
    /// </summary>
    internal static class Signals
    {
        private const int kMaxPhases = 16;
        private static EntityManager EM => City.EM;
        private static OtherMod Mod => OtherMod.Manager;

        // ---- state, for undo ----

        private sealed class Group { public List<Entity> members; public object data; public List<object> phases; public string name; }
        private sealed class Masks { public List<object> edges, lanes; }
        /// <summary>Groups are kept by their junctions, because the mod makes a new group object each time.</summary>
        private sealed class State { public List<Entity> nodes; public List<Group> groups = new List<Group>(); public Dictionary<Entity, Masks> masks = new Dictionary<Entity, Masks>(); }

        private static Entity GroupOf(Entity node) { var m = Mod.Data("member", node); return m == null ? Entity.Null : (Entity)ModShape.Get(m, "m_TrafficLightGroup"); }
        private static List<Entity> Members(Entity group) => Mod.List("members", group).Select(m => (Entity)ModShape.Get(m, "m_TrafficLightMember")).ToList();

        private static State Read(IEnumerable<Entity> nodes)
        {
            var s = new State();
            var all = new HashSet<Entity>(nodes);
            var groups = new HashSet<Entity>(all.Select(GroupOf).Where(g => Mod.Has("group", g)));
            foreach (var g in groups)
            {
                var members = Members(g).Where(LaneTools.Alive).ToList();
                all.UnionWith(members);
                s.groups.Add(new Group { members = members, data = Mod.Data("group", g), phases = Mod.List("phases", g), name = City.Sys<NameSystem>().TryGetCustomName(g, out var n) ? n : null });
            }
            s.nodes = all.ToList();
            foreach (var n in all) s.masks[n] = new Masks { edges = Mod.Has("edges", n) ? Mod.List("edges", n) : null, lanes = Mod.Has("lanes", n) ? Mod.List("lanes", n) : null };
            return s;
        }

        private static string Text(State s)
        {
            string Rows(IEnumerable<object> l) => l == null ? "" : string.Join("", l.Select(ModShape.Text).OrderBy(x => x, StringComparer.Ordinal));
            return string.Join("\n", s.groups.Select(g => string.Join(",", g.members.Select(Fmt.Id).OrderBy(x => x, StringComparer.Ordinal)) + string.Join("", g.phases.Select(ModShape.Text))
                + string.Join("", g.members.OrderBy(m => m).Select(m => Rows(s.masks[m].edges) + Rows(s.masks[m].lanes?.Where(l => PerLane(s.masks[m].edges, (Entity)ModShape.Get(l, "m_Edge"))))))).OrderBy(x => x, StringComparer.Ordinal));
        }

        private static bool PerLane(List<object> edges, Entity edge) => edges != null && edges.Any(e => (Entity)ModShape.Get(e, "m_Edge") == edge && ModShape.Get(e, "m_Options").ToString() == "PerLane");

        private static void Leave(Entity node)
        {
            var g = GroupOf(node);
            Mod.Drop("member", node);
            if (!Mod.Has("members", g)) return;
            var rest = Mod.List("members", g).Where(m => (Entity)ModShape.Get(m, "m_TrafficLightMember") != node).ToList();
            if (rest.Count > 0) Mod.PutRows("members", g, rest); else EM.DestroyEntity(g);
        }

        private static Entity Join(List<Entity> nodes, object data, List<object> phases)
        {
            var g = EM.CreateEntity();
            Mod.Put("group", g, data);
            Mod.PutRows("members", g, nodes.Select(n => { var m = Mod.New("members"); ModShape.Set(m, "m_TrafficLightMember", n); return m; }).ToList());
            Mod.PutRows("phases", g, phases);
            foreach (var n in nodes) { var m = Mod.New("member"); ModShape.Set(m, "m_TrafficLightGroup", g); Mod.Put("member", n, m); }
            return g;
        }

        private static void Rows(string what, Entity node, List<object> rows) { if (rows == null) Mod.Drop(what, node); else Mod.PutRows(what, node, rows); }

        private static void Write(State s)
        {
            var nodes = s.nodes.Where(n => LaneTools.Alive(n)).ToList();
            foreach (var n in nodes) Leave(n);
            foreach (var g in s.groups)
            {
                var members = g.members.Where(m => LaneTools.Alive(m) && EM.HasComponent<TrafficLights>(m)).ToList();
                if (members.Count == 0) continue;
                var made = Join(members, Mod.New("group"), g.phases);
                var data = Mod.New("group");
                ModShape.Set(data, "m_Options", Convert.ToInt32(ModShape.Get(g.data, "m_Options"))); // the running state starts over
                Mod.Put("group", made, data);
                if (g.name != null) City.Sys<NameSystem>().SetCustomName(made, g.name);
            }
            foreach (var n in nodes) { Rows("edges", n, s.masks[n].edges); Rows("lanes", n, s.masks[n].lanes); LaneTools.Updated(n); }
        }

        // ---- the plan ----

        private sealed class Green { public ushort walk; public readonly ushort[] turns = new ushort[5]; public readonly Dictionary<int, ushort[]> lanes = new Dictionary<int, ushort[]>(); }
        private sealed class Plan { public List<Entity> nodes; public List<object> phases = new List<object>(); public Dictionary<(Entity node, Entity edge), Green> green = new Dictionary<(Entity, Entity), Green>(); public string[] never; }

        private static int[] Directions(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return new[] { 0, 1, 2, 3, 4 };
            if (!(t is JArray l) || l.Count == 0) throw new ToolError("\"turns\" must be a list of straight, left, right and u-turn.");
            return l.SelectMany(x => { switch ((string)x) { case "straight": return new[] { 0 }; case "left": return new[] { 1 }; case "right": return new[] { 2 }; case "u-turn": return new[] { 3, 4 }; default: throw new ToolError("\"turns\" can have straight, left, right and u-turn. Slight turns count as straight."); } }).Distinct().ToArray();
        }

        private static List<Entity> Nodes(JObject a)
        {
            Mod.Need();
            var nodes = LaneTools.List(a, "node_ids", 20).Select(i => LaneTools.Junction((string)i)).Distinct().ToList();
            if (nodes.Count == 0) throw new ToolError("\"node_ids\" is empty.");
            foreach (var n in nodes)
            {
                if (!EM.HasComponent<TrafficLights>(n)) throw new ToolError($"{Fmt.Id(n)} has no traffic lights. Add them with set_road_service first.");
                if ((EM.GetComponentData<TrafficLights>(n).m_Flags & TrafficLightFlags.MoveableBridge) != 0) throw new ToolError($"{Fmt.Id(n)} is a moveable bridge, and its lights cannot be changed.");
            }
            return nodes;
        }

        private static Plan Make(JObject a)
        {
            var plan = new Plan { nodes = Nodes(a) };
            var phases = LaneTools.List(a, "phases", kMaxPhases);
            if (phases.Count == 0) throw new ToolError("\"phases\" is empty. Use reset to go back to the game's own lights.");
            foreach (var n in plan.nodes) foreach (var e in LaneTools.Arms(n)) plan.green[(n, e)] = new Green();
            for (int i = 0; i < phases.Count; i++)
            {
                var p = LaneTools.Item(phases[i], "phases");
                ushort bit = (ushort)(1 << i);
                var row = Mod.New("phases");
                float min = Fmt.In(p, "min", 0, 255, 3), max = Fmt.In(p, "max", 0, 255, 255);
                if (max < min) throw new ToolError($"In phase {i + 1}, max is less than min.");
                ModShape.Set(row, "m_MinimumDuration", (int)min);
                ModShape.Set(row, "m_MaximumDuration", (int)max);
                ModShape.Set(row, "m_Options", Fmt.B(p, "linked_with_next") ? 1 : 0);
                foreach (var f in new[] { "m_TargetDurationMultiplier", "m_TurnsSinceLastRunExponent", "m_CarLaneOccupiedMultiplier", "m_TrackLaneOccupiedMultiplier", "m_PedestrianLaneOccupiedMultiplier", "m_WeightedWaitingMultiplier" }) ModShape.Set(row, f, 1f);
                FixedString64Bytes name = default;
                name.CopyFromTruncated(Labels.Clean(p) ?? "");
                ModShape.Set(row, "m_Name", name);
                plan.phases.Add(row);

                List<(Entity node, Entity edge)> Where(string segment, string node)
                {
                    var e = LaneTools.Segment(segment);
                    var l = plan.green.Keys.Where(k => k.Item2 == e && (node == null || Fmt.Id(k.Item1) == node)).ToList();
                    if (l.Count == 0) throw new ToolError($"{segment} does not end at {node ?? "one of these junctions"}.");
                    if (l.Count > 1) throw new ToolError($"{segment} lies between two of these junctions. Add node_id to say at which end.");
                    return l;
                }
                if (p["green"] != null)
                    foreach (var t in LaneTools.List(p, "green", 60))
                    {
                        var g = LaneTools.Item(t, "green");
                        var k = Where(Fmt.Req(g, "segment"), Fmt.S(g, "node_id"))[0];
                        var masks = plan.green[k].turns;
                        if (g["lane"] != null && g["lane"].Type != JTokenType.Null)
                        {
                            int lane = LaneTools.Index(g);
                            if (!LaneTools.At(k.edge, k.node, true).Contains(lane)) throw new ToolError($"Lane {lane} of {Fmt.Id(k.edge)} does not arrive at this junction. Use get_lanes.");
                            if (!plan.green[k].lanes.TryGetValue(lane, out masks)) plan.green[k].lanes[lane] = masks = new ushort[5];
                        }
                        foreach (int d in Directions(g["turns"])) masks[d] |= bit;
                    }
                if (Fmt.B(p, "all_crossings")) foreach (var g in plan.green.Values) g.walk |= bit;
                if (p["crossings"] != null)
                    foreach (var t in LaneTools.List(p, "crossings", 60))
                        plan.green[t is JObject c ? Where(Fmt.Req(c, "segment"), Fmt.S(c, "node_id"))[0] : Where((string)t, null)[0]].walk |= bit;
            }
            // Traffic that never gets a green light would wait for ever.
            var never = new List<string>();
            foreach (var g in plan.green)
            {
                if (!EM.HasBuffer<Game.Net.SubLane>(g.Key.edge)) continue;
                foreach (int lane in LaneTools.At(g.Key.edge, g.Key.node, true))
                    foreach (string turn in Lanes.Turns(g.Key.node, g.Key.edge, lane))
                    {
                        var d = Directions(new JArray(turn.StartsWith("slight") ? "straight" : turn));
                        if (d.All(i => g.Value.turns[i] == 0 && !(g.Value.lanes.TryGetValue(lane, out var own) && own[i] != 0))) never.Add($"{Fmt.Id(g.Key.edge)} lane {lane} {turn}");
                    }
            }
            plan.never = never.Distinct().Take(40).ToArray();
            return plan;
        }

        private static void Fill(object row, ushort[] turns, ushort[] more, ushort walk)
        {
            for (int i = 0; i < 5; i++)
                foreach (string kind in new[] { "Car", "Track" }) ModShape.Set(row, "m_GroupMasks.m_" + kind + ".m_" + ModShape.Turns[i] + ".m_GroupMask", turns[i] | (more == null ? 0 : more[i]));
            ModShape.Set(row, "m_GroupMasks.m_Pedestrian.m_GroupMask", (int)walk);
        }

        /// <summary>Writes the lights of single lanes. The mod lists the lanes itself, a moment after the junction joined a group. False: not there yet.</summary>
        private static bool FillLanes(Plan plan)
        {
            foreach (var n in plan.nodes) if (!LaneTools.Alive(n)) throw new ToolError("The junction was changed meanwhile. Query the area again.");
            var special = plan.green.Where(g => g.Value.lanes.Count > 0).ToList();
            foreach (var node in special.Select(g => g.Key.node).Distinct())
            {
                var rows = Mod.List("lanes", node);
                var todo = new HashSet<(Entity, int)>(special.Where(g => g.Key.node == node).SelectMany(g => g.Value.lanes.Keys.Select(l => (g.Key.edge, l))));
                foreach (var r in rows)
                {
                    var edge = (Entity)ModShape.Get(r, "m_Edge");
                    var lane = (Entity)ModShape.Get(r, "m_SubLane");
                    if (!plan.green.TryGetValue((node, edge), out var g) || !EM.Exists(lane) || !EM.HasComponent<Lane>(lane)) continue;
                    var end = EM.GetComponentData<Lane>(lane).m_EndNode;
                    ushort[] own = null;
                    if (end.GetOwnerIndex() == edge.Index) { int i = end.GetLaneIndex() & 0xFF; if (g.lanes.TryGetValue(i, out own)) todo.Remove((edge, i)); }
                    Fill(r, g.turns, own, g.walk);
                }
                if (todo.Count > 0) return false;
                Mod.PutRows("lanes", node, rows);
                Mod.PutRows("edges", node, EdgeRows(plan, node, true));
                LaneTools.Updated(node);
            }
            return true;
        }

        private static List<object> EdgeRows(Plan plan, Entity node, bool perLane) => plan.green.Where(g => g.Key.node == node).Select(g =>
        {
            var r = Mod.New("edges");
            ModShape.Set(r, "m_Edge", g.Key.edge);
            ModShape.Set(r, "m_Options", perLane && g.Value.lanes.Count > 0 ? 1 : 0);
            Fill(r, g.Value.turns, null, g.Value.walk);
            return r;
        }).ToList();

        // ---- the tool ----

        /// <summary>The mod gives every lane its own signal a moment after a junction joins a group. The junction must be looked at again after that.</summary>
        private static async Task Again(List<Entity> nodes)
        {
            await Task.Delay(200);
            await MainThreadSystem.City<object>(() => { foreach (var n in nodes) if (LaneTools.Alive(n)) LaneTools.Updated(n); return null; });
        }

        private static async Task<UndoResult> Twice(Task<UndoResult> first, List<Entity> nodes)
        {
            var r = await first;
            if (r.done) await Again(nodes);
            return r;
        }

        public static async Task<object> Set(JObject a)
        {
            var undo = Undo.Current;
            bool dry = Fmt.B(a, "dry_run"), reset = Fmt.B(a, "reset");
            if (reset == (a["phases"] != null)) throw new ToolError("Give either phases or reset.");
            if (dry) return await MainThreadSystem.City<object>(() =>
            {
                if (reset) { Nodes(a); return new { ok = true, dry_run = true }; }
                var p = Make(a);
                return new { ok = true, dry_run = true, phases = p.phases.Count, never_green = p.never.Length > 0 ? p.never : null };
            });
            await Saves.BeforeWrite();
            Plan plan = null;
            List<Entity> nodes = null;
            string after = null;
            await MainThreadSystem.City<object>(() =>
            {
                if (reset) nodes = Nodes(a); else { plan = Make(a); nodes = plan.nodes; }
                var old = Read(nodes);
                Undo.Add(undo, "traffic lights set back", () => Twice(MainThreadSystem.City(() =>
                {
                    if (!nodes.Any(LaneTools.Alive)) return UndoResult.Gone;
                    if (after != null && Text(Read(nodes.Where(LaneTools.Alive))) != after) return UndoResult.Theirs;
                    Write(old);
                    return new UndoResult();
                }), old.nodes));
                foreach (var n in nodes) Leave(n);
                if (!reset) Join(nodes, Mod.New("group"), plan.phases);
                foreach (var n in nodes)
                {
                    Rows("edges", n, reset ? null : EdgeRows(plan, n, false));
                    Rows("lanes", n, reset ? null : new List<object>());
                    LaneTools.Updated(n);
                }
                return null;
            });
            await Again(nodes);
            if (!reset && plan.green.Values.Any(g => g.lanes.Count > 0))
            {
                bool done = false;
                for (int i = 0; i < 60 && !done; i++) { await Task.Delay(50); done = await MainThreadSystem.City(() => FillLanes(plan)); }
                if (!done) throw new ToolError("The lights are set, but not those of single lanes: the Traffic Manager mod did not list these lanes in time. Take it back with undo_last, or give the turns without lane.");
            }
            // The mod itself turns the phases into lights. Look whether it did.
            bool works = reset;
            for (int i = 0; i < 40 && !works; i++) { await Task.Delay(50); works = await MainThreadSystem.City(() => nodes.All(n => LaneTools.Alive(n) && EM.HasComponent<TrafficLights>(n) && EM.GetComponentData<TrafficLights>(n).m_SignalGroupCount == plan.phases.Count)); }
            after = await MainThreadSystem.City(() => Text(Read(nodes.Where(LaneTools.Alive))));
            return new { ok = works, phases = reset ? (int?)null : plan.phases.Count, never_green = plan?.never.Length > 0 ? plan.never : null, error = works ? null : "The junction does not show the new phases yet. Check it with get_lanes, or take it back with undo_last." };
        }
    }
}
