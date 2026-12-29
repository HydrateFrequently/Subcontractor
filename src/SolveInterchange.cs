using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Net;
using Game.Prefabs;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using Unity.Mathematics;

namespace CityMcp
{
    /// <summary>
    /// solve_interchange, and what place_interchange and build_network share with it: Instachange works out an interchange made to measure for this very
    /// place, and here its roads are shown, checked by the game and built, so that one undo takes them back.
    /// </summary>
    internal static class SolveInterchange
    {
        private const float kShow = 60f;
        private const string kChanged = "the highway changed meanwhile";

        public static async Task<object> Run(JObject a)
        {
            string list = Fmt.S(a, "list_settings");
            if (list != null) return List(list);
            Buildable(a["settings"] as JObject);
            bool dry = Fmt.B(a, "dry_run");
            var question = (JObject)a.DeepClone(); foreach (string mine in new[] { "dry_run", "replace_highway", "list_settings", "inside_selection" }) question.Remove(mine);
            if (Fmt.B(a, "inside_selection")) question["inside"] = await MainThreadSystem.City(() => Outline(Selection.Need().points));
            if (!dry) await Saves.BeforeWrite();
            var refused = new List<string>(); var found = await Ask(question, true);
            var built = await Build(found, dry, Fmt.B(a, "replace_highway"), refused);
            if (built != null) return built;
            bool lines = found.plans.Count > 0;
            throw new ToolError($"Nothing was built. {string.Join("; ", (lines ? refused : found.Why).Take(6).Select(x => x.TrimEnd('.')))}. {(lines ? "The lines fit, but the game refused them: clear what is in the way, or try another place, type or variant." : found.problems.Count > 0 ? "" : "No type fits with these values: give more room, another place or angle, or change the setting that the reason names.")}");
        }

        /// <summary>
        /// Instachange also makes ditches and raised land, by changing the ground when the player builds with its own tool. The game refuses such roads
        /// from here, so it is said at once and not after a search.
        /// </summary>
        private static void Buildable(JObject settings)
        {
            if (settings == null) return;
            Func<string, IEnumerable<double>> given = name => new[] { settings[name] }.SelectMany(x => x is JArray l ? l.AsEnumerable() : new[] { x }).Where(x => x != null && (x.Type == JTokenType.Integer || x.Type == JTokenType.Float)).Select(x => (double)x);
            if (given("layers").Any(x => x > 4)) throw new ToolError("layers above 4, an open ditch or raised land, only works in the player's own Parametric Interchanges tool. Use 0 to 4. Nothing was done.");
            if (given("elevation").Any(x => x < 0)) throw new ToolError("elevation below 0 digs a ditch, which only works in the player's own Parametric Interchanges tool. Use 0 or more. Nothing was done.");
            if (given("elevation").Any(x => x > 0) && given("layers").Any(x => x > 2)) throw new ToolError("With an elevation there are no tunnels: layers 3 and 4 become open ditches, which only work in the player's own Parametric Interchanges tool. Leave out one of the two. Nothing was done.");
        }

