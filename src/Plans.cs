using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// A split build: the planner proposes main roads and up to twelve areas (propose_plan). After the player's Build, the mod builds the main roads,
    /// then gives each area to a fresh helper conversation, one at a time, and checks each finished area without AI.
    /// No game types, so it can be tested outside the game. The game side fills in the delegates below.
    /// </summary>
    /// <summary>Who made a tool call: the app that runs the game's chat (chat), and the area job its helper was started for (job), or null for the mod itself.</summary>
    public sealed class Caller
    {
        public bool chat;
        public string job;
    }

    public static class Plans
    {
        public const int MaxAreas = 12;

        public sealed class Area
        {
            public int n;
            public List<double[]> points;
            public string purpose, brief, zone;
            public List<string> prefabs;
            public int cost;
            /// <summary>waiting, building, checking, done, failed, stopped, removed, undone</summary>
            public string state = "waiting";
            public string note;
            public bool repaired;
            public string Tag(int plan) => $"plan {plan} area {n}";
        }

        private sealed class Plan
        {
            public int id;
            public string city;
            public string request;
            public readonly List<Area> areas = new List<Area>();
            public JArray roads;
            public int roadsCost;
            public bool roadsBuilt;
            public readonly List<string> demolish = new List<string>();
            public readonly HashSet<string> made = new HashSet<string>();
            public int approved, spent;
            public bool all;
            /// <summary>proposed, roads, building, paused, done, ended</summary>
            public string state = "proposed";
            public string note;
            public bool over;
        }

        private static readonly object s_Lock = new object();
        private static Plan s_Plan;
        private static Area s_Active;
        private static bool s_Repairing; // the planner's model mends the main roads or an area
        private static int s_Next;
        // For the diagnostics log: the running job's time, steps, refusals and tokens, so that helper models can be compared.
        private static readonly System.Diagnostics.Stopwatch s_Clock = new System.Diagnostics.Stopwatch();
        private static int s_Steps, s_Refused;
        private static long s_In, s_Out, s_Cached;
        private static string s_Who = "";

        internal static void Tool(bool refused, Caller who) { lock (s_Lock) { if (s_Plan == null || s_Job == null || who == null || !who.chat || who.job != s_Job) return; Progress(); if (!s_Clock.IsRunning) return; s_Steps++; if (refused) s_Refused++; } }
        internal static void Tokens(long input, long output, long cached) { lock (s_Lock) { if (s_Job != null) Progress(); s_In = input; s_Out = output; s_Cached = cached; } }

        /// <summary>Starts counting a job. Under s_Lock.</summary>
        private static void Count(string who) { s_Who = who; s_Steps = s_Refused = 0; s_In = s_Out = s_Cached = 0; s_Clock.Restart(); }

        /// <summary>Writes the job's numbers with diagnostics on. Under s_Lock.</summary>
        private static void Log(string how)
        {
            if (!s_Clock.IsRunning) return;
            s_Clock.Stop();
            if (Mod.Diagnostics) Mod.log.Info($"Plan {s_Plan?.id}: {s_Who} {how} in {s_Clock.Elapsed.TotalSeconds:0} s, {s_Steps} tool calls, {s_Refused} refused or failed, tokens in {s_In} (cached {s_Cached}) out {s_Out}");
        }

        // ---- filled in by the game ----
        /// <summary>Checks the outlines against the land, the player's selection and each other. Error text or null.</summary>
        public static Func<List<Area>, string> CheckOutlines;
        /// <summary>What is in an area and its look-only margin, for the helper.</summary>
        public static Func<Area, object> Contents;
        /// <summary>Checks a finished area. Problem text, "" when it has to wait (the game is paused), or null when fine.</summary>
        public static Func<Area, IReadOnlyCollection<string>, Task<string>> Verify;
        /// <summary>Builds the main roads (build_road steps). Error text or null.</summary>
        public static Func<JArray, Task<string>> BuildRoads;
        /// <summary>The id of the loaded city: a plan never goes on in another one.</summary>
        public static Func<string> City = () => "";
        /// <summary>The outline of parts of the player's split selection, joined; throws a ToolError when there are no such parts or they do not join.</summary>
        public static Func<int[], List<double[]>> FromParts = NoParts;
        private static List<double[]> NoParts(int[] n) { if (n != null) throw new ToolError("The selection has no numbered parts: give each area an outline."); return null; }
        /// <summary>Whether a working office can sign the contract.</summary>
        public static Func<bool> OfficeOpen = () => true;
        public static Func<string> OfficeWhy = () => "";

        /// <summary>Tools that a helper gets. The planner's tool propose_plan and undo across areas are not among them.</summary>
        public static readonly HashSet<string> HelperTools = new HashSet<string> { "get_city", "get_selection", "get_entity", "query_area", "get_terrain", "map_image", "search_prefabs", "build_road", "build_grid", "build_shape",
            "place_building", "add_upgrade", "set_zoning", "set_road_service", "replace_road", "bulldoze", "do_steps", "wait_for_work", "find_problems", "get_lanes" };

        public static bool HelperRunning { get { lock (s_Lock) return s_Active != null && !s_Repairing; } }
        /// <summary>A call of the running helper: it sees only the helper tools.</summary>
        public static bool IsHelper(Caller who) { lock (s_Lock) return who != null && who.chat && s_Job != null && who.job == s_Job && s_Active != null && !s_Repairing; }
        /// <summary>The outline that every change must stay inside while an area is built, or null.</summary>
        public static List<double[]> Limit { get { lock (s_Lock) return s_Active?.points; } }
        public static int ActiveNumber { get { lock (s_Lock) return s_Active?.n ?? 0; } }
        public static bool Exists { get { lock (s_Lock) return s_Plan != null; } }

        // ---- who may take part ----

        /// <summary>Split builds need Claude Code through the app: its helpers are fresh conversations with only the city tools. A joined session,
        /// Codex, an API key or a local model would get the helpers' jobs with tools of their own, or not the helpers' model.</summary>
        public static bool Available => Agents.Kind == "app" && Models.HelpersOffered;
        public const string Unavailable = "Split builds work only with Claude Code through the Subcontractor app. Choose Claude Code in the app (not an open session that joined, Codex, an API key or a local model), then try again.";

        /// <summary>The job id of the area job that runs now, or null: calls with another id are late calls of an ended job.</summary>
        private static string s_Job;
        private static int s_Jobs;
        private static string NewJob(Plan p, int n) => s_Job = $"p{p.id}-a{n}-{++s_Jobs}";

        /// <summary>Seconds a helper may go without a tool call or tokens before its area is stopped. Settable for the tests.</summary>
        public static double HelperTimeout = 300;
        private static readonly System.Diagnostics.Stopwatch s_Quiet = new System.Diagnostics.Stopwatch();
        private static bool s_TimedOut;
        private static System.Threading.Timer s_Watch;

        private static void Watch()
        {
            bool stop = false;
            lock (s_Lock)
                if (s_Job != null && !s_TimedOut && s_Quiet.Elapsed.TotalSeconds > HelperTimeout) { s_TimedOut = true; stop = true; }
            if (stop) { if (Mod.Diagnostics) Mod.log.Info("Plan: a job made no progress, so it is stopped"); Chat.Stop(); }
        }

        private static void Progress() { s_Quiet.Restart(); }
        public static bool Running { get { lock (s_Lock) return s_Plan != null && (s_Plan.state == "roads" || s_Plan.state == "building"); } }

        // ---- the planner's tool ----

        public static object Propose(JObject a)
        {
            if (!Available) throw new ToolError(Unavailable);
            lock (s_Lock)
            {
                if (s_Active != null || s_Plan != null && (s_Plan.state == "roads" || s_Plan.state == "building")) throw new ToolError("A plan is being built. Wait until it ends, or ask the player to press Stop.");
            }
            var list = a["areas"] as JArray ?? throw new ToolError("areas is missing.");
            if (list.Count == 0) throw new ToolError("A plan needs at least one area. For a small job, build it directly instead.");
            if (list.Count > MaxAreas) throw new ToolError($"At most {MaxAreas} areas. Join some, or leave part of the work for a later plan.");
            var areas = new List<Area>();
            var taken = new HashSet<int>();
            bool byParts = list.OfType<JObject>().Any(o => o["parts"] != null || o["part"] != null);
            int i = 0;
            foreach (var x in list)
            {
                if (!(x is JObject o)) throw new ToolError("Each area must be an object.");
                i++;
                List<double[]> pts;
                int n = i;
                if (byParts)
                {
                    // The player's selection was split into numbered parts: an area is one part or neighbouring parts joined, under the lowest number.
                    var nums = ((o["parts"] as JArray)?.Select(p => p.Type == JTokenType.Integer ? (int)p : 0) ?? (o["part"]?.Type == JTokenType.Integer ? new[] { (int)o["part"] } : new int[0])).Distinct().ToArray();
                    if (nums.Length == 0 || nums.Any(p => p < 1)) throw new ToolError($"Area {i}: give parts, the numbers of the selection's parts, as for the other areas.");
                    foreach (var p in nums) if (!taken.Add(p)) throw new ToolError($"Part {p} is in two areas. Each part may be in one area only.");
                    pts = FromParts(nums);
                    n = nums.Min();
                }
                else
                {
                    pts = (o["outline"] as JArray)?.Select(p => p as JArray).Where(p => p != null && p.Count >= 2).Select(p => new[] { (double)p[0], (double)p[1] }).ToList();
                    if (pts == null || pts.Count < 3) throw new ToolError($"Area {i}: outline needs at least 3 points [x, z].");
                    if (pts.Count > 24) throw new ToolError($"Area {i}: at most 24 outline points.");
                }
                string purpose = (Json.Str(o["purpose"]) ?? "").Trim(), brief = (Json.Str(o["brief"]) ?? "").Trim();
                if (purpose.Length == 0 || brief.Length == 0) throw new ToolError($"Area {i}: purpose and brief are needed.");
                areas.Add(new Area
                {
                    n = n, points = pts, purpose = Cut(purpose, 60), brief = Cut(brief, 1500), zone = Cut((Json.Str(o["zone"]) ?? "").Trim(), 80),
                    prefabs = (o["prefabs"] as JArray)?.Select(p => Cut(Json.Str(p) ?? "", 80)).Where(p => p != "").Take(20).ToList() ?? new List<string>(),
                    cost = Math.Max(0, (int?)o["cost"] ?? 0),
                });
            }
            string wrong = CheckOutlines?.Invoke(areas);
            if (wrong != null) throw new ToolError(wrong + " Nothing was stored.");
            var roads = a["main_roads"] as JArray ?? new JArray();
            if (roads.Count > 30) throw new ToolError("At most 30 main roads.");
            foreach (var r in roads) if (!(r is JObject ro) || !(ro["points"] is JArray)) throw new ToolError("Each main road needs prefab and points, as for build_road.");
            var plan = new Plan
            {
                city = City(), request = Cut(Json.Str(a["summary"]), 300), roads = roads, roadsCost = Math.Max(0, (int?)a["main_roads_cost"] ?? 0),
            };
            foreach (var d in (a["demolish"] as JArray) ?? new JArray()) { string id = Json.Str(d) ?? ""; if (id != "") plan.demolish.Add(id); }
            plan.areas.AddRange(areas);
            lock (s_Lock) { plan.id = ++s_Next; s_Plan = plan; }
            Chat.Touch();
            return new
            {
                ok = true,
                stored = $"{areas.Count} areas, {roads.Count} main roads, about {Total(plan)} in city money",
                next = "The plan is shown to the player with numbered outlines. End your reply now with a two-line summary. The player builds it with Build all or Build next, or types a change; then call propose_plan again with the whole changed plan.",
            };
        }

        private static int Total(Plan p) => p.roadsCost + p.areas.Where(x => x.state != "removed").Sum(x => x.cost);

        // ---- the player's buttons ----

        /// <summary>Build all (all) or Build next.</summary>
        public static void Build(bool all)
        {
            Plan p;
            lock (s_Lock)
            {
                p = s_Plan;
                if (p == null || s_Active != null || p.state == "roads" || p.state == "building" || p.state == "done" || p.state == "ended") return;
                if (Chat.Busy) { Chat.Note("Wait until the agent's reply ends, then build the plan."); return; }
                if (!Available) { Chat.Note(Unavailable); return; }
                if (p.city != City()) { EndLocked(p, "The plan was made in another city, so it was dropped."); return; }
                if (p.state == "proposed")
                {
                    if (!OfficeOpen()) { Chat.Note(OfficeWhy() + " The plan waits until it works."); return; }
                    p.approved = Total(p);
                    System.Threading.Interlocked.Increment(ref Contract.Signed); // the whole plan is one contract
                }
                else if (p.over) { p.approved = p.spent + Math.Max(1000, p.approved / 5); p.over = false; Chat.Note($"Approved: up to {p.approved} in city money for this plan.", "cost"); }
                p.all = all;
                p.note = null;
                Undo.Keep = $"plan {p.id} ";
                if (s_Watch == null) s_Watch = new System.Threading.Timer(_ => Watch(), null, 1000, 1000);
            }
            Go(p);
        }

        public static void Remove(int n)
        {
            lock (s_Lock)
            {
                var a = s_Plan?.areas.FirstOrDefault(x => x.n == n);
                if (a == null || a == s_Active || a.state != "waiting" && a.state != "stopped") return;
                a.state = "removed";
                if (s_Plan.areas.All(x => x.state == "removed")) EndLocked(s_Plan, "All areas were removed, so the plan ended.");
            }
            Chat.Touch();
        }

        /// <summary>Drops a plan that was not built, or ends one that is paused.</summary>
        public static void Drop()
        {
            lock (s_Lock) { if (s_Plan == null || s_Active != null || s_Plan.state == "roads" || s_Plan.state == "building") return; EndLocked(s_Plan, null); }
        }

        /// <summary>Takes back the newest finished area.</summary>
        public static async void UndoLast()
        {
            Area a; Plan p;
            lock (s_Lock)
            {
                p = s_Plan;
                if (p == null || s_Active != null || p.state == "roads" || p.state == "building") return;
                a = p.areas.LastOrDefault(x => x.state == "done" || x.state == "failed" || x.state == "stopped");
                if (a == null) return;
            }
            try
            {
                var r = await Undo.Area(a.Tag(p.id));
                lock (s_Lock) if (r.failed.Count == 0) { a.state = "undone"; a.note = null; } else a.note = "undo: " + string.Join("; ", r.failed.Take(3));
                Chat.Note(r.failed.Count == 0 ? $"Area {a.n} was undone ({r.undone.Count} changes)." : $"Area {a.n} could not be undone fully: {string.Join("; ", r.failed.Take(3))}", r.failed.Count == 0 ? "cost" : "error");
            }
            catch (ToolError e) { Chat.Note(e.Message); }
        }

        // ---- the build ----

        private static void Go(Plan p)
        {
            lock (s_Lock)
            {
                if (s_Plan != p || p.state == "ended") return;
                if (!p.roadsBuilt && p.roads.Count > 0) { p.state = "roads"; Chat.Touch(); }
                else { Next(p); return; }
            }
            Chat.Note($"Plan: building {p.roads.Count} main road{(p.roads.Count == 1 ? "" : "s")}.", "cost");
            Task.Run(async () =>
            {
                string err, job;
                Undo.Tag = $"plan {p.id} roads";
                try { err = BuildRoads == null ? "main roads cannot be built here" : await BuildRoads(p.roads); }
                catch (Exception e) { err = e.Message; }
                finally { Undo.Tag = null; }
                lock (s_Lock)
                {
                    if (s_Plan != p || p.state == "ended") return;
                    p.roadsBuilt = true;
                    if (err == null) { Next(p); return; }
                    // Once to the planner's model, which can see what was built and mend it.
                    if (!Available) { Pause(p, "The agent was switched, so the plan paused. " + Unavailable + " Then press Continue."); return; }
                    s_Repairing = true;
                    p.state = "building";
                    Count("mending the main roads, planner");
                    job = NewJob(p, 0);
                }
                Chat.SendHelper("Mending the main roads", $"[From the mod, not the player:] The plan's main roads did not all build: {Cut(err, 800)}\nMend the main roads with build_road (the areas come after you), then end your reply in one line.", 0, true, job);
            });
        }

        /// <summary>Starts the next waiting area, or ends or pauses the plan. Under s_Lock.</summary>
        private static void Next(Plan p)
        {
            var a = p.areas.FirstOrDefault(x => x.state == "waiting" || x.state == "stopped");
            if (a == null)
            {
                p.state = "done";
                Undo.Keep = null;
                Chat.Note($"The plan is built: {p.areas.Count(x => x.state == "done")} of {p.areas.Count(x => x.state != "removed")} areas, {p.spent} in city money." + (p.areas.Any(x => x.state == "failed") ? " Some areas need a look: see the list." : ""), "cost");
                Chat.Touch();
                return;
            }
            if (p.over) { Pause(p, $"The plan has used {p.spent} of the {p.approved} approved. Continue approves more."); return; }
            if (!Available) { Pause(p, "The agent was switched, so the plan paused. " + Unavailable + " Then press Continue."); return; }
            p.state = "building";
            s_Active = a;
            s_Repairing = false;
            a.state = "building";
            a.note = null;
            Undo.Tag = a.Tag(p.id);
            Count($"area {a.n} ({a.purpose}), helper {Models.Helper}");
            string job = NewJob(p, a.n);
            Chat.Touch();
            Task.Run(() => Chat.SendHelper($"Area {a.n}: {a.purpose}", Job(p, a), a.n, false, job));
        }

        private static void Pause(Plan p, string why)
        {
            p.state = "paused";
            p.note = why;
            s_Active = null;
            s_Job = null;
            Undo.Tag = null;
            Chat.Note(why, "cost");
            Chat.Touch();
        }

        private static string Job(Plan p, Area a)
        {
            object contents = null;
            try { contents = Contents?.Invoke(a); } catch (Exception e) { Mod.log.Warn("plan contents: " + e.Message); }
            var job = new JObject
            {
                ["area"] = a.n,
                ["outline"] = new JArray(a.points.Select(q => new JArray(Math.Round(q[0], 1), Math.Round(q[1], 1)))),
                ["purpose"] = a.purpose,
                ["brief"] = a.brief,
            };
            if (a.zone != "") job["zone"] = a.zone;
            if (a.prefabs.Count > 0) job["prefabs"] = new JArray(a.prefabs);
            if (p.request != "") job["whole_plan"] = p.request;
            if (contents != null) job["contents"] = JToken.FromObject(contents);
            return "[You build one area of a bigger plan. Only this area is yours: the mod refuses changes outside it, except a road that runs up to 8 m past the edge to join an existing road end. "
                + "The contents include a 40 m margin around the area, so you see the road ends of the neighbours: join them where it makes sense. Zone only inside the area. "
                + "Demolish only what you built yourself. Build what the brief asks, check that your roads join, then end your reply in one or two lines.]\n"
                + job.ToString(Formatting.None);
        }

        // ---- events from the game and the chat ----

        /// <summary>A prompt of the chat ended (how: done, error: ..., disconnected).</summary>
        public static void Ended(string how)
        {
            Plan p; Area a; bool repair;
            lock (s_Lock)
            {
                p = s_Plan; a = s_Active; repair = s_Repairing;
                if (p == null || p.state == "ended") return;
                if (s_Job == null) return; // a prompt of the player's own, not a job of the plan
                s_Job = null;
                bool late = s_TimedOut;
                s_TimedOut = false;
                if (late) how = "error: no progress";
                Log(how);
                if (how == "disconnected") { EndLocked(p, "The app was disconnected, so the plan ended. Finished areas stay."); return; }
                if (repair && a == null) { s_Repairing = false; if (how == "done") Next(p); else Pause(p, "The main roads could not be mended: " + Cut(how, 200)); return; }
                if (a == null) return;
                if (how != "done")
                {
                    a.state = "stopped";
                    a.note = late ? $"no progress for {HelperTimeout / 60:0.#} minutes" : how.StartsWith("error: Stopped") ? "stopped" : Cut(how, 200);
                    Pause(p, late ? $"Area {a.n} made no progress for {HelperTimeout / 60:0.#} minutes, so it was stopped. Finished areas stay. Continue tries area {a.n} again."
                        : $"Area {a.n} {(a.note == "stopped" ? "was stopped" : "ended with an error")}. Finished areas stay. Continue goes on with area {a.n}.");
                    return;
                }
                a.state = "checking";
                Chat.Touch();
            }
            Task.Run(() => Check(p, a));
        }

        private static async Task Check(Plan p, Area a)
        {
            string problem;
            List<string> made;
            lock (s_Lock) made = p.made.ToList();
            try { problem = Verify == null ? null : await Verify(a, made); }
            catch (Exception e) { problem = null; Mod.log.Warn("plan check: " + e.Message); }
            if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: area {a.n} check: {(problem == null ? "passed" : problem == "" ? "waits for the game to run" : problem)}");
            bool repair = false;
            lock (s_Lock)
            {
                if (s_Plan != p || p.state == "ended") return;
                if (problem == "") { a.note = "power and water are checked when the game runs"; problem = null; }
                if (problem != null && !a.repaired) { a.repaired = true; repair = true; s_Repairing = true; a.state = "building"; a.note = "being mended"; }
                else
                {
                    a.state = problem == null ? "done" : "failed";
                    if (problem != null) a.note = Cut(problem, 300);
                    s_Active = null;
                    Undo.Tag = null;
                    if (problem != null) { Pause(p, $"Area {a.n} did not pass the check: {Cut(problem, 300)} Look at it, then Continue, Undo area or End."); return; }
                    if (p.all) Next(p);
                    else { p.state = "paused"; p.note = null; Chat.Touch(); }
                    return;
                }
            }
            if (!repair) return;
            string job;
            lock (s_Lock)
            {
                if (s_Plan != p || p.state == "ended") return;
                if (!Available) { a.state = "failed"; a.note = Cut(problem, 300); Pause(p, "The agent was switched, so the plan paused. " + Unavailable + " Then press Continue."); return; }
                Count($"mending area {a.n}, planner");
                job = NewJob(p, a.n);
            }
            Chat.SendHelper($"Area {a.n}: mending", $"[From the mod, not the player:] Area {a.n} of the plan ({a.purpose}) did not pass the mod's check: {problem}\nMend it inside the area, then end your reply in one line.\n" + Job(p, a), a.n, true, job);
        }

        /// <summary>A change was applied (on the main thread): its cost and what it made.</summary>
        public static void Applied(int cost, IEnumerable<string> created)
        {
            lock (s_Lock)
            {
                var p = s_Plan;
                if (p == null || p.state != "roads" && p.state != "building") return;
                p.spent += Math.Max(0, cost);
                foreach (var c in created) p.made.Add(c);
                if (p.approved > 0 && p.spent > p.approved) p.over = true;
            }
        }

        /// <summary>Refuses what a helper or another program may not do while a plan builds. Null when allowed.</summary>
        public static string Refuse(string tool, bool writes, JObject args, Caller who)
        {
            bool chat = who != null && who.chat;
            if (tool == "propose_plan")
            {
                if (!Available) return Unavailable;
                if (!chat) return "Only the agent of the game's chat can propose a plan.";
            }
            Plan p; bool helper, current;
            lock (s_Lock)
            {
                p = s_Plan;
                if (p == null || p.state != "roads" && p.state != "building") return null;
                current = chat && s_Job != null && who.job == s_Job;
                helper = current && s_Active != null && !s_Repairing;
            }
            if (tool == "propose_plan") return "A plan is being built. Wait until it ends.";
            bool dry = args?["dry_run"]?.Type == JTokenType.Boolean && (bool)args["dry_run"];
            if (!chat && writes && !dry) return "A split build is running in the game. Other programs can only look until it ends or the player presses Stop. Nothing was done.";
            if (chat && !current && writes && !dry) return "This call comes from a job of the plan that has ended. Nothing was done. End your reply.";
            if (!helper) return null;
            if (!HelperTools.Contains(tool)) return $"{tool} is not for helpers. Use the building tools for your area only.";
            lock (s_Lock) if (writes && p.over) return $"The plan's approved city cost ({p.approved}) is used up. Nothing more is built until the player approves more. End your reply.";
            if (tool == "bulldoze")
            {
                var ids = new List<string>();
                if (args["id"] != null) ids.Add(Json.Str(args["id"]) ?? "");
                foreach (var x in (args["ids"] as JArray) ?? new JArray()) ids.Add(Json.Str(x) ?? "");
                lock (s_Lock)
                    foreach (var id in ids)
                        if (!p.made.Contains(id) && !p.demolish.Contains(id)) return $"{id} was there before this plan and is not on its demolition list. Helpers demolish only what this plan built. Nothing was demolished.";
            }
            return null;
        }

        /// <summary>The city was unloaded or another one loaded.</summary>
        public static void CityChanged()
        {
            lock (s_Lock) if (s_Plan != null && s_Plan.state != "ended") EndLocked(s_Plan, s_Plan.state == "proposed" ? null : "The city changed, so the plan ended.");
        }

        private static void EndLocked(Plan p, string why)
        {
            p.state = "ended";
            s_Active = null;
            s_Job = null;
            s_Repairing = false;
            Undo.Tag = null;
            Undo.Keep = null;
            if (s_Plan == p) s_Plan = null;
            if (why != null) Chat.Note(why, "cost");
            Chat.Touch();
        }

        /// <summary>For the chat window and the map: the plan, or null.</summary>
        public static object Snapshot()
        {
            lock (s_Lock)
            {
                var p = s_Plan;
                if (p == null) return null;
                return new
                {
                    p.id, p.state, note = p.note, total = Total(p), p.spent, p.approved, over = p.over, roads = p.roads.Count, roadsBuilt = p.roadsBuilt,
                    demolish = p.demolish.Count,
                    areas = p.areas.Select(x => new { x.n, x.purpose, x.cost, x.state, x.note }).ToArray(),
                };
            }
        }

        /// <summary>The outlines to draw: number, points, state.</summary>
        public static List<(int n, List<double[]> points, string state)> Outlines()
        {
            lock (s_Lock) return s_Plan == null ? new List<(int, List<double[]>, string)>() : s_Plan.areas.Where(x => x.state != "removed").Select(x => (x.n, x.points, x.state)).ToList();
        }

        private static string Cut(string s, int n) => s == null ? "" : s.Length > n ? s.Substring(0, n) : s;
    }
}
