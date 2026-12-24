using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using CarLane = Game.Net.CarLane;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;
using Road = Game.Net.Road;
using SubLane = Game.Net.SubLane;

namespace CityMcp
{
    /// <summary>
    /// Whether cars can really drive through a network: the game's own path finder is asked for a way from each end to every other one. It works on
    /// the lanes, so it also sees a ramp that touches the highway but has no lane into it, which the direction of the roads does not show. It runs in
    /// the game's main loop, so no game time passes and a paused game is fine. After some game time, also where cars are stuck.
    /// </summary>
    internal static class Traffic
    {
        private static EntityManager EM => City.EM;
        /// <summary>With more ends than this only the direction of the roads is looked at: every pair is a request, and nobody reads that many.</summary>
        private const int kEnds = 16;
        private const int kSeconds = 10;

        /// <summary>Which ends traffic cannot get between.</summary>
        internal sealed class Reach
        {
            /// <summary>The game's path finder answered for every pair. Otherwise only the direction of the roads was looked at.</summary>
            public bool lanes;
            public int ends, pairs;
            public List<Ways.Gap> gaps = new List<Ways.Gap>();
            /// <summary>The gaps by the direction of the roads alone, also when the path finder answered: the two together show whether a road or a lane is missing.</summary>
            public List<Ways.Gap> byRoads = new List<Ways.Gap>();
            /// <summary>The gaps in few words.</summary>
            public List<string> missing = new List<string>();
            /// <summary>There is a way, but a very long one: a ramp is probably missing and cars drive around through the city.</summary>
            public List<string> detours = new List<string>();
            public bool All => gaps.Count == 0;
            public string How => lanes ? "the game's own path finder on the lanes" : ends > kEnds ? $"the direction of the roads only, because these are more than {kEnds} ends" : "the direction of the roads only; the game's path finder did not answer";
        }

        // ---- asking the path finder ----

        /// <summary>
        /// enter: the ends where traffic comes into the network, leave: where it goes out, as nodes of open ends or as segments. The two carriageways of
        /// one highway are found by themselves and count as one end.
        /// </summary>
        internal static async Task<Reach> Check(List<Entity> leave, List<Entity> enter)
        {
            var ends = await MainThreadSystem.City(() =>
            {
                var m = new List<Ways.Mouth<Entity>>();
                foreach (var e in leave.Concat(enter).Distinct())
                {
                    var road = Segment(e);
                    if (road == Entity.Null) continue;
                    var d = EM.GetComponentData<Edge>(road);
                    // Of a segment, the end that has nothing after it; of a node, that node.
                    bool last = e != road ? d.m_End == e : Courses.Ends(d.m_End).Count == 1;
                    m.Add(MouthOf(road, last, enter.Contains(e), leave.Contains(e)));
                }
                return Ways.Pair(m);
            });
            return await Check(ends);
        }

        /// <summary>Between every two of these ends. enter and leave of an end are road segments. Never throws only because the path finder is late.</summary>
        internal static async Task<Reach> Check(List<Ways.End<Entity>> ends)
        {
            var r = new Reach { ends = ends.Count };
            // Only reading the roads needs the game. Comparing every end with every other can take seconds in a large city, so it runs beside the game.
            var links = await MainThreadSystem.City(() => Links(ends));
            r.gaps = r.byRoads = await Task.Run(() => Ways.Missing(links, ends));
            r.pairs = ends.Sum(a => a.enters ? ends.Count(b => b != a && b.leaves) : 0);
            if (r.pairs > 0 && ends.Count <= kEnds)
            {
                var asked = await Ask(ends);
                if (asked != null)
                {
                    r.lanes = true;
                    r.gaps = asked.Where(q => q.meters < 0f).Select(q => new Ways.Gap { from = q.from, to = q.to, text = ends[q.from].name + " to " + ends[q.to].name }).ToList();
                    foreach (var q in asked)
                    {
                        float direct = math.distance(ends[q.from].at, ends[q.to].at);
                        if (q.meters > 3f * direct + 3000f) r.detours.Add(FormattableString.Invariant($"{ends[q.from].name} to {ends[q.to].name}: {q.meters / 1000f:0.0} km for {direct / 1000f:0.0} km"));
                    }
                }
            }
            r.missing = Ways.Told(r.gaps, ends);
            return r;
        }

