using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// The guides that come with the mod: the .md files of the folder guides, built into the DLL. To change a text, change the file.
    /// They are never written into the player's folder, so an update always brings the new text and cannot touch what the player wrote.
    /// A file of the player's with a guide's name, in the set for all cities, takes the guide's place. guides.json beside those files keeps
    /// what is switched off, and which text of the mod a copy began with, so that the window can say that there is a newer one.
    /// No game types, so it can be tested outside the game.
    /// </summary>
    public static class Guides
    {
        /// <summary>Not sent with the prompt: it goes along when the agent looks for ready-made interchanges, or when place_interchange found none that fits, because then it may build one by hand.</summary>
        public const string Interchanges = "Interchanges.md";
        /// <summary>The building style, taken out of the fixed instructions so that the player can change it.</summary>
        public const string HowToBuild = "How to build.md";
        /// <summary>These two go with every chat. Every other guide costs nothing until it is needed: Interchanges.md goes with the search for them, and the
        /// planning guides (all the rest, so a new file in the folder is one) before the agent plans. See Read, BeforePlan and ForPlanning.</summary>
        private static readonly string[] s_Always = { HowToBuild, "City planning.md" };
        /// <summary>The only planning guide that highway work needs.</summary>
        public const string RoadDesign = "Road design.md";
        /// <summary>The section of a planning guide that each helper of a split build gets with its area.</summary>
        private const string AreaSection = "## Inside one area";
        private const string Prefix = "guide/";
        private static readonly object s_Lock = new object();

        /// <summary>Name and text. The tests put their own here.</summary>
        internal static Dictionary<string, string> Shipped = Built();

        private static Dictionary<string, string> Built()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var a = typeof(Guides).Assembly;
            foreach (string n in a.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)))
                using (var r = new StreamReader(a.GetManifestResourceStream(n), Encoding.UTF8)) d[n.Substring(Prefix.Length)] = r.ReadToEnd().Replace("\r\n", "\n").Trim();
            return d;
        }

        public static bool Has(string name) => name != null && Shipped.ContainsKey(name);
        private static string Mark(string text)
        {
            using (var h = SHA256.Create()) return string.Concat(h.ComputeHash(Encoding.UTF8.GetBytes(text)).Take(8).Select(b => b.ToString("x2")));
        }

        // ---- what the player chose ----

        private static string FileName => Path.Combine(Rules.Root, "guides.json");
        private static JObject State()
        {
            try { if (File.Exists(FileName)) return JObject.Parse(File.ReadAllText(FileName)); }
            catch (JsonException) { Mod.log.Warn("guides.json is broken: all guides count as on"); }
            catch (Exception e) { Mod.log.Warn("guides: " + e.GetType().Name); }
            return new JObject();
        }
        private static void Change(Action<JObject> change)
        {
            lock (s_Lock)
            {
                var s = State();
                change(s);
                Directory.CreateDirectory(Rules.Root);
                string part = FileName + ".new";
                File.WriteAllText(part, s.ToString());
                if (File.Exists(FileName)) File.Delete(FileName);
                File.Move(part, FileName);
            }
        }

        private static bool On(JObject s, string name) => !((s["off"] as JArray)?.Any(x => string.Equals(Json.Str(x), name, StringComparison.OrdinalIgnoreCase)) ?? false);

        internal static void Switch(string name, bool on)
        {
            if (!Has(name)) throw new ToolError("There is no such guide.");
            Change(s =>
            {
                var off = new JArray((s["off"] as JArray ?? new JArray()).Where(x => !string.Equals(Json.Str(x), name, StringComparison.OrdinalIgnoreCase)));
                if (!on) off.Add(name);
                s["off"] = off;
            });
        }

        /// <summary>The player saved a copy: it knows the mod's text of today.</summary>
        internal static void Copied(string name) => Change(s =>
        {
            var from = s["from"] as JObject ?? new JObject();
            from[name.ToLowerInvariant()] = Mark(Shipped[name]);
            s["from"] = from;
        });

        // ---- what the agent gets ----

        /// <summary>For the start of the standing instructions: the guides that are on and that the player has no copy of. own: the names of the player's files for all cities.</summary>
        internal static string Text(ICollection<string> own)
        {
            if (Shipped.Count == 0) return "";
            var s = State();
            return string.Join("\n\n", Shipped.Where(g => !OnDemand(g.Key) && On(s, g.Key) && !own.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Value));
        }

        /// <summary>The building style for a program that connects without the chat, such as --terminal: it gets no standing instructions. With a blank line before it, or "".</summary>
        internal static string Style()
        {
            try
            {
                string text = Rules.Own(HowToBuild) ?? (Has(HowToBuild) && On(State(), HowToBuild) ? Shipped[HowToBuild] : "");
                return text == "" ? "" : "\n\n" + text;
            }
            catch (Exception e) { Mod.log.Warn("guides: " + e.GetType().Name); return ""; }
        }

        private static bool OnDemand(string name) => Has(name) && !s_Always.Contains(name, StringComparer.OrdinalIgnoreCase);
        /// <summary>A player's copy of a guide that goes along when it is needed and not with the prompt.</summary>
        internal static bool Later(string name, string city) => city == "" && OnDemand(name);
        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static readonly Regex s_Asks = new Regex(@"interchange|spui|single.?point|diamond|dumbbell|trumpet|clover|stack|turbine", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Dictionary<string, DateTime> s_Given = new Dictionary<string, DateTime>(); // by helper job; "" is everybody else
        /// <summary>A long job summarises its own chat, and the guide can be lost in that: after this time it goes along again.</summary>
        public static TimeSpan Again = TimeSpan.FromMinutes(10);

        /// <summary>A new prompt can be a new conversation, which does not have the guide yet.</summary>
        public static void NewPrompt() { lock (s_Given) s_Given.Clear(); }

        /// <summary>The interchange guide, when this search is for ready-made interchanges and the asker did not just get it. Else null.</summary>
        internal static string ForSearch(string tool, JObject args, string job)
        {
            if (tool != "search_prefabs" || Json.Str(args["category"]) != "stamp" && !s_Asks.IsMatch(Json.Str(args["query"]) ?? "")) return null;
            return Give(job);
        }

        // ---- the planning guides ----

        /// <summary>The guides that a conversation has. Of the game's chat, and of the programs that connect without it.</summary>
        private static readonly HashSet<string> s_Chat = new HashSet<string>(StringComparer.OrdinalIgnoreCase), s_Other = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static HashSet<string> Known(Caller who) => who == null || who.chat ? s_Chat : s_Other; // null: the agent with an API key
        /// <summary>A conversation began that has no guide yet: a new chat, or a fresh start of a long one.</summary>
        public static void NewTalk(bool chat = true) { lock (s_Given) (chat ? s_Chat : s_Other).Clear(); }

        private static List<string> Planning() => Shipped.Keys.Where(n => OnDemand(n) && !Is(n, Interchanges)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        private static string Short(string name) => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 3) : name;
        /// <summary>The player's copy, else the mod's text, or "" when it is switched off.</summary>
        private static string Used(string name) => Rules.Own(name) ?? (On(State(), name) ? Shipped[name] : "");

        /// <summary>The agent asks for guides itself, best before it plans: it hears of this in the fixed instructions.</summary>
        public static readonly Tool Read = new Tool
        {
            name = "read_guide", writes = false,
            description = "The mod's guides. Without guide: all planning guides at once, City layout (centre, districts, blocks, parks, edges) and Road design (spacing of main roads, junctions, lanes, highways through a city). Read them before you plan a town, district or suburb, or several main roads, once per conversation. Not needed for small jobs. Interchanges is only for building one by hand.",
            schema = new JObject { ["type"] = "object", ["properties"] = new JObject { ["guide"] = new JObject { ["type"] = "string", ["enum"] = new JArray(Shipped.Keys.OrderBy(n => n, StringComparer.Ordinal).Select(Short)) } }, ["required"] = new JArray() },
            run = a => Task.FromResult<object>(Asked(Json.Str(a["guide"])))
        };

        private static object Asked(string guide)
        {
            var names = string.IsNullOrWhiteSpace(guide) ? Planning() : Shipped.Keys.Where(n => Is(Short(n), Short(guide.Trim()))).ToList();
            if (names.Count == 0) throw new ToolError(string.IsNullOrWhiteSpace(guide) ? "There are no planning guides." : "There is no such guide. There are: " + string.Join(", ", Shipped.Keys.Select(Short).OrderBy(n => n, StringComparer.Ordinal)) + ".");
            var o = new JObject();
            foreach (string n in names) { string text = Used(n); o[Short(n)] = text == "" ? "The player switched this guide off." : text; }
            o["note"] = "What the player says counts more.";
            return o;
        }

        /// <summary>After an answer of read_guide: the conversation has these now.</summary>
        private static void Got(JObject args, Caller who)
        {
            string guide = Json.Str(args["guide"]);
            lock (s_Given) foreach (string n in string.IsNullOrWhiteSpace(guide) ? Planning() : new List<string> { Short(guide.Trim()) + ".md" }) Known(who).Add(n);
        }

        /// <summary>Those of names that are on and that the conversation does not have yet, as one text, or null. It counts as given.</summary>
        private static string Missing(IEnumerable<string> names, Caller who)
        {
            try
            {
                var texts = new List<string>();
                lock (s_Given)
                    foreach (string n in names)
                    {
                        if (!Has(n) || Known(who).Contains(n)) continue;
                        string text = Used(n);
                        if (text == "") continue;
                        Known(who).Add(n);
                        texts.Add(text);
                    }
                return texts.Count == 0 ? null : string.Join("\n\n", texts);
            }
            catch (Exception e) { Mod.log.Warn("guides: " + e.GetType().Name); return null; }
        }

        /// <summary>
        /// The planner did not read the guides first, so its plan comes back once, with them. After the plan is stored would be too late: the player
        /// builds it with one click. Null when it has them, or when they are off.
        /// </summary>
        internal static string BeforePlan(Caller who = null)
        {
            string text = Missing(Planning(), who);
            return text == null ? null : "Not stored yet: this conversation has not had the planning guides, which follow. Check your plan against them, change what does not hold up, and call propose_plan again. " +
                "Look above all at where main roads end, at each district's centre, shops, school and park, and at power, water and sewage. What the player says counts more.\n\n" + text;
        }

        /// <summary>
        /// For who starts on roads without having read them: with the first look or preview for highways, and with the first big street grid or
        /// batch of main roads. Not for the helpers of a plan, whose brief has what matters. Once per conversation. Else null.
        /// </summary>
        internal static string ForPlanning(string tool, JObject args, Caller who)
        {
            if (args == null || who?.bench == true || who?.job != null) return null;
            if (tool == Read.name) { Got(args, who); return null; }
            string text = tool == "survey_site" || tool == "build_network" && args["dry_run"]?.Type == JTokenType.Boolean && (bool)args["dry_run"] ? Missing(new[] { RoadDesign }, who)
                : Grid(tool, args) || MainRoads(tool, args) > 1 ? Missing(Planning(), who) : null;
            return text == null ? null : "[The mod's planning guides, for the rest of this work. What the player says counts more:]\n" + text;
        }

        private static IEnumerable<JObject> Steps(JObject args) => (args["steps"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>();
        private const double BigGrid = 400; // metres from corner to corner
        private static bool Grid(string tool, JObject args)
        {
            if (args == null) return false;
            if (tool == "do_steps") return Steps(args).Any(s => Grid(Json.Str(s["tool"]), s["args"] as JObject));
            if (tool != "build_grid") return false;
            if (args["selection"]?.Type == JTokenType.Boolean && (bool)args["selection"]) return true;
            return args["corner"] is JArray a && args["opposite"] is JArray b && a.Count == 2 && b.Count == 2 && Number(a[0], out var x) && Number(a[1], out var z) && Number(b[0], out var u) && Number(b[1], out var v)
                && Math.Sqrt((u - x) * (u - x) + (v - z) * (v - z)) >= BigGrid;
        }
        private static bool Number(JToken t, out double d) { d = 0; if (t.Type != JTokenType.Integer && t.Type != JTokenType.Float) return false; d = (double)t; return true; }
        private static readonly Regex s_Main = new Regex(@"\b(medium|large)\b.*\broad\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static int MainRoads(string tool, JObject args)
        {
            if (args == null) return 0;
            if (tool == "do_steps") return Steps(args).Sum(s => MainRoads(Json.Str(s["tool"]), s["args"] as JObject));
            if (tool != "build_road") return 0;
            string prefab = Json.Str(args["prefab"]) ?? "";
            return new[] { prefab }.Concat((args["more"] as JArray)?.OfType<JObject>().Select(m => Json.Str(m["prefab"]) ?? prefab) ?? Enumerable.Empty<string>()).Count(s_Main.IsMatch);
        }

        /// <summary>For a helper's area: the part of the planning guides that is about filling one area. It ends with a line break, or is "".</summary>
        internal static string ForArea()
        {
            try
            {
                var parts = new List<string>();
                foreach (string n in Planning())
                {
                    string text = "\n" + Used(n);
                    int at = text.IndexOf("\n" + AreaSection + "\n", StringComparison.OrdinalIgnoreCase);
                    if (at < 0) continue;
                    at += AreaSection.Length + 2;
                    int end = text.IndexOf("\n## ", at, StringComparison.Ordinal);
                    parts.Add((end < 0 ? text.Substring(at) : text.Substring(at, end - at)).Trim());
                }
                return parts.Count == 0 ? "" : "[How to fill an area:]\n" + string.Join("\n", parts) + "\n[Your area:]\n";
            }
            catch (Exception e) { Mod.log.Warn("guides: " + e.GetType().Name); return ""; }
        }

        // ---- hints ----

        private const string HighwayHint = "For highways and ramps the highway tools are better: build_network for several places or junctions in one call, build_highway for one road, also a ramp partway on a highway. They work out wide bends and exact heights, and build the nearest line that fits. road_calculator only gives a price or a check first. build_road follows the ground between its points.",
            InterchangeHint = "On an existing highway, place_interchange is better than placing one by hand: it makes one to measure for the highway and the land, and joins it.",
            NoHighwayHint = " Where there is no highway yet, build the through highway first, with interchanges_at for its junctions, or the whole network with build_network; roads between interchanges that stand already often do not fit.";
        private static readonly Regex s_Highway = new Regex(@"\bhighway\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// A pointer to the better tool, once per prompt and kind, when the agent lays a highway or puts down an interchange by hand. Nothing is
        /// refused: both can be right. In R's run of 2026-12-24 the agent drew the big bend itself after refusals, and lost an interchange to a 12% ramp.
        /// </summary>
        internal static string Pointer(string tool, JObject args, string job, bool calculator)
        {
            if (args == null) return null;
            if (tool == "do_steps")
            {
                foreach (var s in Steps(args)) { string p = Pointer(Json.Str(s["tool"]), s["args"] as JObject, job, calculator); if (p != null) return p; }
                return null;
            }
            if (tool != "build_road" && tool != "place_building") return null;
            string name = Json.Str(args["prefab"]) ?? "", text =
                tool == "build_road" ? !calculator || !s_Highway.IsMatch(name) ? null : HighwayHint
                : !s_Asks.IsMatch(name) ? null : InterchangeHint + (calculator ? NoHighwayHint : "");
            if (text == null) return null;
            lock (s_Given) { string key = "pointer " + tool + " " + job; if (s_Given.ContainsKey(key)) return null; s_Given[key] = DateTime.UtcNow; }
            return "[Hint from the mod: " + text + "]";
        }

        /// <summary>The same when place_interchange has none that fits. By its message, because a long call fails in wait_for_work.</summary>
        internal static string ForFailure(string message, string job) => message.IndexOf("ready-made interchange", StringComparison.OrdinalIgnoreCase) >= 0 ? Give(job) : null;

        private static string Give(string job)
        {
            if (!Has(Interchanges)) return null;
            try
            {
                string own = Rules.Own(Interchanges), text = own ?? (On(State(), Interchanges) ? Shipped[Interchanges] : "");
                if (text == "") return null;
                lock (s_Given)
                {
                    if (s_Given.TryGetValue(job ?? "", out var at) && DateTime.UtcNow - at < Again) return null;
                    s_Given[job ?? ""] = DateTime.UtcNow;
                }
                return (own != null ? "[The player's own guide for interchanges:]\n" : "[The mod's guide for interchanges. What the player says counts more:]\n") + text;
            }
            catch (Exception e) { Mod.log.Warn("guides: " + e.GetType().Name); return null; } // the tool itself still answers
        }

        // ---- the window ----

        /// <summary>The rest of what the agents are told, for the player to read. Made from the texts in use, so it is never out of date.</summary>
        internal static JArray Fixed()
        {
            string rules = "WHO THE AGENT IS\n\n" + Direct.Role.Trim() + "\n\nHOW THE CITY TOOLS WORK\n\n" + Mcp.Instructions
                + "\n\nFOR A HELPER THAT BUILDS ONE AREA\n\n" + Plans.AreaText.Trim() + "\n\nFOR A HELPER THAT BUILDS ONE INTERCHANGE OR STRETCH OF HIGHWAY\n\n" + Plans.PieceText.Trim()
                + "\n\nWHEN MAIN ROADS OF A PLAN ARE MISSING\n\n" + Plans.MendText + "\n\nHINTS WHEN THE AGENT PICKS A HARDER TOOL\n\n" + string.Join("\n\n", HighwayHint, InterchangeHint, NoHighwayHint.Trim());
            string tools = string.Join("\n\n", Mcp.Described().Select(t => t.Key + "\n" + t.Value));
            return new JArray(new JObject { ["name"] = "Fixed rules", ["text"] = rules }, new JObject { ["name"] = "What each tool says", ["text"] = tools });
        }

        /// <summary>own: the names of the player's files for all cities. newer: the player's copy began with an older text of the mod.</summary>
        internal static JArray Snapshot(ICollection<string> own)
        {
            var s = State();
            return new JArray(Shipped.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
            {
                bool mine = own.Contains(g.Key, StringComparer.OrdinalIgnoreCase);
                string from = Json.Str((s["from"] as JObject)?[g.Key.ToLowerInvariant()]);
                return new JObject { ["name"] = g.Key, ["text"] = g.Value, ["on"] = On(s, g.Key), ["own"] = mine, ["newer"] = mine && from != null && from != Mark(g.Value), ["later"] = OnDemand(g.Key) };
            }));
        }
    }
}