        /// <summary>The types, and the settings of those with this word in their names, in few words.</summary>
        private static object List(string word)
        {
            var all = Instachange.Describe(null); var types = (all["types"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            Func<JObject, string> line = x =>
            {
                string name = (string)x["name"], about = (string)x["about"] ?? ""; JToken least = x["least"], most = x["most"];
                if (name == "layers") { most = 4; int more = about.IndexOf(", 5:", StringComparison.Ordinal); if (more > 0) about = about.Substring(0, more); } // the rest only the player's own tool can build, see Buildable
                if (name == "elevation") least = 0;
                return FormattableString.Invariant($"{name}: {about}, {least} to {most}, usual {x["usual"]}");
            };
            Func<JToken, IEnumerable<string>> lines = s => (s as JArray ?? new JArray()).OfType<JObject>().Select(line);
            var mine = types.Where(t => ((string)t["name"] ?? "").IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0).SelectMany(t => lines(t["settings"])).Distinct().ToArray();
            return new { types = types.Select(t => new { name = t["name"], junction = t["junction"], about = t["about"], angles = $"{t["least"]}-{t["most"]}", weaves = (bool?)t["weaves"] == true ? true : (bool?)null }).ToArray(), of_type = mine.Length == 0 ? null : mine, general = lines(all["settings"]).ToArray() };
        }

        internal static JArray Outline(IEnumerable<float2> points) => new JArray(points.Select(p => new JArray(p.x, p.y)));

        /// <summary>Asks Instachange. show: the player sees the best so far as the game's own preview, as often as it changes, but not each of the many tries.</summary>
        internal static async Task<Instachange.Answer> Ask(JObject question, bool show)
        {
            if (show) Work.Progress("Working out the interchange");
            Instachange.Plan newest = null, shown = null; var token = Work.Token;
            var solving = Instachange.Solve(question, show ? p => Volatile.Write(ref newest, p) : (Action<Instachange.Plan>)null, token);
            while (show && await Task.WhenAny(solving, Task.Delay(400)) != solving)
            {
                var p = Volatile.Read(ref newest); if (p == null || p == shown || token.IsCancellationRequested) continue;
                shown = p; List<Course> look = null; List<Entity> away = null;
                try { if (await MainThreadSystem.City(() => Roads(p, out look, out away)) == null) await Tools.Build(new BuildOp { kind = OpKind.Courses, courses = look, dryRun = true, brief = true, show = kShow, prepare = op => Replace(op, away) }); }
                catch (Exception e) when (!(e is ToolError t && t.halt)) { if (!(e is ToolError)) Mod.log.Warn("interchange preview: " + e); } // only a picture
            }
            var r = await solving;
            Work.Check();
            return r;
        }

        private static void Replace(BuildOp op, List<Entity> gone)
        {
            if (gone.Any(e => !Courses.Alive(e))) throw new ToolError("The highway changed meanwhile. Call this again.");
            op.entities = gone;
        }

        /// <summary>
        /// Lets the game check the plans in their order, and builds the first that it takes, or with dry shows it. Null when it takes none; refused gets
        /// the reasons. agreed: highway from before the agent's work may be replaced.
        /// </summary>
        internal static async Task<object> Build(Instachange.Answer found, bool dry, bool agreed, List<string> refused)
        {
            foreach (var plan in found.plans)
            {
                Work.Check();
                List<Course> courses = null; List<Entity> gone = null; string why = await MainThreadSystem.City(() => Roads(plan, out courses, out gone));
                if (why != null) { refused.Add($"{plan.type}: {why}"); continue; }
                // A job of a plan rebuilds only highway that its plan built or lists; a highway from before the agent's work only when the player agreed.
                string notOurs = Plans.Replaces(Work.Here, plan.remove, "This interchange"); if (notOurs != null) { if (!refused.Contains(notOurs)) refused.Add(notOurs); continue; }
                int older = await MainThreadSystem.City(() => Older.Of(City.EM, gone).Count);
                if (older > 0 && !dry && !agreed) throw new ToolError($"Nothing was built. {plan.type} replaces {older} highway segments that were there before your work. Ask the player first; when they agree, call again with replace_highway true. One undo_last gives the old highway back.");
                var b = await Tools.Build(new BuildOp { kind = OpKind.Courses, courses = courses, dryRun = dry, show = kShow, prepare = op => Replace(op, gone) });
                if (!b.ok) { refused.Add($"{plan.type} ({plan.Size:0} m): {string.Join(", ", Few(b.errors, 3))}"); continue; }
                var off = dry ? default : await Courses.Reached(courses);
                string dark = dry ? null : await Lights(LightsOf(plan)), needless = dry ? null : await Lights(DarkOf(plan), true);
                return new
                {
                    ok = true, dry_run = dry ? true : (bool?)null, plan.type, made_by = "Instachange", plan.about, size_m = plan.size_m.Select(x => Math.Round(x)).ToArray(), b.cost, highest_road_m = Math.Round(plan.highest_road_m), tightest_ramp_m = Math.Round(plan.tightest_ramp_m),
                    plan.settings_used, replaced_segments = gone.Count, zoned_buildings_demolished = b.zoned > 0 ? b.zoned : (int?)null, steeper_than_usual = plan.steeper ? "ramps up to 9 %, highways up to 6 %: nothing fits with less" : null, weaves = plan.weaves ? true : (bool?)null, heights_off_by_at_most_m = dry ? (double?)null : Math.Round(off.off, 1), nodes_missing = off.lost > 0 ? off.lost : (int?)null, traffic_lights = dark ?? (dry || plan.lights.Count == 0 ? null : "set"), needless_lights = needless,
                    others = found.plans.Where(p => p.type != plan.type).GroupBy(p => p.type).Select(g => g.First()).Take(4).Select(p => new { p.type, size_m = Math.Round(p.Size), highest_road_m = Math.Round(p.highest_road_m) }).ToArray(),
                    ends = b.ends, created = b.created, warnings = b.warnings, refused = refused.Count > 0 ? refused.Take(5).ToArray() : null,
                    note = dry ? "Nothing was built. The player sees the plan for a minute, or until they click. Change it with solve_interchange, its type and settings; list_settings names them." + (older > 0 && !agreed ? $" Building it replaces {older} highway segments from before your work: ask the player, then add replace_highway true." : "") + (b.zoned > 0 ? $" It demolishes {b.zoned} zoned buildings: tell the player." : "")
                        : "Ends with roads 1 are open: go on from them with build_highway or build_road, by id. One undo_last takes all of it back and gives the old highway back." + (b.zoned > 0 ? $" It demolished {b.zoned} zoned buildings, which undo_last cannot bring back: tell the player how many." : "")
                };
            }
            return null;
        }

        /// <summary>The roads of a plan as the game builds them, and the ones that go for it. Null, or why not. On the main thread.</summary>
        private static string Roads(Instachange.Plan plan, out List<Course> courses, out List<Entity> gone)
        {
            courses = new List<Course>(); gone = plan.remove.Select(Fmt.Entity).ToList();
            var joins = plan.nodes.Select(n => n.joins == null ? Entity.Null : Fmt.Entity(n.joins)).ToList();
            if (gone.Any(e => !Courses.Alive(e)) || joins.Any(e => e != Entity.Null && !Courses.Alive(e))) return kChanged;
            foreach (var r in plan.roads)
                courses.Add(new Course
                {
                    prefab = City.Find(r.prefab, "road").entity, curve = new Bezier4x3(P(r.curve[0]), P(r.curve[1]), P(r.curve[2]), P(r.curve[3])),
                    from = joins[r.from], to = joins[r.to], nodeA = P(plan.nodes[r.from].at), nodeB = P(plan.nodes[r.to].at), name = r.name,
                    upgrades = new CompositionFlags { m_General = (CompositionFlags.General)r.flags.general, m_Left = (CompositionFlags.Side)r.flags.left, m_Right = (CompositionFlags.Side)r.flags.right }
                });
            return null;
        }

        private static float3 P(double[] p) => new float3((float)p[0], (float)p[1], (float)p[2]);

        internal static List<float3> DarkOf(Instachange.Plan plan) => plan.no_lights.Select(i => P(plan.nodes[i].at)).ToList();
        internal static List<float3> LightsOf(Instachange.Plan plan) => plan.lights.Select(i => P(plan.nodes[i].at)).ToList();

        /// <summary>A plan as an interchange that stands at its place, for build_network. Null and why not: then the city changed. On the main thread.</summary>
        internal static Interchange.Placed Stand(Instachange.Plan plan, out string why)
        {
            why = Roads(plan, out var courses, out var gone); if (why != null) return null;
            var pieces = new List<Layout.Piece>(); var roads = new List<(Entity, CompositionFlags)>();
            for (int i = 0; i < courses.Count; i++)
            {
                var k = RoadKind.Of(courses[i].prefab); roads.Add((courses[i].prefab, courses[i].upgrades));
                pieces.Add(new Layout.Piece { curve = courses[i].curve, nodes = new int2(plan.roads[i].from, plan.roads[i].to), highway = k.highway, oneway = k.oneway, lanes = k.lanes, width = k.width });
            }
            var d = Interchange.Of(plan.type, null, 0f, new Layout(pieces), roads); d.solved = true; if (!plan.weaves) d.weave = null;
            // The highway that goes through it: the one that is there, otherwise the two arms that lie across from each other best.
            var there = plan.nodes.Where(n => n.joins != null).Select(n => P(n.at)).ToList();
            var t = d.layout.Across(there); if (t == null) { why = "its open ends could not be read"; return null; }
            float2 lo = d.layout.nodes[0].xz, hi = lo; foreach (var n in d.layout.nodes) { lo = math.min(lo, n.xz); hi = math.max(hi, n.xz); }
            return new Interchange.Placed { design = d, courses = courses, gone = new HashSet<Entity>(gone), through = t, pose = new Layout.Pose(t, t.centre, t.Axis, t.a.Y, t.b.Y), at = (lo + hi) / 2f, dir = t.Axis, lights = LightsOf(plan), dark = DarkOf(plan) };
        }

        /// <summary>Gives junctions traffic lights, or with away takes those that the game put there, in the same undo step as the roads. Null, or what went wrong: the roads stay either way.</summary>
        internal static async Task<string> Lights(List<float3> at, bool away = false)
        {
            if (at.Count == 0) return null;
            try
            {
                string service = await MainThreadSystem.City(() => RoadServices.Lights()); if (service == null) return away ? null : "not set: this city has no traffic lights unlocked yet";
                var ids = await MainThreadSystem.City(() => at.Select(p => Courses.NodeAt(p, 14f)).Where(n => n != Entity.Null).Select(n => Fmt.Id(n)).Distinct().ToList());
                string not = away ? "not removed: " : "not set: "; if (ids.Count < at.Count) return not + "the junction was not found";
                var r = JObject.FromObject(await RoadServices.Run(new JObject { ["service"] = service, ["remove"] = away }, ids, Tools.Build));
                return (bool?)r["ok"] == true ? null : not + Fmt.Cut(r["failed"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "no reason given", 200);
            }
            catch (ToolError e) when (!e.halt) { return (away ? "not removed: " : "not set: ") + Fmt.Cut(e.Message, 200); }
        }

        /// <summary>A few errors that stand for all: one of each kind before a second one of any.</summary>
        internal static List<string> Few(List<string> errors, int most)
        {
            var seen = new Dictionary<string, int>();
            return (errors ?? new List<string>()).Select((e, i) => { int at = e.IndexOf(" at ", StringComparison.Ordinal); string k = at < 0 ? e : e.Substring(0, at); seen.TryGetValue(k, out int n); seen[k] = n + 1; return (e, n, i); }).OrderBy(x => x.n).ThenBy(x => x.i).Take(most).Select(x => x.e).ToList();
        }
    }
}