        private struct Asked { public Entity request; public int from, to; public float meters; }

        /// <summary>The length of the way for each pair, below 0 when there is none, as the game marks it. Null when it did not answer in time.</summary>
        private static async Task<List<Asked>> Ask(List<Ways.End<Entity>> ends)
        {
            var all = await MainThreadSystem.City(() =>
            {
                var r = new List<Asked>();
                var queue = City.Sys<PathfindQueueSystem>();
                try
                {
                for (int i = 0; i < ends.Count; i++)
                    for (int k = 0; k < ends.Count; k++)
                    {
                        if (i == k || !ends[i].enters || !ends[k].leaves) continue;
                        var from = Lanes(ends[i].enter); var to = Lanes(ends[k].leave);
                        if (from.Count == 0 || to.Count == 0) { r.Add(new Asked { from = i, to = k, meters = -1f }); continue; }
                        var e = EM.CreateEntity(ComponentType.ReadWrite<PathInformation>());
                        EM.SetComponentData(e, new PathInformation { m_State = PathFlags.Pending });
                        var action = new PathfindAction(from.Count, to.Count, Allocator.Persistent, new PathfindParameters
                        {
                            // An ordinary car on empty roads.
                            m_MaxSpeed = 111f, m_WalkSpeed = 5.5f, m_Weights = new PathfindWeights(1f, 1f, 1f, 1f), m_Methods = PathMethod.Road,
                            m_PathfindFlags = PathfindFlags.Stable | PathfindFlags.IgnoreFlow, m_VehicleTypes = Game.Vehicles.CarTypes.PersonalCar
                        }, SetupTargetType.None, SetupTargetType.None);
                        for (int n = 0; n < from.Count; n++) action.data.m_StartTargets[n] = new PathTarget(ends[i].enter, from[n], 0.5f, 0f);
                        for (int n = 0; n < to.Count; n++) action.data.m_EndTargets[n] = new PathTarget(ends[k].leave, to[n], 0.5f, 0f);
                        // The last frame possible: the simulation never waits for this answer. The game frees the request itself.
                        queue.Enqueue(action, e, default, uint.MaxValue, MainThreadSystem.Instance);
                        r.Add(new Asked { request = e, from = i, to = k });
                    }
                }
                catch
                {
                    // None of the requests made so far may stay in the city, nor go into a save.
                    foreach (var q in r) if (q.request != Entity.Null && EM.Exists(q.request)) EM.DestroyEntity(q.request);
                    throw;
                }
                return r;
            });
            bool done = false;
            try
            {
                for (var clock = Stopwatch.StartNew(); !done && clock.Elapsed.TotalSeconds < kSeconds;)
                {
                    await Task.Delay(40);
                    done = await MainThreadSystem.City(() => all.All(q => q.request == Entity.Null || !Mine(q.request) || (EM.GetComponentData<PathInformation>(q.request).m_State & PathFlags.Pending) == 0));
                }
                if (!done) return null;
                return await MainThreadSystem.City(() => all.Any(q => q.request != Entity.Null && !Mine(q.request)) ? null
                    : all.Select(q => { if (q.request != Entity.Null) q.meters = EM.GetComponentData<PathInformation>(q.request).m_Distance; return q; }).ToList());
            }
            finally
            {
                // Also after Stop. In another city the ids could belong to something else.
                try { await MainThreadSystem.City<object>(() => { foreach (var q in all) if (q.request != Entity.Null && Mine(q.request)) EM.DestroyEntity(q.request); return null; }, true); }
                catch (ToolError) { }
            }
        }

        private static bool Mine(Entity e) => EM.Exists(e) && EM.HasComponent<PathInformation>(e) && !EM.HasComponent<PathOwner>(e) && !EM.HasComponent<Owner>(e) && !EM.HasComponent<PrefabRef>(e);

