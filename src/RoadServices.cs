using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using General = Game.Prefabs.CompositionFlags.General;
using Node = Game.Net.Node;
using Side = Game.Prefabs.CompositionFlags.Side;

namespace CityMcp
{
    /// <summary>
    /// The game's road services: crossings, traffic lights, stop signs, turn bans, wide sidewalks, trees, barriers and so on.
    /// They are prefabs that set or clear flags on a segment or junction. The game's own code decides which flags change.
    /// </summary>
    internal static class RoadServices
    {
        /// <summary>These belong to one end of a segment.</summary>
        private const Side kEnds = Side.AddCrosswalk | Side.RemoveCrosswalk | Side.ForbidLeftTurn | Side.ForbidRightTurn | Side.ForbidStraight;
        internal const Side kBans = Side.ForbidLeftTurn | Side.ForbidRightTurn | Side.ForbidStraight;
        private const General kMedian = General.WideMedian | General.PrimaryMiddleBeautification | General.SecondaryMiddleBeautification;
        private const Side kShown = Side.WideSidewalk | Side.PrimaryBeautification | Side.SecondaryBeautification | Side.SoundBarrier | Side.ParkingSpaces | Side.Raised | Side.Lowered | Side.ForbidSecondary | Side.ZonesDisabled;

        /// <summary>One change: a junction, or one side, the middle or one end of a segment.</summary>
        private sealed class Target { public string id, place; public float t = 0.5f, side; public Entity node; }

        public static bool Is(Entity prefab) => City.EM.HasComponent<PlaceableNetData>(prefab) && (City.EM.GetComponentData<PlaceableNetData>(prefab).m_PlacementFlags & PlacementFlags.IsUpgrade) != 0;
        /// <summary>True when the prefab can only change a road, and is not a road or wall of its own.</summary>
        public static bool Only(Entity prefab) => Is(prefab) && (City.EM.GetComponentData<PlaceableNetData>(prefab).m_PlacementFlags & PlacementFlags.UpgradeOnly) != 0;

        /// <summary>The service that gives a junction traffic lights and as little else as possible, or null.</summary>
        internal static string Lights() => City.Prefabs().Where(p => p.service && City.EM.HasComponent<PlaceableNetData>(p.entity)).Select(p => (p.name, set: City.EM.GetComponentData<PlaceableNetData>(p.entity).m_SetUpgradeFlags.m_General))
            .Where(p => (p.set & General.TrafficLights) != 0).OrderBy(p => math.countbits((uint)p.set)).Select(p => p.name).FirstOrDefault();

        private static void Flags(PlaceableNetData p, out General general, out Side side)
        {
            general = p.m_SetUpgradeFlags.m_General;
            side = p.m_SetUpgradeFlags.m_Left | p.m_SetUpgradeFlags.m_Right;
            if (general != 0 || side != 0) return;
            general = p.m_UnsetUpgradeFlags.m_General;
            side = p.m_UnsetUpgradeFlags.m_Left | p.m_UnsetUpgradeFlags.m_Right;
        }

        public static async Task<object> Run(JObject a, List<string> ids, Func<BuildOp, Task<BuildResult>> build)
        {
            bool dry = Fmt.B(a, "dry_run"), remove = Fmt.B(a, "remove");
            string sides = Fmt.S(a, "side"), at = Fmt.S(a, "at_node");
            if (sides != null && sides != "left" && sides != "right" && sides != "both" && sides != "middle") throw new ToolError("\"side\" must be left, right, both or middle.");
            Entity prefab = default;
            var targets = await MainThreadSystem.City(() =>
            {
                var p = City.Find(Fmt.Req(a, "service"));
                if (!Is(p.entity)) throw new ToolError($"\"{p.name}\" is not a road service. Use search_prefabs with category road_service.");
                prefab = p.entity;
                return Expand(prefab, ids, sides, at);
            });
            if (targets.Count > 400) throw new ToolError("That is more than 400 changes. Use fewer ids.");
            if (!dry) await Saves.BeforeWrite();

            int done = 0, cost = 0, tried = 0;
            var same = new List<string>();
            var failed = new List<object>();
            bool? overlap = null;
            foreach (var t in targets)
            {
                if (Work.Token.IsCancellationRequested) break;
                string where = t.place == null ? t.id : t.id + " " + t.place;
                bool unchanged = false;
                try
                {
                    var r = await build(new BuildOp { kind = OpKind.Service, prefab = prefab, remove = remove, dryRun = dry, prepare = op => unchanged = !Prepare(op, t) });
                    tried++;
                    overlap = overlap ?? r.overlap_allowed;
                    if (r.ok) { done++; cost += r.cost; } else failed.Add(new { id = where, r.errors });
                }
                catch (ToolError e)
                {
                    tried++;
                    if (unchanged) { same.Add(where); continue; }
                    failed.Add(new { id = where, errors = new[] { e.Message } });
                    if (e.halt) break; // the rest would fail in the same way
                }
            }
            return new { ok = failed.Count == 0 && tried == targets.Count, dry_run = dry ? true : (bool?)null, done, unchanged = same.Count > 0 ? same : null, not_tried = targets.Count - tried, cost, overlap_allowed = overlap, failed };
        }

