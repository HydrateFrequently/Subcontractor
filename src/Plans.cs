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
        /// <summary>The standard test (Bench): it needs no contract, and nothing else may change the city while it runs.</summary>
        public bool bench;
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
        /// <summary>Seconds the main roads may take, also while a build waits for the player. Settable for the tests.</summary>
        public static double RoadsTimeout = 600;
        /// <summary>The highest cost estimate taken for one area or the main roads, so that the sums stay in range.</summary>
        public const int MaxCost = 100000000;
        /// <summary>The tool that builds one main road (Plans.RoadsByTool). The tests use a stand-in.</summary>
        public static string RoadTool = "build_road";
        /// <summary>Seconds before an area tries again after the AI service said it was busy, and how often it may.</summary>
        public static double RetryWait = 30;
        public const int MaxRetries = 3;

        public sealed class Area
        {
            public int n;
            public List<double[]> points;
            /// <summary>One interchange or stretch of highway: built before everything else, in order, one at a time, each checked before the next.</summary>
            public bool highway;
            /// <summary>Highway pieces: where the interchange is, or the places the stretch runs through.</summary>
            public List<double[]> along;
            public string purpose, brief, zone;
            public List<string> prefabs;
            public int cost;
            /// <summary>waiting, working, checking, mending, done, failed, stopped, removed, undone</summary>
            public string state = "waiting";
            public string note;
            public string action = "";
            public bool repaired;
            /// <summary>Its first helper ended without changing anything: it had its one new try.</summary>
            public bool emptyAgain;
            /// <summary>The problem the mod's check found, when the planner's model is to mend the area next.</summary>
            public string mend;
            /// <summary>Its power and water still have to be looked at: the game was paused, or the whole city lacks them.</summary>
            public bool later;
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
            public bool roadsBuilt, planLogged;
            /// <summary>Later runs for this plan.</summary>
            public bool looking;
            public readonly List<string> demolish = new List<string>();
            public readonly HashSet<string> made = new HashSet<string>();
            /// <summary>What the main roads made: helpers do not demolish them.</summary>
            public readonly HashSet<string> roadIds = new HashSet<string>();
            /// <summary>The main roads are not all built (why), so no area starts until the planner has mended them.</summary>
            public string roadsBroken, roadsNote;
            /// <summary>The numbers (from 1) of the main roads that did not build, and how often the planner tried to mend them.</summary>
            public List<int> roadsMissing = new List<int>();
            public int roadsTries;
            /// <summary>The game looks whether the main roads are there after a mending: nothing starts meanwhile.</summary>
            public bool roadsChecking;
            /// <summary>The Claude plan's limit was reached: the pause text.</summary>
            public string limited;
            public int approved, spent;
            /// <summary>Zoned buildings that the plan's roads replaced (the owner: allowed without asking, but the player is told how many).</summary>
            public int zonedGone;
            public bool all, stopping, started;
            /// <summary>A highway piece needs the player: nothing is built on it until they press Continue.</summary>
            public bool held;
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
            /// <summary>The planner's model mends an area or the main roads: the helpers' tools, inside the same limits.</summary>
            public bool planner;
            /// <summary>What the planner's model mends.</summary>
            internal string problem;
            /// <summary>A change was refused because the approved cost would be passed: the area is not finished.</summary>
            internal bool costRefused;
            /// <summary>Its conversation ended well, and building work it left queued (wait_for_work) may still finish.</summary>
            internal bool finishing;
            /// <summary>Stopped because the Claude plan's limit was reached: its area waits rather than needing the player.</summary>
            internal bool toWaiting;
            internal readonly List<Task> kept = new List<Task>();
            /// <summary>Building work of this job that goes on after its call answered pending.</summary>
            public void Kept(Task t) { lock (s_Lock) kept.Add(t); }
            internal readonly CancellationTokenSource cancel = new CancellationTokenSource();
            internal readonly System.Diagnostics.Stopwatch quiet = System.Diagnostics.Stopwatch.StartNew(), clock = System.Diagnostics.Stopwatch.StartNew();
            internal bool timedOut, stopped;
            internal DateTime stopAt = DateTime.MaxValue;
            internal int steps, refused;
            /// <summary>Calls that changed the city (writes that were not refused, failed or dry runs).</summary>
            internal int changed;
            internal string lastRefusal;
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
        /// <summary>The main roads while the mod builds them: Stop ends them.</summary>
        private static Job s_Roads;

        // ---- filled in by the game ----
        /// <summary>Checks the outlines against the land, the player's selection and each other. Error text or null.</summary>
        public static Func<List<Area>, string> CheckOutlines;
        /// <summary>What is in an area and its look-only margin, for the helper.</summary>
        public static Func<Area, object> Contents;
        /// <summary>The open road ends and junctions a helper should join, and the main road ends in its area (game side), or null.</summary>
        public static Func<Area, object> Joins;
        /// <summary>Checks the highway pieces against the player's selection. Error text or null.</summary>
        public static Func<List<Area>, string> CheckPieces;
        /// <summary>The highway at a piece's places and the open highway ends near it, for its helper (game side), or null.</summary>
        public static Func<Area, object> Highways;
        /// <summary>Why an interchange piece cannot start yet: the highway it stands on is not there. Null when it can.</summary>
        public static Func<Area, string> NotYet;

        /// <summary>The places of the interchanges that the job's plan builds after it, for a stretch that must be straight there. Null outside a plan.</summary>
        public static List<double[]> LaterInterchanges(object job)
        {
            lock (s_Lock)
            {
                var p = job is Job j ? j.plan : s_Plan != null && s_Plan.state != "ended" && s_Plan.state != "done" && s_Plan.state != "proposed" ? s_Plan : null;
                return p?.areas.Where(x => x.highway && x.along.Count == 1 && (x.state == "waiting" || x.state == "stopped")).Select(x => x.along[0]).ToList();
            }
        }
        /// <summary>Checks a finished area. Problem text, "" when it has to wait (the game is paused), or null when fine.</summary>
        public static Func<Area, IReadOnlyCollection<string>, Task<string>> Verify;
        /// <summary>Only power and water of an area, for later. Answers as Verify does.</summary>
        public static Func<Area, IReadOnlyCollection<string>, Task<string>> Connected;
        /// <summary>
        /// Starts a check's answer when the whole city makes too little power or water. No area's fault, and nothing that a mending inside the area can
        /// solve: ten of them looked around for nothing in the owner's city of 2026-12-25.
        /// </summary>
        public const string CityWide = "city: ";
        /// <summary>Seconds between two looks at the areas whose power and water are still open. Settable for the tests.</summary>
        public static double LaterWait = 10;
        /// <summary>Builds the main roads (build_road steps). Error text or null.</summary>
        public static Func<JArray, Task<string>> BuildRoads;
        /// <summary>
        /// Are the plan's main roads with these numbers (from 1) in the city now? Null when they are, else what is missing. The game looks;
        /// without it (tests), a mending that changed something counts.
        /// </summary>
        public static Func<JArray, List<int>, Task<string>> RoadsCheck;
        /// <summary>A helper that ended without changing anything has failed: its area gets one new helper, then needs the player.</summary>
        public static bool EmptyFails = true;
        /// <summary>How often the planner's model may try to mend the main roads before the plan pauses for the player.</summary>
        public const int RoadTries = 2;
        /// <summary>The id of the loaded city: a plan never goes on in another one.</summary>
        public static Func<string> City = () => "";
        /// <summary>The outline of parts of the player's split selection, joined; throws a ToolError when there are no such parts or they do not join.</summary>
        public static Func<int[], List<double[]>> FromParts = NoParts;
        private static List<double[]> NoParts(int[] n) { if (n != null) throw new ToolError("The selection has no numbered parts: give each area an outline."); return null; }
        /// <summary>Whether a working office can sign the contract.</summary>
        public static Func<bool> OfficeOpen = () => true;
        public static Func<string> OfficeWhy = () => "";

        /// <summary>Tools that a helper gets. The planner's tool propose_plan and undo are not among them.</summary>
        public static readonly HashSet<string> HelperTools = new HashSet<string> { "get_city", "get_selection", "get_entity", "query_area", "survey_site", "get_terrain", "map_image", "check_traffic", "search_prefabs", "build_road", "build_grid", "build_shape", "place_interchange", "build_highway", "road_calculator",
            "place_building", "add_upgrade", "set_zoning", "set_road_service", "replace_road", "bulldoze", "do_steps", "wait_for_work", "find_problems", "get_lanes" };

        // ---- who may take part ----

        /// <summary>Split builds need Claude Code through the app: its helpers are fresh conversations with only the city tools. A joined session,
        /// Codex, an API key or a local model would get the helpers' jobs with tools of their own, or not the helpers' model.</summary>
        public static bool Available => Agents.Kind == "app" && Models.HelpersOffered;
        /// <summary>A new plan may be proposed: helpers are there and the player did not turn them off.</summary>
        public static bool Offered => Available && !Models.HelpersOff;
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

        /// <summary>A call of a job of the plan, a helper's or the planner's mending: it sees only the helpers' tools.</summary>
        public static bool IsHelper(Caller who) => Find(who) != null;
        public static bool Exists { get { lock (s_Lock) return s_Plan != null; } }
        /// <summary>A plan is on the list and not finished: proposed, building or paused.</summary>
        public static bool Open { get { lock (s_Lock) return s_Plan != null && s_Plan.state != "done" && s_Plan.state != "ended"; } }
        /// <summary>The area the player points at in the list (0: none): its outline shows also once the plan is built.</summary>
        public static volatile int Hover;
        public static bool Running { get { lock (s_Lock) return s_Plan != null && (s_Plan.state == "roads" || s_Plan.state == "building"); } }

        private static string NewId()
        {
            var b = new byte[12];
            using (var r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(b);
            return "j" + BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        }

        // ---- progress, for the time limit and the diagnostics log ----

        internal static void Tool(bool refused, Caller who, bool changed = false)
        {
            var j = Find(who);
            if (j == null) return;
            lock (s_Lock) { j.quiet.Restart(); j.steps++; if (refused) j.refused++; if (changed) j.changed++; }
        }

        /// <summary>The last refusal that a job got, for whoever tries its piece next.</summary>
        internal static void Refusal(Caller who, string text)
        {
            var j = Find(who);
            if (j != null) lock (s_Lock) j.lastRefusal = Cut(text, 500);
        }

        /// <summary>A tool's answer shows that something was done: not refused, and at least one part of it worked.</summary>
        internal static bool Worked(JObject answer)
        {
            if (answer == null || answer["isError"] != null) return false;
            string text = Json.Str(answer["content"]?[0]?["text"]);
            if (text == null) return true;
            try { return Worked(JToken.Parse(text)); } catch (JsonException) { return true; } // a text answer: done
        }

        private static bool Worked(JToken t)
        {
            if (!(t is JObject o)) return true;
            if (o["done"] is JArray d) return d.Any(x => Worked(x?["result"] ?? x));
            if (o["dry_run"]?.Type == JTokenType.Boolean && (bool)o["dry_run"]) return false;
            return !(o["ok"]?.Type == JTokenType.Boolean && !(bool)o["ok"]) && o["error"] == null && o["failed"] == null;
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

        /// <param name="lacks">What the whole city lacks, such as "makes no power", or null.</param>
        public static object Propose(JObject a, string lacks = null)
        {
            if (!Available) throw new ToolError(Unavailable);
            lock (s_Lock)
            {
                if (s_Plan != null && (s_Plan.state == "roads" || s_Plan.state == "building" || s_Jobs.Count > 0)) throw new ToolError("A plan is being built. Wait until it ends, or ask the player to press Stop.");
                // A new plan would take away the old one's list and its Undo for each area: the player decides.
                if (s_Plan != null && s_Plan.state != "proposed" && (s_Plan.roadsBuilt || s_Plan.areas.Any(x => x.finished > 0)))
                    throw new ToolError("The player's earlier plan is partly built and still open, with Undo for each area. Nothing was stored. Ask the player to press End (or Close) on it first if they want a new plan, then call propose_plan again.");
            }
            string unread = Guides.BeforePlan();
            if (unread != null) throw new ToolError(unread);
            var pieces = Pieces(a["highways"] as JArray);
            var list = a["areas"] as JArray ?? (pieces.Count > 0 ? new JArray() : throw new ToolError("areas is missing."));
            if (list.Count == 0 && pieces.Count == 0) throw new ToolError("A plan needs at least one area. For a small job, build it directly instead.");
            if (list.Count > MaxAreas) throw new ToolError($"At most {MaxAreas} areas. Join some, or leave part of the work for a later plan.");
            var areas = new List<Area>();
            var taken = new HashSet<int>();
            bool byParts = list.OfType<JObject>().Any(o => o["parts"] != null || o["part"] != null);
            int i = 0, first = byParts ? 0 : pieces.Count; // the pieces come first in the list, so they have the first numbers
            foreach (var x in list)
            {
                if (!(x is JObject o)) throw new ToolError("Each area must be an object.");
                i++;
                List<double[]> pts;
                int n = first + i;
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
                if (purpose.Length == 0 || brief.Length == 0) throw new ToolError($"Area {n}: purpose and brief are needed.");
                // The estimate is what the player approves, and the limit that the helpers cannot pass: it is needed, also as 0 for zoning only.
                if (o["cost"]?.Type != JTokenType.Integer || (long)o["cost"] < 0 || (long)o["cost"] > MaxCost) throw new ToolError($"Area {n}: cost is needed, the estimated city money for the area (0 to {MaxCost}). The helpers cannot spend more than the plan's total. Nothing was stored.");
                areas.Add(new Area
                {
                    n = n, points = pts, purpose = Cut(purpose, 60), brief = Cut(brief, 1500), zone = Cut((Json.Str(o["zone"]) ?? "").Trim(), 80),
                    prefabs = (o["prefabs"] as JArray)?.Select(p => Cut(Json.Str(p) ?? "", 80)).Where(p => p != "").Take(20).ToList() ?? new List<string>(),
                    cost = (int)o["cost"],
                });
            }
            for (int k = 0; k < pieces.Count; k++) pieces[k].n = byParts ? areas.Max(x => x.n) + 1 + k : 1 + k;
            string wrong = (areas.Count > 0 ? CheckOutlines?.Invoke(areas) : null) ?? (pieces.Count > 0 ? CheckPieces?.Invoke(pieces) : null);
            if (wrong != null) throw new ToolError(wrong + " Nothing was stored.");
            var roads = a["main_roads"] as JArray ?? new JArray();
            if (roads.Count > 30) throw new ToolError("At most 30 main roads.");
            foreach (var r in roads) if (!(r is JObject ro) || !(ro["points"] is JArray)) throw new ToolError("Each main road needs prefab and points, as for build_road.");
            var rc = a["main_roads_cost"];
            if (roads.Count > 0 && (rc?.Type != JTokenType.Integer || (long)rc < 0 || (long)rc > MaxCost)) throw new ToolError($"main_roads_cost is needed with main roads, the estimated city money for them (0 to {MaxCost}). Nothing was stored.");
            var plan = new Plan
            {
                city = City(), request = Cut(Json.Str(a["summary"]), 300), roads = roads, roadsCost = roads.Count > 0 ? (int)rc : 0,
            };
            foreach (var d in (a["demolish"] as JArray) ?? new JArray()) { string id = Json.Str(d) ?? ""; if (id != "") plan.demolish.Add(id); }
            plan.areas.AddRange(pieces);
            plan.areas.AddRange(areas);
            lock (s_Lock) { plan.id = ++s_Next; s_Plan = plan; }
            Chat.Touch();
            return new
            {
                ok = true,
                stored = (pieces.Count > 0 ? $"{pieces.Count} highway pieces, " : "") + $"{areas.Count} areas, {roads.Count} main roads, about {Total(plan)} in city money",
                next = (lacks == null ? "" : $"First: the city {lacks}. Unless a brief already gives a spot for it where a dry_run of place_building fitted, find one now, put prefab, spot and road into that area's brief, make the area large enough, and call propose_plan again. Then: ")
                    + "The plan is shown to the player with numbered outlines. End your reply now with a two-line summary. The player builds it with Build all or Build next, or types a change; then call propose_plan again with the whole changed plan. get_plan shows it again, also in a later conversation.",
            };
        }

        public const int MaxPieces = 12;

        /// <summary>
        /// The highway part of a plan: only a sketch of which interchange goes where and which stretches run between them, in building order. Each is
        /// built by a helper with a fresh, short memory. One conversation for a whole highway network lost its way (R, 2026-12-23).
        /// </summary>
        private static List<Area> Pieces(JArray list)
        {
            var r = new List<Area>();
            if (list == null) return r;
            if (list.Count > MaxPieces) throw new ToolError($"At most {MaxPieces} highway pieces. Leave part of the work for a later plan.");
            int i = 0;
            foreach (var x in list)
            {
                i++;
                if (!(x is JObject o)) throw new ToolError("Each highway piece must be an object.");
                string kind = Json.Str(o["kind"]);
                if (kind != "interchange" && kind != "stretch") throw new ToolError($"Highway piece {i}: kind is interchange or stretch.");
                var pts = (o["points"] as JArray)?.Select(q => q as JArray).Where(q => q != null && q.Count >= 2 && q.All(v => v.Type == JTokenType.Integer || v.Type == JTokenType.Float)).Select(q => new[] { (double)q[0], (double)q[1] }).ToList();
                if (pts == null || pts.Count < (kind == "stretch" ? 2 : 1) || pts.Count > 20) throw new ToolError($"Highway piece {i}: points is [[x,z]] for an interchange, and 2 to 20 of them for a stretch.");
                if (kind == "interchange") pts = pts.Take(1).ToList();
                string purpose = (Json.Str(o["purpose"]) ?? "").Trim(), brief = (Json.Str(o["brief"]) ?? "").Trim();
                if (purpose.Length == 0 || brief.Length == 0) throw new ToolError($"Highway piece {i}: purpose and brief are needed.");
                if (o["cost"]?.Type != JTokenType.Integer || (long)o["cost"] < 0 || (long)o["cost"] > MaxCost) throw new ToolError($"Highway piece {i}: cost is needed, the estimated city money (0 to {MaxCost}). Nothing was stored.");
                r.Add(new Area { highway = true, along = pts, points = Around(pts, kind == "interchange" ? 700 : 300), purpose = Cut(purpose, 60), brief = Cut(brief, 1500), zone = "", prefabs = new List<string>(), cost = (int)o["cost"] });
            }
            return r;
        }

        /// <summary>The convex outline that holds everything within d of the points.</summary>
        public static List<double[]> Around(List<double[]> pts, double d)
        {
            var all = pts.SelectMany(p => Enumerable.Range(0, 16).Select(k => new[] { p[0] + d * Math.Cos(k * Math.PI / 8), p[1] + d * Math.Sin(k * Math.PI / 8) })).OrderBy(p => p[0]).ThenBy(p => p[1]).ToList();
            var hull = new List<double[]>();
            foreach (var way in new[] { all, Enumerable.Reverse(all).ToList() })
            {
                int from = hull.Count;
                foreach (var p in way)
                {
                    while (hull.Count >= from + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 1e-6) hull.RemoveAt(hull.Count - 1);
                    hull.Add(p);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }

        private static int Total(Plan p) => p.roadsCost + p.areas.Where(x => x.state != "removed").Sum(x => x.cost);
        /// <summary>A helper's road would demolish a building outside its own area (AreaCheck in the game). Nothing was built.</summary>
        public static string ZonedOutside(double x, double z) => $"OutsideYourArea at {x:0},{z:0}: this road would demolish a building outside your area. Roads may replace zoned buildings only inside your own area of the plan: end the road before it, or go round it.";

        private static string Replaced(Plan p) => p.zonedGone == 0 ? "" : $" Its roads replaced {p.zonedGone} zoned building{(p.zonedGone == 1 ? "" : "s")}.";

        /// <summary>How much more Continue approves when the approved cost is used up.</summary>
        private static int More(Plan p) => Math.Max(1000, p.approved / 5);
        private static string OverText(Plan p) => $"The plan has used {p.spent} of the {p.approved} approved. Continue approves {More(p)} more.";

        // ---- the player's buttons ----

        /// <summary>Build all (all: the whole schedule) or Build next (one area). Also Continue after a pause.</summary>
        public static void Build(bool all)
        {
            Plan p;
            lock (s_Lock)
            {
                p = s_Plan;
                if (p == null || s_Jobs.Count > 0 || s_Roads != null || p.state == "roads" || p.state == "building" || p.state == "done" || p.state == "ended") return;
                if (Chat.Busy) { Chat.Note("Wait until the agent's reply ends, then build the plan."); return; }
                if (!Available) { Chat.Note(Unavailable); return; }
                if (p.city != City()) { EndLocked(p, "The plan was made in another city, so it was dropped."); return; }
                if (p.state == "proposed")
                {
                    if (!OfficeOpen()) { Chat.Note(OfficeWhy() + " The plan waits until it works."); return; }
                    p.approved = Total(p);
                    Interlocked.Increment(ref Contract.Signed); // the whole plan is one contract
                }
                else if (p.over) { int more = More(p); p.approved = Math.Max(p.approved, p.spent) + more; /* never less than was approved before */ p.over = false; Chat.Note($"Approved {more} more: up to {p.approved} in city money for this plan.", "cost"); }
                // Areas that waited for the player go again.
                foreach (var a in p.areas) if (a.state == "stopped") { a.state = "waiting"; a.retries = 0; a.note = null; a.emptyAgain = false; }
                foreach (var a in p.areas) if (a.state == "waiting") a.retries = 0;
                p.all = all;
                p.started = false;
                p.stopping = false;
                p.tired = false;
                p.held = false;
                p.limited = null;
                p.roadsNote = null;
                p.roadsTries = 0;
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
                if (a == null || a.state != "waiting" && a.state != "stopped" || s_Plan.state == "building" || s_Plan.state == "roads") return;
                a.state = "removed";
                if (s_Plan.areas.All(x => x.state == "removed")) EndLocked(s_Plan, "All areas were removed, so the plan ended.");
            }
            Chat.Touch();
        }

        /// <summary>Drops a plan that was not built, or ends one that is paused.</summary>
        public static void Drop()
        {
            lock (s_Lock) { if (s_Plan == null || s_Jobs.Count > 0 || s_Roads != null || s_Plan.state == "roads" || s_Plan.state == "building") return; EndLocked(s_Plan, null); }
        }

        /// <summary>Stop for one area: its helper ends, the others go on, and the area waits for the player.</summary>
        public static void StopArea(int n)
        {
            Job j;
            lock (s_Lock) j = s_Jobs.Values.FirstOrDefault(x => x.area != null && x.area.n == n && !x.stopped);
            if (j != null) StopJob(j);
        }

        /// <summary>The player pressed Stop: every job and the main roads end, nothing new starts, and the plan pauses when the last one has ended.</summary>
        public static void StopAll()
        {
            List<Job> all;
            lock (s_Lock)
            {
                if (s_Plan == null || s_Plan.state != "building" && s_Plan.state != "roads") return;
                s_Plan.stopping = true;
                all = s_Jobs.Values.ToList();
                foreach (var j in all) { j.stopped = true; if (j.stopAt == DateTime.MaxValue) j.stopAt = DateTime.UtcNow; }
                if (s_Roads != null) all.Add(s_Roads);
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
                if (p == null || s_Jobs.Count > 0 || s_Roads != null || p.state == "roads" || p.state == "building") return;
                var done = p.areas.Where(x => x.state == "done" || x.state == "failed" || x.state == "stopped" && x.finished > 0);
                a = n == 0 ? done.OrderByDescending(x => x.finished).FirstOrDefault() : done.FirstOrDefault(x => x.n == n);
                if (a == null) return;
                later = p.areas.Where(x => x != a && x.finished > a.finished && (x.state == "done" || x.state == "failed") && Near(x.points, a.points, Touch)).ToList();
            }
            try
            {
                var r = await Undo.Area(a.Tag(p.id));
                // An area built later beside it may have joined its roads: undo takes back only this area's own changes, so say where to look.
                string beside = later.Count == 0 ? "" : $" Area{(later.Count > 1 ? "s" : "")} {string.Join(", ", later.Select(x => x.n))} {(later.Count > 1 ? "were" : "was")} built later beside it and may have joined its roads: look there too.";
                Chat.Note((r.failed.Count == 0 ? $"Area {a.n} was undone ({r.undone.Count} changes)." : $"Area {a.n} could not be undone fully: {string.Join("; ", r.failed.Take(3))}") + beside, r.failed.Count == 0 ? "cost" : "error");
                // The area's state after its note: whoever sees it undone finds the note that says so, and where to look.
                lock (s_Lock) if (r.failed.Count == 0) { a.state = "undone"; a.note = null; } else a.note = "undo: " + string.Join("; ", r.failed.Take(3));
            }
            catch (ToolError e) { Chat.Note(e.Message); }
            Chat.Touch();
        }

        public static void UndoLast() => UndoArea(0);

        // ---- the build ----

        private static void Go(Plan p)
        {
            Job roads;
            lock (s_Lock)
            {
                if (s_Plan != p || p.state == "ended") return;
                if (p.roadsBuilt || p.roads.Count == 0 || p.areas.Any(x => x.highway && x.state == "waiting")) { p.state = "building"; Schedule(p); return; }
                p.state = "roads";
                // The mod's own job: no id, so nobody's calls can carry it. Stop and the time limit end it, also while a build waits for the player.
                roads = s_Roads = new Job { plan = p, who = "main roads" };
                Chat.Touch();
            }
            try { roads.cancel.CancelAfter(TimeSpan.FromSeconds(RoadsTimeout)); } catch (ArgumentOutOfRangeException) { }
            Chat.Note($"Plan: building {p.roads.Count} main road{(p.roads.Count == 1 ? "" : "s")}.", "cost");
            Task.Run(async () =>
            {
                string err;
                Work.Here = roads;
                Work.Token = roads.Token;
                try { err = BuildRoads == null ? "main roads cannot be built here" : await BuildRoads(p.roads); }
                catch (Exception e) { err = e.Message; }
                finally { Work.Here = null; Work.Token = default; }
                if (err == null && roads.Token.IsCancellationRequested) err = "stopped before all main roads were checked";
                if (err != null && roads.timedOut == false && roads.Token.IsCancellationRequested && !p.stopping) err = $"the main roads took longer than {RoadsTimeout / 60:0.#} minutes: {err}";
                lock (s_Lock)
                {
                    if (s_Roads == roads) s_Roads = null;
                    if (s_Plan != p || p.state == "ended") return;
                    p.roadsBuilt = true;
                    p.state = "building";
                    if (err != null)
                    {
                        // The planner's model mends them before any area starts: no area starts without its main roads.
                        p.roadsBroken = Cut(err, 1200);
                        p.roadsMissing = s_RoadNo.Matches(err).Cast<System.Text.RegularExpressions.Match>().Select(m => int.Parse(m.Groups[1].Value)).Where(n => n >= 1 && n <= p.roads.Count).ToList();
                        var later = s_RoadLater.Match(err);
                        if (later.Success) p.roadsMissing.AddRange(Enumerable.Range(int.Parse(later.Groups[1].Value), Math.Max(0, p.roads.Count - int.Parse(later.Groups[1].Value) + 1)));
                        p.roadsMissing = p.roadsMissing.Distinct().OrderBy(x => x).ToList();
                        if (p.roadsMissing.Count == 0) p.roadsMissing = Enumerable.Range(1, p.roads.Count).ToList();
                    }
                    if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: main roads {(err == null ? "built" : "not all built: " + err)}");
                    Schedule(p);
                }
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
        /// Starts as many jobs as helpers may run, mending first: never two areas that touch (within the look-only margin), in number order, so the
        /// first ones are apart and the rest fill in beside finished neighbours whose road ends they see. Build next starts one area. Under s_Lock.
        /// </summary>
        private static void Schedule(Plan p)
        {
            if (s_Plan != p || p.state != "building") return;
            var start = new List<Job>();
            bool blocked = p.stopping || p.tired || p.limited != null || p.over || p.held;
            // The highways first, one piece at a time: each joins what the one before it left. Then the main roads, then the areas.
            var piece = p.areas.FirstOrDefault(x => x.highway && x.state == "waiting");
            bool pieces = piece != null || p.areas.Any(x => x.highway && (x.state == "working" || x.state == "checking" || x.state == "mending"));
            if (!blocked && !pieces && !p.roadsBuilt && p.roads.Count > 0 && s_Jobs.Count == 0 && s_Roads == null && (p.all || !p.started)) { Go(p); return; }
            if (!blocked && !Available) { if (s_Jobs.Count == 0) Pause(p, "The agent was switched, so the plan paused. " + Unavailable + " Then press Continue."); return; }
            if (!blocked && p.roadsBroken != null)
            {
                // The main roads first: once to the planner's model, which sees what was built and mends it.
                if (s_Jobs.Count == 0 && p.roadsNote == null && !p.roadsChecking)
                {
                    var j = Start(p, null, true, "mending the main roads, planner");
                    j.problem = p.roadsBroken;
                    start.Add(j);
                }
            }
            else if (!blocked)
            {
                int cap = Math.Max(1, Math.Min(s_Cap, Models.HelperCount));
                var busy = p.areas.Where(x => x.state == "working" || x.state == "checking" || x.state == "mending").ToList();
                foreach (var a in p.areas.OrderBy(x => x.mend == null ? 1 : 0))
                {
                    if (s_Jobs.Count >= cap) break;
                    if (a.state != "waiting" || a.retryAt > DateTime.UtcNow) continue;
                    if (!p.all && p.started && a.retries == 0 && a.mend == null) continue; // Build next: one area, and what that area still needs
                    if (pieces && (a != piece || busy.Count > 0)) continue;
                    if (busy.Any(b => Near(b.points, a.points, Touch))) continue;
                    bool mend = a.mend != null;
                    a.state = mend ? "mending" : "working";
                    a.note = mend ? "being mended" : null;
                    a.action = "starting";
                    busy.Add(a);
                    p.started = true;
                    var j = Start(p, a, mend, mend ? $"mending area {a.n}, planner" : $"area {a.n} ({a.purpose}), helper {Models.Helper}");
                    j.problem = a.mend;
                    a.mend = null;
                    start.Add(j);
                }
            }
            if (s_Jobs.Count == 0 && start.Count == 0) Settle(p);
            Chat.Touch();
            if (start.Count == 0) return;
            Task.Run(() =>
            {
                foreach (var j in start)
                {
                    var a = j.area;
                    if (a == null) { Chat.SendJob(j.id, "Mending the main roads", MendRoads(p, j.problem), true, 0); continue; }
                    string wait = null;
                    try { if (a.highway && a.along.Count == 1) wait = NotYet?.Invoke(a); } catch (Exception e) { Mod.log.Warn("plan highway: " + e.Message); }
                    if (wait != null) { JobEnded(j.id, "error: " + wait); continue; }
                    string text = Brief(p, a); // outside the lock: the contents come from the main thread
                    if (j.planner) Chat.SendJob(j.id, $"{(a.highway ? "Highway piece" : "Area")} {a.n}: mending", $"[From the mod, not the player:] {(a.highway ? "Highway piece" : "Area")} {a.n} of the plan ({a.purpose}) did not pass the mod's check: {j.problem}\nMend {(a.highway ? "it" : "it inside the area")}, then end your reply in one line.\n" + text, true, a.n);
                    else Chat.SendJob(j.id, $"{(a.highway ? "Highway piece" : "Area")} {a.n}: {a.purpose}", text, false, a.n);
                }
            });
        }

        private static readonly System.Text.RegularExpressions.Regex s_RoadNo = new System.Text.RegularExpressions.Regex(@"main road (\d+):"), s_RoadLater = new System.Text.RegularExpressions.Regex(@"main road (\d+) and later not tried");

        /// <summary>The planner's job for main roads that are missing: what went wrong, and the roads as planned, so that it needs nothing from its memory.</summary>
        private static string MendRoads(Plan p, string problem)
        {
            JArray planned;
            lock (s_Lock) planned = new JArray(p.roadsMissing.Select(n => new JObject { ["main_road"] = n, ["as_planned"] = p.roads[n - 1].DeepClone() }));
            string list = planned.ToString(Formatting.None);
            if (list.Length > 6000) list = list.Substring(0, 6000) + "...";
            return "[From the mod, not the player:] These main roads of the plan are not in the city: " + problem + "\n"
                + MendText + "\n"
                + "The missing main roads, as planned (points are x,z): " + list;
        }

        /// <summary>The planner's model ended mending the main roads: the game looks whether they are there now. Only then do the areas start.</summary>
        private static async Task RoadsAfterMend(Plan p, Job j)
        {
            List<int> missing; JArray roads;
            lock (s_Lock) { missing = p.roadsMissing.ToList(); roads = p.roads; }
            string still;
            try { still = RoadsCheck != null ? await RoadsCheck(roads, missing) : j.changed > 0 ? null : "nothing was built"; }
            catch (Exception e) { still = "the mod could not look: " + e.Message; }
            lock (s_Lock)
            {
                p.roadsChecking = false;
                if (s_Plan != p || p.state == "ended") return;
                if (still == null)
                {
                    p.roadsBroken = null;
                    p.roadsMissing.Clear();
                    if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: main roads mended");
                }
                else
                {
                    p.roadsTries++;
                    p.roadsBroken = Cut((j.changed == 0 ? "The last try built nothing. " : "") + "Still missing: " + still, 1200);
                    if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: main roads still missing after try {p.roadsTries}: {Cut(still, 300)}");
                    if (p.roadsTries >= RoadTries)
                        p.roadsNote = $"The main roads are still not all there after {p.roadsTries} tries: {Cut(still, 300)}.";
                }
                Schedule(p);
            }
        }

        /// <summary>Nothing runs any more: the plan is done, or waits for the player. Under s_Lock.</summary>
        private static void Settle(Plan p)
        {
            if (s_Plan != p || p.state != "building" || s_Jobs.Count > 0 || s_Roads != null || p.roadsChecking) return;
            if (p.areas.Any(x => x.state == "checking")) return; // its check goes on, and schedules again
            var waiting = p.areas.Where(x => x.state == "waiting").ToList();
            var needs = p.areas.Where(x => x.state == "stopped" || x.state == "failed").ToList();
            Pairing.ResumeWork(); // after Stop, calls may run again
            if (p.limited != null) { Pause(p, p.limited); return; }
            if (p.stopping) { Pause(p, "Stopped. Finished areas stay. Continue goes on with the rest."); return; }
            if (p.tired) { Pause(p, "The AI service stayed busy, so the plan paused. Wait a little, or choose fewer helpers at once, then press Continue."); return; }
            if (p.over) { Pause(p, OverText(p)); return; }
            if (p.held)
            {
                var bad = p.areas.LastOrDefault(x => x.highway && (x.state == "failed" || x.state == "stopped"));
                Pause(p, $"Highway piece {bad?.n} needs you: see the list. Nothing more is built on it until you press Continue; Undo takes the piece back.");
                return;
            }
            if (p.roadsBroken != null) { Pause(p, (p.roadsNote ?? "The main roads are not all built.") + " No area starts without its main roads. Continue lets the planner's model try again, also after you built them yourself; End keeps what was built."); return; }
            // A retry is due: the plan keeps running, and the watch starts it at its time.
            if (waiting.Any(x => x.retries > 0 && x.retries < MaxRetries)) return;
            if (waiting.Count > 0 && !p.all)
            {
                Pause(p, needs.Count > 0 ? $"Area {string.Join(", ", needs.Select(x => x.n))} needs you: see the list. Build next or Continue goes on." : null);
                return;
            }
            if (waiting.Count > 0) return;
            if (needs.Count > 0) { Pause(p, $"All areas ran. Area{(needs.Count > 1 ? "s" : "")} {string.Join(", ", needs.Select(x => x.n))} need{(needs.Count > 1 ? "" : "s")} you: see the list. Continue tries the stopped ones again, Undo takes one back."); return; }
            p.state = "done";
            Undo.Keep = null;
            Chat.Note($"The plan is built: {p.areas.Count(x => x.state == "done")} of {p.areas.Count(x => x.state != "removed")} areas, {p.spent} in city money." + Replaced(p), "cost");
            var lacks = p.areas.Where(x => x.later && x.state == "done" && x.note != null && x.note.StartsWith("the city")).Select(x => x.note).Distinct().ToList();
            if (lacks.Count > 0) Chat.Note("Still missing: " + string.Join("; ", lacks) + ". Nothing was mended for that. The areas are checked again when it does.", "cost");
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
            if (a.highway) return PieceBrief(p, a);
            object contents = null;
            var was = Work.Here;
            Work.Here = new Job { plan = p, area = a }; // "selection" means this area while its contents are read
            object joins = null;
            try { contents = Contents?.Invoke(a); joins = Joins?.Invoke(a); } catch (Exception e) { Mod.log.Warn("plan contents: " + e.Message); }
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
            if (joins != null) job["join"] = JToken.FromObject(joins);
            if (contents != null) job["contents"] = JToken.FromObject(contents);
            return AreaText + Guides.ForArea()
                + job.ToString(Formatting.None);
        }

        // What a helper is told before its job. The window shows these too, see Guides.Fixed.
        internal const string AreaText = "[You build one area of a bigger plan. Only this area is yours: changes outside are refused, except a road that crosses the edge to end on an existing junction, road or road end up to 50 m past it. " +
            "The contents include a 50 m margin. \"join\" lists the open road ends and junctions there, and the main road ends in the area: join every one that your streets meet or line up with, with a street that ends on it (its id as the point's entity). Continue a main road that ends in your area with the same road type to your next junction. Leave no street ending just short of another road. " +
            "Other helpers build at the same time, never next to you. Zone only inside the area. Demolish only what you built yourself, never the plan's main roads. " +
            "Build what the brief asks and check that your roads join: the mod checks it too. End your reply in one or two lines.]\n";
        internal static string PieceText => "[You build one piece of a bigger highway plan: an interchange or a stretch. Only this piece is yours. Earlier pieces are built and checked, later ones are not built yet: leave the ends for them open. " +
            "An interchange on an existing highway: one call of place_interchange with the highway segment and t from there_now. It makes one to measure for that spot. If it is refused, follow its reason. " +
            "A stretch: one call of build_highway, not as a dry run, with its few points. Start it at the open ends that are there, given as [x,z] or ids, and end it at a free place unless the brief joins it to something that stands. Give interchanges_at only for junctions the brief names. If your line does not fit, the mod builds the nearest one: read changed. The mod makes the bends, the heights and straight parts for later interchanges; do not work them out. " +
            "Avoid weaving where you can. Every road that crosses the highway goes over or under it. The mod checks that no highway ends stop short of each other and no traffic runs head-on. " +
            "Look around no more than you need. End your reply in one line.]\n";
        internal const string MendText = "Build each now with build_road, around what is in the way, joined to the roads that are there. The mod checks them, and no area starts before they exist. " +
            "End your reply in one line: what you built, and anything you could not build and why.";

        /// <summary>One interchange or stretch: what it is, what is there, and the whole plan in a sentence. Nothing else, so its memory stays short.</summary>
        private static string PieceBrief(Plan p, Area a)
        {
            object there = null;
            try { there = Highways?.Invoke(a); } catch (Exception e) { Mod.log.Warn("plan highways: " + e.Message); }
            var job = new JObject
            {
                ["piece"] = a.n, ["purpose"] = a.purpose, ["brief"] = a.brief,
                ["points"] = new JArray(a.along.Select(q => new JArray(Math.Round(q[0], 1), Math.Round(q[1], 1)))),
            };
            if (p.request != "") job["whole_plan"] = p.request;
            lock (s_Lock)
            {
                var next = p.areas.Where(x => x.highway && x.n > a.n && x.state == "waiting").Take(2).Select(x => $"{x.n}: {x.purpose}").ToArray();
                if (next.Length > 0) job["built_after_this"] = new JArray(next);
            }
            if (there != null) job["there_now"] = JToken.FromObject(there);
            return PieceText
                + job.ToString(Formatting.None);
        }

        // ---- events from the app ----

        private static readonly System.Text.RegularExpressions.Regex s_Limit = new System.Text.RegularExpressions.Regex(@"hit your (session |usage |weekly |opus |sonnet )?limit|session limit|usage limit|out of extra usage", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex s_Resets = new System.Text.RegularExpressions.Regex(@"resets?\s+[^·\n\.\]]{1,60}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// A job's conversation ended. how: done, stopped, error: ... retry: the AI service was busy. limit: the Claude plan's limit was reached,
        /// so the plan pauses at once and its areas wait, rather than each needing the player.
        /// </summary>
        public static void JobEnded(string id, string how, bool retry = false, bool limit = false)
        {
            Job j; Plan p; Area a;
            var stop = new List<Job>();
            lock (s_Lock)
            {
                if (id == null || !s_Jobs.TryGetValue(id, out j)) return;
                s_Jobs.Remove(id);
                p = j.plan; a = j.area;
                how = how ?? "error";
                bool done = how == "done";
                if (j.timedOut) { how = "error: no progress"; done = retry = limit = false; }
                else if (!done && !limit && s_Limit.IsMatch(how)) { limit = true; retry = false; } // also from an older app
                Log(j, how);
                // Its late calls end, and new ones are refused, as its id is gone. Work that it left queued may finish when it ended well.
                if (done && !j.stopped && j.kept.Count > 0) j.finishing = true;
                else try { j.cancel.Cancel(); } catch (ObjectDisposedException) { }
                if (s_Plan != p || p.state == "ended") return;
                if (limit && p.limited == null)
                {
                    var r = s_Resets.Match(how);
                    p.limited = "Your Claude plan's usage limit was reached" + (r.Success ? $" ({r.Value.Trim()})" : "") + ", so the plan paused. Finished areas stay. Continue goes on when the limit allows it.";
                    foreach (var o in s_Jobs.Values) if (!o.stopped) { o.toWaiting = true; stop.Add(o); }
                }
                if (a == null)
                {
                    // The planner mended the main roads: the game looks whether they are there, and only then do the areas follow.
                    // Otherwise the plan pauses, and Continue tries again.
                    if (done && !j.costRefused) { p.roadsChecking = true; Task.Run(() => RoadsAfterMend(p, j)); }
                    else if (!p.stopping && p.limited == null && !p.over) p.roadsNote = retry ? "The AI service was busy while the main roads were mended." : "The main roads could not be mended: " + Cut(how.StartsWith("error: ") ? how.Substring(7) : how, 200) + ".";
                    Schedule(p);
                }
                else
                {
                    a.action = "";
                    if (j.costRefused || (j.toWaiting || p.limited != null) && !done)
                    {
                        // Not finished, through no fault of its own: the area waits, and Continue starts it again.
                        a.state = "waiting";
                        a.note = j.costRefused ? "the approved cost ran out before it was finished" : "waits until the Claude plan's limit allows it";
                        if (j.planner) a.mend = j.problem;
                        Schedule(p);
                    }
                    else if (!done)
                    {
                        if (retry && !p.stopping && a.retries < MaxRetries)
                        {
                            // Fewer at once, and this area again after a wait.
                            a.retries++;
                            a.state = "waiting";
                            a.retryAt = DateTime.UtcNow.AddSeconds(RetryWait * a.retries);
                            a.note = "the AI service is busy: it tries again soon";
                            if (j.planner) a.mend = j.problem;
                            s_Cap = Math.Max(1, Math.Min(s_Cap, s_Jobs.Count + 1) - 1);
                            Chat.Touch();
                            if (s_Jobs.Count == 0) Settle(p);
                        }
                        else
                        {
                            a.state = "stopped";
                            if (a.highway) p.held = true;
                            a.finished = ++s_Finished;
                            a.note = j.timedOut ? $"no progress for {HelperTimeout / 60:0.#} minutes" : retry ? "the AI service stayed busy" : how == "stopped" || how.StartsWith("error: Stopped") ? "stopped" : Cut(how.StartsWith("error: ") ? how.Substring(7) : how, 200);
                            if (retry) { a.retries = MaxRetries; p.tired = true; }
                            Schedule(p); // the others go on; this one waits for the player at the end
                        }
                    }
                    else if (EmptyFails && j.changed == 0 && !j.finishing)
                    {
                        // It ended without changing anything: one new helper (or the mending again), then the player.
                        a.note = j.planner ? "the mending changed nothing" : "its helper changed nothing";
                        if (!a.emptyAgain && !p.stopping)
                        {
                            a.emptyAgain = true;
                            a.state = "waiting";
                            a.note += ": it tries again";
                            if (j.planner) a.mend = j.problem;
                            // Another light model would run into the same thing (R's network run): a highway piece goes to the planner's model, with the reason.
                            else if (a.highway) { a.mend = "nothing was built. " + (j.lastRefusal != null ? "The last refusal: " + j.lastRefusal : "The helper did not try, or only did a dry run."); a.note = "its helper changed nothing: the planner's model tries"; }
                        }
                        // stopped, not failed: Continue tries this piece again before the ones that need it.
                        else if (a.highway) { a.state = "stopped"; a.finished = ++s_Finished; p.held = true; if (j.lastRefusal != null) a.note = Cut("nothing was built: " + j.lastRefusal, 300); }
                        else { a.state = "failed"; a.finished = ++s_Finished; }
                        if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: area {a.n}: {a.note}");
                        Schedule(p);
                    }
                    else
                    {
                        a.state = "checking";
                        Chat.Touch();
                        a = null; // checked below, outside the lock
                    }
                }
            }
            foreach (var o in stop) StopJob(o);
            if (j.area != null && j.area.state == "checking" && a == null) Task.Run(() => Check(p, j.area, j));
        }

        private static async Task Check(Plan p, Area a, Job j)
        {
            // Building work that the helper left queued is part of its area: it finishes (or fails) before the check.
            Task[] kept;
            lock (s_Lock) kept = j.kept.ToArray();
            if (kept.Length > 0) await Task.WhenAny(Task.WhenAll(kept), Task.Delay(TimeSpan.FromSeconds(HelperTimeout)));
            lock (s_Lock) j.finishing = false;
            try { j.cancel.Cancel(); } catch (ObjectDisposedException) { }
            string problem = null;
            List<string> made;
            lock (s_Lock) made = p.made.ToList();
            if (!j.costRefused)
            {
                try { problem = Verify == null ? null : await Verify(a, made); }
                catch (Exception e) { problem = "the mod's check of this area failed: " + e.Message; Mod.log.Warn("plan check: " + e.Message); } // not passed: nobody looked
                if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: area {a.n} check: {(problem == null ? "passed" : problem == "" ? "waits for the game to run" : problem)}");
            }
            lock (s_Lock)
            {
                if (s_Plan != p || p.state == "ended") return;
                if (j.costRefused)
                {
                    a.state = "waiting";
                    a.note = "the approved cost ran out before it was finished";
                    if (j.planner) a.mend = j.problem;
                }
                else
                {
                    if (StillOpen(a, problem)) { problem = null; if (!p.looking) { p.looking = true; Task.Run(() => Later(p)); } }
                    if (problem != null && !a.repaired && !p.stopping && Available)
                    {
                        // Once to the planner's model: it waits for a place among the helpers, as any job.
                        a.repaired = true;
                        a.retries = 0;
                        a.state = "waiting";
                        a.mend = Cut(problem, 600);
                        a.note = "to be mended";
                    }
                    else
                    {
                        a.state = problem == null ? "done" : "failed";
                        a.finished = ++s_Finished;
                        if (problem != null) { a.note = Cut(problem, 300); if (a.highway) p.held = true; }
                    }
                }
                Schedule(p);
            }
        }

        /// <summary>Whether power and water of an area are still open after a look, with the note that says why. Under s_Lock.</summary>
        private static bool StillOpen(Area a, string problem)
        {
            a.later = problem != null && (problem == "" || problem.StartsWith(CityWide));
            if (a.later) a.note = problem == "" ? "power and water are checked when the game runs" : problem.Substring(CityWide.Length);
            return a.later;
        }

        /// <summary>Looks again at finished areas whose power and water were still open, until all are known or the plan is gone.</summary>
        private static async Task Later(Plan p)
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(LaterWait));
                List<Area> open;
                List<string> made;
                lock (s_Lock)
                {
                    open = s_Plan != p || p.state == "ended" ? new List<Area>() : p.areas.Where(x => x.later && x.state == "done").ToList();
                    if (open.Count == 0) { p.looking = false; return; }
                    made = p.made.ToList();
                }
                foreach (var a in open)
                {
                    string problem;
                    try { problem = Connected == null ? null : await Connected(a, made); }
                    catch (Exception e) { Mod.log.Warn("plan check, later: " + e.Message); continue; }
                    lock (s_Lock)
                    {
                        if (s_Plan != p || p.state == "ended") break;
                        if (a.state != "done" || !a.later || StillOpen(a, problem)) continue;
                        if (Mod.Diagnostics) Mod.log.Info($"Plan {p.id}: area {a.n} later check: {problem ?? "passed"}");
                        a.note = problem == null ? null : Cut(problem, 300);
                        if (problem != null && p.state == "building" && !a.repaired && !p.stopping && Available)
                        {
                            a.repaired = true;
                            a.retries = 0;
                            a.state = "waiting";
                            a.mend = Cut(problem, 600);
                            a.note = "to be mended";
                            Schedule(p);
                        }
                        else if (problem != null) Chat.Note($"Area {a.n} of the plan: {a.note}", "cost");
                        Chat.Touch();
                    }
                }
            }
        }

        /// <summary>The chat's reply ended: when it proposed a plan, the planner's share goes in the diagnostics log, so whole plans can be compared.</summary>
        public static void PlannerEnded(string how, string model, long tin, long cached, long tout)
        {
            if (!Mod.Diagnostics) return;
            lock (s_Lock)
            {
                var p = s_Plan;
                if (p == null || p.planLogged || p.state != "proposed") return;
                p.planLogged = true;
                Mod.log.Info($"Plan {p.id}: planner {model} {how}, {p.areas.Count} areas, {p.roads.Count} main roads, about {Total(p)}, tokens in {tin} (cached {cached}) out {tout}");
            }
        }

        /// <summary>The app was disconnected: every job ends, the plan ends.</summary>
        public static void Ended(string how)
        {
            if (how != "disconnected") return;
            lock (s_Lock) if (s_Plan != null && s_Plan.state != "ended" && s_Plan.state != "proposed") EndLocked(s_Plan, "The app was disconnected, so the plan ended. Finished areas stay.");
        }

        // ---- building, from the game ----

        /// <summary>
        /// Before a change of a job is applied (main thread, one change at a time): its cost must fit in what the player approved for the plan, together
        /// with what all its jobs spent: helpers, mending and the main roads alike. So two helpers cannot spend more together than one alone. Error text or null.
        /// </summary>
        public static string Reserve(object job, int cost)
        {
            if (!(job is Job j)) return null;
            lock (s_Lock)
            {
                var p = j.plan;
                if (s_Plan != p || p.state != "roads" && p.state != "building") return "The plan is not being built now. Nothing was built.";
                if (j.id != null && (!s_Jobs.ContainsKey(j.id) && !j.finishing || j.stopped)) return "This job of the plan has ended. Nothing was built.";
                if (j.id == null && j.Token.IsCancellationRequested) return "The main roads were stopped. Nothing was built.";
                if ((long)p.spent + Math.Max(0, cost) > p.approved)
                {
                    p.over = true;
                    j.costRefused = true;
                    return $"The plan's approved city cost ({p.approved}, {p.spent} spent) would be passed. Nothing was built. End your reply: the player approves more with Continue.";
                }
            }
            return null;
        }

        /// <summary>A change was applied (on the main thread): its cost and what it made.</summary>
        public static void Applied(object job, int cost, IEnumerable<string> created, int zonedGone = 0)
        {
            if (!(job is Job j)) return; // not a change of the plan
            lock (s_Lock)
            {
                var p = j.plan;
                if (p != s_Plan || p.state != "roads" && p.state != "building") return;
                p.spent += Math.Max(0, cost);
                p.zonedGone += Math.Max(0, zonedGone);
                foreach (var c in created) { p.made.Add(c); if (j.area == null) p.roadIds.Add(c); }
                if (p.spent > p.approved) p.over = true;
            }
        }

        /// <summary>The main roads one at a time with the build tool, so that Stop and the time limit end them between roads, and each road's answer is read. Error text or null.</summary>
        public static async Task<string> RoadsByTool(JArray roads)
        {
            var tool = Mcp.Find(RoadTool);
            if (tool == null) return RoadTool + " is missing";
            // Every road that can be built is built: one in the way does not hold up the others. The failed ones are listed with their reason.
            int built = 0, n = 0;
            var failed = new List<string>();
            foreach (var r in roads)
            {
                n++;
                if (Work.Token.IsCancellationRequested) return string.Join("; ", failed.Concat(new[] { "Stopped" })) + $" (main roads built: {built} of {roads.Count}; main road {n} and later not tried)";
                var args = r.DeepClone() as JObject ?? new JObject();
                string bad;
                try
                {
                    Mcp.Known(tool, args);
                    var result = await tool.run(args);
                    bad = Failed(result == null ? null : JToken.FromObject(result, JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore })));
                }
                catch (ToolError e) { bad = e.Message; }
                catch (OperationCanceledException) { return string.Join("; ", failed.Concat(new[] { "Stopped" })) + $" (main roads built: {built} of {roads.Count}; main road {n} and later not tried)"; }
                if (bad != null) failed.Add($"main road {n}: {Cut(bad, 300)}");
                else built++;
            }
            return failed.Count == 0 ? null : string.Join("; ", failed) + $" (main roads built: {built} of {roads.Count})";
        }

        /// <summary>What went wrong in a tool's answer: ok false, errors, failed or error, also in the steps of do_steps. Null when it worked.</summary>
        private static string Failed(JToken t)
        {
            if (!(t is JObject o)) return null;
            var errors = (o["errors"] as JArray)?.Select(x => x.ToString()).Take(5).ToList();
            if (o["ok"]?.Type == JTokenType.Boolean && !(bool)o["ok"]) return errors != null && errors.Count > 0 ? string.Join("; ", errors) : "not built";
            if (o["error"] != null) return o["error"].ToString();
            if (o["failed"] != null) return "step " + o["failed"] + " failed";
            foreach (var d in (o["done"] as JArray) ?? new JArray()) { var b = Failed(d?["result"]); if (b != null) return b; }
            return null;
        }

        // ---- calls ----

        /// <summary>Refuses what a job of the plan or another program may not do. Null when allowed.</summary>
        public static string Refuse(string tool, bool writes, JObject args, Caller who)
        {
            bool chat = who != null && who.chat;
            if (tool == "propose_plan")
            {
                if (Available && Models.HelpersOff) return "The player turned the helpers off, so there are no plans now. Build it yourself, with the building tools.";
                if (!Available) return Unavailable;
                if (!chat) return "Only the agent of the game's chat can propose a plan.";
            }
            var j = Find(who);
            // A job id that does not run (ended, stopped, made up): nothing, whatever the plan does now.
            if (chat && !string.IsNullOrEmpty(who.job) && j == null) return "This call comes from a job of the plan that has ended. Nothing was done. End your reply.";
            Plan p;
            bool running;
            lock (s_Lock) { p = s_Plan; running = p != null && (p.state == "roads" || p.state == "building" || s_Jobs.Count > 0 || s_Roads != null); }
            bool dry = args?["dry_run"]?.Type == JTokenType.Boolean && (bool)args["dry_run"];
            if (j == null)
            {
                if (!running) return null;
                if (tool == "propose_plan") return "A plan is being built. Wait until it ends.";
                if (!chat && writes && !dry) return "A split build is running in the game. Other programs can only look until it ends or the player presses Stop. Nothing was done.";
                if (chat && writes && !dry) return "This call comes from a job of the plan that has ended. Nothing was done. End your reply.";
                return null;
            }
            // Helpers and the planner's mending alike: the building tools, the plan's cost, its demolition list.
            if (!HelperTools.Contains(tool)) return j.area == null ? $"{tool} is not for mending the main roads. Use the building tools: build, reroute or demolish only what this plan built or lists for demolition." : $"{tool} is not for the jobs of a plan. Use the building tools for your area only.";
            // They take existing highway away, so they are for the pieces that the player approved as such.
            if ((tool == "place_interchange" || tool == "build_highway" || tool == "road_calculator") && j.area != null && !j.area.highway) return $"{tool} is only for the plan's highway pieces. Join the roads that are there.";
            lock (s_Lock) if (writes && !dry && p.over) { j.costRefused = true; return $"The plan's approved city cost ({p.approved}) is used up. Nothing more is built until the player approves more. End your reply."; }
            string bad = Removes(tool, args, p, j);
            if (bad != null) return bad;
            // The steps of do_steps are held to the same rules as the tools themselves.
            if (tool == "do_steps")
                foreach (var x in (args?["steps"] as JArray) ?? new JArray())
                {
                    string name = Json.Str((x as JObject)?["tool"]) ?? "";
                    if (!HelperTools.Contains(name) || name == "do_steps") return $"{name} is not for the jobs of a plan. Nothing was done.";
                    if ((bad = Removes(name, (x as JObject)?["args"] as JObject, p, j)) != null) return bad;
                }
            return null;
        }

        /// <summary>Demolishing or changing roads: only what this plan built or lists for demolition, and helpers keep the main roads. Null when allowed.</summary>
        private static string Removes(string tool, JObject args, Plan p, Job j)
        {
            if (tool != "bulldoze" && tool != "replace_road") return null;
            var ids = new List<string>();
            if (args?["id"] != null) ids.Add(Json.Str(args["id"]) ?? "");
            foreach (var x in (args?["ids"] as JArray) ?? new JArray()) ids.Add(Json.Str(x) ?? "");
            lock (s_Lock)
                foreach (var id in ids)
                {
                    if (!p.made.Contains(id) && !p.demolish.Contains(id))
                        return tool == "bulldoze" ? $"{id} was there before this plan and is not on its demolition list. Jobs of the plan demolish only what this plan built. Nothing was demolished."
                            : $"{id} was there before this plan and is not on its demolition list. Jobs of the plan change only roads this plan built. Nothing was changed.";
                    if (j.area != null && p.roadIds.Contains(id) && !p.demolish.Contains(id)) return $"{id} is one of the plan's main roads. Helpers do not demolish or change them. Nothing was done.";
                }
            return null;
        }

        /// <summary>
        /// build_highway with replace_highway: the ramp's extra lane rebuilds segments of the highway, which the tool knows only once it has
        /// worked out the ramp. In a job of a plan, the same rule as for replace_road: only what this plan built or lists for demolition,
        /// and helpers keep the main roads. Null when allowed, and outside a plan, where the tool's own question to the player counts.
        /// </summary>
        /// <summary>A helper of an area is held to the player's selection too, when Stay inside is on: its road may pass its area's edge to join a road, never the selection's.</summary>
        public static bool KeptInSelection(object job, bool stay, bool selected) => job is Job j && j.area != null && stay && selected;

        public static string Replaces(object job, IEnumerable<string> ids, string what = "This ramp")
        {
            if (!(job is Job j) || j.plan == null) return null;
            var p = j.plan;
            lock (s_Lock)
            {
                var before = ids.Where(id => !p.made.Contains(id) && !p.demolish.Contains(id)).ToList();
                if (before.Count > 0)
                    return $"Nothing was built. {what} would rebuild {before.Count} highway segment{(before.Count == 1 ? "" : "s")} that {(before.Count == 1 ? "was" : "were")} there before this plan and {(before.Count == 1 ? "is" : "are")} not on its demolition list ({string.Join(", ", before.Take(6))}{(before.Count > 6 ? ", …" : "")}). replace_highway does not change that: jobs of the plan change only roads this plan built. Let the ramp leave or join a segment this plan built, or end your reply and say so.";
                if (j.area != null)
                {
                    var main = ids.Where(id => p.roadIds.Contains(id) && !p.demolish.Contains(id)).ToList();
                    if (main.Count > 0) return $"Nothing was built. This ramp would rebuild {string.Join(", ", main.Take(6))}, the plan's main roads. Helpers do not change them.";
                }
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
            if (s_Roads != null) { try { s_Roads.cancel.Cancel(); } catch (ObjectDisposedException) { } s_Roads = null; }
            bool app = Chat.Connected;
            foreach (var j in jobs) { try { j.cancel.Cancel(); } catch (ObjectDisposedException) { } if (app) Chat.StopJob(j.id); }
            Undo.Keep = null;
            if (s_Plan == p) s_Plan = null;
            Chat.PlanBusy(false);
            if (why != null || p.zonedGone > 0) Chat.Note(((why ?? "The plan ended.") + Replaced(p)).Trim(), "cost");
            Chat.Touch();
        }

        /// <summary>For the chat window and the map: the plan, or null.</summary>
        /// <summary>The ids of what the main roads made, for the game's check.</summary>
        public static List<string> MainRoadIds() { lock (s_Lock) return s_Plan == null ? new List<string>() : s_Plan.roadIds.ToList(); }

        /// <summary>The outlines of the plan's areas, for the game's check.</summary>
        public static List<List<double[]>> AreaOutlines() { lock (s_Lock) return s_Plan == null ? new List<List<double[]>>() : s_Plan.areas.Where(x => x.state != "removed" && !x.highway).Select(x => x.points).ToList(); }

        public static object Snapshot()
        {
            lock (s_Lock)
            {
                var p = s_Plan;
                if (p == null) return null;
                return new
                {
                    p.id, p.state, note = p.note, total = Total(p), p.spent, p.approved, over = p.over, zoned_buildings_replaced = p.zonedGone, roads = p.roads.Count, roadsBuilt = p.roadsBuilt,
                    demolish = p.demolish.Count, running = s_Jobs.Count,
                    areas = p.areas.Select(x => new { x.n, x.highway, x.purpose, x.cost, x.state, x.note, x.action }).ToArray(),
                };
            }
        }

        /// <summary>For the planner's model (get_plan): the open plan with its coordinates, so that a fresh conversation can go on with it.</summary>
        public static object Describe()
        {
            lock (s_Lock)
            {
                var p = s_Plan;
                if (p == null || p.state == "done" || p.state == "ended") return new { plan = (object)null, note = "There is no open plan." };
                var missing = p.roadsBroken != null ? p.roadsMissing : new List<int>();
                return new
                {
                    p.id, p.state, note = p.note, summary = p.request, total = Total(p), p.spent, p.approved,
                    main_roads = p.roads.Select((r, i) => new { n = i + 1, built = p.roadsBuilt && !missing.Contains(i + 1), as_planned = r }).ToArray(),
                    main_roads_problem = p.roadsBroken,
                    highways = p.areas.Where(x => x.highway && x.state != "removed").Select(x => new { x.n, x.purpose, x.brief, x.state, x.note, points = x.along }).ToArray(),
                    areas = p.areas.Where(x => !x.highway && x.state != "removed").Select(x => new { x.n, x.purpose, x.state, x.note, x.zone, outline = x.points.Select(q => new[] { Math.Round(q[0]), Math.Round(q[1]) }).ToArray() }).ToArray(),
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