        /// <summary>The lanes of a road that the path finder knows: where several run side by side, the game has one that stands for them all.</summary>
        private static List<Entity> Lanes(Entity road)
        {
            var r = new List<Entity>();
            if (!Courses.Alive(road) || !EM.HasBuffer<SubLane>(road)) return r;
            foreach (var s in EM.GetBuffer<SubLane>(road, true))
                if ((s.m_PathMethods & PathMethod.Road) != 0 && EM.HasComponent<CarLane>(s.m_SubLane) && !EM.HasComponent<SlaveLane>(s.m_SubLane)) r.Add(s.m_SubLane);
            return r;
        }

        // ---- the network ----

        /// <summary>The segment itself, or the only road at a node, or Null.</summary>
        private static Entity Segment(Entity e)
        {
            if (!Courses.Alive(e)) return Entity.Null;
            if (EM.HasComponent<Edge>(e)) return e;
            return EM.HasComponent<Node>(e) ? Courses.Ends(e).Where(IsRoad).FirstOrDefault() : Entity.Null;
        }

        private static bool IsRoad(Entity e) => Courses.Alive(e) && EM.HasComponent<Edge>(e) && EM.HasComponent<Curve>(e) && EM.HasComponent<Road>(e) && Kind(e).road;
        private static RoadKind Kind(Entity e) => RoadKind.Of(EM.GetComponentData<PrefabRef>(e).m_Prefab);
        private static float2 At(Entity node) => EM.GetComponentData<Node>(node).m_Position.xz;

        /// <summary>One end of a segment as an end of the network. last: its end node, where its traffic goes out.</summary>
        private static Ways.Mouth<Entity> MouthOf(Entity road, bool last, bool enters, bool leaves)
        {
            var d = EM.GetComponentData<Edge>(road);
            var at = At(last ? d.m_End : d.m_Start);
            return new Ways.Mouth<Entity> { node = road, at = at, away = Layout.Tangent(EM.GetComponentData<Curve>(road).m_Bezier, last ? 1f : 0f) * (last ? 1f : -1f), enters = enters, leaves = leaves, name = Name(at) };
        }

        private static string Name(float2 p) => FormattableString.Invariant($"{p.x:0},{p.y:0}");

        /// <summary>
        /// Where these roads end: their open ends, and where they go on in other roads. There the first segment of the other road counts, because
        /// an off-ramp and the on-ramp across the junction belong to the same road.
        /// </summary>
        internal static List<Ways.End<Entity>> Ends(ICollection<Entity> roads)
        {
            var mouths = new List<Ways.Mouth<Entity>>(); var taken = new HashSet<Entity>();
            foreach (var n in roads.SelectMany(e => { var d = EM.GetComponentData<Edge>(e); return new[] { d.m_Start, d.m_End }; }).Distinct())
            {
                var here = Courses.Ends(n).Where(IsRoad).ToList();
                var others = here.Where(e => !roads.Contains(e)).ToList();
                if (others.Count == 0 && here.Count == 1)
                {
                    bool last = EM.GetComponentData<Edge>(here[0]).m_End == n, both = !Kind(here[0]).oneway;
                    mouths.Add(MouthOf(here[0], last, both || !last, both || last));
                    continue;
                }
                bool two = false;
                foreach (var o in others)
                {
                    bool from = EM.GetComponentData<Edge>(o).m_Start == n, both = !Kind(o).oneway;
                    if (both && two || !taken.Add(o)) continue; // the arms of one crossing road are the same end
                    two |= both;
                    var m = MouthOf(o, !from, both || !from, both || from);
                    m.away = -m.away; // out of the network, along the other road
                    mouths.Add(m);
                }
            }
            return Ways.Pair(mouths);
        }

