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
    /// Only plain files directly in ModsData/CityMcp/instructions are read or written; a name can never point anywhere else.
    /// They go to the agent with a prompt when they are new or changed, see Standing. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Rules
    {
        public const int MaxFile = 8000, MaxAll = 24000, MaxFiles = 20; // characters: every prompt pays for them
        private sealed class Doc { public string name, text, why; } // text null: cannot be edited here. why: not used, for the player
        private static readonly Regex s_Name = new Regex(@"^[\p{L}\p{N}][\p{L}\p{N} ._\-]{0,59}\.md\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex s_Device = new Regex(@"^(con|prn|aux|nul|com\d|lpt\d) *\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); // Windows opens a device for these
        private static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false);
        private static readonly object s_Lock = new object();
        private static List<Doc> s_Docs = new List<Doc>();
        private static string s_Error = "";
        private static int s_Saved, s_Version = 1; // s_Saved: the window keeps its text until this goes up

        private static string Dir => Path.Combine(Config.Dir, "instructions");
        public static int Version => Volatile.Read(ref s_Version);

        /// <summary>CLAUDE.md first, then by name. A file that is not used says why.</summary>
        private static List<Doc> Read()
        {
            var docs = new List<Doc>();
            if (!Directory.Exists(Dir)) return docs;
            var files = new DirectoryInfo(Dir).GetFiles().Where(f => Good(f.Name) && (f.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderBy(f => !f.Name.Equals("CLAUDE.md", StringComparison.OrdinalIgnoreCase)).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
            int all = 0;
            foreach (var f in files.Take(MaxFiles))
            {
                var d = new Doc { name = f.Name };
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
            try { return string.Join("\n\n", Read().Where(d => d.why == null).Select(d => "## " + d.name + "\n" + d.text.Trim())); }
            catch (Exception e) { Mod.log.Warn("instructions: " + e.GetType().Name); return ""; }
        }

        /// <summary>
        /// For the start of a message: the instructions when this conversation does not have them yet, or what became of them, or "".
        /// Not in the system prompt: Claude Code records that once per conversation, so a change would not arrive. The bridge has the same.
        /// </summary>
        internal static string Standing(string known, string now)
        {
            known = known ?? ""; now = now ?? "";
            if (now == known) return "";
            if (now == "") return "[The player removed the standing instructions. The earlier ones no longer count.]\n";
            return (known == "" ? "[The player's standing instructions, from files that they wrote for you:]\n" : "[The player changed the standing instructions. These replace the earlier ones:]\n") + now + "\n";
        }

        // ---- the window ----

        public static void Refresh() => Do(() => { });

        /// <summary>From the window: {name, text, was}. was is the text that the player began with, or null for a new file.</summary>
        public static void Save(string json) => Do(() =>
        {
            var q = Json.Parse(json);
            string name = (Json.Str(q["name"]) ?? "").Trim(), text = Clean(Json.Str(q["text"])), was = Json.Str(q["was"]);
            if (!name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) name += ".md";
            if (!Good(name)) throw new ToolError("Use a short name of letters, digits, spaces, - and _.");
            if (text.Trim() == "") throw new ToolError("There is no text to save.");
            if (text.Length > MaxFile) throw new ToolError($"A file can have at most {MaxFile} characters.");
            if (Direct.HasKey(text)) throw new ToolError("The text holds an API key, so it was not saved.");
            var docs = Read();
            var old = docs.Find(d => d.name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (was == null && (old != null || File.Exists(Path.Combine(Dir, name)))) throw new ToolError("There is a file with this name already.");
            if (was != null && old != null && old.text != was) throw new ToolError("The file was changed outside the game. Copy your text, click Cancel and open it again.");
            if (old == null && docs.Count >= MaxFiles) throw new ToolError($"There can be at most {MaxFiles} files.");
            Directory.CreateDirectory(Dir);
            string file = Path.Combine(Dir, old?.name ?? name), part = file + ".new";
            File.WriteAllText(part, text, s_Utf8); // a crash here must not leave half a file
            if (File.Exists(file)) File.Delete(file);
            File.Move(part, file);
            s_Saved++;
        });

        /// <summary>Puts the file aside as name.md.old, which the agent does not read.</summary>
        public static void Remove(string name) => Do(() =>
        {
            var old = Read().Find(d => d.name == name);
            if (old == null) return;
            string file = Path.Combine(Dir, old.name);
            if (File.Exists(file + ".old")) File.Delete(file + ".old");
            File.Move(file, file + ".old");
            s_Saved++;
        });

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

        public static string Snapshot() { lock (s_Lock) return JsonConvert.SerializeObject(new { files = s_Docs, error = s_Error, saved = s_Saved, max = MaxFile }); }
    }
}
