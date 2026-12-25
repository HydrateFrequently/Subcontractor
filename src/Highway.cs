using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Node = Game.Net.Node;
using Open = CityMcp.OpenEnds.End;

namespace CityMcp
{
    /// <summary>
    /// build_highway and road_calculator: both carriageways of a highway, or one ramp, between two places. The mod works out the curve and one
    /// steady grade, with bridges over water and roads (Fit), and when it does not fit, one road that does. Each calculation has a number, and
    /// build_highway builds that number. When the line asked for does not fit, build_highway builds the nearest one that does and says what is different.
    /// </summary>
    internal static class Highway
    {
        private static EntityManager EM => City.EM;
        /// <summary>Bends on open stretches, and the tighter ones that are fine within kNearJunction of an interchange (R, 2026-12-24: "a compact class").</summary>
        private const float kFloor = 350f, kCompact = 250f, kNearJunction = 300f;
        /// <summary>The last resort without asking the player: highways 8 % and bends of 150 m, one-way ramps 10 % and 50 m (R, 2026-12-24).</summary>
        public const float kLastSlope = 0.08f, kLastFloor = 150f, kLastRampSlope = 0.10f, kLastRampFloor = 50f;

        private static Open Read(string id)
        {
            var n = City.Live(id);
            if (!EM.HasComponent<Node>(n)) throw new ToolError($"{id} is not a road node.");
            var o = OpenEnds.At(n);
            if (o == null) throw new ToolError($"{id} has {Courses.Ends(n).Count} roads, so it is not an open end. Give the place as [x,z] instead of ids, and the mod finds the open ends there.");
            return o;
        }

        private const float kFind = 150f;

        /// <summary>
        /// The open ends that were named: node ids, one id of a pair, or a place [x,z]. Ids go stale with every build, a place does not.
        /// single: one carriageway only, whose traffic runs out of the end at the start and into it at the far side (leaves).
        /// </summary>
        private static List<Open> Ends(JObject a, string key, bool single, bool leaves)
        {
            var given = a[key] as JArray;
            // [[x,z]], a list with one place in it, is the place.
            if (given != null && given.Count == 1 && given[0] is JArray inner) given = inner;
            if (given != null && given.Any(x => x is JArray)) throw new ToolError($"\"{key}\" is one place as [x,z], or node ids as [\"id\",\"id\"]: not several places.");
            var l = new List<Open>();
            if (given != null && given.Count == 2 && given.All(x => x.Type == JTokenType.Integer || x.Type == JTokenType.Float))
            {
                var at = Fmt.Pos(given);
                var near = OpenEnds.Near(at, kFind);
                if (single) near = near.Where(m => (leaves ? m.keyLeave : m.keyEnter) != null).OrderBy(m => math.distance((leaves ? m.leave : m.enter).xz, at)).ToList();
                var best = near.FirstOrDefault() ?? throw new ToolError($"\"{key}\": " + (single && OpenEnds.Near(at, kFind).Count > 0 ? $"the open ends near {at.x:0},{at.y:0} have traffic the other way. A one-way road runs from from_ends to to_ends." : OpenEnds.None(at, kFind)));
                foreach (var k in single ? new[] { leaves ? best.keyLeave : best.keyEnter } : new[] { best.keyLeave, best.keyEnter }) if (k is Entity n && !l.Any(o => o.node == n)) l.Add(OpenEnds.At(n));
                return l;
            }
            if (given != null) l = given.Select(x => Read((string)x)).ToList();
            if (l.Count > 2) throw new ToolError($"\"{key}\" takes at most two open ends, one for each carriageway, or a place as [x,z].");
            if (l.Count == 1 && l[0].kind.oneway && !single)
            {
                // The other carriageway belongs to it, whether or not it was named.
                var m = OpenEnds.Near(l[0].at.xz, 10f).FirstOrDefault(x => x.pair && (l[0].node.Equals(x.keyLeave) || l[0].node.Equals(x.keyEnter)));
                if (m != null) l.Add(OpenEnds.At((Entity)(l[0].leaves ? m.keyEnter : m.keyLeave)));
            }
            if (l.Count == 2 && l.All(o => o.kind.oneway) && l[0].leaves == l[1].leaves) throw new ToolError($"The two nodes in \"{key}\" have traffic in the same direction, so they are not the two carriageways of one highway.");
            if (l.Count == 2 && math.dot(l[0].away, l[1].away) < 0.8f) throw new ToolError($"The two nodes in \"{key}\" do not point the same way.");
            return l;
        }

        /// <summary>One question: which ends, which road, and what the calculator is asked about it.</summary>
        private sealed class Job
        {
            public List<Open> start, end;
            public RoadKind kind;
            public bool single;
            public float gap, hand, steepest;
            public bool mayMoveFrom, mayMoveTo;
            public Fit.Ask ask;
            public Fit.Land land;
            /// <summary>The highway that a ramp leaves at the start or joins at the end, or null.</summary>
            public Side leave, join;
            public JObject asked;
            public string moved = "";
            public IEnumerable<Side> Sides { get { if (leave != null) yield return leave; if (join != null) yield return join; } }
            public bool Pair => kind.oneway && !single;
            public IEnumerable<Open> Ends => start.Concat(end);
        }

        /// <summary>A place partway on an existing highway where the ramp leaves or joins, with the stretch that gets built again there.</summary>
        private sealed class Side
        {
            public List<Entity> gone = new List<Entity>();
            public List<Course> courses = new List<Course>();
            public Partway.Joint joint;
            public string highway, wide;
            public CompositionFlags upgrades;
            public Open open;
        }

        private static string Needs(Side x) => x.joint.why.StartsWith("the highway goes onto") ? "" : $" It needs about {Partway.kExtra + Partway.kBeside + 60f:0} m of highway without a junction.";