        /// <summary>Which segment leads into which, by the direction of the roads, for everything around these ends.</summary>
        private static List<Ways.Link<Entity>> Links(List<Ways.End<Entity>> ends)
        {
            var r = new List<Ways.Link<Entity>>();
            if (ends.Count == 0) return r;
            float2 lo = ends[0].at, hi = lo;
            foreach (var e in ends) { lo = math.min(lo, e.at); hi = math.max(hi, e.at); }
            var nodes = new HashSet<Entity>();
            using (var near = City.Nets(new Bounds2(lo - 800f, hi + 800f)))
                foreach (var e in near) if (IsRoad(e)) { var d = EM.GetComponentData<Edge>(e); nodes.Add(d.m_Start); nodes.Add(d.m_End); }
            var kinds = new Dictionary<Entity, RoadKind>(); Func<Entity, bool> oneway = e => { var p = EM.GetComponentData<PrefabRef>(e).m_Prefab; if (!kinds.TryGetValue(p, out var k)) kinds[p] = k = RoadKind.Of(p); return k.oneway; };
            foreach (var n in nodes)
            {
                var here = Courses.Ends(n).Where(IsRoad).ToList();
                foreach (var a in here)
                {
                    if (oneway(a) && EM.GetComponentData<Edge>(a).m_End != n) continue;
                    foreach (var b in here) if (a != b && (!oneway(b) || EM.GetComponentData<Edge>(b).m_Start == n)) r.Add(new Ways.Link<Entity>(a, b));
                }
            }
            return r;
        }

        /// <summary>Entries just before an exit and very short pieces before a split, on the one-way highways and ramps among these.</summary>
        internal static List<string> Short(IEnumerable<Entity> roads)
        {
            var links = roads.Where(e => Kind(e).oneway && Kind(e).highway).Select(e => { var d = EM.GetComponentData<Edge>(e); return new Ways.Link<Entity>(d.m_Start, d.m_End, EM.GetComponentData<Curve>(e).m_Length); });
            return Ways.Short(links).Take(6).Select(s => s.weave
                ? FormattableString.Invariant($"at {Name(At(s.from))} traffic comes in, and {s.length:0} m further on it leaves: cars weave there")
                : FormattableString.Invariant($"the last piece before the split at {Name(At(s.to))} is only {s.length:0} m: cars change lanes late there")).ToList();
        }

        // ---- after the simulation ran ----

        /// <summary>How traffic flows on these roads and their junctions, by the game's own numbers.</summary>
        internal sealed class Flows
        {
            public int roads, measured, cars;
            /// <summary>Roads with the slowest flow, 100 is free: id, x, z, percent, cars on it now.</summary>
            public List<object[]> slowest = new List<object[]>();
            /// <summary>Where the game shows its traffic jam sign, or is about to.</summary>
            public List<string> jams = new List<string>();
            public double? worst;
        }

