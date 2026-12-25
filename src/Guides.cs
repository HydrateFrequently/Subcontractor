using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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
            return string.Join("\n\n", Shipped.Where(g => !Is(g.Key, Interchanges) && On(s, g.Key) && !own.Contains(g.Key, StringComparer.OrdinalIgnoreCase)).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Value));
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

        /// <summary>A player's file that goes along with the interchange search and not with the prompt.</summary>
        internal static bool Later(string name, string city) => city == "" && Has(Interchanges) && Is(name, Interchanges);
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
                foreach (var s in (args["steps"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>()) { string p = Pointer(Json.Str(s["tool"]), s["args"] as JObject, job, calculator); if (p != null) return p; }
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
                return new JObject { ["name"] = g.Key, ["text"] = g.Value, ["on"] = On(s, g.Key), ["own"] = mine, ["newer"] = mine && from != null && from != Mark(g.Value), ["later"] = Is(g.Key, Interchanges) };
            }));
        }
    }
}
