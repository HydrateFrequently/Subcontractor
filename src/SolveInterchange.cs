using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.City;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using RampSolver;
using Unity.Entities;
using Unity.Mathematics;
using Edge = Game.Net.Edge;
using Path = System.IO.Path;

namespace CityMcp
{
    /// <summary>
    /// solve_interchange: works out an interchange made to measure for this very place, of any type, and builds it. The shapes come from RampSolver, which
    /// knows nothing of the game; here the place is read from the city, and the answer becomes roads. When nothing can be built, the question is kept as
    /// a file (ModsData/CityMcp/interchange-cases) that tests/SolverTest.cs answers again outside the game.
    /// </summary>
    internal static class SolveInterchange
    {
        private const double kReach = 1400, kCell = 40, kArm = 60, kMeet = 1300; // kMeet: so near a highway has to end for a leg to run into it
        private const float kShow = 60f;
        private const int kBuilds = 5, kSeconds = 40, kCases = 30;
        private static EntityManager EM => City.EM;

        /// <summary>One carriageway that is there: its roads in the direction of its traffic, and the nodes between them.</summary>
        private sealed class Old { public readonly List<Entity> edges = new List<Entity>(); public readonly List<Entity> nodes = new List<Entity>(); public Track line; }

        private sealed class Ask
        {
            public RampSolver.Site site; // as the solver sees it: around 0,0, and in a mirror where traffic keeps left
            public string joins, type;
            public float2 origin;
            public bool left;
            public RoadKind highway, second, ramp, road, ring;
            public int most;
            /// <summary>Where the ramps of the last plan leave and join, in the city: only for the scripted test.</summary>
            public List<Looks> joints = new List<Looks>();
            /// <summary>Where the posts of the last plan are expected, for the scripted test.</summary>
            public List<Post> posts = new List<Post>();
            /// <summary>The junctions of the last plan that get traffic lights, in the city.</summary>
            public List<float3> lights = new List<float3>();
            /// <summary>Open ends of highways that legs run into: the node, and whether traffic leaves the interchange there.</summary>
            public readonly List<(Entity node, bool leaves, string id)> meets = new List<(Entity, bool, string)>();
            /// <summary>Highways too far away for that: the direction from the crossing and how far away they begin, as the solver sees it.</summary>
            public readonly List<(V way, double far, string id)> stumps = new List<(V, double, string)>();
            /// <summary>The carriageways that are there.</summary>
            public readonly List<Old> old = new List<Old>();
        }

