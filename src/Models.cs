using System;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// The models that the player can choose in the window. The Claude key, the OpenAI key, the local server and the Subcontractor app each keep their own choice:
    /// a key costs money per token, a local model is free, and the app uses the plan and also has "Default", which leaves it to Claude Code.
    /// A new choice counts from the next prompt. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Models
    {
        public sealed class Model
        {
            /// <summary>line: Claude Code's name for the newest model of its kind, or the middle of OpenAI's name. id: for the API.</summary>
            public string line, id, name;
            public double input, output, write, read; // USD per million tokens, caching for the shortest time
            /// <summary>Requests with more input tokens than this cost so many times as much. 0: one price.</summary>
            public long dearAbove;
            public double dearIn = 1, dearOut = 1;
            /// <summary>The API can send its notes between tool calls apart from its thinking. Others write them as normal text.</summary>
            public bool notes = true;

            public double Cost(long fresh, long written, long cached, long answer)
            {
                bool dear = dearAbove > 0 && fresh + written + cached > dearAbove;
                return ((fresh * input + written * write + cached * read) * (dear ? dearIn : 1) + answer * output * (dear ? dearOut : 1)) / 1e6;
            }
        }

        // Prices and names: platform.claude.com, 2026-12-22.
        public static readonly Model[] All =
        {
            new Model { line = "fable", id = "claude-fable-5-2", name = "Fable 5.2", input = 8, output = 40, write = 10, read = 0.2 },
            new Model { line = "opus", id = "claude-opus-5-6", name = "Opus 5.6", input = 4, output = 20, write = 5, read = 0.2 },
            new Model { line = "sonnet", id = "claude-sonnet-5-6", name = "Sonnet 5.6", input = 2, output = 10, write = 2.5, read = 0.1 },
            new Model { line = "haiku", id = "claude-haiku-5-5", name = "Haiku 5.5", input = 0.1, output = 0.5, write = 0.125, read = 0.01, dearAbove = 100000, dearIn = 5, dearOut = 5, notes = false },
        };
        // Prices and names: developers.openai.com, 2026-12-22.
        public static readonly Model[] OpenAi =
        {
            new Model { line = "astra", id = "gpt-6.3-astra", name = "GPT-6.3 Astra", input = 8, output = 40, write = 10, read = 0.4, dearAbove = 272000, dearIn = 2, dearOut = 1.5 },
            new Model { line = "sol", id = "gpt-6.2-sol", name = "GPT-6.2 Sol", input = 2, output = 10, write = 2.5, read = 0.1, dearAbove = 272000, dearIn = 2, dearOut = 1.5 },
            new Model { line = "terra", id = "gpt-6.1-terra", name = "GPT-6.1 Terra", input = 1, output = 5, write = 1.25, read = 0.05, dearAbove = 272000, dearIn = 2, dearOut = 1.5 },
            new Model { line = "luna", id = "gpt-6-luna", name = "GPT-6 Luna", input = 0.1, output = 0.5, write = 0.125, read = 0.01, dearAbove = 272000, dearIn = 2, dearOut = 1.5 },
        };
        private static volatile Model[] s_OpenAi = OpenAi; // those that the player's key can use

        /// <summary>From OpenAI: the models of this key. Only those with a known price are offered, because the spending limit needs it. False when there is none.</summary>
        public static bool Offer(JObject list)
        {
            var ids = new System.Collections.Generic.HashSet<string>((list["data"] as JArray ?? new JArray()).OfType<JObject>().Select(m => Json.Str(m["id"]) ?? ""));
            var some = OpenAi.Where(m => ids.Contains(m.id)).ToArray();
            if (some.Length > 0) s_OpenAi = some;
            return some.Length > 0;
        }

        private static readonly Model Usual = All.First(m => m.line == "sonnet"); // the owner's default, 2026-12-23: Sonnet at medium effort

        /// <summary>The choice for the agent inside the game. by: claude, openai or local.</summary>
        public static Model Now(string by)
        {
            if (by == "openai") { var a = s_OpenAi; return a.FirstOrDefault(m => m.id == Mod.config.openAiModel) ?? a.FirstOrDefault(m => (Mod.config.openAiModel ?? "").EndsWith("-" + m.line)) ?? a.FirstOrDefault(m => m.line == "sol") ?? a[0]; }
            if (by == "local") { string id = Mod.config.localModel ?? ""; return new Model { line = id, id = id, name = Short(id), notes = false }; }
            return Api;
        }

        /// <summary>llama.cpp names a model by its file, with the whole path.</summary>
        internal static string Short(string id)
        {
            string s = Regex.Replace(id.Substring(id.LastIndexOfAny(new[] { '/', '\\' }) + 1), @"(-\d{5}-of-\d{5})?\.gguf$", "");
            return s.Length > 40 ? s.Substring(0, 39) + "…" : s == "" ? "local model" : s;
        }

        /// <summary>For the Claude API. A model of an earlier version of the mod becomes the newest of its kind, so that a cheap choice stays cheap.</summary>
        public static Model Api => Find(Mod.config.model);
        public static Model Find(string id) => All.FirstOrDefault(m => m.id == id) ?? All.FirstOrDefault(m => (id ?? "").StartsWith("claude-" + m.line + "-")) ?? Usual;

        /// <summary>For the Subcontractor app: a line. With Claude Code, Sonnet when the player chose none; with Codex, "" leaves it to Codex.</summary>
        public static string App => Agents.Codex ? Mod.config.codexModel ?? "" : All.Any(m => m.line == Mod.config.appModel) ? Mod.config.appModel : Usual.line;
        /// <summary>What Codex offers this player: ids and names.</summary>
        private static volatile string[][] s_Codex = new string[0][];
        private static volatile string s_Used = ""; // what Claude Code really runs for this choice

        /// <summary>The player chose a line in the window.</summary>
        public static void Choose(string line)
        {
            string by = Direct.By;
            var m = All.FirstOrDefault(x => x.line == line);
            if (by == "openai") { var o = s_OpenAi.FirstOrDefault(x => x.line == line); if (o == null) return; Mod.config.openAiModel = o.id; }
            else if (by == "local") { if (!Direct.Served.Contains(line)) return; Mod.config.localModel = line; }
            else if (by == "claude") { if (m == null) return; Mod.config.model = m.id; }
            else if (Agents.Codex) { if (line != "" && s_Codex.All(x => x[0] != line)) return; if (line != App) { Mod.config.codexModel = line; s_Used = ""; } }
            else if (m == null && line != "") return;
            else if (line != App) { Mod.config.appModel = line; s_Used = ""; }
            Mod.config.Save();
            Chat.Touch();
        }

        /// <summary>From the bridge: Codex's list, [{"id":"gpt-6.2-sol","name":"GPT-6.2-Sol"}]. A choice that is gone becomes the default.</summary>
        public static void Codex(JToken list)
        {
            if (!(list is JArray a) || a.Count == 0) return;
            s_Codex = a.OfType<JObject>().Select(m => new[] { Json.Str(m["id"]), Json.Str(m["name"]) }).Where(m => !string.IsNullOrEmpty(m[0]) && m[0].Length <= 100 && !string.IsNullOrEmpty(m[1])).Take(30).Select(m => new[] { m[0], Short(m[1]) }).ToArray();
            if (Mod.config.codexModel != "" && s_Codex.All(x => x[0] != Mod.config.codexModel)) { Mod.config.codexModel = ""; Mod.config.Save(); }
        }

        /// <summary>What Codex's requests would cost with an API key: a ChatGPT plan has no price per prompt, and hardmode needs one. calls: [[new, written, cached, answer]].</summary>
        public static double CodexCost(string id, JToken calls)
        {
            // A model without a known price counts as the one that the mod itself would take.
            var m = OpenAi.FirstOrDefault(x => x.id == id) ?? OpenAi.FirstOrDefault(x => (id ?? "").EndsWith("-" + x.line)) ?? OpenAi.First(x => x.line == "sol");
            double usd = 0;
            if (calls is JArray a)
                foreach (var c in a.OfType<JArray>())
                    if (c.Count == 4 && c.All(x => x.Type == JTokenType.Integer && x is JValue v && v.Value is long n && n >= 0 && n < 10000000000)) usd += m.Cost((long)c[0], (long)c[1], (long)c[2], (long)c[3]);
            return usd;
        }

        /// <summary>From the bridge: the model that Claude Code or Codex started with, and the choice it was for.</summary>
        public static void Used(string id, string choice, bool codex)
        {
            if (id == null || codex != Agents.Codex || (choice ?? "") != App) return;
            if (codex) { s_Used = s_Codex.FirstOrDefault(c => c[0] == id)?[1] ?? Short(id); return; }
            var x = Regex.Match(id, @"^claude-([a-z]+)-(\d+)(?:-(\d{1,2}))?(?!\d)");
            s_Used = x.Success ? char.ToUpperInvariant(x.Groups[1].Value[0]) + x.Groups[1].Value.Substring(1) + " " + x.Groups[2].Value + (x.Groups[3].Success ? "." + x.Groups[3].Value : "") : id.Length > 40 ? id.Substring(0, 40) : id;
            // Claude Code's name ("opus") means the newest model that this Claude Code knows: an older Claude Code runs an older model.
            var known = x.Success ? All.FirstOrDefault(m => m.line == x.Groups[1].Value) : null;
            var k = known == null ? Match.Empty : Regex.Match(known.id, @"^claude-[a-z]+-(\d+)(?:-(\d{1,2}))?$");
            if (k.Success && Version(x.Groups[2].Value, x.Groups[3].Value) < Version(k.Groups[1].Value, k.Groups[2].Value)) s_Used += " (update Claude Code for " + known.name + ")";
        }

        /// <summary>Effort levels, as the Claude API and Claude Code take them; all of the Claude models offered here have all five (platform.claude.com, 2026-12-23).</summary>
        public static readonly string[] Efforts = { "low", "medium", "high", "xhigh", "max" };

        /// <summary>Where the player can choose the effort: Claude, with a key or through the app. Not Codex, OpenAI or a local model.</summary>
        public static bool EffortOffered => Direct.By == "claude" || (Direct.By == "" && !Agents.Codex);

        /// <summary>The chosen effort for the Claude API or for Claude Code in the app, "medium" when none.</summary>
        public static string ApiEffort => Efforts.Contains(Mod.config.effort) ? Mod.config.effort : "medium";
        public static string AppEffort => Agents.Codex ? "" : Efforts.Contains(Mod.config.appEffort) ? Mod.config.appEffort : "medium";

        public static void ChooseEffort(string level)
        {
            if (!EffortOffered || (level != "" && !Efforts.Contains(level))) return;
            if (Direct.By == "claude") Mod.config.effort = level == "" ? "" : level; else Mod.config.appEffort = level;
            Mod.config.Save();
            Chat.Touch();
        }

        /// <summary>For the window: the effort choice, or null where there is none.</summary>
        public static object EffortSnapshot()
        {
            if (!EffortOffered) return null;
            bool api = Direct.By == "claude";
            string now = api ? ApiEffort : AppEffort;
            var list = Efforts.Select(e => new { level = e, name = e == "xhigh" ? "Extra high" : char.ToUpperInvariant(e[0]) + e.Substring(1) }).ToArray();
            return new { now, list };
        }

        /// <summary>Helpers of a split build (Plans): Claude Code through the app only. Sonnet until the game test shows Haiku copes.</summary>
        public static readonly string[] Helpers = { "haiku", "sonnet", "opus" };
        public static bool HelpersOffered => Direct.By == "" && !Agents.Codex;
        public static string Helper => !HelpersOffered ? "" : Helpers.Contains(Mod.config.helperModel) ? Mod.config.helperModel : "sonnet";
        /// <summary>Medium for every helper: all three take the effort levels.</summary>
        public static string HelperEffort => HelpersOffered ? "medium" : "";

        /// <summary>The player chose Helpers: Off: no plans are offered and areas are not split. A plan that runs already goes on.</summary>
        public static bool HelpersOff => Mod.config.helpersOff;

        /// <summary>Helpers at once: 1 to 4, 3 when none was chosen.</summary>
        public static int HelperCount => Mod.config.helperCount >= 1 && Mod.config.helperCount <= 4 ? Mod.config.helperCount : 3;

        /// <summary>From the Helpers list: a model ("sonnet"), a number of helpers at once ("2"), or "off".</summary>
        public static void ChooseHelper(string line)
        {
            if (HelpersOffered && line == "off")
            {
                Mod.config.helpersOff = true;
                Mod.config.Save();
                Chat.Touch();
                return;
            }
            if (HelpersOffered && line != null && line.Length == 1 && line[0] >= '1' && line[0] <= '4')
            {
                Mod.config.helperCount = line[0] - '0';
                Mod.config.helpersOff = false;
                Mod.config.Save();
                Chat.Touch();
                return;
            }
            if (!HelpersOffered || !Helpers.Contains(line)) return;
            Mod.config.helperModel = line;
            Mod.config.Save();
            Chat.Touch();
        }

        public static object HelperSnapshot() => HelpersOffered ? new { now = Helper, count = HelperCount, off = HelpersOff, list = Helpers.Select(h => new { line = h, name = char.ToUpperInvariant(h[0]) + h.Substring(1) }).ToArray() } : null;

        private static int Version(string major, string minor) => int.Parse(major) * 100 + (minor == "" ? 0 : int.Parse(minor));

        /// <summary>For the window. used is empty until it is known.</summary>
        public static object Snapshot()
        {
            string by = Direct.By;
            if (by == "local") return new { now = Now(by).line, used = Now(by).name, list = Direct.Served.Take(30).Select(id => new { line = id, name = Short(id) }).ToArray() };
            if (by == "" && Agents.Codex) return new { now = App, used = s_Used, list = new[] { new { line = "", name = "Default" } }.Concat(s_Codex.Select(x => new { line = x[0], name = x[1] })).ToArray() };
            var list = (by == "openai" ? s_OpenAi : All).Select(m => new { m.line, name = char.ToUpperInvariant(m.line[0]) + m.line.Substring(1) });
            return new { now = by == "" ? App : Now(by).line, used = by == "" ? s_Used : Now(by).name, list = list.ToArray() };
        }
    }
}
