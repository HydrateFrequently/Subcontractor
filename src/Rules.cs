using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// The player's standing instructions: .md files such as CLAUDE.md, written in the game's window or put in the folder by hand.
    /// One set is for all cities, and each city can have its own. A city is known by the id that the game keeps in all its saves, so two cities with one name stay apart.
    /// Only plain files directly in ModsData/CityMcp/instructions and in the city's folder below it are read or written; a name can never point anywhere else.
    /// They go to the agent with a prompt when they are new or changed, see Standing. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Rules
    {
        public const int MaxFile = 8000, MaxAll = 24000, MaxFiles = 20; // characters: every prompt pays for them
        private sealed class Doc { public string name, text, why, city; } // city: its id, or "" for all cities. text null: cannot be edited here. why: not used, for the player
        private static readonly Regex s_Name = new Regex(@"^[\p{L}\p{N}][\p{L}\p{N} ._\-]{0,59}\.md\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex s_Device = new Regex(@"^(con|prn|aux|nul|com\d|lpt\d) *\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); // Windows opens a device for these
        private static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false);
        private static readonly object s_Lock = new object();
        private static List<Doc> s_Docs = new List<Doc>();
        private static string s_Error = "";
        private static int s_Saved, s_Version = 1; // s_Saved: the window keeps its text until this goes up

        private static string s_City = "", s_CityName = ""; // the loaded city; no id: only the set for all cities

        internal static string Root => Path.Combine(Config.Dir, "instructions");

        /// <summary>The set's folder. A city's has its name for the player, but only the id at the end counts: the player can rename the city. Null when it is not there; make gives the name for a new one.</summary>
        private static string Dir(string city, bool make = false)
        {
            if (city == "") return Root;
            string all = Path.Combine(Root, "cities"), end = " (" + city + ")";
            var old = !Directory.Exists(all) ? null : new DirectoryInfo(all).GetDirectories().FirstOrDefault(d => d.Name.EndsWith(end, StringComparison.OrdinalIgnoreCase) && (d.Attributes & FileAttributes.ReparsePoint) == 0);
            if (old != null || !make) return old?.FullName;
            string name = Regex.Replace(s_CityName, @"[^\p{L}\p{N} _\-]", "").Trim();
            return Path.Combine(all, (name == "" ? "City" : name) + end);
        }

        /// <summary>The loaded city, or an empty id for none. Main thread, called often.</summary>
        public static void City(Guid id, string name)
        {
            string city = id == Guid.Empty ? "" : id.ToString("N").Substring(0, 12);
            name = Regex.Replace(name ?? "", @"[\p{C}\s]+", " ").Trim();
            if (name.Length > 40) name = name.Substring(0, 40);
            lock (s_Lock) { if (city == s_City && name == s_CityName) return; s_City = city; s_CityName = name; }
            Refresh();
        }

        public static int Version => Volatile.Read(ref s_Version);

        /// <summary>CLAUDE.md first, then by name. A file that is not used says why.</summary>
        private static List<Doc> Read()
        {
            string city;
            lock (s_Lock) city = s_City;
            int all = 0;
            var own = city == "" ? new List<Doc>() : Read(city, ref all); // first: when there is too much text, the city's own files are kept
            var docs = Read("", ref all);
            docs.AddRange(own);
            return docs;
        }

        private static List<Doc> Read(string city, ref int all)
        {
            var docs = new List<Doc>();
            string dir = Dir(city);
            if (dir == null || !Directory.Exists(dir)) return docs;
            var files = new DirectoryInfo(dir).GetFiles().Where(f => Good(f.Name) && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderBy(f => !f.Name.Equals("CLAUDE.md", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files.Take(MaxFiles))
            {
                var d = new Doc { name = f.Name, city = city };
                docs.Add(d);
                try
                {
                    string text = f.Length > MaxFile * 4 ? null : Clean(File.ReadAllText(f.FullName, s_Utf8));
                    if (text == null || text.Length > MaxFile) d.why = $"Not used: longer than {MaxFile} characters.";
                    else if (Direct.HasKey(text)) d.why = "Not used: it holds an API key.";
                    else
                    {
                        d.text = text;
                        if (text.Trim() == "") d.why = "Empty.";
                        else if (Guides.Later(f.Name, city)) { } // not in the prompt, so it takes no room there
                        else if (all + text.Length > MaxAll) d.why = $"Not used: all files together are longer than {MaxAll} characters.";
                        else all += text.Length;
                    }
                }
                catch (Exception e) { d.why = "Not used: it cannot be read."; Mod.log.Warn("instructions: " + e.GetType().Name); }
            }
            return docs;
        }

        private static bool Good(string name) => s_Name.IsMatch(name) && !s_Device.IsMatch(name);
        private static string Clean(string s) => Regex.Replace((s ?? "").Replace("\r\n", "\n").Replace('\r', '\n'), @"[\x00-\x08\x0B-\x1F\x7F]", "");

        /// <summary>All used files as one text for the agent, or "". Read from disk for every prompt, so a change outside the game counts too.</summary>
        public static string Text()
        {
            try
            {
                var docs = Read();
                var used = docs.Where(d => d.why == null && !Guides.Later(d.name, d.city)).ToList();
                Func<bool, string> Set = own => string.Join("\n\n", used.Where(d => d.city != "" == own).Select(d => "## " + d.name + "\n" + d.text.Trim()));
                string all = Set(false), city = Set(true), guide = Guides.Text(Names(docs));
                if (guide != "") all = guide + (all == "" ? "" : "\n\n# For all cities\n\n" + all);
                else if (all != "" && city != "") all = "# For all cities\n\n" + all;
                // Without the city's name: that can come from a downloaded save.
                return city == "" ? all : (all == "" ? "" : all + "\n\n") + "# Only for the city that is loaded now" + (all == "" ? "" : " (these count more than the ones for all cities)") + "\n\n" + city;
            }
            catch (Exception e) { Mod.log.Warn("instructions: " + e.GetType().Name); return ""; }
        }

        /// <summary>The player's files for all cities that count. One that is empty or too long does not take a guide's place.</summary>
        private static List<string> Names(List<Doc> docs) => docs.Where(d => d.city == "" && d.why == null).Select(d => d.name).ToList();

        /// <summary>The text of the player's own file for all cities, or null.</summary>
        internal static string Own(string name) => Read().Find(d => d.city == "" && d.why == null && d.name.Equals(name, StringComparison.OrdinalIgnoreCase))?.text.Trim();

        /// <summary>
        /// For the start of a message: the instructions when this conversation does not have them yet, or what became of them, or "".
        /// Not in the system prompt: Claude Code records that once per conversation, so a change would not arrive. The bridge has the same.
        /// </summary>
        internal static string Standing(string known, string now)
        {
            known = known ?? ""; now = now ?? "";
            if (now == known) return "";
            if (now == "") return "[The player removed the standing instructions. The earlier ones no longer count.]\n";
            return (known == "" ? "[The player's standing instructions, from files that they wrote for you or that came with the mod:]\n" : "[The player changed the standing instructions. These replace the earlier ones:]\n") + now + "\n";
        }

        // ---- the window ----

        public static void Refresh() => Do(() => { });

        /// <summary>The player opened the page. Only from then on the snapshot has the fixed texts: they are long, and before that the tools may not be there yet.</summary>
        public static void Open() { s_Opened = true; Refresh(); }
        private static volatile bool s_Opened;

        /// <summary>The set that the window means. The player may have loaded another city since then.</summary>
        private static string Asked(JObject q)
        {
            string city = Json.Str(q["city"]) ?? "";
            if (city != "" && city != s_City) throw new ToolError("Another city is loaded now. Copy your text and click Cancel, or load the first city again.");
            return city;
        }

        /// <summary>From the window: {name, text, was, city}. was is the text that the player began with, or null for a new file.</summary>
        public static void Save(string json) => Do(() =>
        {
            var q = Json.Parse(json);
            string name = (Json.Str(q["name"]) ?? "").Trim(), text = Clean(Json.Str(q["text"])), was = Json.Str(q["was"]), city = Asked(q), dir = Dir(city, true);
            if (!name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) name += ".md";
            if (!Good(name)) throw new ToolError("Use a short name of letters, digits, spaces, - and _.");
            if (text.Trim() == "") throw new ToolError("There is no text to save.");
            if (text.Length > MaxFile) throw new ToolError($"A file can have at most {MaxFile} characters.");
            if (Direct.HasKey(text)) throw new ToolError("The text holds an API key, so it was not saved.");
            bool guide = city == "" && Guides.Has(name);
            if (guide && was == null && text.Trim() == Guides.Shipped[name]) { s_Saved++; return; } // nothing changed: the mod's own text stays in use, and updates
            var docs = Read().FindAll(d => d.city == city);
            var old = docs.Find(d => d.name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (was == null && (old != null || File.Exists(Path.Combine(dir, name)))) throw new ToolError("There is a file with this name already.");
            if (was != null && old != null && old.text != was) throw new ToolError("The file was changed outside the game. Copy your text, click Cancel and open it again.");
            if (old == null && docs.Count >= MaxFiles) throw new ToolError($"There can be at most {MaxFiles} files here.");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, old?.name ?? name), part = file + ".new";
            File.WriteAllText(part, text, s_Utf8); // a crash here must not leave half a file
            if (File.Exists(file)) File.Delete(file);
            File.Move(part, file);
            s_Saved++;
            if (guide) Guides.Copied(name);
        });

        /// <summary>From the window: {name, city}. Puts the file aside as name.md.old, which the agent does not read.</summary>
        public static void Remove(string json) => Do(() =>
        {
            var q = Json.Parse(json);
            string name = Json.Str(q["name"]), city = Asked(q);
            var old = Read().Find(d => d.name == name && d.city == city);
            if (old == null) return;
            string file = Path.Combine(Dir(city), old.name);
            if (File.Exists(file + ".old")) File.Delete(file + ".old");
            File.Move(file, file + ".old");
            s_Saved++;
        });

        /// <summary>From the window: {name, on}. A guide of the mod.</summary>
        public static void Switch(string json) => Do(() => { var q = Json.Parse(json); Guides.Switch(Json.Str(q["name"]), q["on"]?.Type == JTokenType.Boolean && (bool)q["on"]); });

        private static void Do(Action change)
        {
            lock (s_Lock)
            {
                s_Error = "";
                try { change(); }
                catch (ToolError e) { s_Error = e.Message; }
                catch (Exception e) { s_Error = "The file could not be saved: " + e.GetType().Name; Mod.log.Warn("instructions: " + e.Message); }
                try { s_Docs = Read(); } catch (Exception e) { Mod.log.Warn("instructions: " + e.Message); }
                Interlocked.Increment(ref s_Version);
            }
        }

        public static string Snapshot() { lock (s_Lock) return JsonConvert.SerializeObject(new { files = s_Docs, guides = Guides.Snapshot(Names(s_Docs)), @fixed = s_Opened ? Guides.Fixed() : new JArray(), city = s_City, cityName = s_CityName, error = s_Error, saved = s_Saved, max = MaxFile }); }
    }
}
