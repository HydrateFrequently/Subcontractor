using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// The Instachange mod works out interchanges and gives them back as finished roads, which this mod previews, builds and undoes. Everything that
    /// is said between the two is here; what it means is in docs/interface.md of github.com/HydrateFrequently/Instachange. It is looked up while the game runs
    /// and is no build reference, because the game does not load a mod whose reference is missing, and then nobody could tell the player what is
    /// missing. No game types, so it can be tested outside the game (tests/InstachangeTest.cs).
    /// </summary>
    internal static class Instachange
    {
        /// <summary>The version of the interface that this was written for. Another one counts as missing.</summary>
        private const int kVersion = 1;
        private const string kMissing = "Subcontractor needs the Instachange mod, which works out its interchanges, and it is not turned on. Add Instachange from Paradox Mods in the game's mod list, then start the game again.",
            kOther = "This version of the Instachange mod does not work together with this version of Subcontractor. Update both mods, then start the game again.";
        private static readonly TimeSpan s_Again = TimeSpan.FromSeconds(5);
        /// <summary>
        /// How long it is waited for beyond the seconds of the question: it may first have to end a search for the player's own tool, and reads the city.
        /// Then, and after Stop, how long it has to give back what it found. A mod that hangs must not hold up the agent or the Stop button.
        /// </summary>
        internal static TimeSpan Margin = TimeSpan.FromSeconds(60), Grace = TimeSpan.FromSeconds(3);

        private static readonly object s_Lock = new object();
        private static Func<string, string> s_Describe;
        private static Func<string, Action<string>, CancellationToken, Task<string>> s_Solve;
        private static string s_Problem;
        private static DateTime s_Looked;

        /// <summary>Why Instachange cannot be used, for the player, or null when it can.</summary>
        public static string Problem { get { Look(); lock (s_Lock) return s_Solve != null ? null : s_Problem; } }

        private static void Look()
        {
            lock (s_Lock)
            {
                // The game loads the mods one after the other, so one that is not there yet can still come.
                if (s_Solve != null || DateTime.UtcNow - s_Looked < s_Again) return;
                s_Looked = DateTime.UtcNow;
                var mod = AppDomain.CurrentDomain.GetAssemblies().LastOrDefault(x => x.GetName().Name == "Instachange");
                if (mod == null) { s_Problem = kMissing; return; }
                try
                {
                    var api = mod.GetType("Instachange.Api", true);
                    int version = (int)api.GetProperty("Version").GetValue(null);
                    if (version != kVersion) throw new NotSupportedException("its interface has version " + version);
                    s_Describe = (Func<string, string>)Delegate.CreateDelegate(typeof(Func<string, string>), api.GetMethod("Describe", new[] { typeof(string) }));
                    s_Solve = (Func<string, Action<string>, CancellationToken, Task<string>>)Delegate.CreateDelegate(typeof(Func<string, Action<string>, CancellationToken, Task<string>>), api.GetMethod("Solve", new[] { typeof(string), typeof(Action<string>), typeof(CancellationToken) }));
                }
                catch (Exception e)
                {
                    if (s_Problem != kOther) Mod.log.Warn("Instachange is not as expected: " + ((e as TargetInvocationException)?.InnerException ?? e).Message);
                    s_Problem = kOther;
                }
            }
        }

        // ---- what it answers ----

        public sealed class Answer
        {
            public bool ok, stopped;
            public List<Plan> plans = new List<Plan>();
            public List<Reason> refused = new List<Reason>(), problems = new List<Reason>();
            /// <summary>Types on which the solver itself broke.</summary>
            public JArray faults;
            /// <summary>Only with diagnostics: the place and the question as text, which Instachange can read again outside the game.</summary>
            [JsonProperty("case")] public string replay;

            /// <summary>Why there is no plan, a sentence for each type or problem.</summary>
            public List<string> Why => problems.Select(x => x.text).Concat(refused.Select(x => x.type == null ? x.text : x.type + ": " + x.text)).Concat(new[] { stopped ? "the time ran out before anything was found" : null }).Where(x => !string.IsNullOrEmpty(x)).ToList();
        }

        public sealed class Reason { public string type, code, text; }

        /// <summary>One interchange as finished roads, already joined to the highways that are there.</summary>
        public sealed class Plan
        {
            public string type, about;
            public double[] size_m = new double[2];
            public double highest_road_m, tightest_ramp_m;
            public bool steeper, weaves;
            public JObject settings_used;
            public List<Node> nodes = new List<Node>();
            public List<Road> roads = new List<Road>();
            /// <summary>Ids of the segments that it takes the place of.</summary>
            public List<string> remove = new List<string>();
            /// <summary>Numbers of the nodes that get traffic lights.</summary>
            public List<int> lights = new List<int>();
            /// <summary>Only with diagnostics, for the scripted test: see Faults.</summary>
            public JArray joints, posts;
            [JsonIgnore] public double Size => Math.Max(size_m[0], size_m[1]);
        }

        /// <summary>joins: the id of the node in the city that this one is, or null for a new one.</summary>
        public sealed class Node { public double[] at; public string joins; }

        /// <summary>from and to are numbers in nodes. curve: four places, in the direction of the traffic.</summary>
        public sealed class Road { public string prefab, name; public int from, to; public double[][] curve; public Flags flags = new Flags(); }

        /// <summary>The game's CompositionFlags of a road.</summary>
        public sealed class Flags { public uint general, left, right; }

        /// <summary>Its types and settings. type: a word in a type's name, or null for all.</summary>
        public static JObject Describe(string type)
        {
            Need();
            try { return JObject.Parse(s_Describe(type)); }
            catch (Exception e) { throw Broken(e); }
        }

        /// <summary>
        /// Works out an interchange. better: gets the best plan so far, from another thread, or null. Never wait for this on the main thread: Instachange
        /// reads the city there. A question that cannot be answered comes back as an answer; an error is a fault of one of the two mods.
        /// </summary>
        public static async Task<Answer> Solve(JObject question, Action<Plan> better, CancellationToken stop)
        {
            Need();
            try
            {
                Action<string> heard = x =>
                {
                    if (better == null) return;
                    try { var p = Read(x).plans.FirstOrDefault(); if (p != null) better(p); }
                    catch (Exception e) { Mod.log.Warn("Instachange, on the way: " + e.Message); } // only a picture
                };
                string text = await Answered(question, heard, stop).ConfigureAwait(false); if (text == null) return new Answer { stopped = true };
                var r = Read(text);
                if (r.faults != null && r.faults.Count > 0) Mod.log.Warn("Instachange left types out, which is a fault in it: " + r.faults.ToString(Formatting.None));
                return r;
            }
            catch (Exception e) { throw Broken(e); }
        }

        /// <summary>What it answers, or null when it was stopped and gave nothing back.</summary>
        private static async Task<string> Answered(JObject question, Action<string> heard, CancellationToken stop)
        {
            var s = question["seconds"]; double seconds = s != null && (s.Type == JTokenType.Integer || s.Type == JTokenType.Float) ? Math.Max(0, Math.Min(600, (double)s)) : 40;
            string asked = question.ToString(Formatting.None);
            using (var end = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                var token = end.Token; var solving = Task.Run(() => s_Solve(asked, heard, token));
                try { await Task.WhenAny(solving, Task.Delay(TimeSpan.FromSeconds(seconds) + Margin, token)).ConfigureAwait(false); }
                finally { if (!solving.IsCompleted) end.Cancel(); }
                if (!solving.IsCompleted) await Task.WhenAny(solving, Task.Delay(Grace)).ConfigureAwait(false);
                if (!solving.IsCompleted) { if (stop.IsCancellationRequested) return null; throw new TimeoutException("no answer in time"); }
                try { return await solving.ConfigureAwait(false); }
                catch (OperationCanceledException) { return null; }
            }
        }

        private static void Need() { string no = Problem; if (no != null) throw new ToolError(no); }

        private static ToolError Broken(Exception e)
        {
            Mod.log.Warn("Instachange: " + e);
            return new ToolError("The Instachange mod did not answer as expected, which is a fault in one of the two mods and not in the question. Tell the player.");
        }

        /// <summary>An answer, checked: nothing that is built may rest on a number that points nowhere.</summary>
        internal static Answer Read(string text)
        {
            var r = JsonConvert.DeserializeObject<Answer>(text) ?? throw new FormatException("an empty answer");
            foreach (var p in r.plans)
            {
                string wrong = p.type == null || p.size_m?.Length != 2 || p.roads.Count == 0 ? "a plan without a type, a size or roads"
                    : p.nodes.Any(n => !Place(n.at)) ? "a node without a place"
                    : p.roads.Any(x => string.IsNullOrEmpty(x.prefab) || x.curve == null || x.curve.Length != 4 || !x.curve.All(Place)) ? "a road without a type or a curve"
                    : p.roads.Any(x => x.from < 0 || x.from >= p.nodes.Count || x.to < 0 || x.to >= p.nodes.Count || x.from == x.to) || p.lights.Any(i => i < 0 || i >= p.nodes.Count) ? "a node that is not there"
                    : p.nodes.Any(n => n.joins != null && !Id(n.joins)) || !p.remove.All(Id) ? "an id that is none" : null;
                if (wrong != null) throw new FormatException(wrong);
            }
            return r;
        }

        /// <summary>The game's entity as text, such as 123:4.</summary>
        private static bool Id(string s) { var p = (s ?? "").Split(':'); return p.Length == 2 && p.All(x => x.Length > 0 && x.All(c => c >= '0' && c <= '9') && int.TryParse(x, out _)); }

        private static bool Place(double[] p) => p != null && p.Length == 3 && p.All(v => !double.IsNaN(v) && !double.IsInfinity(v));
    }
}