        public static async Task<object> Run(JObject a)
        {
            string list = Fmt.S(a, "list_settings");
            if (list != null)
            {
                var r = Solver.Recipes.Where(x => x.name.IndexOf(list, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                return new { types = Solver.Recipes.Where(x => !x.drawn).Select(x => new { x.name, junction = Word(x.joins), x.about, angles = $"{x.least:0}-{x.most:0}", weaves = x.weaves ? true : (bool?)null }).ToArray(), of_type = r.Count == 0 ? null : r.SelectMany(Settings.List).Distinct().ToArray(), general = Settings.List(null).ToArray() };
            }
            bool dry = Fmt.B(a, "dry_run");
            var ask = await MainThreadSystem.City(() => Read(a));
            if (!dry) await Saves.BeforeWrite();
            var watch = Stopwatch.StartNew(); var token = Work.Token;
            Work.Progress("Working out the interchange");
            List<KeyValuePair<Recipe, RampSolver.Answer>> found; string text = Mod.Diagnostics ? Case.Write(ask.site, ask.type ?? "", kCell, kReach) : null;
            try
            {
                Plan newest = null, shown = null;
                var solving = Task.Run(() => Solver.Choose(ask.site, ask.joins, ask.type, p => System.Threading.Volatile.Write(ref newest, p), () => token.IsCancellationRequested || watch.Elapsed.TotalSeconds > kSeconds));
                // Meanwhile the player sees the best so far as the game's own preview, as often as it changes, but not each of the many tries.
                while (await Task.WhenAny(solving, Task.Delay(400)) != solving)
                {
                    var p = System.Threading.Volatile.Read(ref newest); if (p == null || p == shown || token.IsCancellationRequested) continue;
                    shown = p; List<Course> look = null; List<Entity> away = null;
                    try { if (await MainThreadSystem.City(() => Roads(ask, p, out look, out away)) == null) await Tools.Build(Preview(look, away)); }
                    catch (Exception e) when (!(e is ToolError t && t.halt)) { if (!(e is ToolError)) Mod.log.Warn("solver preview: " + e); } // only a picture
                }
                found = await solving;
                foreach (var f in found) if (f.Value.fault != null) Mod.log.Warn($"solver, {f.Key.name}, left out: {f.Value.fault}");
                Work.Check();
            }
            catch (Exception e) when (!(e is ToolError))
            {
                Mod.log.Warn("solver: " + e);
                throw new ToolError($"The solver failed on this place, which is a fault of the mod. {Keep(text, "error " + e.GetType().Name + " " + e.Message)}");
            }
            if (found.Count == 0) throw new ToolError($"There is no type \"{Fmt.Cut(ask.type, 40)}\" for {Word(ask.joins)}. Types: {string.Join("; ", Solver.Recipes.Where(r => r.joins == ask.joins && !r.drawn).Select(r => r.name))}.");
            var refused = found.Where(f => f.Value.Best == null).Select(f => $"{f.Key.name}: {f.Value.Why}").ToList(); int none = refused.Count;
            // The best of each type first, then the second choices.
            var plans = found.SelectMany(f => f.Value.plans.Select((p, i) => (recipe: f.Key, plan: p, i))).OrderBy(x => x.i).ThenBy(x => x.plan.score).Take(kBuilds).ToList();
            foreach (var (recipe, plan, _) in plans)
            {
                Work.Check();
                List<Course> courses = null; List<Entity> gone = null; string why = await MainThreadSystem.City(() => Roads(ask, plan, out courses, out gone));
                if (why != null) { refused.Add($"{recipe.name}: {why}"); continue; }
                // A job of a plan rebuilds only highway that its plan built or lists; a highway from before the agent's work only when the player agreed.
                var ids = await MainThreadSystem.City(() => gone.Where(e => City.EM.Exists(e)).Select(e => Fmt.Id(e)).ToList());
                string notOurs = Plans.Replaces(Work.Here, ids, "This interchange"); if (notOurs != null) { if (!refused.Contains(notOurs)) refused.Add(notOurs); continue; }
                int older = await MainThreadSystem.City(() => Older.Of(City.EM, gone).Count);
                if (older > 0 && !dry && !Fmt.B(a, "replace_highway")) throw new ToolError($"Nothing was built. {recipe.name} replaces {older} highway segments that were there before your work. Ask the player first; when they agree, call again with replace_highway true. One undo_last gives the old highway back.");
                var b = await Tools.Build(new BuildOp
                {
                    kind = OpKind.Courses, courses = courses, dryRun = dry, show = kShow,
                    prepare = op => { if (gone.Any(e => !Courses.Alive(e))) throw new ToolError("The highway changed meanwhile. Call this again."); op.entities = gone; }
                });
                if (!b.ok)
                {
                    double size = Math.Max(plan.Size.x, plan.Size.z); refused.Add($"{recipe.name} ({size:0} m): {string.Join(", ", Faults.Few(b.errors, 3))}");
                    if (Mod.Diagnostics && Bench.TestCity) await MainThreadSystem.City<object>(() => { Faults.Note(recipe.name, size, ask.origin, courses, b, ask.joints, ask.posts); return null; });
                    continue;
                }
                if (Mod.Diagnostics && Bench.TestCity) Faults.Taken(recipe.name, ask.origin, ask.joints);
                if (Mod.Diagnostics && Bench.TestCity && b.joints != null) { double size = Math.Max(plan.Size.x, plan.Size.z); await MainThreadSystem.City<object>(() => { Faults.Joints(recipe.name, size, ask.origin, courses, b); return null; }); }
                var off = dry ? default : await Courses.Reached(courses);
                string dark = dry ? null : await Lights(ask.lights);
                return new
                {
                    ok = true, dry_run = dry ? true : (bool?)null, type = recipe.name, recipe.about, size_m = new[] { Math.Round(plan.Size.x), Math.Round(plan.Size.z) }, b.cost, highest_road_m = Math.Round(plan.Top), tightest_ramp_m = Math.Round(plan.Ramps.Min(t => t.radius)),
                    settings_used = plan.used, replaced_segments = gone.Count, zoned_buildings_demolished = b.zoned > 0 ? b.zoned : (int?)null, steeper_than_usual = found.Any(f => f.Key == recipe && f.Value.steeper) ? "ramps up to 9 %, highways up to 6 %: nothing fits with less" : null, weaves = recipe.weaves ? true : (bool?)null, heights_off_by_at_most_m = dry ? (double?)null : Math.Round(off.off, 1), nodes_missing = off.lost > 0 ? off.lost : (int?)null, traffic_lights = dark ?? (dry || ask.lights.Count == 0 ? null : "set"),
                    others = found.Where(f => f.Key != recipe && f.Value.Best != null).Take(4).Select(f => new { type = f.Key.name, size_m = Math.Round(Math.Max(f.Value.Best.Size.x, f.Value.Best.Size.z)), highest_road_m = Math.Round(f.Value.Best.Top) }).ToArray(),
                    ends = b.ends, created = b.created, warnings = b.warnings, refused = refused.Count > 0 ? refused.Take(5).ToArray() : null,
                    note = dry ? "Nothing was built. The player sees the plan for a minute, or until they click. Change it with type and settings; list_settings names them." + (older > 0 ? $" Building it replaces {older} highway segments from before your work: ask the player, then add replace_highway true." : "") + (b.zoned > 0 ? $" It demolishes {b.zoned} zoned buildings: tell the player." : "")
                        : "Ends with roads 1 are open: go on from them with build_highway or build_road, by id. One undo_last takes all of it back and gives the old highway back." + (b.zoned > 0 ? $" It demolished {b.zoned} zoned buildings, which undo_last cannot bring back: tell the player how many." : "")
                };
            }
            string kept = Keep(text, string.Join("\n", refused));
            throw new ToolError($"Nothing was built. {string.Join("; ", refused.Take(6))}. {(none == found.Count ? "No type fits with these values: give more room, another place or angle, or change the setting that the reason names." : "The lines fit, but the game refused them: clear what is in the way, or try another place, type or variant.")} {kept}");
        }

        /// <summary>Gives junctions traffic lights, in the same undo step as the roads. Null, or what went wrong: the roads stay either way.</summary>
        private static async Task<string> Lights(List<float3> at)
        {
            if (at.Count == 0) return null;
            try
            {
                string service = await MainThreadSystem.City(() => RoadServices.Lights()); if (service == null) return "not set: this city has no traffic lights unlocked yet";
                var ids = await MainThreadSystem.City(() => at.Select(p => Courses.NodeAt(p, 14f)).Where(n => n != Entity.Null).Select(n => Fmt.Id(n)).Distinct().ToList());
                if (ids.Count < at.Count) return "not set: the junction was not found";
                var r = JObject.FromObject(await RoadServices.Run(new JObject { ["service"] = service }, ids, Tools.Build));
                return (bool?)r["ok"] == true ? null : "not set: " + Fmt.Cut(r["failed"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "no reason given", 200);
            }
            catch (ToolError e) when (!e.halt) { return "not set: " + Fmt.Cut(e.Message, 200); }
        }

        /// <summary>The turns that a road may not make at its ends, as the game marks them: for its end on its right side, for its start on its left, and the other way round where traffic keeps left.</summary>
        private static CompositionFlags Bans(Bit b, Entity road, bool left)
        {
            Func<Turning, CompositionFlags.Side> side = t => ((t & Turning.Left) != 0 ? CompositionFlags.Side.ForbidLeftTurn : 0) | ((t & Turning.Right) != 0 ? CompositionFlags.Side.ForbidRightTurn : 0) | ((t & Turning.Straight) != 0 ? CompositionFlags.Side.ForbidStraight : 0);
            var can = EM.GetComponentData<NetData>(road).m_SideFlagMask; CompositionFlags.Side end = side(b.banTo) & can, start = side(b.banFrom) & can;
            return new CompositionFlags { m_Right = left ? start : end, m_Left = left ? end : start };
        }

        private static BuildOp Preview(List<Course> roads, List<Entity> away) => new BuildOp { kind = OpKind.Courses, courses = roads, dryRun = true, brief = true, show = kShow, prepare = op => { if (away.Any(e => !Courses.Alive(e))) throw new ToolError("The highway changed meanwhile."); op.entities = away; } };

        private static string Word(string joins) => joins == "cross" ? "highway_crosses" : joins == "end" ? "highway_ends" : "road_crosses";

        /// <summary>The place, from the city. On the main thread.</summary>
        private static Ask Read(JObject a)
        {
            var ask = new Ask { site = new RampSolver.Site { tries = 120 }, type = Fmt.S(a, "type"), left = City.Sys<CityConfigurationSystem>().leftHandTraffic };
            string joins = Fmt.Req(a, "junction"), id = Fmt.S(a, "highway"), id2 = Fmt.S(a, "second_highway"), prefab = Fmt.S(a, "prefab");
            ask.joins = joins == "highway_crosses" ? "cross" : joins == "highway_ends" ? "end" : joins == "road_crosses" ? "road" : throw new ToolError("\"junction\" is highway_crosses, highway_ends or road_crosses.");
            var site = ask.site;
            Mainline one = null, two = null;
            if (id != null)
            {
                one = Mainline.Find(id, math.saturate(Fmt.F(a, "t", 0.5f)));
                if (one.twin == null) throw new ToolError("The highway needs two one-way carriageways.");
                ask.origin = one.centre;
            }
            else
            {
                if (!(a["at"] is JArray at)) throw new ToolError("Give \"highway\", the id of a segment of a highway that is there, or \"at\" [x,z] and \"heading_deg\" for new ones.");
                ask.origin = Fmt.Pos(at);
            }
            if (id2 != null)
            {
                if (ask.joins != "cross") throw new ToolError("second_highway is for highway_crosses. A highway that ends is built from the interchange outwards: give second_heading_deg.");
                two = Mainline.Find(id2, 0.5f);
                if (two.twin == null) throw new ToolError("The second highway needs two one-way carriageways.");
            }
            var ends = one != null && two != null ? new List<End>() : Ends(a, ask);
            // What was not said, the highways that the legs run into say: the directions and the road types.
            a = (JObject)a.DeepClone(); if (one == null) Heading(a, "heading_deg", ask.origin, ends, null); double first = one != null ? Math.Atan2(one.dir.y, one.dir.x) : Math.PI / 2 - Fmt.Deg(a, "heading_deg", 0f) * Math.PI / 180;
            if (two == null) Heading(a, "second_heading_deg", ask.origin, ends, first);
            RoadKind mine = ends.Where(e => Beside(e.way, first)).Select(e => e.kind).FirstOrDefault(), other = ends.Where(e => !Beside(e.way, first)).Select(e => e.kind).FirstOrDefault();
            ask.highway = one != null ? one.mine.kind : prefab != null ? Kind(prefab) : mine ?? Kind("Highway Oneway - 3 lanes");
            ask.second = two != null ? two.mine.kind : Fmt.S(a, "second_prefab") != null ? Kind(Fmt.S(a, "second_prefab")) : other ?? ask.highway;
            foreach (var k in new[] { ask.highway, ask.second }) if (!k.highway || !k.oneway || k.lanes < 1) throw new ToolError($"\"{k.name}\" is not a one-way highway type, such as Highway Oneway - 3 lanes.");
            ask.ramp = MadeRoads.One("Highway Oneway - 1 lane", k => k.highway && k.oneway && k.lanes == 1) ?? throw new ToolError("This city has no one-lane highway ramp unlocked yet.");
            if (ask.joins == "road")
            {
                string cross = Fmt.S(a, "crossing_road"); ask.road = cross != null ? RoadKind.Of(City.Find(cross, "road").entity) : MadeRoads.One("Medium Road", k => !k.highway && !k.oneway && k.lanes >= 2 && k.lanes <= 4);
                if (ask.road == null || ask.road.oneway || ask.road.highway) throw new ToolError("crossing_road has to be a normal two-way road that is unlocked.");
                site.roadWidth = ask.road.width;
            }
            string round = Fmt.S(a, "ring_road"); ask.ring = round != null ? RoadKind.Of(City.Find(round, "road").entity) : ask.joins == "road" ? null : Highway.Wider(ask.ramp, 2);
            // Where a road meets a highway the ring is a street, and between two highways it is a highway itself.
            ask.ring = ask.ring ?? MadeRoads.One("Medium Road Oneway", k => k.oneway && !k.highway && k.lanes == 2);
            if (round != null && !ask.ring.oneway) throw new ToolError($"ring_road: \"{ask.ring.name}\" is a two-way road, and a roundabout needs a one-way one.");
            var limits = site.limits; if (ask.ring != null) limits.ringWidth = math.clamp(ask.ring.width, 8f, 24f); limits.border = math.clamp(ask.highway.width - ask.highway.lanes * (float)limits.lane, 2f, 8f);
            for (int n = ask.most = ask.highway.lanes; n <= 6; n++) if (n == ask.highway.lanes || Highway.Wider(ask.highway, n) != null) ask.most = n; else break;
            // Pillars and bridge pieces as the game has them for these road types.
            var lr = GameLimits.Of(ask.ramp.entity); var lh = GameLimits.Of(ask.highway.entity);
            if (lr.bridge > 0f && lh.bridge > 0f) limits.bridge = Math.Min(limits.bridge, Math.Min(lr.bridge, lh.bridge));
            limits.pillar = Math.Max(limits.pillar, Math.Max(lr.pillar, lh.pillar) + 1.0);
            limits.clear = math.clamp(math.ceil(math.max(ask.highway.above, ask.second.above) - ask.ramp.below + 1.5f), 11f, 14f);

            // The two roads, first as they lie in the world.
            var skip = new HashSet<Entity>(); if (one != null && two != null) ask.origin = Cross(one, two);
            float gap = Fmt.In(a, "carriageway_gap", 8f, 80f, one != null ? math.clamp(one.Gap, 8f, 80f) : 24f);
            site.a = one != null ? Existing(ask, one, "A", skip) : New(a, "A", "heading_deg", "bend_radius", ask, ask.highway, math.max(gap, ask.highway.width), false);
            if (two != null) site.b = Existing(ask, two, "B", skip);
            else
            {
                if (a["second_heading_deg"] == null) throw new ToolError("Give \"second_heading_deg\": the compass direction, seen from the crossing, in which the second road lies (0 north, 90 east). For highway_ends that is the side it comes from.");
                var b = New(a, "B", "second_heading_deg", "second_bend_radius", ask, ask.second, math.max(gap, ask.second.width), ask.joins == "end");
                if (ask.joins == "road") { b.middle.name = "road"; b.middle.kind = RampSolver.Kind.Road; site.road = b.middle; } else site.b = b;
            }
            site.ends = ask.joins == "end";
            Legs(a, ask, ends, skip);
            if (a["settings"] is JObject set)
                foreach (var p in set.Properties())
                {
                    double[] v; try { v = p.Value is JArray l ? l.Select(x => (double)x).ToArray() : new[] { (double)p.Value }; } catch (Exception e) when (e is FormatException || e is ArgumentException || e is InvalidCastException || e is OverflowException) { v = null; }
                    string wrong = Settings.Set(site, p.Name, v); if (wrong != null) throw new ToolError(Fmt.Cut(wrong, 300) + ". list_settings names them all.");
                }
            // The land and the water, and what passes through.
            int m = (int)(kReach / kCell); var y = new double[2 * m + 1, 2 * m + 1];
            for (int i = 0; i <= 2 * m; i++) for (int k = 0; k <= 2 * m; k++) { var p = ask.origin + new float2((i - m) * (float)kCell, (k - m) * (float)kCell); y[i, k] = Site.Water(p) is float w ? w + 3f : City.Ground(p); }
            site.land = v => { double x = math.clamp(v.x / kCell + m, 0, 2 * m - 1e-6), z = math.clamp(v.z / kCell + m, 0, 2 * m - 1e-6); int i = (int)x, k = (int)z; x -= i; z -= k; return (y[i, k] * (1 - x) + y[i + 1, k] * x) * (1 - z) + (y[i, k + 1] * (1 - x) + y[i + 1, k + 1] * x) * z; };
            if (Fmt.B(a, "keep_roads", true))
            {
                float r = Fmt.In(a, "look_around", 100f, 1200f, 600f);
                foreach (var road in Site.Roads(new Bounds2(ask.origin - r, ask.origin + r), skip).OrderBy(x => math.distance(MathUtils.Position(x.curve, 0.5f).xz, ask.origin)).Take(200))
                {
                    var c = road.curve; if (MathUtils.Length(c.xz) < 8f) continue;
                    if (c.a.y < City.Ground(c.a.xz) - 8f && c.d.y < City.Ground(c.d.xz) - 8f) continue; // a tunnel
                    var pts = Enumerable.Range(0, 9).Select(i => MathUtils.Position(c, i / 8f)).ToList();
                    var t = Track.Through("existing " + Fmt.Id(road.e), RampSolver.Kind.Fixed, pts.Select(p => Local(ask, p.xz)).ToList(), 5, pts.Select(p => (double)p.y).ToList()); t.width = road.width; site.through.Add(t);
                }
            }
            if (Fmt.B(a, "inside_selection")) { site.inside = Selection.Need().points.Select(p => Local(ask, p)).ToArray(); site.mustStayInside = true; }
            // So far as in the world; the solver knows only traffic on the right.
            if (ask.left) { for (int i = 0; i < ask.stumps.Count; i++) { var s = ask.stumps[i]; s.way = new V(-s.way.x, s.way.z); ask.stumps[i] = s; } ask.site = site.Mirrored(); foreach (var o in ask.old) o.line = o.line.Mirrored(); }
            return ask;
        }

        /// <summary>The open end of a highway that a leg runs into, in world places around the crossing.</summary>
        private sealed class End { public string id; public RoadKind kind; public double way, far; public Stump stump; public Entity right, left; public List<Entity> edges = new List<Entity>(); }

        /// <summary>Whether a direction from the crossing lies along a highway with a heading, one way or the other.</summary>
        private static bool Beside(double way, double heading) => Math.Abs(Math.Cos(way - heading)) > 0.7;

        /// <summary>The highways that legs were asked to run into. Whichever of their segments was given, the end that is nearest to the crossing counts.</summary>
        private static List<End> Ends(JObject a, Ask ask)
        {
            var r = new List<End>(); if (!(a["legs"] is JArray legs)) return r;
            var wrong = new List<string>(); // all of them in one answer: each call costs the agent a turn
            foreach (string id in legs.OfType<JObject>().Select(l => Fmt.S(l, "highway")).Where(x => x != null))
            try
            {
                var m = Mainline.Find(id, 0.5f); if (m.twin == null) throw new ToolError($"the highway {id} needs two one-way carriageways");
                var e = new End { id = id, kind = m.mine.kind }; var s = e.stump = new Stump { id = id }; V outward = new V(); double climb = 0; bool open = true; Entity rightmost = Entity.Null, leftmost = Entity.Null;
                var two = m.Ways.Select(w => { var old = new Old(); old.line = Line(m, w, m.dir, old); return old; }).ToList(); var here = new V(ask.origin.x, ask.origin.y);
                foreach (var o in two)
                {
                    e.edges.AddRange(o.edges); var l = o.line; int n = l.Count - 1; bool starts = (l.p[0] - here).Length < (l.p[n] - here).Length; var node = o.nodes[starts ? 0 : o.nodes.Count - 1];
                    var at = EM.GetComponentData<Node>(node).m_Position; int i = starts ? 0 : n, k = starts ? Math.Min(n, 2) : Math.Max(0, n - 2); var d = l.p[k] - l.p[i]; outward += d * (1 / Math.Max(0.1, d.Length)); climb += (l.y[k] - l.y[i]) / Math.Max(0.1, d.Length) / 2;
                    open &= Courses.Ends(node).Count == 1; var p = Local(ask, at.xz);
                    // Where a carriageway begins, traffic goes away from the interchange: on the right, or on the left in a city that drives there.
                    if (starts != ask.left) { s.right = p; s.rightY = at.y; e.right = node; rightmost = o.edges[starts ? 0 : o.edges.Count - 1]; } else { s.left = p; s.leftY = at.y; e.left = node; leftmost = o.edges[starts ? 0 : o.edges.Count - 1]; }
                }
                if (e.right == Entity.Null || e.left == Entity.Null || outward.Length < 1.9) throw new ToolError($"the two directions of the highway {id} do not end side by side");
                s.heading = Math.Atan2(outward.z, outward.x); s.grade = climb; s.at = (s.right + s.left) * 0.5; e.far = s.at.Length; e.way = Math.Atan2(s.at.z, s.at.x);
                double apart = (s.right - s.left).Dot(V.Along(s.heading));
                if (Math.Abs(apart) > 25) throw new ToolError($"of the highway {id}, segment {Fmt.Id(apart > 0 ? leftmost : rightmost)} reaches {Math.Abs(apart):0} m nearer to the interchange than {Fmt.Id(apart > 0 ? rightmost : leftmost)}, the end of the other direction: make them end side by side");
                if (!open) throw new ToolError($"the highway {id} does not end towards the interchange, other roads go on from there: give one with an open end");
                r.Add(e);
            }
            catch (ToolError x) when (!x.halt) { wrong.Add(x.Message.TrimEnd('.')); }
            if (wrong.Count > 0) throw new ToolError("legs: " + string.Join("; ", wrong) + ".");
            return r;
        }

        /// <summary>Sets a direction that was not given to that of the highways its legs run into. along: the first highway's heading, for the second one's.</summary>
        private static void Heading(JObject a, string name, float2 origin, List<End> ends, double? along)
        {
            if (a[name] != null) return; var mine = ends.Where(e => along == null || !Beside(e.way, along.Value)).ToList(); if (mine.Count == 0) return;
            var v = V.Along(mine[0].way); var over = mine.FirstOrDefault(e => Math.Cos(e.way - mine[0].way) < -0.7); if (over != null) v = v - V.Along(over.way);
            a[name] = (450 - Math.Atan2(v.z, v.x) * 180 / Math.PI) % 360;
        }

        /// <summary>Where each leg ends: at the highway that it runs into, or with the gap that was given.</summary>
        private static void Legs(JObject a, Ask ask, List<End> ends, HashSet<Entity> skip)
        {
            if (!(a["legs"] is JArray legs)) return;
            var wide = new Dictionary<RampSolver.Highway, List<double>>(); var into = new Dictionary<RampSolver.Highway, List<Stump>>();
            foreach (var x in legs)
            {
                var leg = x as JObject ?? throw new ToolError("legs: each is {highway} or {heading_deg, gap}.");
                string id = Fmt.S(leg, "highway"); double heading, gap; End end = null;
                if (id != null)
                {
                    end = ends.FirstOrDefault(e => e.id == id) ?? throw new ToolError("legs: a highway that is there keeps its own gap; give legs only for new highways.");
                    heading = end.way; gap = end.stump.Gap; foreach (var e in end.edges) skip.Add(e);
                }
                else { if (leg["heading_deg"] == null || leg["gap"] == null) throw new ToolError("legs: give highway, or heading_deg and gap."); heading = (90 - Fmt.Deg(leg, "heading_deg", 0f)) * Math.PI / 180; gap = Fmt.F(leg, "gap", 24f); }
                float least = math.max(ask.highway.width, ask.second.width);
                if (gap < least - 0.5 || gap > 100) throw new ToolError($"legs: the gap is {gap:0.#} m; it can be {least:0} to 100 m.");
                var h = ask.site.Leg(heading, gap) ?? throw new ToolError($"legs: no highway leg of this interchange lies towards {(450 - heading * 180 / Math.PI) % 360:0} degrees.");
                if (h.stays) throw new ToolError("legs: a highway that is there keeps its own gap; give legs only for new highways.");
                if (!wide.TryGetValue(h, out var l)) wide[h] = l = new List<double>(); l.Add(gap);
                if (end == null) continue;
                if (end.far > kMeet) { ask.stumps.Add((V.Along(end.way), end.far, id)); continue; }
                if (!into.TryGetValue(h, out var s)) into[h] = s = new List<Stump>(); s.Add(end.stump); ask.meets.Add((end.right, !ask.left, id)); ask.meets.Add((end.left, ask.left, id));
            }
            // In the middle something between them, when nobody said what.
            if (a["carriageway_gap"] == null) foreach (var w in wide) w.Key.gap = math.clamp(w.Value.Average(), math.max(ask.highway.width, ask.second.width), 40);
            var not = into.Select(h => Stumps.Join(h.Key, h.Value)).Where(no => no != null).ToList(); if (not.Count > 0) throw new ToolError("legs: " + string.Join("; ", not) + ".");
        }

        /// <summary>Why a leg does not end before the highway that it should meet, or null.</summary>
        private static string Short(Ask ask, Plan plan)
        {
            foreach (var s in ask.stumps)
            {
                double far = plan.tracks.Where(t => t.kind == RampSolver.Kind.Main).SelectMany(t => new[] { t.p[0], t.p[t.Count - 1] }).Where(p => p.Length > 1 && p.Dot(s.way) / p.Length > 0.8).Select(p => p.Dot(s.way)).DefaultIfEmpty(0).Max();
                if (far > s.far - 20) return $"its leg is {far:0} m long, and the highway {s.id} that it should meet begins {s.far:0} m from the crossing";
            }
            return null;
        }

        private static V Local(Ask ask, float2 p) => new V(p.x - ask.origin.x, p.y - ask.origin.y);

        private static RoadKind Kind(string name) => RoadKind.Of(City.Find(name, "road").entity);

        private static RampSolver.Highway New(JObject a, string name, string heading, string bend, Ask ask, RoadKind kind, float gap, bool towards)
        {
            if (a[heading] == null) throw new ToolError($"Give \"{heading}\", degrees: 0 is north, 90 east.");
            double h = (90 - Fmt.Deg(a, heading, 0f)) * Math.PI / 180 + (towards ? Math.PI : 0), r = Fmt.F(a, bend, 0f);
            if (r != 0 && Math.Abs(r) < 150) throw new ToolError($"{bend}: at least 150 m, above 0 for a bend to the left, below 0 to the right, 0 for straight.");
            return RampSolver.Highway.Bent(name, new V(), h, towards ? -r : r, 1500, kind.lanes, gap);
        }

        /// <summary>Where the middle lines of two highways cross.</summary>
        private static float2 Cross(Mainline one, Mainline two)
        {
            var p = Line(one, one.mine, one.dir, null).p; var q = Line(two, two.mine, two.dir, null).p; double best = 1e9; float2 at = one.centre;
            foreach (var x in p) foreach (var z in q) { double d = (x - z).Length; if (d < best) { best = d; at = new float2((float)(x.x + z.x) / 2f, (float)(x.z + z.z) / 2f); } }
            if (best > 60) throw new ToolError($"The two highways do not cross within {kReach:0} m of the segments given: the nearest they come is {best:0} m.");
            return at;
        }

        /// <summary>A carriageway as far as it runs freely, in world places. old: gets its roads and nodes.</summary>
        private static Track Line(Mainline m, Mainline.Way w, float2 dir, Old old)
        {
            float2 way = Layout.Tangent(EM.GetComponentData<Curve>(w.edge).m_Bezier, w.t); // of its traffic
            var back = m.Follow(w, -way, (float)kReach); var on = m.Follow(w, way, (float)kReach);
            var edges = Enumerable.Reverse(back.gone).Concat(on.gone.Skip(1)).ToList(); var pts = new List<float3>();
            foreach (var e in edges)
            {
                var c = EM.GetComponentData<Curve>(e).m_Bezier; var ends = EM.GetComponentData<Edge>(e); // one-way: the curve runs with the traffic
                if (old != null) { if (old.nodes.Count == 0) old.nodes.Add(ends.m_Start); old.nodes.Add(ends.m_End); old.edges.Add(e); }
                for (int i = pts.Count == 0 ? 0 : 1; i <= 12; i++) pts.Add(MathUtils.Position(c, i / 12f));
            }
            return Track.Through("", RampSolver.Kind.Main, pts.Select(p => new V(p.x, p.z)).ToList(), 5, pts.Select(p => (double)p.y).ToList());
        }

        /// <summary>A highway that is there. Its middle line is worked out from one carriageway; the two have to run side by side.</summary>
        private static RampSolver.Highway Existing(Ask ask, Mainline m, string name, HashSet<Entity> skip)
        {
            Old mine = new Old(), twin = new Old(); var o = new V(ask.origin.x, ask.origin.y);
            foreach (var x in new[] { (old: mine, way: m.mine), (old: twin, way: m.twin) })
            {
                x.old.line = Line(m, x.way, m.dir, x.old); for (int i = 0; i < x.old.line.Count; i++) x.old.line.p[i] -= o;
                foreach (var e in x.old.edges) skip.Add(e);
                // Roads that join at the last node belong to the highway, and do not pass through.
                foreach (var n in new[] { x.old.nodes[0], x.old.nodes[x.old.nodes.Count - 1] }) foreach (var e in Courses.Ends(n)) skip.Add(e);
            }
            var t = mine.line; var middle = t.Beside(name, (ask.left ? 1 : -1) * m.Gap / 2.0, false);
            middle.first = 0; middle.first = -middle.Nearest(new V());
            ask.old.Add(mine); ask.old.Add(twin);
            return new RampSolver.Highway { middle = middle, lanes = m.mine.kind.lanes, gap = m.Gap, stays = true };
        }

        /// <summary>The roads of a plan as the game builds them, and the ones that go for it. Null, or why not. On the main thread.</summary>
        private static string Roads(Ask ask, Plan plan, out List<Course> courses, out List<Entity> gone)
        {
            courses = new List<Course>(); gone = new List<Entity>();
            // Existing highways are replaced from node to node. Which carriageway a track is, its place says: a type may have turned the highway round.
            var own = new Dictionary<string, Old>();
            foreach (var t in plan.tracks.Where(t => t.kind == RampSolver.Kind.Main))
            {
                var at = t.At(t.first + t.Length / 2, out double h);
                var o = ask.old.Where(x => { x.line.At(x.line.Nearest(at), out double g); return Math.Cos(g - h) > 0.5; }).OrderBy(x => (x.line.At(x.line.Nearest(at), out _) - at).Length).FirstOrDefault();
                if (o != null && t.floor != null) own[t.name] = o;
            }
            plan.Trim(kArm, (t, s, way) =>
            {
                if (!own.TryGetValue(t.name, out var o)) return s;
                double best = 1e9;
                foreach (var n in o.nodes) { double x = (t.Nearest(Flat(ask, EM.GetComponentData<Node>(n).m_Position)) - s) * way; if (x >= 0 && x < best) best = x; }
                return s + way * (best < 1e9 ? best : 0);
            }, (t, s) =>
            {
                if (!own.TryGetValue(t.name, out var o)) return 0;
                var at = t.At(s, out double h); return (o.line.At(o.line.Nearest(at), out _) - at).Dot(V.Right(h));
            });
            string near = Short(ask, plan); if (near != null) return near;
            var cut = new Pieces(plan, ask.most);
            if (Mod.Diagnostics && Bench.TestCity) { ask.posts = PostList.Of(cut); if (ask.left) foreach (var p in ask.posts) p.at.x = -p.at.x; }
            if (ask.left) cut.Mirror();
            ask.lights = cut.lights.Select(n => World(ask, cut.nodes[n])).ToList();
            if (Mod.Diagnostics && Bench.TestCity) ask.joints = Looks.Of(plan, cut);
            var meets = ask.meets.Where(m => Courses.Alive(m.node)).Select(m => (m.node, m.leaves, m.id, at: EM.GetComponentData<Node>(m.node).m_Position)).ToList(); int met = 0;
            if (meets.Count < ask.meets.Count) return "the highway that a leg should run into changed meanwhile";
            var road = new List<Course>(); var used = new Dictionary<Old, List<int>>();
            foreach (var b in cut.bits)
            {
                RoadKind same = b.track.StartsWith("B", StringComparison.Ordinal) ? ask.second : ask.highway;
                var k = b.kind == RampSolver.Kind.Main ? (b.lanes == same.lanes ? same : Highway.Wider(same, b.lanes) ?? same) : b.ring ? ask.ring ?? Highway.Wider(ask.ramp, 2) : b.kind == RampSolver.Kind.Ramp ? (b.lanes == 1 ? ask.ramp : Highway.Wider(ask.ramp, b.lanes) ?? ask.ramp)
                    : ask.road != null && b.twoWay ? ask.road : ask.ring;
                if (k == null) return "this city has no one-way road unlocked for the roundabout";
                var c = new Course { prefab = k.entity, curve = new Bezier4x3(World(ask, b.a), World(ask, b.b), World(ask, b.c), World(ask, b.d)), nodeA = World(ask, cut.nodes[b.from]), nodeB = World(ask, cut.nodes[b.to]), upgrades = Bans(b, k.entity, ask.left) };
                if (b.kind == RampSolver.Kind.Main && own.TryGetValue(b.track, out var o))
                {
                    if (!used.TryGetValue(o, out var at)) used[o] = at = new List<int>();
                    foreach (bool start in new[] { true, false })
                    {
                        int i = o.nodes.FindIndex(n => math.distance(EM.GetComponentData<Node>(n).m_Position.xz, (start ? c.curve.a : c.curve.d).xz) < 9f);
                        if (i < 0 || cut.bits.Count(x => x.from == (start ? b.from : b.to) || x.to == (start ? b.from : b.to)) > 1) continue; // only the ends of what is new
                        var p = EM.GetComponentData<Node>(o.nodes[i]).m_Position; at.Add(i);
                        if (start) { c.from = o.nodes[i]; c.curve.b += p - c.curve.a; c.curve.a = p; c.nodeA = p; } else { c.to = o.nodes[i]; c.curve.c += p - c.curve.d; c.curve.d = p; c.nodeB = p; }
                    }
                }
                else if (b.kind == RampSolver.Kind.Main)
                    foreach (var m in meets)
                    {
                        // Traffic leaves the interchange where a new road ends, and comes in where one begins.
                        if (math.distance(m.at.xz, (m.leaves ? c.curve.d : c.curve.a).xz) > 6f || cut.bits.Count(x => m.leaves ? x.from == b.to : x.to == b.from) > 0) continue;
                        met++; if (m.leaves) { c.to = m.node; c.curve.c += m.at - c.curve.d; c.curve.d = m.at; c.nodeB = m.at; } else { c.from = m.node; c.curve.b += m.at - c.curve.a; c.curve.a = m.at; c.nodeA = m.at; }
                    }
                road.Add(c);
            }
            if (met < meets.Count) return "a leg does not end at the highway that it should run into: " + string.Join(", ", meets.Select(m => m.id).Distinct());
            foreach (var o in own.Values.Distinct())
            {
                if (!used.TryGetValue(o, out var at) || at.Count < 2) return "the highway is not free for long enough on both sides of the middle, or its two directions do not run side by side";
                for (int i = at.Min(); i < at.Max(); i++) gone.Add(o.edges[i]);
            }
            for (int i = 0; i < road.Count; i++) { string t = cut.bits[i].track; road[i].name = FormattableString.Invariant($"{t}\t{cut.bits.Take(i + 1).Count(x => x.track == t)}/{cut.bits.Count(x => x.track == t)}"); }
            courses = road;
            return null;
        }

        private static V Flat(Ask ask, float3 p) { var v = Local(ask, p.xz); return ask.left ? new V(-v.x, v.z) : v; }
        private static float3 World(Ask ask, P p) => new float3((float)p.x + ask.origin.x, (float)p.y, (float)p.z + ask.origin.y);

        /// <summary>Keeps the question and what came of it, the newest few.</summary>
        private static string Keep(string text, string what)
        {
            if (text == null) return ""; // only with diagnostics on
            try
            {
                string dir = Path.Combine(Config.Dir, Bench.TestCity ? "interchange-cases-test" : "interchange-cases"); Directory.CreateDirectory(dir);
                // The newest few, and never more than so many MB together.
                long room = (Bench.TestCity ? 30L : 5L) << 20, used = 0;
                foreach (var f in Directory.GetFiles(dir, "case-*.txt").OrderByDescending(f => f, StringComparer.Ordinal).Select((f, i) => (f, i)))
                    if (f.i >= (Bench.TestCity ? 400 : kCases - 1) || (used += new FileInfo(f.f).Length) > room - text.Length) File.Delete(f.f);
                string name = $"case-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.txt";
                File.WriteAllText(Path.Combine(dir, name), text + string.Concat(what.Split('\n').Select(l => "said " + l + "\n")));
                return $"Kept as {name} for the mod's author.";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Mod.log.Warn("interchange case: " + e.GetType().Name); return ""; }
        }
    }
}