        private static Side Beside(string id, float t, float by, bool leaves, RoadKind ramp)
        {
            var e = City.Live(id);
            if (!EM.HasComponent<Edge>(e) || !EM.HasComponent<Curve>(e)) throw new ToolError($"{id} is not a road segment.");
            var prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab; var kind = RoadKind.Of(prefab);
            if (!kind.highway || !kind.oneway) throw new ToolError($"{id} is a {kind.name}. A ramp leaves or joins partway only on one carriageway of a highway with separate carriageways.");
            if (EM.HasComponent<Game.Common.Owner>(e)) throw new ToolError($"{id} is part of a building.");
            // The pieces of the ramp are told from those of the highway by 0 lanes: a highway that reads as 0 would be rebuilt as ramp.
            if (kind.lanes < 1 || ramp.lanes < 1) throw new ToolError($"The lanes of {(kind.lanes < 1 ? kind.name : ramp.name)} could not be read, so no ramp can part from it here.");
            // The segments around it, along the traffic, as far as needed; a junction or another road type ends it.
            float ahead = by + (leaves ? Partway.kBeside + 40f : Partway.kExtra + 40f), back = -by + (leaves ? Partway.kExtra + 40f : Partway.kBeside + 40f);
            float length = MathUtils.Length(EM.GetComponentData<Curve>(e).m_Bezier.xz);
            var chain = new List<Entity> { e };
            Entity Next(Entity from, bool forward)
            {
                var d = EM.GetComponentData<Edge>(from); var node = forward ? d.m_End : d.m_Start;
                var all = Courses.Ends(node);
                if (all.Count != 2) return Entity.Null;
                var o = all[0] == from ? all[1] : all[0]; var od = EM.GetComponentData<Edge>(o);
                return EM.GetComponentData<PrefabRef>(o).m_Prefab == prefab && (forward ? od.m_Start : od.m_End) == node && !EM.HasComponent<Game.Common.Owner>(o) && !chain.Contains(o) ? o : Entity.Null;
            }
            float before = t * length, after = (1f - t) * length, at = t * length;
            while (after < ahead) { var o = Next(chain[chain.Count - 1], true); if (o == Entity.Null) break; chain.Add(o); after += MathUtils.Length(EM.GetComponentData<Curve>(o).m_Bezier.xz); }
            while (before < back) { var o = Next(chain[0], false); if (o == Entity.Null) break; chain.Insert(0, o); float l = MathUtils.Length(EM.GetComponentData<Curve>(o).m_Bezier.xz); before += l; at += l; }
            // Segments that the ramp does not need stay as they are.
            float s = at + by, from0 = s - (leaves ? Partway.kExtra + 40f : Partway.kBeside + 40f), to0 = s + (leaves ? Partway.kBeside + 40f : Partway.kExtra + 40f);
            float pos = 0f; var use = new List<Entity>(); float cut = 0f;
            foreach (var x in chain)
            {
                float l = MathUtils.Length(EM.GetComponentData<Curve>(x).m_Bezier.xz);
                if (pos + l > from0 && pos < to0) use.Add(x); else if (use.Count == 0) cut += l;
                pos += l;
            }
            var side = new Side { gone = use, highway = kind.name };
            if (use.Count == 0) { side.joint = new Partway.Joint { why = "the highway ends before that" }; return side; }
            var strip = new Partway.Strip();
            foreach (var x in use) strip.Add(EM.GetComponentData<Curve>(x).m_Bezier);
            side.upgrades = Courses.Of(use[0]).upgrades;
            if (use.Any(x => !Courses.Of(x).upgrades.Equals(side.upgrades))) side.upgrades = default;

            var wide = Wider(kind, kind.lanes + ramp.lanes);
            float hand = City.Sys<CityConfigurationSystem>().leftHandTraffic ? -1f : 1f;
            side.joint = Partway.Make(strip, s - cut, leaves, kind.lanes, ramp.lanes, wide != null, hand, kind.width, ramp.width);
            if (side.joint.why != null && wide != null) { var plain = Partway.Make(strip, s - cut, leaves, kind.lanes, ramp.lanes, false, hand, kind.width, ramp.width); if (plain.why == null) { side.joint = plain; wide = null; } }
            if (side.joint.why != null) return side;
            // Where ramp and highway are one surface, the game must not cut the highway for its height above the ground.
            var limits = GameLimits.Of(prefab);
            string split = Partway.Cut(strip, s - cut, s - cut + (leaves ? 1f : -1f) * Partway.kBeside, kind.width, limits.lift, City.Ground);
            // Only an order: the game built such a ramp 20 m from where this check would refuse it (R's test on 2026-12-24).
            side.joint.cut = split;
            side.wide = wide?.name;
            var first = EM.GetComponentData<Edge>(use[0]).m_Start; var last = EM.GetComponentData<Edge>(use[use.Count - 1]).m_End;
            foreach (var p in side.joint.pieces)
            {
                var c = new Course { curve = p.curve, nodeA = p.a, nodeB = p.b, prefab = p.lanes == 0 ? ramp.entity : p.lanes == kind.lanes ? prefab : wide.entity };
                if (p.lanes != 0) c.upgrades = side.upgrades;
                if (p.first) { c.from = first; c.nodeA = EM.GetComponentData<Node>(first).m_Position; }
                if (p.last) { c.to = last; c.nodeB = EM.GetComponentData<Node>(last).m_Position; }
                side.courses.Add(c);
            }
            side.open = new Open { at = side.joint.at, away = side.joint.dir * (leaves ? 1f : -1f), leaves = leaves, kind = ramp };
            return side;
        }

        /// <summary>The same kind of highway with so many lanes, or null: by its name first, as the game numbers them.</summary>
        internal static RoadKind Wider(RoadKind k, int lanes)
        {
            var all = City.Prefabs().Where(p => p.category == "road" && !City.Locked(p.entity)).ToList();
            string name = System.Text.RegularExpressions.Regex.Replace(k.name, @"\d+(?= lane)", lanes.ToString());
            foreach (var p in all.Where(p => p.name == name).Concat(all.Where(p => p.name.IndexOf("highway", StringComparison.OrdinalIgnoreCase) >= 0)))
            {
                var o = RoadKind.Of(p.entity);
                if (o.highway && o.oneway && o.lanes == lanes && (p.name == name || math.abs(o.width - k.width - (lanes - k.lanes) * Partway.kLane) < 1.5f)) return o;
            }
            return null;
        }