        internal static Flows Flow(IEnumerable<Entity> ids)
        {
            var f = new Flows();
            var slow = new List<(double percent, Entity e, int cars)>();
            var owners = new HashSet<Entity>();
            foreach (var e in ids.Distinct())
            {
                if (!IsRoad(e)) continue;
                f.roads++;
                var road = EM.GetComponentData<Road>(e); var d = EM.GetComponentData<Edge>(e);
                owners.Add(e); owners.Add(d.m_Start); owners.Add(d.m_End);
                int cars = 0;
                if (EM.HasBuffer<SubLane>(e))
                    foreach (var s in EM.GetBuffer<SubLane>(e, true))
                        if (EM.HasComponent<CarLane>(s.m_SubLane) && EM.HasBuffer<LaneObject>(s.m_SubLane))
                            foreach (var o in EM.GetBuffer<LaneObject>(s.m_SubLane, true)) if (EM.HasComponent<Game.Vehicles.Car>(o.m_LaneObject)) cars++;
                f.cars += cars;
                if (math.csum(road.m_TrafficFlowDistance0 + road.m_TrafficFlowDistance1) <= 0f) continue; // no car has been counted here
                f.measured++;
                slow.Add((Math.Round(math.csum(NetUtils.GetTrafficFlowSpeed(road)) * 25f), e, cars));
            }
            slow.Sort((a, b) => a.percent.CompareTo(b.percent));
            if (slow.Count > 0) f.worst = slow[0].percent;
            foreach (var s in slow.Where(s => s.percent < 70).Take(8))
            {
                var p = MathUtils.Position(EM.GetComponentData<Curve>(s.e).m_Bezier, 0.5f);
                f.slowest.Add(new object[] { Fmt.Id(s.e), Math.Round(p.x), Math.Round(p.z), s.percent, s.cars });
            }
            foreach (var o in owners)
            {
                if (!EM.HasBuffer<SubLane>(o)) continue;
                int most = 0; float3 at = default;
                foreach (var s in EM.GetBuffer<SubLane>(o, true))
                {
                    if (!EM.HasComponent<Bottleneck>(s.m_SubLane) || !EM.HasComponent<Curve>(s.m_SubLane)) continue;
                    var b = EM.GetComponentData<Bottleneck>(s.m_SubLane);
                    if (b.m_Timer > most) { most = b.m_Timer; at = MathUtils.Position(EM.GetComponentData<Curve>(s.m_SubLane).m_Bezier, b.m_Position / 255f); }
                }
                // The game counts up to 20 before it shows its sign.
                if (most > 0) f.jams.Add($"{Name(at.xz)} ({(EM.HasComponent<Node>(o) ? "junction" : "road")} {Fmt.Id(o)}): {(most >= 20 ? "jammed" : "starting to jam")}");
            }
            f.jams = f.jams.OrderBy(j => j.EndsWith(": jammed") ? 0 : 1).Take(8).ToList();
            return f;
        }

        // ---- the tool ----

        /// <summary>check_traffic: reads only.</summary>
        internal static async Task<object> Tool(JObject a)
        {
            var (roads, ends, close) = await MainThreadSystem.City(() =>
            {
                var found = new HashSet<Entity>();
                if (a["ids"] is JArray ids && ids.Count > 0)
                {
                    foreach (var x in ids)
                    {
                        var e = City.Live((string)x);
                        if (EM.HasComponent<Node>(e)) found.UnionWith(Courses.Ends(e).Where(IsRoad));
                        else if (IsRoad(e)) found.Add(e);
                        else throw new ToolError($"{x} is not a road.");
                    }
                }
                else
                {
                    var c = Fmt.Pos(a); float r = Fmt.In(a, "radius", 50f, 6000f);
                    using (var near = City.Nets(new Bounds2(c - r, c + r)))
                        foreach (var e in near)
                            if (IsRoad(e) && !EM.HasComponent<Owner>(e) && Kind(e).highway && math.distance(MathUtils.Position(EM.GetComponentData<Curve>(e).m_Bezier.xz, 0.5f), c) <= r) found.Add(e);
                    if (found.Count == 0) throw new ToolError("There is no highway there. For other roads give their \"ids\".");
                }
                if (found.Count == 0) throw new ToolError("There are no roads at these ids.");
                return (found, Ends(found), Short(found));
            });
            var reach = await Check(ends);
            var flow = await MainThreadSystem.City(() => Flow(roads.Where(Courses.Alive)));
            return new
            {
                roads = flow.roads, ends = reach.ends, all_ends_reach_each_other = reach.pairs == 0 ? (bool?)null : reach.All,
                missing = reach.missing.Count == 0 ? null : reach.missing.Take(12).ToArray(), detours = reach.detours.Count == 0 ? null : reach.detours.Take(6).ToArray(),
                checked_with = reach.pairs == 0 ? "nothing: these roads have fewer than two ends" : reach.How,
                too_short = close.Count == 0 ? null : close,
                cars_now = flow.cars, slowest_id_x_z_flow_cars = flow.slowest.Count == 0 ? null : flow.slowest, jams = flow.jams.Count == 0 ? null : flow.jams,
                note = flow.measured == 0 ? "No car has driven here yet, so nothing is known about jams. Ways between ends are checked all the same. The game has to run for a while before flow shows." : flow.slowest.Count == 0 && flow.jams.Count == 0 ? "Traffic flows." : null
            };
        }
    }
}