        private static List<Target> Expand(Entity prefab, List<string> ids, string sides, string at)
        {
            var em = City.EM;
            var data = em.GetComponentData<PlaceableNetData>(prefab);
            Flags(data, out var general, out var side);
            string name = City.PrefabName(prefab);
            bool junction = (data.m_PlacementFlags & PlacementFlags.NodeUpgrade) != 0, ends = (side & kEnds) != 0, middle = (general & kMedian) != 0, flanks = side != 0 && !ends;
            Entity only = at == null ? Entity.Null : City.Live(at);
            if (at != null && !ends) throw new ToolError($"\"{name}\" does not belong to one end of a road. Leave out at_node.");
            if (sides != null && (junction || ends)) throw new ToolError($"\"{name}\" has no left or right side. Leave out side.");
            if (sides == "middle" && !middle) throw new ToolError($"\"{name}\" cannot go in the middle of a road.");
            var l = new List<Target>();
            foreach (var id in ids)
            {
                var e = City.Live(id);
                bool node = em.HasComponent<Node>(e);
                if (!node && !em.HasComponent<Edge>(e)) throw new ToolError($"{id} is not a road segment or junction.");
                if (junction)
                {
                    if (!node) throw new ToolError($"\"{name}\" goes on a junction. Give node ids, such as start_node or end_node from get_entity.");
                    l.Add(new Target { id = id, node = e });
                }
                else if (ends && node)
                {
                    foreach (var c in em.GetBuffer<ConnectedEdge>(e, true))
                    {
                        var d = em.GetComponentData<Edge>(c.m_Edge);
                        if (d.m_Start == e) l.Add(End(c.m_Edge, d, true));
                        if (d.m_End == e) l.Add(End(c.m_Edge, d, false));
                    }
                }
                else if (node) throw new ToolError($"\"{name}\" goes on road segments, and {id} is a junction.");
                else if (ends)
                {
                    var d = em.GetComponentData<Edge>(e);
                    if (only != Entity.Null && only != d.m_Start && only != d.m_End) throw new ToolError($"{at} is not an end of {id}.");
                    if (only == Entity.Null || only == d.m_Start) l.Add(End(e, d, true));
                    if (only == Entity.Null || only == d.m_End) l.Add(End(e, d, false));
                }
                else if (flanks || middle)
                {
                    string s = sides ?? (flanks ? "both" : "middle");
                    if (!flanks && s != "middle") throw new ToolError($"\"{name}\" goes only in the middle of a road.");
                    if (s == "left" || s == "both") l.Add(new Target { id = id, place = "left", side = -1f });
                    if (s == "right" || s == "both") l.Add(new Target { id = id, place = "right", side = 1f });
                    if (s == "middle") l.Add(new Target { id = id, place = "middle" });
                }
                else l.Add(new Target { id = id });
            }
            return l.GroupBy(t => (t.id, t.place)).Select(g => g.First()).ToList();
        }

        private static Target End(Entity e, Edge d, bool start)
        {
            var n = start ? d.m_Start : d.m_End;
            return new Target { id = Fmt.Id(e), place = "at " + Fmt.Id(n), t = start ? 0.02f : 0.98f, node = n };
        }