        private const string kCannot = "The ramp cannot ";

        /// <summary>The question; a ramp that has no room at its place on the highway takes the nearest place along it that has.</summary>
        private static Job ReadNear(JObject a)
        {
            try { return Read(a); }
            catch (ToolError e) when (e.Message.StartsWith(kCannot))
            {
                bool from = e.Message.StartsWith(kCannot + "leave");
                foreach (float by in Partway.Shifts)
                    try { var j = Read(a, from ? by : 0f, from ? 0f : by); j.moved = $" There was no room at the place given, so the ramp {(from ? "leaves" : "joins")} the highway {math.abs(by):0} m {(by > 0f ? "further along" : "earlier")}."; return j; } catch (ToolError) { }
                throw;
            }
        }

        private static Job Read(JObject a, float byFrom = 0f, float byTo = 0f)
        {
            string leaveId = Fmt.S(a, "leave_highway"), joinId = Fmt.S(a, "join_highway");
            bool single = Fmt.B(a, "one_carriageway") || leaveId != null || joinId != null;
            var start = Ends(a, "from_ends", single, true); var end = Ends(a, "to_ends", single, false);
            Side leave = null, join = null;
            if (leaveId != null || joinId != null)
            {
                if (leaveId != null && start.Count > 0 || joinId != null && end.Count > 0) throw new ToolError("Give leave_highway or from_ends, and join_highway or to_ends: one start and one end.");
                a = (JObject)a.DeepClone(); a["one_carriageway"] = true;
                string type = Fmt.S(a, "prefab") ?? start.Concat(end).FirstOrDefault()?.kind.name ?? "Highway Oneway - 1 lane";
                a["prefab"] = type;
                var ramp = RoadKind.Of(City.Find(type, "road").entity);
                if (!ramp.highway || !ramp.oneway) throw new ToolError($"\"{type}\" is not a one-way highway or ramp.");
                if (leaveId != null) { leave = Beside(leaveId, math.saturate(Fmt.F(a, "leave_t", 0.5f)), byFrom, true, ramp); if (leave.open == null) throw new ToolError(kCannot + $"leave the highway there: {leave.joint.why}.{Needs(leave)}"); start.Add(leave.open); }
                if (joinId != null) { join = Beside(joinId, math.saturate(Fmt.F(a, "join_t", 0.5f)), byTo, false, ramp); if (join.open == null) throw new ToolError(kCannot + $"join the highway there: {join.joint.why}.{Needs(join)}"); end.Add(join.open); }
                if (leave != null && join != null && leave.gone.Intersect(join.gone).Any()) throw new ToolError("The ramp leaves and joins the same stretch of highway. Move the two places further apart.");
            }
            string name = Fmt.S(a, "prefab") ?? start.Concat(end).FirstOrDefault()?.kind.name ?? throw new ToolError("Give \"prefab\": the highway type, or open ends to go on from.");
            var kind = RoadKind.Of(City.Find(name, "road").entity);
            if (!kind.highway) throw new ToolError($"\"{name}\" is not a highway. Use build_road for other roads.");
            var j = new Job { start = start, end = end, kind = kind, single = Fmt.B(a, "one_carriageway"), leave = leave, join = join, asked = a };
            if (j.single && !kind.oneway) throw new ToolError($"\"{name}\" is two-way: one_carriageway is for one-way roads, such as ramps.");
            if (start.Concat(end).Any(o => o.kind.oneway != kind.oneway)) throw new ToolError($"\"{name}\" is {(kind.oneway ? "one-way" : "two-way")} and the open ends are not.");
            if (j.single)
            {
                if (start.Count > 1 || end.Count > 1) throw new ToolError("With one_carriageway give one open end at each side.");
                if (start.Count == 1 && !start[0].leaves) throw new ToolError($"Traffic comes out of the road at {Fmt.Id(start[0].node)} the other way: a one-way road runs from from_ends to to_ends. Swap them.");
                if (end.Count == 1 && end[0].leaves) throw new ToolError($"Traffic of the road at {Fmt.Id(end[0].node)} runs against the new one: a one-way road runs from from_ends to to_ends. Swap them.");
            }
            j.gap = j.Pair ? Fmt.In(a, "gap", kind.width, 100f, kind.width + 8f) : 0f;
            j.hand = City.Sys<CityConfigurationSystem>().leftHandTraffic ? -1f : 1f;
            j.steepest = math.min(kind.slope, Fit.kSteep);
            string moves = Fmt.S(a, "may_move") ?? "both";
            j.mayMoveFrom = (moves == "both" || moves == "from") && start.Count > 0 && leave == null; j.mayMoveTo = (moves == "both" || moves == "to") && end.Count > 0 && join == null;
            float slope = math.min(kind.slope, Fmt.In(a, "max_slope_percent", 1f, 15f, j.single ? 6f : 4f) / 100f);

            // With one of the two carriageways given, the middle is half a gap to its side.
            float2 Centre(List<Open> o) => o.Count == 1 && j.Pair ? o[0].at.xz - Layout.Right(o[0].away) * j.hand * (o[0].leaves ? 1f : -1f) * j.gap / 2f
                : o.Aggregate(default(float2), (s, x) => s + x.at.xz) / o.Count;
            var points = (a["points"] as JArray)?.Select(Fmt.Pos).ToList() ?? new List<float2>();
            float2? dirA = null, dirB = null;
            if (start.Count > 0) { points.Insert(0, Centre(start)); dirA = math.normalize(start.Aggregate(default(float2), (s, x) => s + x.away)); }
            if (end.Count > 0) { points.Add(Centre(end)); dirB = -math.normalize(end.Aggregate(default(float2), (s, x) => s + x.away)); }
            for (int i = points.Count - 1; i > 0; i--) if (math.distance(points[i], points[i - 1]) < 20f) { if (i == points.Count - 1 && end.Count > 0) points.RemoveAt(i - 1); else points.RemoveAt(i); }
            if (points.Count < 2) throw new ToolError("Give at least two \"points\" that are 20 m or more apart, or open ends at both sides.");
            if (points.Count > 30) throw new ToolError("At most 30 points. A few are enough: the mod makes the curve.");

            // Interchanges that the plan puts on this highway later need a straight part.
            var later = (Plans.LaterInterchanges(Work.Here) ?? new List<double[]>()).Select(q => new float2((float)q[0], (float)q[1])).Concat((a["interchanges_at"] as JArray)?.Select(Fmt.Pos) ?? new float2[0]).ToList();
            float From(float2 q) { float d = float.MaxValue; for (int i = 0; i + 1 < points.Count; i++) d = math.min(d, MathUtils.Distance(new Line2.Segment(points[i], points[i + 1]), q, out float _)); return d; }
            j.ask = new Fit.Ask
            {
                tall = Fmt.In(a, "max_height_m", 10f, 300f, Fit.kTall),
                deep = Fmt.In(a, "max_depth_m", 11f, 300f, Fit.kTunnelDeep),
                points = points, first = dirA, last = dirB, slope = slope, reach = j.gap / 2f + kind.width / 2f, above = kind.above, below = kind.below,
                pillar = GameLimits.Of(kind.entity).pillar, side = j.single ? 0f : j.gap / 2f, span = GameLimits.Of(kind.entity).bridge, shortest = GameLimits.Of(kind.entity).length.min, middle = GameLimits.Of(kind.entity).middle,
                floor = Fmt.In(a, "min_radius", 30f, 2000f, j.single ? 135f : kFloor),
                ya = start.Count > 0 ? start.Average(o => o.at.y) : (float?)null, yb = end.Count > 0 ? end.Average(o => o.at.y) : (float?)null,
                later = later.Where(q => From(q) < 300f && math.distance(points[0], q) > 150f && math.distance(points[points.Count - 1], q) > 150f).ToList()
            };
            // Targets, and the last resort used without asking when nothing fits with them (R, 2026-12-24). A value the player gave stays.
            j.ask.goalSlope = math.max(j.ask.slope, j.steepest); j.ask.goalFloor = j.ask.floor;
            j.ask.lastSlope = Fmt.S(a, "max_slope_percent") != null ? j.ask.goalSlope : math.min(kind.slope > 0f ? kind.slope : 1f, j.single ? kLastRampSlope : kLastSlope);
            j.ask.lastFloor = Fmt.S(a, "min_radius") != null ? j.ask.floor : j.single ? kLastRampFloor : kLastFloor;
            if (!j.single && Fmt.S(a, "min_radius") == null)
            {
                // Beside an interchange the player's own highways bend tighter too. Open stretches keep the wide bends.
                j.ask.compact = j.ask.later.Select(q => new Near { at = q, reach = kNearJunction, floor = kCompact }).ToList();
                foreach (var ends in new[] { start, end })
                    if (ends.Any(o => o.node != Entity.Null && OpenEnds.AtInterchange(o.node, o.edge))) j.ask.compact.Add(new Near { at = Centre(ends), reach = kNearJunction, floor = kCompact });
            }
            Look(j);
            return j;
        }

