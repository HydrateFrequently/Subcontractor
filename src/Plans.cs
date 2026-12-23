using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>Who made a tool call: the app that runs the game's chat (chat), and the job id that the app added to a helper's calls, or null.</summary>
    public sealed class Caller
    {
        public bool chat;
        public string job;
    }

    /// <summary>
    /// A split build: the planner proposes main roads and up to twelve areas (propose_plan). After the player's Build, the mod builds the main roads,
    /// then gives the areas to fresh helper conversations, several at once (areas that touch never together), and checks each finished area without AI.
    /// Every helper runs as a job with a random id from the mod; the app adds the id to that helper's calls, and the job's area, cost, undo tag and tools
    /// follow the call (Work.Context). No game types, so it can be tested outside the game. The game side fills in the delegates below.
    /// </summary>
    public static class Plans
    {
        public const int MaxAreas = 12;
        /// <summary>Areas closer than this (the helpers' look-only margin) never run at the same time.</summary>
        public const double Touch = 40;
        /// <summary>Seconds a job may go without a tool call or tokens before it is stopped. Settable for the tests.</summary>
        public static double HelperTimeout = 300;
        /// <summary>Seconds before an area tries again after the AI service said it was busy, and how often it may.</summary>
        public static double RetryWait = 30;
        public const int MaxRetries = 3;

        public sealed class Area
        {
            public int n;
            public List<double[]> points;
            public string purpose, brief, zone;
            public List<string> prefabs;
            public int cost;
            /// <summary>waiting, working, checking, mending, done, failed, stopped, removed, undone</summary>
            public string state = "waiting";
            public string note;
            public string action = "";
            public bool repaired;
            public int retries, finished;
            public DateTime retryAt;
            public string Tag(int plan) => $"plan {plan} area {n}";
        }

        internal sealed class Plan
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
            public bool all, stopping, started;
            /// <summary>An area found the AI service busy too often: nothing new starts, and the plan pauses when the running ones end.</summary>
            public bool tired;
            /// <summary>proposed, roads, building, paused, done, ended</summary>
            public string state = "proposed";
            public string note;
            public bool over;
        }

        /// <summary>One helper or mending conversation, or the mod's own main roads (no id). Its calls carry it in Work.Context.</summary>
        public sealed class Job
        {
            public string id;
            internal Plan plan;
            /// <summary>The area, or null for the main roads.</summary>
            public Area area;
            /// <summary>The planner's model mends an area or the main roads: all city tools, inside the same limits.</summary>
            public bool planner;
            internal readonly CancellationTokenSource cancel = new CancellationTokenSource();
            internal readonly System.Diagnostics.Stopwatch quiet = System.Diagnostics.Stopwatch.StartNew(), clock = System.Diagnostics.Stopwatch.StartNew();
            internal bool timedOut, stopped;
            internal DateTime stopAt = DateTime.MaxValue;
            internal int steps, refused;
            internal long tin, tout, tcached;
            internal string who = "";
            public int Plan => plan.id;
            /// <summary>The outline that every change of this job must stay inside, or null (the main roads: the player's selection, if Stay inside is on).</summary>
            public List<double[]> Limit => area?.points;
            public string Tag => area != null ? area.Tag(plan.id) : $"plan {plan.id} roads";
            public CancellationToken Token => cancel.Token;
        }

        private static readonly object s_Lock = new object();
        private static Plan s_Plan;
        private static readonly Dictionary<string, Job> s_Jobs = new Dictionary<string, Job>();
        private static int s_Next, s_Finished;
        /// <summary>Helpers at once now: the player's choice, less after the AI service said it was busy.</summary>
        private static int s_Cap = 4;
        private static Timer s_Watch;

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

        /// <summary>Tools that a helper gets. The planner's tool propose_plan and undo are not among them.</summary>
        public static readonly HashSet<string> HelperTools = new HashSet<string> { "get_city", "get_selection", "get_entity", "query_area", "get_terrain", "map_image", "search_prefabs", "build_road", "build_grid", "build_shape",
            "place_building", "add_upgrade", "set_zoning", "set_road_service", "replace_road", "bulldoze", "do_steps", "wait_for_work", "find_problems", "get_lanes" };

        // ---- who may take part ----

        /// <summary>Split builds need Claude Code through the app: its helpers are fresh conversations with only the city tools. A joined session,
        /// Codex, an API key or a local model would get the helpers' jobs with tools of their own, or not the helpers' model.</summary>
        public static bool Available => Agents.Kind == "app" && Models.HelpersOffered;
        public const string Unavailable = "Split builds work only with Claude Code through the Subcontractor app. Choose Claude Code in the app (not an open session that joined, Codex, an API key or a local model), then try again.";

        /// <summary>The job of the call that runs now (it follows awaits and queued main-thread work), or null.</summary>
        public static Job Here => Work.Here as Job;
        /// <summary>The outline that the running call must stay inside, from its job, or null.</summary>
        public static List<double[]> Limit => Here?.Limit;
        public static int ActiveNumber => Here?.area?.n ?? 0;

        /// <summary>The running job a call belongs to: only from the app that runs the chat, and only with the id of a job that runs now.</summary>
        public static Job Find(Caller who)
        {
            if (who == null || !who.chat || string.IsNullOrEmpty(who.job)) return null;
            lock (s_Lock) return s_Jobs.TryGetValue(who.job, out var j) && !j.stopped ? j : null;
        }

        /// <summary>A helper's call: it sees only the helper tools.</summary>
        public static bool IsHelper(Caller who) { var j = Find(who); return j != null && j.area != null && !j.planner; }
        public static bool Exists { get { lock (s_Lock) return s_Plan != null; } }
        public static bool Running { get { lock (s_Lock) return s_Plan != null && (s_Plan.state == "roads" || s_Plan.state == "building"); } }

        private static string NewId()
        {
            var b = new byte[12];
            using (var r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(b);
            return "j" + BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        // ---- progress, for the time limit and the diagnostics log ----

        internal static void Tool(bool refused, Caller who)
        {
            var j = Find(who);
            if (j == null) return;
            lock (s_Lock) { j.quiet.Restart(); j.steps++; if (refused) j.refused++; }
        }

        /// <summary>Running token totals of a job, from the app's event.</summary>
        internal static void Tokens(string job, JObject e)
        {
            Tokens(job, N(e["input"]), N(e["output"]), N(e["cached"]));
        }

        private static long N(JToken t) { try { return t?.Type == JTokenType.Integer ? Math.Max(0, (long)t) : 0; } catch (OverflowException) { return 0; } }

        internal static void Tokens(string job, long input, long output, long cached)
        {
            lock (s_Lock)
            {
                if (job == null || !s_Jobs.TryGetValue(job, out var j)) return;
                j.quiet.Restart(); j.tin = input; j.tout = output; j.tcached = cached;
            }
        }

        /// <summary>What a job does now (a tool it calls), for the plan list.</summary>
        internal static void Action(string job, string text)
        {
            lock (s_Lock)
            {
                if (job == null || !s_Jobs.TryGetValue(job, out var j)) return;
                j.quiet.Restart();
                if (j.area != null) j.area.action = Cut((text ?? "").Replace("\n", " "), 60);
            }
            Chat.Touch();
        }

        private static void Log(Job j, string how)
        {
            if (Mod.Diagnostics) Mod.log.Info($"Plan {j.plan.id}: {j.who} {how} in {j.clock.Elapsed.TotalSeconds:0} s, {j.steps} tool calls, {j.refused} refused or failed, tokens in {j.tin} (cached {j.tcached}) out {j.tout}");
        }

        /// <summary>Once a second: stops jobs without progress, and starts areas that wait for a retry.</summary>
        private static void Watch()
        {
            var stop = new List<Job>();
            Plan p;
            lock (s_Lock)
            {
                p = s_Plan;
                foreach (var j in s_Jobs.Values)
                    if (!j.timedOut && !j.stopped && j.quiet.Elapsed.TotalSeconds > HelperTimeout) { j.timedOut = true; stop.Add(j); }
            }
            foreach (var j in stop) { if (Mod.Diagnostics) Mod.log.Info($"Plan: {j.who} made no progress, so it is stopped"); StopJob(j); }
            // A job that the app did not end after Stop (the app hangs): it ends here, so that the plan can go on.
            List<string> silent;
            lock (s_Lock) silent = s_Jobs.Values.Where(j => j.stopped && (DateTime.UtcNow - j.stopAt).TotalSeconds > 20).Select(j => j.id).ToList();
            foreach (var id in silent) JobEnded(id, "stopped");
            if (p != null) lock (s_Lock) if (s_Plan == p && p.state == "building") Schedule(p);
        }

        /// <summary>Ends one job: the app stops its conversation, and its tool calls in the game end.</summary>
        private static void StopJob(Job j)
        {
            lock (s_Lock) { j.stopped = true; if (j.stopAt == DateTime.MaxValue) j.stopAt = DateTime.UtcNow; }
            try { j.cancel.Cancel(); } catch (ObjectDisposedException) { }
            Chat.StopJob(j.id);
        }

        // ---- the planner's tool ----

        public static object Propose(JObject a)
        {
            if (!Available) throw new ToolError(Unavailable);
            lock (s_Lock)
            {
                if (s_Plan != null && (s_Plan.state == "roads" || s_Plan.state == "building" || s_Jobs.Count > 0)) throw new ToolError("A plan is being built. Wait until it ends, or ask the player to press Stop.");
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

        /// <summary>Build all (all: the whole schedule) or Build next (one area). Also Continue after a pause.</summary>
        public static void Build(bool all)
        {
            Plan p;
            lock (s_Lock)
            {
                p = s_Plan;
                if (p == null || s_Jobs.Count > 0 || p.state == "roads" || p.state == "building" || p.state == "done" || p.state == "ended") return;
                if (Chat.Busy) { Chat.Note("Wait until the agent's reply ends, then build the plan."); return; }
                if (!Available) { Chat.Note(Unavailable); return; }
                if (p.city != City()) { EndLocked(p, "The plan was made in another city, so it was dropped."); return; }
                if (p.state == "proposed")
                {
                    if (!OfficeOpen()) { Chat.Note(OfficeWhy() + " The plan waits until it works."); return; }
                    p.approved = Total(p);
                    Interlocked.Increment(ref Contract.Signed); // the whole plan is one contract
                }
                else if (p.over) { p.approved = p.spent + Math.Max(1000, p.approved / 5); p.over = false; Chat.Note($"Approved: up to {p.approved} in city money for this plan.", "cost"); }
                // Areas that waited for the player go again.
                foreach (var a in p.areas) if (a.state == "stopped") { a.state = "waiting"; a.retries = 0; a.note = null; }
                p.all = all;
                p.started = false;
                p.stopping = false;
                p.tired = false;
                p.note = null;
                s_Cap = Models.HelperCount;
                Undo.Keep = $"plan {p.id} ";
                if (s_Watch == null) s_Watch = new Timer(_ => Watch(), null, 1000, 1000);
            }
            Chat.PlanBusy(true);
            Go(p);
        }

        public static void Remove(int n)
        {
            lock (s_Lock)
            {
                var a = s_Plan?.areas.FirstOrDefault(x => x.n == n);
                if (a == null || a.state != "waiting" && a.state != "stopped") return;
                a.state = "removed";
                if (s_Plan.areas.All(x => x.state == "removed")) EndLocked(s_Plan, "All areas were removed, so the plan ended.");
            }
            Chat.Touch();
        }

        /// <summary>Drops a plan that was not built, or ends one that is paused.</summary>
        public static void Drop()
        {
            lock (s_Lock) { if (s_Plan == null || s_Jobs.Count > 0 || s_Plan.state == "roads" || s_Plan.state == "building") return; EndLocked(s_Plan, null); }
        }

        /// <summary>Stop for one area: its helper ends, the others go on, and the area waits for the player.</summary>
        public static void StopArea(int n)
        {
            Job j;
            lock (s_Lock) j = s_Jobs.Values.FirstOrDefault(x => x.area != null && x.area.n == n && !x.stopped);
            if (j != null) StopJob(j);
        }

        /// <summary>The player pressed Stop: every job ends, nothing new starts, and the plan pauses when the last one has ended.</summary>
        public static void StopAll()
        {
            List<Job> all;
            lock (s_Lock)
            {
                if (s_Plan == null || s_Plan.state != "building" && s_Plan.state != "roads") return;
                s_Plan.stopping = true;
                all = s_Jobs.Values.ToList();
                foreach (var j in all) { j.stopped = true; if (j.stopAt == DateTime.MaxValue) j.stopAt = DateTime.UtcNow; }
            }
            foreach (var j in all) try { j.cancel.Cancel(); } catch (ObjectDisposedException) { }
            lock (s_Lock) if (s_Plan != null && s_Plan.state == "building" && s_Jobs.Count == 0) Settle(s_Plan);
        }

        /// <summary>Takes back the newest finished area (n = 0), or area n.</summary>
        public static async void UndoArea(int n = 0)
        {
            Area a; Plan p; List<Area> later;
            lock (s_Lock)
            {
                p = s_Plan;
                if (p == null || s_Jobs.Count > 0 || p.state == "roads" || p.state == "building") return;
                var done = p.areas.Where(x => x.state == "done" || x.state == "failed" || x.state == "stopped" && x.finished > 0);
                a = n == 0 ? done.OrderByDescending(x => x.finished).FirstOrDefault() : done.FirstOrDefault(x => x.n == n);
                if (a == null) return;
                later = p.areas.Where(x => x != a && x.finished > a.finished && (x.state == "done" || x.state == "failed") && Near(x.points, a.points, Touch)).ToList();
            }
            try
            {
                var r = await Undo.Area(a.Tag(p.id));
                lock (s_Lock) if (r.failed.Count == 0) { a.state = "undone"; a.note = null; } else a.note = "undo: " + string.Join("; ", r.failed.Take(3));
                // An area built later beside it may have joined its roads: undo takes back only this area's own changes, so say where to look.
                string beside = later.Count == 0 ? "" : $" Area{(later.Count > 1 ? "s" : "")} {string.Join(", ", later.Select(x => x.n))} {(later.Count > 1 ? "were" : "was")} built later beside it and may have joined its roads: look there too.";
                Chat.Note((r.failed.Count == 0 ? $"Area {a.n} was undone ({r.undone.Count} changes)." : $"Area {a.n} could not be undone fully: {string.Join("; ", r.failed.Take(3))}") + beside, r.failed.Count == 0 ? "cost" : "error");
            }
            catch (ToolError e) { Chat.Note(e.Message); }
            Chat.Touch();
        }

        public static void UndoLast() => UndoArea(0);

        // ---- the build ----

        private static void Go(Plan p)
        {
            lock (s_Lock)
            {
                if (s_Plan != p || p.state == "ended") return;
                if (!p.roadsBuilt && p.roads.Count > 0) { p.state = "roads"; Chat.Touch(); }
                else { p.state = "building"; Schedule(p); return; }
            }
            Chat.Note($"Plan: building {p.roads.Count} main road{(p.roads.Count == 1 ? "" : "s")}.", "cost");
            var roads = new Job { plan = p, who = "main roads" }; // the mod's own job: no id, nobody else's calls can carry it
            Task.Run(async () =>
            {
                string err;
                Work.Here = roads;
                try { err = BuildRoads == null ? "main roads cannot be built here" : await BuildRoads(p.roads); }
                catch (Exception e) { err = e.Message; }
                Job mend = null;
                lock (s_Lock)
                {
                    if (s_Plan != p || p.state == "ended") return;
                    p.roadsBuilt = true;
                    p.state = "building";
                    if (err == null || p.stopping) { if (p.stopping) Settle(p); else Schedule(p); return; }
                    if (!Available) { Pause(p, "The agent was switched, so the plan paused. " + Unavailable + " Then press Continue."); return; }
                    // Once to the planner's model, which can see what was built and mend it.
                    mend = Start(p, null, true, "mending the main roads, planner");
                }
                Chat.SendJob(mend.id, "Mending the main roads", $"[From the mod, not the player:] The plan's main roads did not all build: {Cut(err, 800)}\nMend the main roads with build_road (the areas come after you), then end your reply in one line.", true, 0);
            });
        }

        /// <summary>Makes a job and counts it as running. Under s_Lock.</summary>
        private static Job Start(Plan p, Area a, bool planner, string who)
        {
            var j = new Job { id = NewId(), plan = p, area = a, planner = planner, who = who };
            s_Jobs[j.id] = j;
            return j;
        }

        /// <summary>
        /// Starts as many areas as helpers may run: never two that touch (within the look-only margin), in number order, so the first ones are apart
        /// and the rest fill in beside finished neighbours whose road ends they see. Build next starts one. Under s_Lock.
        /// </summary>
        private static void Schedule(Plan p)
        {
            if (s_Plan != p || p.state != "building") return;
            var start = new List<(Job j, Area a)>();
            if (!p.stopping && !p.tired && !(p.over && s_Jobs.Count > 0))
            {
                if (p.over) { Settle(p); return; }
                if (!Available) { if (s_Jobs.Count == 0) Pause(p, "The agent was switched, so the plan paused. " + Unavailable + " Then press Continue."); return; }
                int cap = Math.Max(1, Math.Min(s_Cap, Models.HelperCount));
                var busy = p.areas.Where(x => x.state == "working" || x.state == "checking" || x.state == "mending").ToList();
                foreach (var a in p.areas)
                {
                    if (s_Jobs.Count >= cap || !p.all && p.started) break;
                    if (a.state != "waiting" || a.retryAt > DateTime.UtcNow) continue;
                    if (busy.Any(b => Near(b.points, a.points, Touch))) continue;
                    a.state = "working";
                    a.note = null;
                    a.action = "starting";
                    busy.Add(a);
                    p.started = true;
                    start.Add((Start(p, a, false, $"area {a.n} ({a.purpose}), helper {Models.Helper}"), a));
                }
            }
            if (s_Jobs.Count == 0 && start.Count == 0 && !p.areas.Any(x => x.state == "checking" || x.state == "waiting" && x.retryAt > DateTime.UtcNow && !p.stopping)) Settle(p);
            Chat.Touch();
            if (start.Count == 0) return;
            Task.Run(() =>
            {
                foreach (var s in start)
                {
                    string text = Brief(p, s.a); // outside the lock: the contents come from the main thread
                    Chat.SendJob(s.j.id, $"Area {s.a.n}: {s.a.purpose}", text, false, s.a.n);
                }
            });
        }

        /// <summary>Nothing runs any more: the plan is done, or waits for the player. Under s_Lock.</summary>
        private static void Settle(Plan p)
        {
            if (s_Plan != p || p.state != "building" || s_Jobs.Count > 0) return;
            var waiting = p.areas.Where(x => x.state == "waiting").ToList();
            var needs = p.areas.Where(x => x.state == "stopped" || x.state == "failed").ToList();
            Pairing.ResumeWork(); // after Stop, calls may run again
            if (p.stopping) { Pause(p, "Stopped. Finished areas stay. Continue goes on with the rest."); return; }
            if (p.tired) { Pause(p, "The AI service stayed busy, so the plan paused. Wait a little, or choose fewer helpers at once, then press Continue."); return; }
            if (p.over) { Pause(p, $"The plan has used {p.spent} of the {p.approved} approved. Continue approves more."); return; }
            if (waiting.Count > 0 && !p.all)
            {
                Pause(p, needs.Count > 0 ? $"Area {string.Join(", ", needs.Select(x => x.n))} needs you: see the list. Build next or Continue goes on." : null);
                return;
            }
            if (waiting.Count > 0) return; // retries wait for their time
            if (needs.Count > 0) { Pause(p, $"All areas ran. Area{(needs.Count > 1 ? "s" : "")} {string.Join(", ", needs.Select(x => x.n))} need{(needs.Count > 1 ? "" : "s")} you: see the list. Continue tries the stopped ones again, Undo area takes one back."); return; }
            p.state = "done";
            Undo.Keep = null;
            Chat.Note($"The plan is built: {p.areas.Count(x => x.state == "done")} of {p.areas.Count(x => x.state != "removed")} areas, {p.spent} in city money.", "cost");
            Chat.PlanBusy(false);
            Chat.Touch();
        }

        private static void Pause(Plan p, string why)
        {
            p.state = "paused";
            p.note = why;
            Chat.PlanBusy(false);
            if (why != null) Chat.Note(why, "cost");
            Chat.Touch();
        }

        private static string Brief(Plan p, Area a)
        {
            object contents = null;
            var was = Work.Here;
            Work.Here = new Job { plan = p, area = a }; // "selection" means this area while its contents are read
            try { contents = Contents?.Invoke(a); } catch (Exception e) { Mod.log.Warn("plan contents: " + e.Message); }
            finally { Work.Here = was; }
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
                + "The contents include a 40 m margin around the area, so you see the road ends of the neighbours: join them where it makes sense. Other helpers build other areas at the same time, never next to yours. Zone only inside the area. "
                + "Demolish only what you built yourself. Build what the brief asks, check that your roads join, then end your reply in one or two lines.]\n"
                + job.ToString(Formatting.None);
        }

        // ---- events from the app ----

        /// <summary>A job's conversation ended. how: done, stopped, error: ... retry: the AI service was busy or over its limit.</summary>
        public static void JobEnded(string id, string how, bool retry = false)
        {
            Job j; Plan p; Area a;
            lock (s_Lock)
            {
                if (id == null || !s_Jobs.TryGetValue(id, out j)) return;
                s_Jobs.Remove(id);
                p = j.plan; a = j.area;
                try { j.cancel.Cancel(); } catch (ObjectDisposedException) { } // its late calls end; new ones are refused, as its id is gone
                if (j.timedOut) { how = "error: no progress"; retry = false; }
                Log(j, how);
                if (s_Plan != p || p.state == "ended") return;
                if (a == null)
                {
                    // The planner mended the main roads: the areas follow.
                    if (how != "done" && !p.stopping) { Pause(p, "The main roads could not be mended: " + Cut(how, 200)); return; }
                    Schedule(p);
                    return;
                }
                a.action = "";
                if (how != "done")
                {
                    if (retry && !p.stopping && a.retries < MaxRetries)
                    {
                        // Fewer at once, and this area again after a wait.
                        a.retries++;
                        a.state = "waiting";
                        a.retryAt = DateTime.UtcNow.AddSeconds(RetryWait * a.retries);
                        a.note = "the AI service is busy: it tries again soon";
                        s_Cap = Math.Max(1, Math.Min(s_Cap, s_Jobs.Count + 1) - 1);
                        Chat.Touch();
                        if (s_Jobs.Count == 0) Settle(p);
                        return;
                    }
                    a.state = "stopped";
                    a.finished = ++s_Finished;
                    a.note = j.timedOut ? $"no progress for {HelperTimeout / 60:0.#} minutes" : retry ? "the AI service stayed busy" : how == "stopped" || how.StartsWith("error: Stopped") ? "stopped" : Cut(how.StartsWith("error: ") ? how.Substring(7) : how, 200);
                    if (retry) { a.retries = MaxRetries; p.tired = true; }
                    Schedule(p); // the others go on; this one waits for the player at the end
                    return;
                }
                a.state = "checking";
                a.action = "";
                Chat.Touch();
            }
            Task.Run(() => Check(p, a, j.planner));
        }

        private static async Task Check(Plan p, Area a, bool mended)
        {
            string problem;
            List<string> made;
            lock (s_Lock) made = p.made.ToList();
            try { problem = Verify == null ? null : await Verify(a, made); }
            catch (Exception e) { problem = null; Mod.log.Warn("plan check: " + e.Message); }
            if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: area {a.n} check: {(problem == null ? "passed" : problem == "" ? "waits for the game to run" : problem)}");
            Job mend = null;
            lock (s_Lock)
            {
                if (s_Plan != p || p.state == "ended") return;
                if (problem == "") { a.note = "power and water are checked when the game runs"; problem = null; }
                if (problem != null && !a.repaired && !p.stopping && Available)
                {
                    a.repaired = true;
                    a.state = "mending";
                    a.note = "being mended";
                    mend = Start(p, a, true, $"mending area {a.n}, planner");
                }
                else
                {
                    a.state = problem == null ? "done" : "failed";
                    a.finished = ++s_Finished;
                    if (problem != null) a.note = Cut(problem, 300);
                    Schedule(p);
                    return;
                }
            }
            Chat.Touch();
            Chat.SendJob(mend.id, $"Area {a.n}: mending", $"[From the mod, not the player:] Area {a.n} of the plan ({a.purpose}) did not pass the mod's check: {problem}\nMend it inside the area, then end your reply in one line.\n" + Brief(p, a), true, a.n);
        }

        /// <summary>The app was disconnected, or the chat's agent changed: every job ends, the plan ends.</summary>
        public static void Ended(string how)
        {
            if (how != "disconnected") return;
            lock (s_Lock) if (s_Plan != null && s_Plan.state != "ended" && s_Plan.state != "proposed") EndLocked(s_Plan, "The app was disconnected, so the plan ended. Finished areas stay.");
        }

        // ---- building, from the game ----

        /// <summary>
        /// Before a change of a job is applied (main thread, one change at a time): its cost must fit in what the player approved for the plan, together
        /// with what all its jobs spent. So two helpers cannot spend more together than one alone. Error text or null.
        /// </summary>
        public static string Reserve(object job, int cost)
        {
            if (!(job is Job j)) return null;
            lock (s_Lock)
            {
                var p = j.plan;
                if (s_Plan != p || p.state != "roads" && p.state != "building") return "The plan has ended. Nothing was built.";
                if (j.id != null && !s_Jobs.ContainsKey(j.id)) return "This job of the plan has ended. Nothing was built.";
                if (p.approved > 0 && p.spent + Math.Max(0, cost) > p.approved && j.area != null)
                {
                    p.over = true;
                    return $"The plan's approved city cost ({p.approved}, {p.spent} spent) would be passed. Nothing was built. End your reply.";
                }
            }
            return null;
        }

        /// <summary>A change was applied (on the main thread): its cost and what it made.</summary>
        public static void Applied(object job, int cost, IEnumerable<string> created)
        {
            lock (s_Lock)
            {
                var p = (job as Job)?.plan ?? s_Plan;
                if (p == null || p != s_Plan || p.state != "roads" && p.state != "building") return;
                if (!(job is Job)) return; // not a change of the plan
                p.spent += Math.Max(0, cost);
                foreach (var c in created) p.made.Add(c);
                if (p.approved > 0 && p.spent > p.approved) p.over = true;
            }
        }

        // ---- calls ----

        /// <summary>Refuses what a helper or another program may not do while a plan builds. Null when allowed.</summary>
        public static string Refuse(string tool, bool writes, JObject args, Caller who)
        {
            bool chat = who != null && who.chat;
            if (tool == "propose_plan")
            {
                if (!Available) return Unavailable;
                if (!chat) return "Only the agent of the game's chat can propose a plan.";
            }
            var j = Find(who);
            Plan p;
            lock (s_Lock) { p = s_Plan; if (p == null || p.state != "roads" && p.state != "building" && s_Jobs.Count == 0) return null; }
            if (tool == "propose_plan") return "A plan is being built. Wait until it ends.";
            bool dry = args?["dry_run"]?.Type == JTokenType.Boolean && (bool)args["dry_run"];
            if (!chat && writes && !dry) return "A split build is running in the game. Other programs can only look until it ends or the player presses Stop. Nothing was done.";
            if (chat && j == null && writes && !dry) return "This call comes from a job of the plan that has ended. Nothing was done. End your reply.";
            if (j == null || j.planner || j.area == null) return null;
            if (!HelperTools.Contains(tool)) return $"{tool} is not for helpers. Use the building tools for your area only.";
            lock (s_Lock) if (writes && !dry && p.over) return $"The plan's approved city cost ({p.approved}) is used up. Nothing more is built until the player approves more. End your reply.";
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
            var jobs = s_Jobs.Values.ToList();
            s_Jobs.Clear();
            bool app = Chat.Connected;
            foreach (var j in jobs) { try { j.cancel.Cancel(); } catch (ObjectDisposedException) { } if (app) Chat.StopJob(j.id); }
            Undo.Keep = null;
            if (s_Plan == p) s_Plan = null;
            Chat.PlanBusy(false);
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
                    demolish = p.demolish.Count, running = s_Jobs.Count,
                    areas = p.areas.Select(x => new { x.n, x.purpose, x.cost, x.state, x.note, x.action }).ToArray(),
                };
            }
        }

        /// <summary>The outlines to draw: number, points, state.</summary>
        public static List<(int n, List<double[]> points, string state)> Outlines()
        {
            lock (s_Lock) return s_Plan == null ? new List<(int, List<double[]>, string)>() : s_Plan.areas.Where(x => x.state != "removed").Select(x => (x.n, x.points, x.state)).ToList();
        }

        // ---- geometry ----

        /// <summary>Two outlines overlap or come closer than d.</summary>
        public static bool Near(List<double[]> a, List<double[]> b, double d)
        {
            if (a.Any(q => Inside(b, q)) || b.Any(q => Inside(a, q))) return true;
            for (int i = 0; i < a.Count; i++)
                for (int k = 0; k < b.Count; k++)
                    if (SegDist(a[i], a[(i + 1) % a.Count], b[k], b[(k + 1) % b.Count]) < d) return true;
            return false;
        }

        private static bool Inside(List<double[]> p, double[] q)
        {
            bool c = false;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
                if (p[i][1] > q[1] != p[j][1] > q[1] && q[0] < (p[j][0] - p[i][0]) * (q[1] - p[i][1]) / (p[j][1] - p[i][1]) + p[i][0]) c = !c;
            return c;
        }

        private static double PtSeg(double[] q, double[] a, double[] b)
        {
            double dx = b[0] - a[0], dy = b[1] - a[1], l = dx * dx + dy * dy;
            double t = l > 0 ? Math.Max(0, Math.Min(1, ((q[0] - a[0]) * dx + (q[1] - a[1]) * dy) / l)) : 0;
            double x = a[0] + dx * t - q[0], y = a[1] + dy * t - q[1];
            return Math.Sqrt(x * x + y * y);
        }

        private static double Cross(double[] o, double[] p, double[] q) => (p[0] - o[0]) * (q[1] - o[1]) - (p[1] - o[1]) * (q[0] - o[0]);

        private static double SegDist(double[] a, double[] b, double[] c, double[] d)
        {
            if (Math.Sign(Cross(a, b, c)) * Math.Sign(Cross(a, b, d)) < 0 && Math.Sign(Cross(c, d, a)) * Math.Sign(Cross(c, d, b)) < 0) return 0;
            return Math.Min(Math.Min(PtSeg(a, c, d), PtSeg(b, c, d)), Math.Min(PtSeg(c, a, b), PtSeg(d, a, b)));
        }

        private static string Cut(string s, int n) => s == null ? "" : s.Length > n ? s.Substring(0, n) : s;
    }
}
