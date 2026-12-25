using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace CityMcp
{
    /// <summary>
    /// Tokens of the running prompt and of this game start, and the Claude plan limits that Claude Code reports.
    /// No game types, so it can be tested outside the game.
    /// </summary>
    public static class Usage
    {
        private const long MaxTokens = 10000000000;
        private static readonly object s_Lock = new object();
        /// <summary>Running totals per answer of the API: they are sent again as they grow, so only the newest counts.</summary>
        private static readonly Dictionary<string, (long input, long output, long cached)> s_Prompt = new Dictionary<string, (long, long, long)>();
        private static long s_SessionIn, s_SessionOut;
        private sealed class Window { public string name; public double used; public long resets; }
        private static readonly List<Window> s_Limits = new List<Window>();

        /// <summary>The chat's own count for the running prompt (not the helpers'): input, cached, output.</summary>
        public static (long input, long cached, long output) Prompt() { lock (s_Lock) { s_Prompt.TryGetValue("bridge", out var b); return (b.input, b.cached, b.output); } }

        private static int s_Turns; private static long s_Longest; private static long? s_Thinking;

        /// <summary>Of the chat's running prompt: the model's answers, the longest in tokens, and the thinking tokens. Null for what the app did not say.</summary>
        public static (int? turns, long longest, long? thinking) Turns() { lock (s_Lock) return (s_Turns > 0 ? s_Turns : (int?)null, s_Longest, s_Thinking); }

        /// <summary>A new prompt starts: its count starts at 0, the session's goes on.</summary>
        public static void Start() { lock (s_Lock) { s_Prompt.Clear(); s_Turns = 0; s_Longest = 0; s_Thinking = null; } }

        /// <summary>
        /// The running totals of one answer, or of a whole prompt when the bridge counts. input: all tokens sent, cached or not. Only growth is added to the session.
        /// </summary>
        public static void Set(string part, long input, long output, long cached = 0)
        {
            if (part == null || input < 0 || output < 0 || input > MaxTokens || output > MaxTokens) return;
            if (cached < 0 || cached > input) cached = 0; // cached is a part of input
            lock (s_Lock)
            {
                s_Prompt.TryGetValue(part, out var was);
                s_SessionIn += Math.Max(0, input - was.input);
                s_SessionOut += Math.Max(0, output - was.output);
                s_Prompt[part] = (Math.Max(input, was.input), Math.Max(output, was.output), Math.Max(cached, was.cached));
            }
        }

        /// <summary>From the bridge: {"input":n,"output":n,"cached":n}, the totals of the running prompt so far; cached is the part of input read from the cache.</summary>
        public static void Tokens(JObject e)
        {
            if (e["input"]?.Type == JTokenType.Integer && e["output"]?.Type == JTokenType.Integer)
            {
                // A job of a split build counts from 0 in its own conversation: a part of its own, and the bar adds all parts up.
                string job = Json.Str(e["job"]);
                long cached = e["cached"]?.Type == JTokenType.Integer ? Clamp(e["cached"]) : 0;
                Set(job == null ? "bridge" : "job " + job, Clamp(e["input"]), Clamp(e["output"]), cached);
                if (job == null)
                    lock (s_Lock)
                    {
                        if (e["turns"]?.Type == JTokenType.Integer) s_Turns = (int)Math.Max(0, Math.Min(100000, Clamp(e["turns"])));
                        if (e["longest"]?.Type == JTokenType.Integer) s_Longest = Math.Max(0, Clamp(e["longest"]));
                        if (e["thinking"]?.Type == JTokenType.Integer && Clamp(e["thinking"]) >= 0) s_Thinking = Clamp(e["thinking"]);
                    }
            }
        }

        private static long Clamp(JToken t) { try { return (long)t; } catch (OverflowException) { return -1; } }

        /// <summary>
        /// From the bridge: the plan's windows as Claude Code reports them in rate_limit_event, {"five_hour":{"used":0.76,"resets":1797810000},"seven_day":{...}}.
        /// Anything odd is left out, so the bar hides rather than guesses.
        /// </summary>
        public static void Limits(JToken windows)
        {
            if (!(windows is JObject w)) return;
            var got = new List<Window>();
            foreach (var pair in new[] { new[] { "five_hour", "5h" }, new[] { "seven_day", "7d" } })
            {
                string key = pair[0], name = pair[1];
                if (!(w[key] is JObject o)) continue;
                var used = o["used"]; var resets = o["resets"];
                if (used == null || (used.Type != JTokenType.Float && used.Type != JTokenType.Integer) || resets?.Type != JTokenType.Integer) continue;
                double u = (double)used;
                long r = Clamp(resets);
                if (!(u >= 0 && u <= 10) || r < 1600000000 || r > 4000000000) continue; // a fraction of the window, and a time in seconds
                got.Add(new Window { name = name, used = u, resets = r });
            }
            if (got.Count == 0) return; // a report without windows does not remove the ones that are known
            lock (s_Lock) { s_Limits.Clear(); s_Limits.AddRange(got); }
        }

        /// <summary>For the window. Limits are in % with the reset as Unix seconds; the window hides one whose reset has passed.</summary>
        public static object Snapshot()
        {
            lock (s_Lock)
            {
                long input = s_Prompt.Values.Sum(x => x.input), output = s_Prompt.Values.Sum(x => x.output), cached = s_Prompt.Values.Sum(x => x.cached);
                if (s_SessionIn + s_SessionOut == 0 && s_Limits.Count == 0) return null;
                return new { input, output, cached, session = s_SessionIn + s_SessionOut, limits = s_Limits.Select(l => new { l.name, used = Math.Round(l.used * 100, 1), l.resets }).ToArray() };
            }
        }
    }
}