        /// <summary>What stands on the land around the question, with room for ways round.</summary>
        private static void Look(Job j)
        {
            float2 lo = j.ask.points[0], hi = lo;
            foreach (var p in j.ask.points) { lo = math.min(lo, p); hi = math.max(hi, p); }
            var box = new Bounds2(lo - 900f, hi + 900f);
            // The new road goes on from the grade that the old one has at its end.
            float? Grade(List<Open> ends)
            {
                var l = ends.Where(o => o.edge != Entity.Null && EM.HasComponent<Curve>(o.edge)).ToList();
                if (l.Count == 0) return null;
                return l.Average(o => { var c = EM.GetComponentData<Curve>(o.edge).m_Bezier; bool last = EM.GetComponentData<Edge>(o.edge).m_End == o.node; var d = last ? c.d - c.c : c.b - c.a; return math.clamp(d.y / math.max(0.5f, math.length(d.xz)), -0.2f, 0.2f) * (last ? 1f : -1f); });
            }
            j.ask.gradeA = Grade(j.start); j.ask.gradeB = -Grade(j.end);
            var land = j.land = new Fit.Land { ground = City.Ground, water = Site.Water };
            foreach (var r in Site.Roads(box, new HashSet<Entity>(j.Ends.Select(o => o.edge)))) land.roads.Add(new Fit.Road { curve = r.curve, body = r.body, width = r.width, name = City.PrefabOf(r.e), id = Fmt.Id(r.e) });
            Houses(land, box);
        }

        /// <summary>Copies the ground and the water, so that the roads can be worked out beside the game: on its own thread one line takes it up to a second.</summary>
        private static async Task Copy(Job j)
        {
            float2 lo = j.ask.points[0], hi = lo;
            foreach (var p in j.ask.points) { lo = math.min(lo, p); hi = math.max(hi, p); }
            var land = await Site.Copy(lo - 900f, hi + 900f, 4f); j.land.ground = land.ground; j.land.water = land.water;
        }

        /// <summary>The road as it was asked for, worked out beside the game, or null and why not.</summary>
        private static async Task<(Fit.Plan plan, Fit.Miss miss)> First(Job j)
        {
            await Copy(j); Fit.Miss miss = null; var plan = await Task.Run(() => Fit.Try(j.land, j.ask, out miss)); Work.Check(); return (plan, miss);
        }