        /// <summary>Fills in the op. Throws when the service does not fit, and returns false, after which nothing is built, when it is already so.</summary>
        private static bool Prepare(BuildOp op, Target t)
        {
            var em = City.EM;
            var e = City.Live(t.id);
            string name = City.PrefabName(op.prefab);
            var net = em.GetComponentData<NetData>(em.GetComponentData<PrefabRef>(e).m_Prefab);
            Flags(em.GetComponentData<PlaceableNetData>(op.prefab), out var general, out var side);
            if ((net.m_GeneralFlagMask & general) == 0 && (net.m_SideFlagMask & side) == 0) throw new ToolError($"{City.PrefabOf(e)} does not support \"{name}\".");
            if (t.place == "middle" && (net.m_GeneralFlagMask & general & kMedian) == 0) throw new ToolError($"{City.PrefabOf(e)} has no middle strip for \"{name}\".");
            if (t.side != 0f && (net.m_SideFlagMask & side) == 0) throw new ToolError($"{City.PrefabOf(e)} takes \"{name}\" only in the middle.");

            // The place a player would point at. The game derives the side and the end from it.
            ControlPoint c;
            if (em.HasComponent<Edge>(e))
            {
                if (t.node != Entity.Null) // the segment may have been split or joined since
                {
                    var d = em.GetComponentData<Edge>(e);
                    if (d.m_Start != t.node && d.m_End != t.node) throw new ToolError($"{t.id} has changed. Query the area again.");
                    t.t = d.m_Start == t.node ? 0.02f : 0.98f;
                }
                c = City.NetPoint(op.prefab, default, 0f, 0f, t.id, t.t);
                float2 right = MathUtils.Right(math.normalizesafe(MathUtils.Tangent(em.GetComponentData<Curve>(e).m_Bezier, t.t).xz));
                float width = em.HasComponent<Composition>(e) ? em.GetComponentData<NetCompositionData>(em.GetComponentData<Composition>(e).m_Edge).m_Width : 8f;
                c.m_HitPosition.xz += right * (t.side * width * 0.4f);
            }
            else c = City.NetPoint(op.prefab, default, 0f, 0f, t.id, 0f);

            if (t.node != Entity.Null) op.spot = em.GetComponentData<Node>(t.node).m_Position.xz;
            if (!AgentToolSystem.Instance.PlanService(op, c)) throw new ToolError($"{t.id} belongs to a building and cannot be changed.");
            var u = op.upgrade;
            var after = (u.m_OldFlags & ~u.m_RemoveFlags) | u.m_AddFlags;
            if (after != u.m_OldFlags || u.m_SubReplacementType != SubReplacementType.None) return true;
            op.skip = true;
            return false;
        }

        // ---- reading ----

        internal static General NodeFlags(Entity edge, bool start)
        {
            var em = City.EM;
            if (!em.HasComponent<Composition>(edge)) return 0;
            var c = em.GetComponentData<Composition>(edge);
            var n = start ? c.m_StartNode : c.m_EndNode;
            return em.HasComponent<NetCompositionData>(n) ? em.GetComponentData<NetCompositionData>(n).m_Flags.m_General : 0;
        }

        private static JArray Names(Enum flags) => new JArray(flags.ToString().Split(new[] { ", " }, StringSplitOptions.None).Where(s => s != "0"));
        private static void Put(JObject o, string key, JArray v) { if (v.Count > 0) o[key] = v; }

        /// <summary>The services on a segment or junction as the game shows them now, for get_entity.</summary>
        public static JObject Describe(Entity e)
        {
            var em = City.EM;
            var o = new JObject();
            if (em.HasComponent<Edge>(e) && em.HasComponent<Road>(e))
            {
                var d = em.GetComponentData<Edge>(e);
                var up = em.HasComponent<Upgraded>(e) ? em.GetComponentData<Upgraded>(e).m_Flags : default;
                bool lht = City.Sys<CityConfigurationSystem>().leftHandTraffic;
                Put(o, "left", Names(up.m_Left & kShown));
                Put(o, "right", Names(up.m_Right & kShown));
                Put(o, "road", Names(up.m_General & (kMedian | General.Lighting)));
                foreach (bool start in new[] { true, false })
                    o[start ? "at_start_node" : "at_end_node"] = new JObject
                    {
                        ["crosswalk"] = (NodeFlags(e, start) & General.Crosswalk) != 0,
                        ["turn_bans"] = Names((start != lht ? up.m_Left : up.m_Right) & kBans)
                    };
            }
            else if (em.HasComponent<Node>(e) && em.HasBuffer<ConnectedEdge>(e))
            {
                General g = 0;
                bool road = false;
                foreach (var c in em.GetBuffer<ConnectedEdge>(e, true))
                {
                    var d = em.GetComponentData<Edge>(c.m_Edge);
                    if (d.m_Start != e && d.m_End != e) continue;
                    road |= em.HasComponent<Road>(c.m_Edge);
                    g |= NodeFlags(c.m_Edge, d.m_Start == e);
                }
                if (!road) return null;
                o["traffic_lights"] = (g & General.TrafficLights) != 0;
                o["all_way_stop"] = (g & General.AllWayStop) != 0;
                o["roundabout"] = (g & General.Roundabout) != 0;
            }
            return o.Count > 0 ? o : null;
        }
    }
}
