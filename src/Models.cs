using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace CityMcp
{
    /// <summary>
    /// The Claude models that the player can choose in the window. The API key and the Subcontractor app each keep their own choice:
    /// one costs money per token, the other uses the plan and also has "Default", which leaves it to Claude Code.
    /// A new choice counts from the next prompt. No game types, so it can be tested outside the game.
    /// </summary>
    public static class Models
    {
        public sealed class Model
        {
            /// <summary>line: Claude Code's name for the newest model of its kind. id: for the API.</summary>
            public string line, id, name;
            public double input, output, write, read; // USD per million tokens, caching for 5 minutes
            /// <summary>Requests with more input tokens than this cost 5 times as much. 0: one price.</summary>
            public long dearAbove;
            /// <summary>The API can send its notes between tool calls apart from its thinking. Others write them as normal text.</summary>
            public bool notes = true;
        }

        // Prices and names: platform.claude.com, 2026-12-22.
        public static readonly Model[] All =
        {
            new Model { line = "fable", id = "claude-fable-5-2", name = "Fable 5.2", input = 8, output = 40, write = 10, read = 0.2 },
            new Model { line = "opus", id = "claude-opus-5-6", name = "Opus 5.6", input = 4, output = 20, write = 5, read = 0.2 },
            new Model { line = "sonnet", id = "claude-sonnet-5-6", name = "Sonnet 5.6", input = 2, output = 10, write = 2.5, read = 0.1 },
            new Model { line = "haiku", id = "claude-haiku-5-5", name = "Haiku 5.5", input = 0.1, output = 0.5, write = 0.125, read = 0.01, dearAbove = 100000, notes = false },
        };
        private static readonly Model Usual = All.First(m => m.line == "opus");

        /// <summary>For the agent with an API key. A model of an earlier version of the mod becomes the newest of its kind, so that a cheap choice stays cheap.</summary>
        public static Model Api => Find(Mod.config.model);
        public static Model Find(string id) => All.FirstOrDefault(m => m.id == id) ?? All.FirstOrDefault(m => (id ?? "").StartsWith("claude-" + m.line + "-")) ?? Usual;

        /// <summary>For the Subcontractor app: a line, or "" for the default.</summary>
        public static string App => All.Any(m => m.line == Mod.config.appModel) ? Mod.config.appModel : "";
        private static volatile string s_Used = ""; // what Claude Code really runs for this choice

        /// <summary>The player chose a line in the window.</summary>
        public static void Choose(string line)
        {
            var m = All.FirstOrDefault(x => x.line == line);
            if (Direct.On) { if (m == null) return; Mod.config.model = m.id; }
            else if (m == null && line != "") return;
            else if (line != App) { Mod.config.appModel = line; s_Used = ""; }
            Mod.config.Save();
            Chat.Touch();
        }

        /// <summary>From the bridge: the model that Claude Code started with, and the choice it was for.</summary>
        public static void Used(string id, string choice)
        {
            if (id == null || (choice ?? "") != App) return;
            var x = Regex.Match(id, @"^claude-([a-z]+)-(\d+)(?:-(\d{1,2}))?(?!\d)");
            s_Used = x.Success ? char.ToUpperInvariant(x.Groups[1].Value[0]) + x.Groups[1].Value.Substring(1) + " " + x.Groups[2].Value + (x.Groups[3].Success ? "." + x.Groups[3].Value : "") : id.Length > 40 ? id.Substring(0, 40) : id;
        }

        /// <summary>For the window. used is empty until it is known.</summary>
        public static object Snapshot()
        {
            bool api = Direct.On;
            var list = All.Select(m => new { m.line, name = char.ToUpperInvariant(m.line[0]) + m.line.Substring(1) });
            if (!api) list = new[] { new { line = "", name = "Default" } }.Concat(list);
            return new { now = api ? Api.line : App, used = api ? Api.name : s_Used, list = list.ToArray() };
        }
    }
}