        /// <summary>The buildings in a rectangle, for the calculator.</summary>
        internal static void Houses(Fit.Land land, Bounds2 box)
        {
            using (var all = City.Objects(box))
                foreach (var e in all)
                {
                    if (!Courses.Alive(e) || !EM.HasComponent<Game.Buildings.Building>(e) || EM.HasComponent<Game.Common.Owner>(e)) continue;
                    var prefab = EM.GetComponentData<PrefabRef>(e).m_Prefab;
                    if (!EM.HasComponent<BuildingData>(prefab)) continue;
                    var t = EM.GetComponentData<Game.Objects.Transform>(e);
                    float top = EM.HasComponent<ObjectGeometryData>(prefab) ? EM.GetComponentData<ObjectGeometryData>(prefab).m_Bounds.max.y : 20f;
                    land.houses.Add(new Fit.House
                    {
                        key = e, id = Fmt.Id(e), name = City.PrefabName(prefab), at = t.m_Position.xz, front = math.normalizesafe(math.forward(t.m_Rotation).xz, new float2(0f, 1f)),
                        half = (float2)EM.GetComponentData<BuildingData>(prefab).m_LotSize * 4f, bottom = t.m_Position.y, top = t.m_Position.y + top,
                        // Signature buildings count as placed: the player chose them.
                        placed = !EM.HasComponent<SpawnableBuildingData>(prefab) || EM.HasComponent<SignatureBuildingData>(prefab)
                    });
                }
        }

        private static List<Course> Lay(Job j, Fit.Plan plan)
        {
            var r = new List<Course>();
            foreach (bool forward in j.Pair ? new[] { true, false } : new[] { true })
            {
                var s = j.Pair ? j.start.FirstOrDefault(o => o.leaves == forward) : j.start.FirstOrDefault();
                var e = j.Pair ? j.end.FirstOrDefault(o => o.leaves != forward) : j.end.FirstOrDefault();
                var way = Fit.Carriageway(plan, j.Pair ? (forward ? 1f : -1f) * j.hand * j.gap / 2f : 0f, s == null ? (Fit.Tip?)null : new Fit.Tip { at = s.at, dir = s.away }, e == null ? (Fit.Tip?)null : new Fit.Tip { at = e.at, dir = -e.away });
                for (int i = 0; i < way.Count; i++)
                {
                    Entity a = i == 0 && s != null ? s.node : Entity.Null, b = i == way.Count - 1 && e != null ? e.node : Entity.Null;
                    r.Add(new Course { prefab = j.kind.entity, curve = forward ? way[i] : Fit.Back(way[i]), from = forward ? a : b, to = forward ? b : a });
                }
            }
            return r;
        }

        // ---- numbered calculations ----

        private sealed class Kept { public int n; public Job job; public Fit.Plan plan; public List<Course> courses; }
        private static readonly List<Kept> s_Kept = new List<Kept>();
        private static int s_Next;

        /// <summary>Another city: the old numbers are worth nothing there.</summary>
        public static void Forget() { lock (s_Kept) s_Kept.Clear(); }

        private static Kept Keep(Job j, Fit.Plan p)
        {
            var k = new Kept { job = j, plan = p, courses = j.Sides.SelectMany(s => s.courses).Concat(Lay(j, p)).ToList() };
            lock (s_Kept) { k.n = ++s_Next; s_Kept.Add(k); if (s_Kept.Count > 40) s_Kept.RemoveAt(0); }
            return k;
        }

        private static async Task<BuildResult> Send(Kept k, bool dry) => await Tools.Build(new BuildOp
        {
            kind = OpKind.Courses, courses = k.courses, dryRun = dry,
            prepare = op =>
            {
                if (k.job.Ends.Any(o => o.node != Entity.Null && (!Courses.Alive(o.node) || Courses.Ends(o.node).Count != 1))) throw new ToolError("An open end changed meanwhile. Look again.");
                if (k.job.Sides.Any(s => s.gone.Any(e => !Courses.Alive(e)))) throw new ToolError("The highway changed meanwhile. Calculate again.");
                op.entities = k.job.Sides.SelectMany(s => s.gone).Concat(k.plan.gone.Select(b => (Entity)b.key).Where(Courses.Alive)).ToList();
            }
        });

        /// <summary>
        /// The road that fits and differs least from what was asked: checked by the game too when it can be built at once. Null when nothing
        /// realistic fits. It is worked out beside the game, so that the game does not stand still.
        /// </summary>
        private static async Task<(Kept road, Fit.Plan moved, BuildResult said)> Solve(Job j, bool build)
        {
            // A ramp partway: first the same ramp a bit further along the highway.
            int sent = 0; var clock = System.Diagnostics.Stopwatch.StartNew();
            if (j.Sides.Any())
                for (int pass = 0; pass < 2; pass++)
                foreach (float by in Partway.Shifts)
                    foreach (bool from in new[] { true, false })
                    {
                        if ((from ? j.leave == null : j.join == null) || sent >= Partway.kAsk || clock.Elapsed.TotalSeconds > kSeconds / 2.0) continue;
                        var o = await MainThreadSystem.City(() => { try { return Read(j.asked, from ? by : 0f, from ? 0f : by); } catch (ToolError) { return null; } });
                        // First the places where the highway stays at one kind of height, then the others.
                        if (o == null || o.Sides.Any(x => x.joint.cut != null) != (pass == 1)) continue;
                        o.land.ground = j.land.ground; o.land.water = j.land.water; // it lies within what was copied
                        var p = await Task.Run(() => Fit.Try(o.land, o.ask, out Fit.Miss _)); Work.Check();
                        if (p == null) continue;
                        p.ask.change = $"the ramp {(from ? "leaves" : "joins")} the highway {math.abs(by):0} m {(by > 0f ? "further along" : "earlier")}";
                        var moved = await MainThreadSystem.City(() => Keep(o, p));
                        sent++;
                        clock.Stop(); var said = await Send(moved, true); clock.Start();
                        if (said.ok) return (moved, null, said);
                        Differ(moved.plan, "a ramp partway, not checked by the rules, the game says " + string.Join("; ", said.errors ?? new List<string>()));
                        lock (s_Kept) s_Kept.Remove(moved);
                    }
            var others = await Task.Run(() => Fit.Others(j.land, j.ask, j.steepest, j.mayMoveFrom, j.mayMoveTo));
            // To build something, a road between the ends as they are comes before any with another end: that one could only be offered.
            if (build) others = others.OrderBy(x => x.Moved).ToList();
            var gone = j.Sides.SelectMany(s => s.gone).Select(Fmt.Id).ToList();
            var sides = j.Sides.SelectMany(s => s.courses).ToList(); var token = Work.Token;
            var limits = await MainThreadSystem.City(() => sides.Select(c => c.prefab).Concat(new[] { j.kind.entity }).Distinct().ToDictionary(e => e, GameLimits.Of));
            var refused = new List<(Fit.Plan plan, float2 at)>(); var doubted = new List<Fit.Plan>();
            int next = 0, asked = 0, ruled = 0, alike = 0, nowhere = 0;
            // Only the time of the calculation counts: the game's check also waits while the player is drawing something.
            Func<Kept, Task<BuildResult>> check = async x => { clock.Stop(); try { return await Send(x, true); } finally { clock.Start(); } };
            while (next < others.Count && asked < kAsked && clock.Elapsed.TotalSeconds < kSeconds)
            {
                var found = await Task.Run(() =>
                {
                    while (next < others.Count && clock.Elapsed.TotalSeconds < kSeconds && !token.IsCancellationRequested)
                    {
                        var p = Fit.Try(j.land, others[next++], out Fit.Miss _);
                        if (p == null) continue;
                        if (refused.Any(x => Fit.Same(x.plan, p, x.at))) { alike++; continue; }
                        // An end that moves takes its interchange along, so only the line itself can be checked now.
                        var broken = p.ask.Moved ? Fit.Curves(p).SelectMany(c => GameRules.Edge(c, limits[j.kind.entity], j.land)).ToList() : GameLimits.Check(sides.Concat(Lay(j, p)), j.land, gone, of: e => limits[e]);
                        if (broken.Count == 0) return p;
                        ruled++; if (!p.ask.Moved && doubted.Count < kDoubts) doubted.Add(p);
                    }
                    return null;
                });
                Work.Check(); if (found == null) break;
                if (found.ask.Moved) return (null, found, null);
                var k = await MainThreadSystem.City(() => Keep(j, found));
                var r = await check(k); asked++;
                if (r.ok) { Count("found"); return (k, null, r); }
                lock (s_Kept) s_Kept.Remove(k);
                Differ(found, "the rules allow it, the game says " + string.Join("; ", r.errors ?? new List<string>()));
                int before = refused.Count;
                foreach (string e in r.errors ?? new List<string>()) if (!e.StartsWith("Outside", StringComparison.Ordinal) && !e.StartsWith("NotEnoughMoney", StringComparison.Ordinal) && Place(e) is float2 at) refused.Add((found, at));
                // An error without a place is not about this line (the area of the job, its money), so another line gets the same.
                if (refused.Count == before && ++nowhere >= kDoubts) break;
            }
            // The copied rules may be too strict: before giving up, the game itself says about the first few that they threw out.
            foreach (var p in doubted)
            {
                if (clock.Elapsed.TotalSeconds > kSeconds + 2f) break;
                var k = await MainThreadSystem.City(() => Keep(j, p));
                var r = await check(k); asked++;
                if (r.ok)
                {
                    string why = await MainThreadSystem.City(() => string.Join("; ", GameLimits.Check(k.courses, j.land, gone).Select(b => $"{b.rule} at {b.at.x:0},{b.at.z:0} by {b.by:0.00} {b.other}")));
                    Differ(p, "the game allows it, the rules say " + why); Count("found among those the rules threw out");
                    return (k, null, r);
                }
                lock (s_Kept) s_Kept.Remove(k);
            }
            Count("nothing found");
            return default;

            void Count(string end) { if (Mod.Diagnostics) Mod.log.Info($"highway search: {end}; {next} of {others.Count} tried, {ruled} thrown out by the rules, {alike} like a refused one, {asked} checked by the game, {clock.Elapsed.TotalSeconds:0.0} s"); }
        }

        /// <summary>The whole search takes no longer than this. The rules are worked out in no time; it is the game's own check that needs frames.</summary>
        private const double kSeconds = 20.0;
        private const int kDoubts = 3, kAsked = 25;

        /// <summary>Where an error of the game is, from its text such as "OverlapExisting at 12,-34 (...)", or null.</summary>
        private static float2? Place(string error)
        {
            var m = System.Text.RegularExpressions.Regex.Match(error, @"^\w+ at (-?\d+),(-?\d+)");
            return m.Success ? new float2(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (float2?)null;
        }

        /// <summary>The copied rules and the game disagree: what about, so that the rules can be tuned from the log of a run.</summary>
        private static void Differ(Fit.Plan p, string what)
        {
            if (Mod.Diagnostics) Mod.log.Info($"game rules differ: {what} | {p.ask.change}, {p.route.Length:0} m, bends {p.route.radius:0} m, {p.steepest * 100f:0.0}%, {p.ask.points[0].x:0},{p.ask.points[0].y:0} to {p.ask.points[p.ask.points.Count - 1].x:0},{p.ask.points[p.ask.points.Count - 1].y:0}, heights {string.Join(" ", p.y.Select(y => y.ToString("0.0")))}");
        }

        private static object Short(Kept k, Fit.Plan p, BuildResult said) => new
        {
            number = k?.n, change = p.ask.change, compact_bend = Compact(k?.job, p), cost = said?.cost, length_m = Math.Round(p.route.Length), steepest_percent = Math.Round(p.steepest * 100f, 1), tightest_radius_m = Math.Round(math.min(p.route.radius, 9999f)),
            highest_above_ground_m = Math.Round(p.highest), deepest_below_ground_m = Math.Round(p.deepest), tunnel_m = p.tunnel > 0f ? Math.Round(p.tunnel) : (double?)null,
            crossings = p.crossings.Count == 0 ? null : p.crossings.OrderBy(c => c.spare).Take(12).Select(c => new { road = c.road.name, c.road.id, at = new[] { Math.Round(c.at.x), Math.Round(c.at.y) }, passes = c.over ? "over" : "under", spare_m = Math.Round(c.spare, 1) }).ToArray(),
            not_level_for_an_interchange_at = Fit.NotLevel(p), past_targets = Fit.Past(p, k?.job != null && k.job.single ? "ramp" : "highway"),
            zoned_buildings_demolished = Zoned(p, said) == 0 ? (int?)null : Zoned(p, said),
            changes_highway = k == null || !k.job.Sides.Any() ? null : k.job.Sides.Select(s => new { replaced_segments = s.gone.Select(Fmt.Id).ToArray(), how = s.wide != null ? $"built again with {s.wide} over {s.joint.extra:0} m, and the extra lane runs straight on as the ramp" : "built again; no road type with a lane more fits here, so the ramp parts from the outer lane at a small angle", ask_first = "If this highway was there before your work, ask the player before you build: undo builds the old segments again, with new ids." }).ToArray(),
            do_this = k == null ? "First move that interchange or end by this much, then calculate again with its new ends. Not checked: whether the interchange itself fits there." : null
        };

        /// <summary>For the answer: its tightest bend is of the compact class, which only stands beside interchanges. Null when it is not.</summary>
        private static string Compact(Job j, Fit.Plan p) =>
            j != null && j.single || p.route.radius >= kFloor || p.ask.floor < kFloor ? null : $"a bend of {p.route.radius:0} m near {p.route.bend.x:0},{p.route.bend.y:0}: tight, as is usual beside an interchange. Open stretches keep {kFloor:0} m or more";

        private static readonly System.Text.RegularExpressions.Regex s_Via = new System.Text.RegularExpressions.Regex(@"^by way of -?\d+,-?\d+(?=$|,)");

        /// <summary>In plain words, what differs from the question in a road that was built instead.</summary>
        private static string Changed(Job j, Fit.Plan p)
        {
            string s = p.ask.change ?? "another way round";
            if (s_Via.IsMatch(s)) s = s_Via.Replace(s, m => m.Value + ((j.asked["points"] as JArray)?.Count > 0 ? " instead of your points" : " instead of straight on"));
            if (p.route.radius < 1000f) s += $"; bends {p.route.radius:0} m";
            return s + FormattableString.Invariant($"; up to {p.steepest * 100f:0.#}% steep") + (p.gone.Count > 0 ? $"; {p.gone.Count} zoned building{(p.gone.Count == 1 ? "" : "s")} go" : "");
        }

        /// <summary>How many zoned buildings stand on the line that was asked for, as straight from place to place: the player has accepted those.</summary>
        private static int Standing(Job j)
        {
            int n = 0;
            foreach (var h in j.land.houses)
            {
                if (h.placed) continue;
                for (int i = 0; i + 1 < j.ask.points.Count; i++)
                    if (MathUtils.Distance(new Line2.Segment(j.ask.points[i], j.ask.points[i + 1]), h.at, out float _) < j.ask.reach + math.cmin(h.half)) { n++; break; }
            }
            return n;
        }

        /// <summary>
        /// The road that is built when the first line does not fit. It asks the agent only where the player must decide: an end that has to move,
        /// more houses that go, or an existing highway that changes. error: what the agent reads then, or null.
        /// </summary>
        private static async Task<(Kept road, string error)> Instead(Job j, string wrong, bool ask)
        {
            Work.Progress("Looking for the nearest road that fits");
            var s = await Solve(j, !ask);
            if (s.road == null && s.moved == null) return (null, $"Nothing was built. {wrong} {Nothing(j)}");
            int gone = s.road == null ? 0 : Zoned(s.road.plan, s.said), before = Standing(j);
            string why = ask ? null : s.road == null ? "An end has to move for it, so nothing was built" : j.Sides.Any() ? "It changes an existing highway at another place than you gave, so nothing was built"
                : gone > before ? $"It demolishes {gone} zoned buildings and your line {before}, so nothing was built: ask the player" : null;
            if (!ask && why == null) return (s.road, null);
            string offer = Newtonsoft.Json.JsonConvert.SerializeObject(Short(s.road, s.road?.plan ?? s.moved, s.said), Mcp.s_Json);
            return (null, $"{why ?? "Nothing was built"}. {wrong} This one fits: {offer}" + (s.road == null ? "" : " Build it with build_highway and only its number."));
        }

        /// <summary>What to say when a road does not fit: one solution, or that there is none.</summary>
        private static async Task<object> Solution(Job j)
        {
            var s = await Solve(j, false);
            return s.road == null && s.moved == null ? null : Short(s.road, s.road?.plan ?? s.moved, s.said);
        }

        private static string Nothing(Job j) => $"No other way that is realistic was found: tried ways round up to 600 m aside, up to {math.max(j.steepest, j.ask.slope) * 100f:0}% steep{(j.mayMoveFrom || j.mayMoveTo ? ", and an end moved by up to 600 m" : "")}. Bridges stay under {j.ask.tall:0} m. Choose other places, or a simpler interchange; if the player wants a higher bridge, give max_height_m.";

        public static async Task<object> Calculate(JObject a)
        {
            var job = await MainThreadSystem.City(() => ReadNear(a));
            var (plan, miss) = await First(job);
            if (plan == null)
            {
                var other = await Solution(job);
                return new { fits = false, wrong = miss.text, solution = other, note = other == null ? Nothing(job) : null, road = (object)null };
            }
            var k = await MainThreadSystem.City(() => Keep(job, plan));
            var r = await Send(k, true);
            if (r.ok) return new { fits = true, wrong = (string)null, solution = (object)null, note = $"Build it with build_highway and number {k.n}." + job.moved + Gone(Zoned(plan, r)), road = Short(k, plan, r) };
            lock (s_Kept) s_Kept.Remove(k);
            var way = await Solution(job);
            return new { fits = false, wrong = "The game refuses it: " + string.Join("; ", (r.errors ?? new List<string>()).Take(4)), solution = way, note = way == null ? Nothing(job) : null, road = (object)null };
        }

        /// <summary>The calculation sees buildings that the road runs through; the game also those that a pillar hits.</summary>
        private static int Zoned(Fit.Plan p, BuildResult said) => math.max(p.gone.Count, said?.zoned ?? 0);

        private static string Gone(int n) => n == 0 ? "" : $" It demolishes {n} zoned building{(n == 1 ? "" : "s")}, and undo_last cannot bring those back: tell the player how many.";

        public static async Task<object> Build(JObject a)
        {
            bool dry = Fmt.B(a, "dry_run");
            string unfit = Fmt.S(a, "if_it_does_not_fit") ?? "build_nearest";
            if (unfit != "build_nearest" && unfit != "ask") throw new ToolError("\"if_it_does_not_fit\" is build_nearest or ask.");
            Kept kept = null; string wrong = null; bool asked = false; Job job = null; // wrong: why the first line was not built
            if (a["number"] != null && a["number"].Type != JTokenType.Null)
            {
                asked = true;
                int number = Fmt.I(a, "number", 0, 0, int.MaxValue);
                lock (s_Kept) kept = s_Kept.FirstOrDefault(k => k.n == number);
                if (kept == null) throw new ToolError($"There is no calculation {number} any more. Ask road_calculator again.");
            }
            else
            {
                job = await MainThreadSystem.City(() => ReadNear(a));
                var (found, miss) = await First(job);
                if (found == null)
                {
                    wrong = miss.text;
                    var other = await Instead(job, wrong, unfit == "ask");
                    kept = other.road ?? throw new ToolError(other.error);
                }
                else kept = await MainThreadSystem.City(() => Keep(job, found));
            }
            if (kept.job.Sides.Any())
            {
                var replaced = await MainThreadSystem.City(() => kept.job.Sides.SelectMany(x => x.gone).Where(e => City.EM.Exists(e)).Select(e => Fmt.Id(e)).ToList());
                string no = Plans.Replaces(Work.Here, replaced);
                if (no != null) throw new ToolError(no);
            }
            if (!dry && kept.job.Sides.Any() && !Fmt.B(a, "replace_highway")) throw new ToolError($"Nothing was built. This ramp replaces {kept.job.Sides.Sum(s => s.gone.Count)} segments of the highway with new ones that have an extra lane. If the highway was there before your work, ask the player first. Then call build_highway with number {kept.n} and replace_highway true.");
            if (!dry) await Saves.BeforeWrite();
            var r = await Send(kept, dry);
            // Only for what is wrong with the line: another one costs as much, and lies in the same area.
            if (!r.ok && wrong == null && !asked && (r.errors ?? new List<string>()).Any(e => Place(e) != null) && !r.errors.Any(e => e.StartsWith("NotEnoughMoney", StringComparison.Ordinal) || e.StartsWith("Outside", StringComparison.Ordinal)))
            {
                // Our calculation passed and the game refused: another road can still fit.
                string refused = "The game refuses it: " + string.Join("; ", (r.errors ?? new List<string>()).Take(4)) + ".";
                var other = await Instead(job, refused, unfit == "ask");
                lock (s_Kept) s_Kept.Remove(kept);
                kept = other.road ?? throw new ToolError(other.error);
                wrong = refused;
                r = await Send(kept, dry);
            }
            var plan = kept.plan;
            float? off = null;
            if (r.ok && Zoned(plan, r) > 0) (r.warnings ?? (r.warnings = new List<string>())).Add(Gone(Zoned(plan, r)).Trim());
            if (r.ok && !dry)
            {
                var got = await Courses.Reached(kept.courses);
                off = got.off;
                if (got.off > 0.5f) (r.warnings ?? (r.warnings = new List<string>())).Add($"The game built some places up to {got.off:0.0} m higher or lower than planned.");
                if (got.lost > 0) (r.warnings ?? (r.warnings = new List<string>())).Add($"{got.lost} ends of its pieces are not where they were planned. Look at the highway with query_area.");
            }
            int step = 1 + plan.along.Length / 40;
            return new
            {
                changed = wrong != null ? Changed(job, plan) : !string.IsNullOrEmpty(job?.moved) ? job.moved.Trim() : null,
                why_changed = wrong,
                past_targets = Fit.Past(plan, kept.job.single ? "ramp" : "highway"),
                note = !r.ok ? null : "Its heights are one steady line already: do not use even_slope on it.",
                no_straight_part_for_an_interchange_near = plan.route.cramped.Count == 0 ? null : plan.route.cramped.Select(q => new[] { Math.Round(q.x), Math.Round(q.y) }).ToArray(),
                not_level_for_an_interchange_at = Fit.NotLevel(plan),
                passes_your_points_within_m = Math.Round(plan.route.off),
                planned_heights = Enumerable.Range(0, plan.along.Length).Where(i => i % step == 0 || i == plan.along.Length - 1).Select(i => { var q = plan.route.At(plan.along[i], out _); return new[] { Math.Round(q.x), Math.Round(q.y), Math.Round(plan.y[i], 1) }; }).ToArray(),
                heights_off_by_at_most_m = off == null ? (double?)null : Math.Round(off.Value, 2),
                r.ok, dry_run = dry ? true : (bool?)null, r.cost, length_m = Math.Round(plan.route.Length), steepest_percent = Math.Round(plan.steepest * 100f, 1), tightest_radius_m = Math.Round(math.min(plan.route.radius, 9999f)),
                tight_bend = !kept.job.single && plan.route.radius < kFloor && plan.ask.floor < kFloor ? $"tighter than {kFloor:0} m, as asked" : null, compact_bend = Compact(kept.job, plan),
                highest_above_ground_m = Math.Round(plan.highest), deepest_below_ground_m = Math.Round(plan.deepest), tunnel_m = plan.tunnel > 0f ? Math.Round(plan.tunnel) : (double?)null, r.ends, r.errors, r.warnings
            };
        }
    }
}
